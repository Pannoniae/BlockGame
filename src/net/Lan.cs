using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using BlockGame.util;
using BlockGame.util.log;
using LiteNetLib;
using LiteNetLib.Utils;

namespace BlockGame.net;

public static class Lan {
    public static readonly IPAddress group = IPAddress.Parse("239.255.13.37");
    public const int port = 1338;

    public const uint magic = 0x4E4C4742; // "BGLN"
    public const byte ANNOUNCE = 0;
    public const byte QUERY = 1;
    public const byte STATUS = 2;

    /**
     * udp spam prevention for cunts
     */
    public const int querySize = 256;
    public const int maxName = 64;

    public const long interval = 1500;
    public const long timeout = 5000;

    public static void write(NetDataWriter w, byte kind, in LanStatus st) {
        w.Put(magic);
        w.Put(kind);
        w.Put(st.id);
        w.Put(st.version);
        w.Put((ushort)st.port);
        w.Put((ushort)st.players);
        w.Put((ushort)st.maxPlayers);
        w.Put(st.name.Length > maxName ? st.name[..maxName] : st.name);
    }

    public static void writeQuery(NetDataWriter w) {
        w.Put(magic);
        w.Put(QUERY);
        w.Put(pad);
    }

    private static readonly byte[] pad = new byte[querySize - 5];

    /** returns the message id, or -1 if it isn't ours / is malformed */
    public static int read(NetDataReader r, out LanStatus st) {
        st = default;
        try {
            if (r.AvailableBytes < 5 || r.GetUInt() != magic) {
                return -1;
            }

            var id = r.GetByte();
            if (id == QUERY) {
                return r.AvailableBytes >= querySize - 5 ? QUERY : -1;
            }

            st.id = r.GetUInt();
            st.version = r.GetInt();
            st.port = r.GetUShort();
            st.players = r.GetUShort();
            st.maxPlayers = r.GetUShort();
            st.name = r.GetString(maxName);
            return id;
        }
        catch (Exception) {
            return -1;
        }
    }

    /** IPv4 addresses of every interface available */
    public static List<IPAddress> getIPs() {
        var list = new List<IPAddress>();
        try {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    !ni.SupportsMulticast) {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses) {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) {
                        list.Add(ua.Address);
                    }
                }
            }
        }
        catch (NetworkInformationException e) {
            Log.warn($"LAN: couldn't enumerate interfaces: {e.Message}");
        }

        if (list.Count == 0) {
            list.Add(IPAddress.Loopback);
        }

        return list;
    }
    
    public static IPEndPoint norm(IPEndPoint ep) {
        return ep.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(ep.Address.MapToIPv4(), ep.Port) : ep;
    }

    public static Socket mcast(IPAddress addr) {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
        return s;
    }
    
    public static Socket? getBindGroup() {
        try {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            if (OperatingSystem.IsWindows()) {
                s.ExclusiveAddressUse = false;
            }

            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Bind(new IPEndPoint(IPAddress.Any, port));
            foreach (var addr in getIPs()) {
                try {
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group, addr));
                }
                catch (SocketException e) {
                    Log.warn($"LAN: can't join group on {addr}: {e.SocketErrorCode}");
                }
            }

            s.Blocking = false;
            return s;
        }
        catch (SocketException e) {
            Log.warn($"LAN: couldn't bind {port}: {e.SocketErrorCode}");
            return null;
        }
    }
}

public struct LanStatus {
    public uint id;
    public int version;
    public int port;
    public int players;
    public int maxPlayers;
    public string name;
}

/** multicasts the status every Lan.interval, serverside */
public sealed class Lancaster {
    private readonly List<Socket> socks = [];
    private readonly Socket? rx;
    private readonly Func<LanStatus> status;
    private readonly NetDataWriter w = new();
    private readonly NetDataReader r = new();
    private readonly byte[] buf = new byte[512];
    private readonly IPEndPoint dest = new(Lan.group, Lan.port);
    private long lastSend = -Lan.interval;
    private long lastScan;

    public Lancaster(Func<LanStatus> status) {
        this.status = status;
        rx = Lan.getBindGroup();
    }

    public void tick(long now) {
        if (now - lastSend >= Lan.interval) {
            send(now);
        }

        if (rx == null || rx.Available == 0) {
            return;
        }

        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        while (rx.Available > 0) {
            int n;
            try {
                n = rx.ReceiveFrom(buf, ref from);
            }
            catch (SocketException) {
                break;
            }

            r.SetSource(buf, 0, n);
            if (Lan.read(r, out _) != Lan.QUERY) {
                continue;
            }

            w.Reset();
            Lan.write(w, Lan.STATUS, status());
            try {
                rx.SendTo(w.Data, 0, w.Length, SocketFlags.None, from);
            }
            catch (SocketException) {
                // they left, whatever
            }
        }
    }

    private void send(long now) {
        lastSend = now;

        if (socks.Count == 0 || now - lastScan > 30000) {
            rescan();
            lastScan = now;
        }

        w.Reset();
        Lan.write(w, Lan.ANNOUNCE, status());
        foreach (var s in socks) {
            try {
                s.SendTo(w.Data, 0, w.Length, SocketFlags.None, dest);
            }
            catch (SocketException) {
                // interface died between rescans, who cares
            }
        }
    }

    private void rescan() {
        foreach (var s in socks) {
            s.Dispose();
        }
        socks.Clear();

        foreach (var addr in Lan.getIPs()) {
            try {
                socks.Add(Lan.mcast(addr));
            }
            catch (SocketException e) {
                Log.warn($"LAN: can't announce on {addr}: {e.SocketErrorCode}");
            }
        }
    }

    public void close() {
        foreach (var s in socks) {
            s.Dispose();
        }

        socks.Clear();
        rx?.Dispose();
    }
}

public sealed class LanServer {
    public IPEndPoint ep = null!;
    public LanStatus st;
    public long seen;
}

/** client side */
public sealed class Lanlistener {
    public readonly Dictionary<uint, LanServer> servers = [];
    
    public int counter;
    
    private readonly Socket? sock;
    private readonly List<Socket> qs = [];
    private readonly byte[] buf = new byte[512];
    private readonly NetDataReader r = new();
    private readonly NetDataWriter w = new();
    private readonly IPEndPoint dest = new(Lan.group, Lan.port);
    private long lastQuery = -Lan.interval;

    public Lanlistener() {
        sock = Lan.getBindGroup();
        foreach (var addr in Lan.getIPs()) {
            try {
                var s = Lan.mcast(addr);
                s.Bind(new IPEndPoint(addr, 0));
                s.Blocking = false;
                qs.Add(s);
            }
            catch (SocketException e) {
                Log.warn($"LAN: can't query on {addr}: {e.SocketErrorCode}");
            }
        }
    }

    public void poll(long now) { 
        if (now - lastQuery >= Lan.interval) {
            lastQuery = now;
            w.Reset();
            Lan.writeQuery(w);
            foreach (var s in qs) {
                try {
                    s.SendTo(w.Data, 0, w.Length, SocketFlags.None, dest);
                }
                catch (SocketException) {
                }
            }
        }

        if (sock != null) {
            recv(sock, Lan.ANNOUNCE, now);
        }

        foreach (var s in qs) {
            recv(s, Lan.STATUS, now);
        }

        foreach (var (id, sv) in servers) {
            if (now - sv.seen > Lan.timeout) {
                servers.Remove(id);
                counter++;
            }
        }
    }

    private void recv(Socket s, int id, long now) {
        if (s.Available == 0) {
            return;
        }

        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        while (s.Available > 0) {
            int n;
            try {
                n = s.ReceiveFrom(buf, ref from);
            }
            catch (SocketException) {
                break;
            }

            r.SetSource(buf, 0, n);
            if (Lan.read(r, out var st) != id) {
                continue;
            }

            if (servers.TryGetValue(st.id, out var sv)) {
                if (sv.ep.Port != st.port) {
                    sv.ep = new IPEndPoint(sv.ep.Address, st.port);
                }

                sv.st = st;
                sv.seen = now;
            }
            else {
                var ip = ((IPEndPoint)from).Address;
                servers[st.id] = new LanServer { ep = new IPEndPoint(ip, st.port), st = st, seen = now };
                counter++;
            }
        }
    }

    public void close() {
        sock?.Dispose();
        foreach (var s in qs) {
            s.Dispose();
        }
    }
}

/** client side */
public sealed class ServerPinger {
    private readonly NetManager nm;
    private readonly NetDataWriter w = new();

    public Action<IPEndPoint, LanStatus>? onReply;

    public ServerPinger() {
        var l = new EventBasedNetListener();
        l.NetworkReceiveUnconnectedEvent += (ep, reader, _) => {
            if (Lan.read(reader, out var st) == Lan.STATUS) {
                onReply?.Invoke(Lan.norm(ep), st);
            }

            reader.Recycle();
        };
        nm = new NetManager(l) { UnconnectedMessagesEnabled = true };
        nm.Start();
    }

    public void send(IPEndPoint ep) {
        w.Reset();
        Lan.writeQuery(w);
        nm.SendUnconnectedMessage(w, ep);
    }

    public void poll() {
        nm.PollEvents();
    }

    public void close() {
        nm.Stop();
    }
}
