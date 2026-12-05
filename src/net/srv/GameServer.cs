using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using BlockGame.main;
using BlockGame.mod;
using BlockGame.net.packet;
using BlockGame.util;
using BlockGame.util.cmd;
using BlockGame.util.log;
using BlockGame.util.xNBT;
using BlockGame.world;
using BlockGame.world.block;
using BlockGame.world.block.entity;
using BlockGame.world.chunk;
using BlockGame.world.entity;
using BlockGame.world.item;
using BlockGame.world.item.inventory;
using LiteNetLib;
using LiteNetLib.Utils;
using Molten;
using Molten.DoublePrecision;

namespace BlockGame.net.srv;

/**
 * TODO we should really vendor in LiteNetLib because it's being weird af. Like how you can't even get the fucking IP address you bound to??
 * also start using separate channels? right now everything is on channel 0
 */
public class GameServer : INetEventListener {
    public const double TPS = 60.0;
    public const double mspt = 1000.0 / TPS;
    public static GameServer instance;

    public int maxPlayers;
    public bool pvp;

    public readonly bool devMode;
    public bool running;
    private bool stopping; // prevent double-call of stop()
    public NetManager? netManager;

    public readonly Stopwatch sw = Stopwatch.StartNew();

    // todo migrate these to OUR collections
    public readonly Dictionary<int, ServerConnection> connections = new();
    public readonly Dictionary<NetPeer, ServerConnection> peerToConnection = new();

    public MemServerConnection? memConn;
    public readonly Dictionary<string, string> userPasswords = new(); // username -> hashed password
    public readonly HashSet<string> ops = new(); // op usernames

    public readonly EntityTracker entityTracker;

    /** chunk trackers for batching block updates */
    public readonly XLongMap<ChunkTracker> chunkTrackers = new();

    public readonly ServerProperties properties;
    public readonly ConcurrentQueue<(Packet, ServerConnection)> incomingPackets = new();
    public readonly ServerConsole console = null!;
    public readonly string ip;
    public readonly string ip6;
    public int port;

    /** are we a dedicated server? */
    public readonly bool isDedicated;

    public NetManager? lanManager;

    public int lanPort;

    public bool isOpenToLAN => lanManager != null;

    private Lancaster? caster;
    private readonly uint lanId = (uint)Random.Shared.Next();
    private string lanName = "";

    /** what to load */
    private readonly string levelName;
    private readonly int seed;
    private readonly string generator;

    public readonly ManualResetEventSlim stopped = new(false);

    public volatile Exception? crash;

    /**
     * is the server ready for joins?
     */
    public readonly ManualResetEventSlim ready = new(false);

    /**
     * should we use better sync? volatile seems fine here
     */
    public volatile bool paused;

    public DiscordBridge? discord = null;

    // game state
    public World world;
    public long lastProgress;
    public int tickCtr = 0;

    /**
     * Simulated ticks since start - the stamp on entity snapshots. NOT world.worldTick: that's time of day,
     * /time set moves it backwards and every client then drops every snapshot as stale.
     */
    public int simTick;
    private int pingUpdateCtr = 0;
    private int timeUpdateCtr = 0;
    private int chunkSyncCtr = 0;
    private int furnaceSyncCtr = 0;
    private long lastAutoSave = 0;
    private long lastNetStats = 0;


    public GameServer(bool devMode, bool isDedicated = true, string? level = null, int seed = 0,
        string? generator = null) {
        instance = this;
        this.devMode = devMode;
        this.isDedicated = isDedicated;

        Log.info(isDedicated ? "Server initialized" : "Integrated server initialized");

        if (isDedicated) {
            Net.mode = NetMode.DED;
        }

        entityTracker = new EntityTracker(this);

        properties = new ServerProperties();
        if (isDedicated) {
            properties.load();
        }

        maxPlayers = properties.getInt("maxPlayers", 20);
        pvp = properties.getBool("pvp", true);

        if (!isDedicated) {
            // loopback
            // todo connect only in-memory instead of a "real" socket....
            levelName = level!;
            this.seed = seed;
            this.generator = generator!;
            ip = "127.0.0.1";
            ip6 = "::1";
            port = 0;
        }
        else {
            // todo stop hardcoding the defaults here, centralise in some constants
            levelName = properties.getString("levelName", "mplevel");
            this.seed = properties.getInt("seed", new Random().Next());
            this.generator = properties.getString("generator", "v3");
            ip = properties.getString("ip", "0.0.0.0");
            ip6 = properties.getString("ip6", "::");
            port = properties.getInt("port", Constants.defaultPort);
        }

        if (isDedicated) {
            try {
                netManager = new NetManager(this);
                netManager.ChannelsCount = 4; // 0-3 for different packet priorities
                netManager.UseNativeSockets = true;
                netManager.UnconnectedMessagesEnabled = true; // status queries from the server browser
                netManager.Start(ip, ip6, port);
            }
            catch (Exception e) {
                Log.error("FATAL: Failed to start network!");
                Log.error(e);
                throw; // crash the server, don't run in a broken state
            }

            port = netManager.LocalPort;
            Log.info($"Server listening on port {port}");

            lanName = properties.getString("motd", "A BlockGame server");
            if (properties.getBool("lanAnnounce", true)) {
                caster = new Lancaster();
            }
        }

        if (isDedicated) {
            console = new ServerConsole(this);
        }

        running = true;

        // the integrated server has its own loop
        if (isDedicated) {
            loop();
        }
    }

    private void initDiscord() {
        var discordSettings = properties.getCompound("discord");

        if (discordSettings != null) {
            var token = discordSettings.getString("token", "");
            var channelId = discordSettings.getULong("channelId", 0);

            if (token == "" || channelId == 0) {
                return;
            }

            discord = new DiscordBridge(token, channelId);
            discord.start();
        }
    }

    public void start() {
        if (isDedicated) {
            loadUsers();
            loadOps();

            ModLoader.discover();
            Block.preLoad();
            Item.preLoad();
            Entities.preLoad();
            BlockEntity.preLoad();
            Recipe.preLoad();
            SmeltingRecipe.preLoad();
            // mods go after all of vanilla is registered, but before postLoad and the content hash
            ModLoader.invokeInit();

            Block.postLoad();

            // compute content hash to detect client/server mismatches
            Constants.computeContentHash();

            Command.register();

            initDiscord();
        }

        loadWorld();
    }

    public void loop() {
        Log.info($"Starting game server on {ip}:{port}...");

        if (isDedicated) {
            console.start();
            Log.info("Type 'help' for available commands");
        }

        // TODO: load world, initialize systems
        start();

        if (isDedicated) {
            Console.CancelKeyPress += (sender, e) => {
                // if already stopping, ignore
                if (stopping || !running) {
                    return;
                }

                e.Cancel = true; // prevent immediate termination
                running = false; // trigger close()
            };
        }

        // world's up
        ready.Set();

        // 60 TPS game loop
        sw.Restart();
        using var timer = new TickTimer();
        var next = sw.Elapsed.TotalMilliseconds;

        while (running) {
            var now = sw.Elapsed.TotalMilliseconds;
            if (now < next) {
                timer.sleepUntil(sw, next);
                continue;
            }

            update();
            next += mspt;

            // drop the backlog
            if (now - next > mspt * 10) {
                next = now;
            }
        }

        stop();
    }

    private void loadWorld() {
        Log.info("Loading world...");

        var levelPath = $"{WorldIO.root}{levelName}/level.xnbt";

        try {
            bool loading;
            if (File.Exists(levelPath)) {
                // load existing world
                world = WorldIO.load(Side.SERVER, levelName);
                Log.info($"Loaded existing world: {world.displayName}");
                loading = true;
            }
            else {
                // create new world
                world = new World(Side.SERVER, levelName, seed, levelName, generator);
                Log.info($"Created new world with seed {seed}");
                loading = false;
            }

            // actually load
            var co = loadWorldCoroutine(isLoading: loading);
            while (co.MoveNext()) {
                // just complete
            }

            Log.info($"World '{world.displayName}' loaded! (seed: {world.seed})");

            world.listen(new ServerWorldListener(this));
        }
        catch (Exception e) {
            Log.error("FATAL: Failed to load world!");
            Log.error(e);
            throw; // crash the server, don't run in a broken state
        }
    }


    private int updateCounter = 0;
    private long lastLogTime = 0;
    private readonly ConcurrentQueue<Action> mainThreadActions = new();

    private readonly double[] msptWindow = new double[60];
    private int msptIdx;
    private int msptCount;
    private long lastStatsSend;
    private int statsCtr;

    public void update() {
        var tickStart = sw.Elapsed.TotalMilliseconds;
        tick();
        msptWindow[msptIdx] = sw.Elapsed.TotalMilliseconds - tickStart;
        msptIdx = (msptIdx + 1) % msptWindow.Length;
        msptCount = int.Min(msptCount + 1, msptWindow.Length);

        statsCtr++;
        if (statsCtr >= STATS_INTERVAL) {
            sendStats(statsCtr);
            statsCtr = 0;
        }
    }

    private const int STATS_INTERVAL = 1;

    private void sendStats(int since) {
        if (connections.Count == 0) {
            return;
        }

        var n = msptCount;
        if (n == 0) {
            return;
        }

        double sum = 0;
        double peak = 0;
        for (var i = 0; i < n; i++) {
            sum += msptWindow[i];
            peak = double.Max(peak, msptWindow[i]);
        }
        var mean = sum / n;

        var count = int.Min(since, n);
        var samples = new float[count];
        for (var i = 0; i < count; i++) {
            var idx = ((msptIdx - count + i) % msptWindow.Length + msptWindow.Length) % msptWindow.Length;
            samples[i] = (float)msptWindow[idx];
        }

        var now = sw.ElapsedMilliseconds;
        var elapsed = now - lastStatsSend;
        var tps = elapsed > 0 ? since * 1000.0 / elapsed : 0;
        lastStatsSend = now;

        var packet = new ServerStatsPacket {
            mspt = (float)mean,
            peak = (float)peak,
            tps = (float)double.Min(tps, 1000.0 / mspt),
            chunks = world.chunks.Count,
            queue = world.chunkLoadQueue.Count,
            entities = world.entities.Count,
            samples = samples
        };

        foreach (var conn in connections.Values) {
            conn.send(packet, DeliveryMethod.Unreliable);
        }
    }

    private void tick() {
        // 60 TPS game loop
        updateCounter++;
        // log TPS every 2 minutes
        if (sw.ElapsedMilliseconds - lastLogTime >= 120000) {
            double elapsed = (sw.ElapsedMilliseconds - lastLogTime) / 1000.0;
            double tps = updateCounter / elapsed;
            Log.info($"TPS: {tps:F1} (expected 60)");
            updateCounter = 0;
            lastLogTime = sw.ElapsedMilliseconds;
        }

        netManager?.PollEvents();
        lanManager?.PollEvents();

        var now = sw.ElapsedMilliseconds;
        if (caster != null && caster.shouldSend(now)) {
            caster.send(now, lanStatus());
        }

        updateMem();

        // process all main thread actions (usually commands)
        while (mainThreadActions.TryDequeue(out var action)) {
            try {
                action();
            }
            catch (Exception e) {
                Log.error("Error executing main thread action:");
                Log.error(e);
            }
        }

        // process all incoming packets on game thread
        while (incomingPackets.TryDequeue(out var item)) {
            var (packet, conn) = item;

            try {
                conn.handler.handle(packet);
            }
            catch (Exception e) {
                Log.error($"Error handling packet {packet.GetType().Name}:");
                Log.error(e);
            }
        }


        sortChunks();

        // process chunk loading queue
        int loadedChunks = 0;
        world.updateChunkloading(loading: false, ref loadedChunks);

        // update world, entities, lighting, etc.
        if (!(paused && !isDedicated && connections.Count <= 1)) {
            world.update(mspt / 1000.0);
            simTick++;
        }

        entityTracker.update();

        // update chunk tracking for all connected players
        foreach (var conn in connections.Values) {
            conn.updateLoadedChunks();
        }

        // unload chunks not needed players every 5 seconds
        tickCtr++;
        if (tickCtr >= 300) {
            unloadUnusedChunks();
            tickCtr = 0;
        }

        // update player list pings every 3 seconds
        pingUpdateCtr++;
        if (pingUpdateCtr >= 180) {
            updatePlayerListPings();
            pingUpdateCtr = 0;
        }

        // sync world time every 3 seconds
        timeUpdateCtr++;
        if (timeUpdateCtr >= 180) {
            sendTimeUpdate();
            timeUpdateCtr = 0;
        }

        // broadcast block break progress every tick
        broadcastBlockBreakProgress();

        // sync furnace state to viewers every 2 ticks
        furnaceSyncCtr++;
        if (furnaceSyncCtr >= 2) {
            syncOpenFurnaces();
            furnaceSyncCtr = 0;
        }

        // periodic chunk sync check every 15 seconds
        chunkSyncCtr++;
        if (chunkSyncCtr >= 900) {
            syncLoadedChunks();
            chunkSyncCtr = 0;
        }

        // reset netstats every second
        if (sw.ElapsedMilliseconds - lastNetStats >= 1000) {
            foreach (var conn in connections.Values) {
                conn.metrics.clearNet();
            }

            lastNetStats = sw.ElapsedMilliseconds;
        }

        /*foreach (var conn in connections.Values) {
            var stats = conn.peer.Statistics;
            Console.WriteLine($"[{conn.username}] Sent: {stats.PacketsSent}, Loss: {stats.PacketLoss} Queue: {netManager.Statistics.BytesSent}");
        }*/

        // autosave every 10 seconds
        if (sw.ElapsedMilliseconds - lastAutoSave >= 10000) {
            autoSave();
            lastAutoSave = sw.ElapsedMilliseconds;
        }

        // flush all chunk trackers (send batched block changes)
        flushChunkTrackers();
    }

    private IEnumerator loadWorldCoroutine(bool isLoading) {
        Log.info("Setting up world...");
        progress(0.05f); // Setup complete: 5%
        Log.info("Loading spawn chunks...");
        world.preInit(isLoading);
        progress(0.10f); // Init complete: 10%
        world.init(isLoading);

        Log.info("Generating initial terrain");
        // load spawn chunks on dedicated server
        world.setPlayerPosition(Vector3D.Zero);
        world.playerRadius = 8;
        world.loadChunksAroundChunk(new ChunkCoord(0, 0), 8, ChunkStatus.LIGHTED);
        world.sortChunks();
        progress(0.15f);

        // Initial chunk loading phase
        int total = world.chunkLoadQueue.Count;
        int c = 0;
        Log.info("Loading chunks...");

        while (world.chunkLoadQueue.Count > 0) {
            world.updateChunkloading(loading: true, ref c);

            int currentChunks = world.chunkLoadQueue.Count;
            c = total - currentChunks;
            float chunkProgress = total > 0 ? (float)c / total : 1f;
            // Initial chunk loading: 15%-45%
            progress(mapProgress(chunkProgress, 0.15f, 0.45f));

            Log.info($"Loading chunks ({c}/{total})...");
        }

        // process all lighting updates
        Log.info("Lighting up...");
        var totalSkyLight = world.skyLightQueue.Count;
        c = 0;

        while (world.skyLightQueue.Count > 0) {
            int before = world.skyLightQueue.Count;
            world.processSkyLightQueueLoading(1000);
            int after = world.skyLightQueue.Count;
            // it hits hard
            c += (before - after);

            if (c % 1000 == 0 || world.skyLightQueue.Count == 0) {
                float skyLightProgress = totalSkyLight > 0 ? (float)c / totalSkyLight : 1f;
                progress(mapProgress(skyLightProgress, 0.45f, 0.65f));
                Log.info($"Processing skylight ({c}/{totalSkyLight})...");
            }
        }

        // skip meshing on dedicated server (client-only)
        progress(0.95f);

        world.postInit(isLoading);

        Log.info("Ready!");
        progress(1.0f); // Complete: 100%

        yield break;
    }

    public void progress(float progress) {
        // only log every second
        if (sw.ElapsedMilliseconds > lastProgress + 1000) {
            lastProgress = sw.ElapsedMilliseconds;
            Log.info($"Loading progress: {progress * 100f:0.00}%");
        }
    }

    private static float mapProgress(float progress, float startPercent, float endPercent) {
        return startPercent + (progress * (endPercent - startPercent));
    }

    public void send<T>(T packet, DeliveryMethod method, ServerConnection? exclude = null) where T : Packet {
        // broadcast to all connected clients
        foreach (var conn in connections.Values) {
            if (conn == exclude) {
                continue;
            }

            conn.send(packet, method);
        }
    }

    public void send<T>(Vector3D pos, double radius, T packet, DeliveryMethod method, ServerConnection? exclude = null) where T : Packet {
        // broadcast to clients near position
        double radiusSq = radius * radius;
        foreach (var conn in connections.Values) {
            if (conn == exclude) {
                continue;
            }

            if (conn.player == null) {
                continue;
            }

            double distSq = Vector3D.DistanceSquared(conn.player.position, pos);
            if (distSq <= radiusSq) {
                conn.send(packet, method);
            }
        }
    }

    /**
     * helper to open an inventory for a player (server-side)
     * eliminates boilerplate from block entity onUse handlers
     * TODO I switched everything to int IDs to not have to worry about overflows and stuff ever, but this should be cleaned up later
     */
    public static bool openInventory(
        ServerPlayer player,
        InventoryContext ctx,
        byte invType,
        string title,
        Vector3I position,
        ItemStack[] slots,
        Action<ServerConnection>? additionalPackets = null
    ) {
        if (player == null) {
            return false;
        }

        var conn = player.conn;
        if (conn == null) {
            return false;
        }

        if (player.currentInventoryID != Constants.INV_ID_PLAYER) {
            player.currentCtx.removeViewer(conn);
            player.closeInventory();
        }

        player.openInventory(player.nextWindowID(), ctx);

        // send open packet
        conn.send(new InventoryOpenPacket {
            invID = player.currentInventoryID,
            invType = invType,
            title = title,
            slotCount = (byte)slots.Length,
            position = position
        }, DeliveryMethod.ReliableOrdered);

        conn.send(new InventorySyncPacket {
            invID = player.currentInventoryID,
            items = ctx.snapshot()
        }, DeliveryMethod.ReliableOrdered);

        // send cursor state (the client needs to know what's in cursor when switching inventories, desync alert!!)
        conn.send(new SetSlotPacket {
            invID = Constants.INV_ID_CURSOR,
            slotIndex = 0,
            stack = player.inventory.cursor
        }, DeliveryMethod.ReliableOrdered);

        // send any additional packets (e.g., FurnaceSyncPacket)
        additionalPackets?.Invoke(conn);

        // add player as viewer for broadcasting changes
        // IMPORTANT: we pass currentInventoryID, not invType!
        // invType is 0/1/2 (chest/crafting/furnace), but invID is the actual window ID and we keep fucking it up
        ctx.addViewer(conn, player.currentInventoryID);

        return true;
    }

    /**
     * Every viewer of a container has their own context over the same block entity, so a change made through one
     * context has to be pushed to the others by hand. Without this, B never sees A's changes and B's next click NACKs.
     */
    public void notifyOtherViewers(ServerConnection except, Inventory inv, int index, ItemStack stack) {
        if (inv is PlayerInventory) {
            return;
        }

        foreach (var c in connections.Values) {
            var p = c.player;
            if (c == except || p == null || p.currentInventoryID == Constants.INV_ID_PLAYER) {
                continue;
            }

            var i = p.currentCtx.find(inv, index);
            if (i >= 0) {
                c.send(new SetSlotPacket {
                    invID = p.currentInventoryID,
                    slotIndex = (ushort)i,
                    stack = stack
                }, DeliveryMethod.ReliableOrdered);
            }
        }
    }

    /** actually notify the players / whatevers close to it */
    public void closeViewers(Inventory inv) {
        foreach (var c in connections.Values) {
            var p = c.player;
            if (p == null || p.currentInventoryID == Constants.INV_ID_PLAYER || !p.currentCtx.uses(inv)) {
                continue;
            }

            var id = p.currentInventoryID;
            p.currentCtx.removeViewer(c);
            p.closeInventory();
            p.pickup(p.inventory.cursor);
            p.inventory.cursor = ItemStack.EMPTY;

            c.send(new InventoryClosePacket { invID = id }, DeliveryMethod.ReliableOrdered);
            p.syncInventory();
        }
    }

    // authentication
    public void loadUsers() {
        const string path = "users.snbt";
        if (!File.Exists(path)) {
            Log.info("No users.snbt found, starting with empty user db");
            return;
        }

        try {
            var nbt = (NBTCompound)SNBT.readFromFile(path);
            userPasswords.Clear();

            foreach (var key in nbt.dict.Keys) {
                userPasswords[key] = nbt.getString(key);
            }

            Log.info($"Loaded {userPasswords.Count} users from {path}");
        }
        catch (Exception e) {
            Log.error($"Error loading users from {path}:");
            Log.error(e);
            Log.warn("Continuing with empty user database");
            userPasswords.Clear();
        }
    }

    public void saveUsers() {
        const string path = "users.snbt";
        try {
            var nbt = new NBTCompound();
            foreach (var (username, hash) in userPasswords) {
                nbt.addString(username, hash);
            }

            SNBT.writeToFile(nbt, path, prettyPrint: true);
            Log.info($"Saved {userPasswords.Count} users to {path}");
        }
        catch (Exception e) {
            Log.error($"Error saving users to {path}:");
            Log.error(e);
        }
    }

    public void loadOps() {
        const string path = "ops.txt";
        if (!File.Exists(path)) {
            Log.info("No ops.txt found, starting with no operators");
            return;
        }

        try {
            ops.Clear();
            var lines = File.ReadAllLines(path);
            foreach (var line in lines) {
                var trimmed = line.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith('#')) {
                    ops.Add(trimmed);
                }
            }

            Log.info($"Loaded {ops.Count} operators from {path}");
        }
        catch (Exception e) {
            Log.error($"Error loading ops from {path}:");
            Log.error(e);
            ops.Clear();
        }
    }

    public void saveOps() {
        const string path = "ops.txt";
        try {
            var lines = new List<string> { "# Operator list - one username per line" };
            lines.AddRange(ops.OrderBy(s => s));

            File.WriteAllLines(path, lines);
            Log.info($"Saved {ops.Count} operators to {path}");
        }
        catch (Exception e) {
            Log.error($"Error saving ops to {path}:");
            Log.error(e);
        }
    }

    public bool isOp(string username) {
        return ops.Contains(username);
    }

    // player data persistence
    public string getPlayerDataPath(string username) {
        var playersDir = Path.Combine(world.name, "players");
        Directory.CreateDirectory(playersDir);
        return Path.Combine(playersDir, $"{username}.enbt");
    }

    public ServerPlayer? loadPlayerData(string username) {
        var path = getPlayerDataPath(username);
        if (!File.Exists(path)) {
            return null; // new player
        }

        try {
            var nbt = NBTScrambler.loadScrambled(path);
            var player = new ServerPlayer(world, 0, 0, 0);
            player.read(nbt);
            return player;
        }
        catch (Exception e) {
            Log.error($"Error loading player data for {username}:");
            Log.error(e);
            return null;
        }
    }

    public void savePlayerData(ServerConnection conn) {
        if (conn.player == null || string.IsNullOrEmpty(conn.username)) {
            return;
        }

        var path = getPlayerDataPath(conn.username);
        try {
            var nbt = new NBTCompound();
            conn.player.write(nbt);
            NBTScrambler.saveScrambled(path, nbt);
        }
        catch (Exception e) {
            Log.error($"Error saving player data for {conn.username}:");
            Log.error(e);
        }
    }

    public void saveAllPlayers() {
        int saved = 0;
        foreach (var conn in connections.Values) {
            if (conn.authenticated && conn.player != null) {
                savePlayerData(conn);
                saved++;
            }
        }

        if (saved > 0) {
            Log.info($"Saved {saved} player(s)");
        }
        else {
            Log.info("No players to save");
        }
    }


    public void acceptMem(MemPipe pipe) {
        if (memConn != null) {
            SkillIssueException.throwNew("integrated server already has a host connection");
        }

        Log.info("Host connected");
        memConn = new MemServerConnection(pipe);
    }

    private void updateMem() {
        if (memConn == null) {
            return;
        }

        var pipe = memConn.pipe;
        while (pipe.toServer.TryDequeue(out var frame)) {
            try {
                memConn.metrics.bytesReceived += frame.len;
                memConn.metrics.packetsReceived++;
                incomingPackets.Enqueue((PacketRegistry.decode(frame.buf.AsSpan(0, frame.len), out _), memConn));
            }
            catch (Exception e) {
                Log.error("Error processing packet:");
                Log.error(e);
            }
            finally {
                ArrayPool<byte>.Shared.Return(frame.buf);
            }
        }

        // the client hung up
        if (!pipe.open) {
            var conn = memConn;
            memConn = null;
            dropConnection(conn, "in-process client disconnected");
        }
    }

    public void OnConnectionRequest(ConnectionRequest request) {
        Log.info($"Connection request from {request.RemoteEndPoint}");

        // TODO: validate connection key properly
        // For now, just accept all connections
        request.AcceptIfKey(Constants.connectionKey);
    }


    public void OnPeerConnected(NetPeer peer) {
        Log.info($"Player connected: {peer}");
        var conn = new ServerConnection(peer);

        conn.isHost = false;

        peerToConnection[peer] = conn;
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo) {

        if (peerToConnection.Remove(peer, out var conn)) {
            dropConnection(conn, disconnectInfo.Reason.ToString());
        }
    }

    private void dropConnection(ServerConnection conn, string reason) {
        Log.info($"{(string.IsNullOrEmpty(conn.username) ? "Unknown" : conn.username)} disconnected: {reason}");
        connections.Remove(conn.entityID);

        // broadcast leave message if player was authenticated
        if (conn.authenticated && !string.IsNullOrEmpty(conn.username) && (isDedicated || connections.Count > 0)) {
            send(
                new ChatMessagePacket { message = $"&e{conn.username} &cleft the game" },
                DeliveryMethod.ReliableOrdered
            );

            discord?.sendMessage($"**{conn.username}** left the game");
            discord?.updatePlayerCountStatus();

            // remove from player list
            send(
                new PlayerListRemovePacket { entityID = conn.entityID },
                DeliveryMethod.ReliableOrdered
            );
        }

        // close any open invs
        if (conn.player != null) {
            // remove from viewer list before context reset
            conn.player.currentCtx?.removeViewer(conn);
            conn.player.closeInventory();
            conn.player.pickupLooseItems();
        }

        // save player data before removing
        if (conn.authenticated && conn.player != null) {
            savePlayerData(conn);
        }

        // remove player entity from world
        if (conn.player != null) {
            world.removeEntity(conn.player);
        }
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod) {
        try {
            if (!peerToConnection.TryGetValue(peer, out var conn)) {
                return;
            }

            // get span directly from reader - no copy
            var span = reader.RawData.AsSpan(reader.Position, reader.AvailableBytes);

            // track metrics
            conn.metrics.bytesReceived += span.Length;
            conn.metrics.packetsReceived++;

            // queue for game thread processing
            incomingPackets.Enqueue((PacketRegistry.decode(span, out _), conn));
        }
        catch (Exception e) {
            Log.error($"Error processing packet:");
            Log.error(e);
        }
        finally {
            reader.Recycle();
        }
    }

    public void OnNetworkError(System.Net.IPEndPoint endPoint, System.Net.Sockets.SocketError socketError) {
        Log.error($"Network error from {endPoint}: {socketError}");
    }

    public void OnNetworkReceiveUnconnected(System.Net.IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) {
        if (Lan.read(reader, out _) == Lan.QUERY) {
            var w = new NetDataWriter();
            Lan.write(w, Lan.STATUS, lanStatus());
            (netManager ?? lanManager)?.SendUnconnectedMessage(w, remoteEndPoint);
        }

        reader.Recycle();
    }

    public LanStatus lanStatus() {
        return new LanStatus {
            id = lanId,
            version = Constants.netVersion,
            port = isDedicated ? port : lanPort,
            players = connections.Count,
            maxPlayers = maxPlayers,
            name = lanName
        };
    }

    public void OnNetworkLatencyUpdate(NetPeer peer, int latency) {
        if (peerToConnection.TryGetValue(peer, out var conn)) {
            conn.ping = latency;
            conn.metrics.ping = latency;
        }
    }

    /** broadcast ping updates to all clients */
    private void updatePlayerListPings() {
        foreach (var conn in connections.Values) {
            if (!conn.authenticated) {
                continue;
            }

            // broadcast this player's ping to all clients
            send(
                new PlayerListUpdatePingPacket {
                    entityID = conn.entityID,
                    ping = conn.metrics.ping
                },
                DeliveryMethod.Unreliable
            );
        }
    }

    /** send time sync to all clients */
    private void sendTimeUpdate() {
        if (world == null || !world.inited) {
            return;
        }

        send(
            new TimeUpdatePacket {
                worldTick = world.worldTick,
                snap = false
            },
            DeliveryMethod.ReliableSequenced
        );
    }

    /** broadcast block break progress for all actively breaking players */
    private void broadcastBlockBreakProgress() {
        if (world == null || !world.inited) {
            return;
        }

        int currentTick = world.worldTick;

        foreach (var conn in connections.Values) {
            if (!conn.authenticated || conn.player == null || !conn.breakingBlock.HasValue) {
                continue;
            }

            if (currentTick - conn.lastProgressBroadcastTick < 5) {
                continue;
            }

            var pos = conn.breakingBlock.Value;

            // broadcast progress to nearby players
            send(
                new Vector3D(pos.X, pos.Y, pos.Z),
                128.0,
                new BlockBreakProgressPacket {
                    playerEntityID = conn.entityID,
                    position = pos,
                    progress = conn.breakProgress
                },
                DeliveryMethod.Unreliable,
                conn // exclude sender
            );

            conn.lastProgressBroadcastTick = currentTick;
        }
    }

    /** autosave world data and modified chunks */
    private const int MAX_CHUNKS_PER_AUTOSAVE = 50;

    private void autoSave() {
        if (world == null || !world.inited) {
            return;
        }

        // save all online players
        saveAllPlayers();

        // save world metadata
        world.worldIO.saveWorldData(false);

        var now = (ulong)Game.permanentStopwatch.ElapsedMilliseconds;
        int saved = 0;

        foreach (var chunk in world.chunks) {
            if (saved >= MAX_CHUNKS_PER_AUTOSAVE) {
                break;
            }

            if (chunk.dirty && chunk.status >= ChunkStatus.LIGHTED && chunk.lastSaved + 20000 < now) {
                world.worldIO.saveChunkAsync(world, chunk);
                saved++;
            }
        }

        if (saved > 0) {
            Log.info($"Autosaved world data + {saved} chunks");
        }
    }

    private readonly List<ChunkCoord> playerChunks = [];

    public void unsortChunks() {
        playerChunks.Clear();
    }

    private void sortChunks() {
        var changed = false;
        var i = 0;

        foreach (var conn in connections.Values) {
            if (conn.player == null) {
                continue;
            }

            var pc = new ChunkCoord((int)conn.player.position.X >> 4, (int)conn.player.position.Z >> 4);
            if (i >= playerChunks.Count) {
                playerChunks.Add(pc);
                changed = true;
            }
            else if (playerChunks[i] != pc) {
                playerChunks[i] = pc;
                changed = true;
            }
            i++;
        }

        // somebody left
        if (playerChunks.Count > i) {
            playerChunks.RemoveRange(i, playerChunks.Count - i);
            changed = true;
        }

        if (!changed) {
            return;
        }

        world.playerPositions.Clear();
        var maxrd = 0;
        foreach (var conn in connections.Values) {
            if (conn.player == null) {
                continue;
            }

            world.playerPositions.Add(conn.player.position);
            maxrd = int.Max(maxrd, conn.renderDistance);

            var pc = new ChunkCoord((int)conn.player.position.X >> 4, (int)conn.player.position.Z >> 4);
            // +2: we send rd+1 (the visible circle plus one LIGHTED ring)
            world.loadChunksAroundChunk(pc, conn.renderDistance + 2, ChunkStatus.LIGHTED);
        }

        world.playerRadius = maxrd + 2;

        world.sortChunks();
    }

    private void unloadUnusedChunks() {
        var toUnload = new List<ChunkCoord>();
        var keep = world.playerRadius + World.LOADMARGIN;
        var keepSq = keep * keep;

        foreach (var chunk in world.chunks) {
            var coord = chunk.coord;
            var needed = false;

            foreach (var pc in playerChunks) {
                if (pc.distanceSq(coord) < keepSq) {
                    needed = true;
                    break;
                }
            }

            if (!needed) {
                toUnload.Add(coord);
            }
        }

        if (toUnload.Count > 0) {
            Log.info($"Unloading {toUnload.Count} unused chunks");
            foreach (var coord in toUnload) {
                world.unloadChunk(coord);
                chunkTrackers.Remove(coord.toLong());
            }
        }
    }

    /**
     * This needs to be slightly more complicated than it should be.
     * TODO fix? this is a mess
     */
    public static int getNewID() {
        return World.nextID();
    }

    /** sync entity state changes (sneaking, on fire, flying, etc.) */
    /** safety guard: verify loadedChunks matches reality:tm: */
    private void syncLoadedChunks() {
        foreach (var conn in connections.Values) {
            if (conn.player == null) {
                continue;
            }

            var toRemove = new List<ChunkCoord>();

            // check if chunks in loadedChunks still exist in world
            foreach (var coord in conn.loadedChunks) {
                if (!world.getChunkMaybe(coord, out _)) {
                    toRemove.Add(coord);
                }
            }

            // remove stale chunks
            foreach (var coord in toRemove) {
                conn.unloadChunk(coord);
            }

            if (toRemove.Count > 0) {
                Log.warn($"Cleaned up {toRemove.Count} stale chunks from {conn.username}'s loadedChunks, fuckup?");
            }
        }
    }

    /** get or create a chunk tracker for a given chunk coord */
    public ChunkTracker get(ChunkCoord coord) {
        long key = coord.toLong();
        ref var tracker = ref chunkTrackers.GetOrAdd(key, out var added);
        if (added) {
            tracker = new ChunkTracker(coord, this);
        }

        return tracker;
    }

    private void syncOpenFurnaces() {
        foreach (var conn in connections.Values) {
            if (conn.player?.currentCtx is FurnaceMenuContext ctx && ctx.getFurnaceInventory() is FurnaceBlockEntity furnace) {
                ctx.sync(conn, furnace);
            }
        }
    }

    /** flush all dirty chunk trackers (batched block update sending) */
    private void flushChunkTrackers() {
        foreach (var tracker in chunkTrackers) {
            tracker.flush();
        }
    }

    public void stop() {
        if (stopping) {
            return; // already stopping, don't do it twice :(
        }

        Log.info("Shutting down!");

        // stop console thread FIRST to avoid deadlock with logging..
        console?.stop();

        discord?.stop();

        // kick everyone with message
        send(
            new ChatMessagePacket { message = "&cServer is shutting down..." },
            DeliveryMethod.ReliableOrdered
        );

        foreach (var conn in connections.Values) {
            conn.send(
                new DisconnectPacket { reason = "Server is shutting down" },
                DeliveryMethod.ReliableOrdered
            );
        }

        stopping = true;
        running = false;

        Log.info("Stopping server...");

        // run queued main thread actions to avoid dangling stuff
        while (mainThreadActions.TryDequeue(out var action)) {
            try {
                action();
            }
            catch (Exception e) {
                Log.error("Error executing main thread action:");
                Log.error(e);
            }
        }

        // save all players before shutdown
        Log.info("About to save players");
        saveAllPlayers();
        Log.info("Players saved");

        // save world before shutdown
        if (world != null && world.inited) {
            Log.info("Saving world...");
            world.worldIO.save(world, world.name, saveChunks: true);
            Log.info("WorldIO saved, disposing...");
            world.worldIO.Dispose();
            Log.info("World saved");
        }

        Log.info("Stopping network");
        memConn?.pipe.close();
        netManager?.Stop();
        lanManager?.Stop();
        caster?.close();
        saveUsers();

        if (isDedicated) {
            Net.mode = NetMode.NONE;
        }

        Log.info("Server stopped");

        // delete world.lock!!
        var lockPath = WorldIO.getLockFilePath(world.name);
        try {
            if (File.Exists(lockPath)) {
                File.Delete(lockPath);
                Log.info("Deleted world.lock");
            }
        }
        catch (Exception e) {
            Log.error("Error deleting world.lock:");
            Log.error(e);
        }

        instance = null!;
        stopped.Set();

        if (isDedicated) {
            Environment.Exit(0);
        }
    }

    public int openToLAN(string host, int port = 0) {
        if (lanManager != null) {
            return lanPort;
        }

        try {
            var mgr = new NetManager(this);
            mgr.ChannelsCount = 4;
            mgr.UseNativeSockets = true;
            mgr.UnconnectedMessagesEnabled = true;
            if (!mgr.Start(port)) {
                Log.error("Failed to open to LAN: couldn't bind to socket?");
                return -1;
            }

            lanManager = mgr;
            lanPort = mgr.LocalPort;
            lanName = $"{host} - {levelName}";
            caster = new Lancaster();
            Log.info($"Opened to LAN on port {lanPort}");
            return lanPort;
        }
        catch (Exception e) {
            Log.error("Failed to open to LAN:");
            Log.error(e);
            return -1;
        }
    }

    public void runOnMainThread(Action action) {
        mainThreadActions.Enqueue(action);
    }
}