using System.Net;
using System.Net.Sockets;
using System.Numerics;
using BlockGame.main;
using BlockGame.net;
using BlockGame.ui.element;
using BlockGame.util;
using BlockGame.util.log;
using Molten;
using Silk.NET.Input;
using Button = BlockGame.ui.element.Button;

namespace BlockGame.ui.menu;

/**
 * WIP SERVER BROWSER
 */
public class MultiplayerMenu : ScrollableMenu {
    private readonly TextBox name;
    private readonly Button joinButton;

    private Lanlistener? lan;
    private ServerPinger? pinger;
    private int lanVer = -1;

    private readonly Dictionary<uint, ServerEntry> lanServers = [];
    private readonly List<ServerEntry> savedServers = [];
    private ServerEntry? sel;
    private int idx;
    private long lastPing;

    private const long pinginterval = 5000;
    private const long pingtimeout = 3000;

    protected override int viewportY => 40;
    
    protected override int viewportMargin => 40 + 58;

    public MultiplayerMenu() {
        var title = Text.createText(this, "title", new Vector2I(0, 8), "Multiplayer");
        title.scale = 2f;
        title.font = Game.gui.guiFontScribe;
        title.horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS;
        title.verticalAnchor = VerticalAnchor.TOP;
        addElement(title);

        name = new TextBox(this, "nameBox") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.TOP,
            maxLength = 32,
            header = "Name: "
        };
        name.tooltip = "What's your name?";
        name.setPosition(new Rectangle(0, 20, 160, 16));
        addElement(name);
        
        var direct = new Button(this, "direct", false, "Direct Connect") {
            horizontalAnchor = HorizontalAnchor.LEFT,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        direct.setPosition(new Vector2I(8, -38));
        direct.clicked += _ => SERVER_EDIT.open(ServerEditMenu.DC, null);
        addElement(direct);

        var add = new Button(this, "add", false, "Add Server") {
            horizontalAnchor = HorizontalAnchor.RIGHT,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        add.setPosition(new Vector2I(-8 - add.guiPosition.Width, -38));
        add.clicked += _ => SERVER_EDIT.open(ServerEditMenu.ADD, null);
        addElement(add);

        joinButton = new Button(this, "join", true, "Join Server") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        joinButton.setPosition(new Vector2I(0, -38));
        joinButton.clicked += _ => join();
        addElement(joinButton);

        // row 2: back / edit / delete
        var back = new Button(this, "back", false, "Back") {
            horizontalAnchor = HorizontalAnchor.LEFT,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        back.setPosition(new Vector2I(8, -18));
        back.clicked += _ => Game.instance.switchTo(MAIN_MENU);
        addElement(back);

        var del = new Button(this, "delete", false, "Delete") {
            horizontalAnchor = HorizontalAnchor.RIGHT,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        del.setPosition(new Vector2I(-8 - del.guiPosition.Width, -18));
        del.clicked += _ => delete();
        addElement(del);

        var edit = new Button(this, "edit", false, "Edit") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        edit.setPosition(new Vector2I(0, -18));
        edit.clicked += _ => {
            if (sel?.saved != null) {
                SERVER_EDIT.open(ServerEditMenu.EDIT, sel.saved);
            }
        };
        addElement(edit);
    }

    public override void activate() {
        base.activate();
        if (string.IsNullOrEmpty(name.getInput())) {
            name.setInput(Settings.instance.playerName);
        }

        sel = null;

        lan = new Lanlistener();
        lanVer = -1;
        foreach (var e in lanServers.Values) {
            removeScrollable(e);
        }
        lanServers.Clear();

        pinger = new ServerPinger();
        pinger.onReply = onReply;

        // saved list may have been edited behind our back, just rebuild it
        foreach (var e in savedServers) {
            removeScrollable(e);
        }
        savedServers.Clear();
        foreach (var s in Settings.instance.servers) {
            savedServers.Add(mkRow(null, s));
        }

        lastPing = Game.permanentStopwatch.ElapsedMilliseconds;
        foreach (var e in savedServers) {
            e.needPing = true;
        }

        layout();
    }

    public override void deactivate() {
        base.deactivate();
        saveName();
        lan?.close();
        lan = null;
        pinger?.close();
        pinger = null;
    }

    private ServerEntry mkRow(LanServer? l, SavedServer? s) {
        var e = new ServerEntry(this, $"server_{idx++}", l, s) {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.TOP
        };
        e.selected += select;
        e.clicked += _ => join();
        return e;
    }

    private void select(GUIElement element) {
        sel?.isSelected = false;
        sel = (ServerEntry)element;
    }

    private void layout() {
        var w = Math.Clamp((int)(Game.gui.uiWidth * 0.8f), 200, 500);
        var y = viewportY;

        foreach (var e in lanServers.Values) {
            removeScrollable(e);
        }
        foreach (var e in savedServers) {
            removeScrollable(e);
        }

        foreach (var e in lanServers.Values) {
            e.setPosition(new Rectangle(0, y, w, 32));
            addScrollable(e);
            y += 36;
        }
        foreach (var e in savedServers) {
            e.setPosition(new Rectangle(0, y, w, 32));
            addScrollable(e);
            y += 36;
        }

        calculateScrollBounds();
    }

    private void syncLan() {
        foreach (var (id, sv) in lan!.servers) {
            if (!lanServers.ContainsKey(id)) {
                lanServers[id] = mkRow(sv, null);
            }
        }

        foreach (var (id, e) in lanServers) {
            if (!lan.servers.ContainsKey(id)) {
                removeScrollable(e);
                lanServers.Remove(id);
                if (sel == e) {
                    sel = null;
                }
            }
        }
    }

    public override void update(double dt) {
        base.update(dt);
        var now = Game.permanentStopwatch.ElapsedMilliseconds;

        if (lan != null) {
            lan.poll(now);
            if (lan.counter != lanVer) {
                lanVer = lan.counter;
                syncLan();
                layout();
            }
        }

        if (pinger == null) {
            return;
        }

        pinger.poll();

        if (now - lastPing >= pinginterval) {
            lastPing = now;
            foreach (var e in savedServers) {
                e.needPing = true;
            }
        }

        foreach (var e in savedServers) {
            if (e.waiting && now - e.sentAt > pingtimeout) {
                e.waiting = false;
                e.ok = false;
                e.offline = true;
            }

            if (!e.needPing || e.isNaughty) {
                continue;
            }

            var ep = e.ep;
            if (ep == null) {
                if (!e.resolvingatm) {
                    if (parse(e.saved!.addr, out var host, out var port)) {
                        e.resolvingatm = true;
                        _ = resolve(e, host, port);
                    }
                    else {
                        e.isNaughty = true;
                    }
                }
                continue;
            }

            e.needPing = false;
            if (!e.waiting) {
                e.sentAt = now;
                e.waiting = true;
            }
            pinger.send(ep);
        }
    }

    private static async Task resolve(ServerEntry e, string host, int port) {
        try {
            var addrs = await Dns.GetHostAddressesAsync(host);
            // prefer v4
            var a = addrs.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
            if (a == null) {
                e.isNaughty = true;
            }
            else {
                e.ep = new IPEndPoint(a, port);
            }
        }
        catch (Exception) {
            e.isNaughty = true;
        }

        e.resolvingatm = false;
    }

    private void onReply(IPEndPoint ep, LanStatus st) {
        var now = Game.permanentStopwatch.ElapsedMilliseconds;
        foreach (var e in savedServers) {
            if (e.waiting && ep.Equals(e.ep)) {
                e.stats = st;
                e.ping = now - e.sentAt;
                e.ok = true;
                e.offline = false;
                e.waiting = false;
            }
        }
    }

    private void join() {
        if (sel == null) {
            return;
        }

        saveName();
        if (sel.lan != null) {
            connect(sel.lan.ep.Address.ToString(), sel.lan.ep.Port);
        }
        else if (parse(sel.saved!.addr, out var host, out var port)) {
            connect(host, port);
        }
        else {
            Log.warn($"Bad server address '{sel.saved.addr}'");
        }
    }

    private void delete() {
        var s = sel?.saved;
        if (s == null) {
            return;
        }

        Game.instance.switchTo(CONFIRM_DIALOG);
        CONFIRM_DIALOG.show(
            $"Delete '{(s.name.Length > 0 ? s.name : s.addr)}'?",
            () => {
                Settings.instance.servers.Remove(s);
                Settings.instance.save();
                Game.instance.switchTo(MULTIPLAYER_MENU);
            },
            () => Game.instance.switchTo(MULTIPLAYER_MENU)
        );
    }

    private void saveName() {
        var name = this.name.getInput().Trim();
        Settings.instance.playerName = string.IsNullOrEmpty(name) ? "Player" : name;
        Settings.instance.save();
    }

    public static void connect(string host, int port) {
        Net.mode = NetMode.MPC;
        var name = Settings.instance.playerName;
        Log.info($"Connecting to {host}:{port} as {name}...");

        Game.client ??= new ClientConnection();
        Game.client.connect(host, port, name);

        Game.instance.switchTo(LOADING);
        LOADING.connect();
    }
    
    public static bool parse(string s, out string host, out int port) {
        s = s.Trim();
        host = s;
        port = Constants.defaultPort;
        if (s.Length == 0) {
            return false;
        }

        if (s[0] == '[') {
            var end = s.IndexOf(']');
            if (end < 0) {
                return false;
            }

            host = s[1..end];
            var rest = s[(end + 1)..];
            if (rest.Length == 0) {
                return host.Length > 0;
            }

            return host.Length > 0 && rest[0] == ':' && int.TryParse(rest[1..], out port) && port is > 0 and < 65536;
        }

        var i = s.IndexOf(':');
        // more than one colon = bare v6 literal without a port
        if (i < 0 || i != s.LastIndexOf(':')) {
            return true;
        }

        host = s[..i];
        return host.Length > 0 && int.TryParse(s[(i + 1)..], out port) && port is > 0 and < 65536;
    }

    public override void resize(Vector2I newSize) {
        base.resize(newSize);
        
        var wide = Game.gui.uiWidth >= 480;
        if (joinButton.wide != wide) {
            joinButton.wide = wide;
            joinButton.guiPosition.Width = wide ? 192 : 128;
            joinButton.setPosition(joinButton.guiPosition);
        }

        layout();
    }

    public override void draw() {
        Game.gui.drawBG(16);
        base.draw();

        if (lanServers.Count == 0) {
            var dots = (int)(Game.permanentStopwatch.ElapsedMilliseconds / 400 % 4);
            var str = "Scanning for LAN games" + new string('.', dots);
            var w = Game.gui.measureString("Scanning for LAN games").X;
            var y = size.Y - 54 * GUI.guiScale;
            Game.gui.drawString(str, new Vector2((size.X - w) / 2f, y), new Color(160, 160, 160, 255));
        }
    }

    public override void onKeyDown(IKeyboard keyboard, Key key, int scancode) {
        base.onKeyDown(keyboard, key, scancode);
        switch (key) {
            case Key.Escape:
                Game.instance.switchTo(MAIN_MENU);
                break;
            case Key.Enter:
                join();
                break;
        }
    }
}
