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

    /** returns the message kind, or -1 if it isn't ours / is malformed */
    public static int read(NetDataReader r, out LanStatus st) {
        st = default;
        try {
            if (r.AvailableBytes < 5 || r.GetUInt() != magic) {
                return -1;
            }

            var kind = r.GetByte();
            if (kind == QUERY) {
                return r.AvailableBytes >= querySize - 5 ? QUERY : -1;
            }

            st.id = r.GetUInt();
            st.version = r.GetInt();
            st.port = r.GetUShort();
            st.players = r.GetUShort();
            st.maxPlayers = r.GetUShort();
            st.name = r.GetString(maxName);
            return kind;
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
    private readonly NetDataWriter w = new();
    private readonly IPEndPoint dest = new(Lan.group, Lan.port);
    private long lastSend = -Lan.interval;
    private long lastScan;

    public bool shouldSend(long now) => now - lastSend >= Lan.interval;

    public void send(long now, in LanStatus st) {
        lastSend = now;
        
        if (socks.Count == 0 || now - lastScan > 30000) {
            rescan();
            lastScan = now;
        }

        w.Reset();
        Lan.write(w, Lan.ANNOUNCE, st);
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
        close();
        foreach (var addr in Lan.getIPs()) {
            try {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                socks.Add(s);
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
    private readonly byte[] buf = new byte[512];
    private readonly NetDataReader r = new();

    public Lanlistener() {
        try {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            if (OperatingSystem.IsWindows()) {
                s.ExclusiveAddressUse = false;
            }

            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Bind(new IPEndPoint(IPAddress.Any, Lan.port));
            foreach (var addr in Lan.getIPs()) {
                try {
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Lan.group, addr));
                }
                catch (SocketException e) {
                    Log.warn($"LAN: can't listen on {addr}: {e.SocketErrorCode}");
                }
            }

            s.Blocking = false;
            sock = s;
        }
        catch (SocketException e) {
            Log.warn($"LAN: discovery disabled, couldn't bind {Lan.port}: {e.SocketErrorCode}");
        }
    }

    public void poll(long now) {
        if (sock != null) {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (sock.Available > 0) {
                int n;
                try {
                    n = sock.ReceiveFrom(buf, ref from);
                }
                catch (SocketException) {
                    break;
                }

                r.SetSource(buf, 0, n);
                if (Lan.read(r, out var st) != Lan.ANNOUNCE) {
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

        foreach (var (id, sv) in servers) {
            if (now - sv.seen > Lan.timeout) {
                servers.Remove(id);
                counter++;
            }
        }
    }

    public void close() {
        sock?.Dispose();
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
