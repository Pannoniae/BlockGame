using System.Reflection.Metadata;
using BlockGame.main;
using BlockGame.net;
using BlockGame.render.model;
using BlockGame.ui;
using BlockGame.util.log;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace BlockGame.util;

public class Spy {
    public static bool enabled;

    private static string projectDir;

    private static FileSystemWatcher[]? spies;
    private static FileSystemWatcher? charSpy;

    /** ms without events before a file counts as saved. one save fires a bunch of events */
    private const int QUIET = 400;
    /** ms to keep retrying a locked/half-written file */
    private const int GIVEUP = 10000;

    /** changed files -> last event / first failure (0 = none), guarded by itself */
    private static readonly Dictionary<string, (long last, long fail)> pending = new(StringComparer.OrdinalIgnoreCase);
    private static Timer? timer;
    /** full path of the custom skin */
    private static string skinSrc;


    public static void init() {
        enabled = Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1" || MetadataUpdater.IsSupported;

        Log.info(enabled ? "Spy enabled" : "No spy!");

        // output working directory
        Log.info("Working directory: " + Directory.GetCurrentDirectory());

        if (enabled) {
            setup();
        }
    }

    public static void setup() {
        // Go up from output dir to project dir
        var outputDir = AppDomain.CurrentDomain.BaseDirectory; // D:\dev\cs\BlockGame\bin\Debug\net10.0\
        projectDir = Path.GetFullPath(Path.Combine(outputDir, "..", "..", "..")); // D:\dev\cs\BlockGame\

        var folders = new[] { "textures", "shaders", "snd", "fonts", "texturepacks" };
        spies = folders.Select(folder => {
            // texturepacks lives directly in src/, not inside assets/
            var sourcePath = folder == "texturepacks"
                ? Path.Combine(projectDir, "src", folder)
                : Path.Combine(projectDir, "src", Assets.getPath(folder));
            var watcher = new FileSystemWatcher(sourcePath, "*.*") {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size |
                               NotifyFilters.Attributes | NotifyFilters.FileName
            };
            watcher.Filters.Add("*.png");
            watcher.Filters.Add("*.vert");
            watcher.Filters.Add("*.frag");
            watcher.Filters.Add("*.glsl");
            watcher.Filters.Add("*.inc");
            watcher.Filters.Add("*.ogg");
            watcher.Filters.Add("*.flac");
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Renamed += changed;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }).ToArray();


        // custom player skin next to the exe, optional. the default one is in textures/
        skinSrc = Path.GetFullPath(Settings.instance.skinPath);
        var skinDir = Path.GetDirectoryName(skinSrc);
        if (Directory.Exists(skinDir)) {
            charSpy = new FileSystemWatcher(skinDir, Path.GetFileName(skinSrc)) {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size |
                               NotifyFilters.Attributes | NotifyFilters.FileName
            };
            charSpy.Changed += changed;
            charSpy.Created += changed;
            charSpy.Renamed += changed;
            charSpy.EnableRaisingEvents = true;
        }

        // one-shot, rearmed at the end of flush() so it can't overlap itself
        timer = new Timer(_ => flush(), null, QUIET, Timeout.Infinite);
    }

    private static void changed(object sender, FileSystemEventArgs e) {
        // SANITY CHECK SHIT
        // if it doesn't *actually* match the extension, ignore it (.pdnsave for example)
        var ext = Path.GetExtension(e.FullPath).ToLower();
        if (ext is not (".png" or ".vert" or ".frag" or ".glsl" or ".inc" or ".ogg" or ".flac")) {
            return;
        }

        lock (pending) {
            pending[e.FullPath] = (Environment.TickCount64, 0);
        }
    }

    /** copy everything which settled down, then reload once for the whole batch */
    private static void flush() {
        try {
            var now = Environment.TickCount64;
            KeyValuePair<string, (long last, long fail)>[] ready;
            lock (pending) {
                ready = pending.Where(p => now - p.Value.last >= QUIET).ToArray();
                foreach (var p in ready) {
                    pending.Remove(p.Key);
                }
            }

            var assets = false;
            var skin = false;
            foreach (var (path, (last, fail)) in ready) {
                // editors save through temp files, it might be gone by now
                if (!File.Exists(path)) {
                    continue;
                }

                try {
                    if (path.Equals(skinSrc, StringComparison.OrdinalIgnoreCase)) {
                        // already in place, just check that it's usable
                        using var img = Image.Load<Rgba32>(File.ReadAllBytes(path));
                        skin = true;
                    } else {
                        copy(path);
                        assets = true;
                    }
                    Log.info("Reloading due to file change: " + path);
                } catch (Exception ex) {
                    // still locked or half-written, try again later
                    var first = fail == 0 ? now : fail;
                    if (now - first < GIVEUP) {
                        lock (pending) {
                            // a newer event wins
                            pending.TryAdd(path, (last, first));
                        }
                    } else {
                        Log.warn("Couldn't reload " + path + ":");
                        Log.warn(ex);
                    }
                }
            }

            if (assets) {
                Game.instance.executeOnMainThread(reload);
            }
            if (skin) {
                Game.instance.executeOnMainThread(reloadSkin);
            }
        } catch (Exception ex) {
            // timer thread, an escaped exception kills the game
            Log.warn("Hot reload failed:");
            Log.warn(ex);
        } finally {
            timer?.Change(QUIET, Timeout.Infinite);
        }
    }

    /** copy from src/ to the working directory, throws if the file isn't usable yet */
    private static void copy(string path) {
        // read once so what we check is what we write
        var data = File.ReadAllBytes(path);
        if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)) {
            using var img = Image.Load<Rgba32>(data);
        }

        // Get relative path from src: textures\items.png
        var dest = Path.Combine(Directory.GetCurrentDirectory(),
            Path.GetRelativePath(Path.Combine(projectDir, "src"), path));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(dest, data);
    }

    private static void reload() {
        try {
            Game.textures.reloadAll();
            EntityRenderers.reloadAll();
            BlockEntityRenderers.reloadAll();
            Log.info("Reloaded assets");
        } catch (Exception ex) {
            Log.warn("Failed to reload assets:");
            Log.warn(ex);
        }
    }

    private static void reloadSkin() {
        try {
            var path = Settings.instance.skinPath;
            if (!File.Exists(path)) {
                return;
            }

            // the handle gets recreated, don't trust the bind cache
            Game.graphics.invalidateTextures();
            Game.textures.loadSkin();
            Log.info("Reloaded local player skin");

            // in SMP, send updated skin to server
            if (Net.mode.isMPC() && ClientConnection.instance.authenticated) {
                var skinData = File.ReadAllBytes(path);

                if (skinData.Length > 65536) {
                    Log.warn("Skin too large to send to server");
                    return;
                }

                ClientConnection.instance.send(new net.packet.PlayerSkinPacket {
                    entityID = ClientConnection.instance.entityID,
                    skinData = skinData
                }, LiteNetLib.DeliveryMethod.ReliableOrdered);

                Log.info("Sent updated skin to server");
            }
        } catch (Exception ex) {
            Log.warn("Failed to reload skin:");
            Log.warn(ex);
        }
    }
}
