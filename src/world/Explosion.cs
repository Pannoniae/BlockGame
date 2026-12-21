using BlockGame.net.packet;
using BlockGame.net.srv;
using BlockGame.util;
using BlockGame.world.block;
using BlockGame.world.entity;
using LiteNetLib;
using Molten;
using Molten.DoublePrecision;

namespace BlockGame.world;

public static class Explosion {

    /** energy lost per block */
    private const float LOSS = 0.3f;

    // these two should add up to 1!
    private const float PATH = 0.3f;
    private const float SPREAD = 0.7f;

    /** energy per power^3 */
    private const float ENERGY = 1.8f;

    private const float LIQUID_RESIST = 3;

    private const float DROP_CHANCE = 0.7f;

    [ThreadStatic] private static float[]? _resists;
    [ThreadStatic] private static float[]? _path;

    /** how hard it was for the blast to get here, inf = none */
    [ThreadStatic] private static float[]? _reach;

    [ThreadStatic] private static int[]? _from;

    [ThreadStatic] private static PriorityQueue<int, float>? _queue;
    [ThreadStatic] private static List<int>? _broken;
    [ThreadStatic] private static List<Entity>? _victims;

    public static void explode(World world, Vector3D pos, double power, Entity src) {
        if (!world.isServer) {
            return;
        }

        // entities can get further than the crater
        var r = (int)Math.Ceiling(power * 3);
        var n = 2 * r + 1;
        var o = pos.toBlockPos() - new Vector3I(r, r, r);

        var edge = flood(world, pos, o, n, power, out var vent);

        // do entities first so the drops don't get hit
        hurt(world, pos, o, n, power, src);
        blow(world, pos, o, n, power, edge, vent);

        sendExplode(pos, (float)power);
    }

    /** = server only */
    public static void sendExplode(Vector3D pos, float power) {
        GameServer.instance.send(pos, 128.0, new ExplosionPacket {
            position = pos,
            power = power
        }, DeliveryMethod.ReliableOrdered);
    }

    private static Vector3I unpack(int c, int n) => new(c % n, c / (n * n), c / n % n);

    private static float flood(World world, Vector3D pos, Vector3I o, int n, double power, out Vector3D vent) {
        var size = n * n * n;
        if (_reach == null || _reach.Length < size) {
            _resists = new float[size];
            _path = new float[size];
            _reach = new float[size];
            _from = new int[size];
        }

        var resist = _resists!;
        var path = _path!;
        var reach = _reach;
        var from = _from!;
        var queue = _queue ??= new PriorityQueue<int, float>();
        var broken = _broken ??= [];

        Array.Fill(path, float.PositiveInfinity, 0, size);
        Array.Fill(reach, float.PositiveInfinity, 0, size);
        queue.Clear();
        broken.Clear();

        var origin = pos - new Vector3D(o.X + 0.5, o.Y + 0.5, o.Z + 0.5);
        var budget = (float)(ENERGY * power * power * power);
        var max = (float)(power * 2);
        var edge = 0f;
        var air = 0;
        vent = Vector3D.Zero;

        var r = n / 2;
        var centre = (r * n + r) * n + r;
        path[centre] = 0;
        from[centre] = centre;
        resist[centre] = getResist(world.getBlock(o.X + r, o.Y + r, o.Z + r));
        if (float.IsInfinity(resist[centre])) {
            resist[centre] = 0;
        }

        queue.Enqueue(centre, 0);

        while (queue.TryDequeue(out var c, out var k)) {
            // we've already found a better direction
            if (!float.IsInfinity(reach[c])) {
                continue;
            }

            var p = unpack(c, n);
            var block = world.getBlock(o.X + p.X, o.Y + p.Y, o.Z + p.Z);

            if (budget > 0) {
                budget -= LOSS + resist[c];
            }

            if (budget > 0) {
                edge = float.Max(edge, k);
                if (block == 0) {
                    vent += new Vector3D(p.X, p.Y, p.Z) - origin;
                    air++;
                }
                else if (!Block.liquid[block] && Block.hardness[block] >= 0) {
                    broken.Add(c);
                }
            }
            else if (k > max) {
                break;
            }
            else if (Block.collision[block]) {
                continue;
            }

            reach[c] = k;

            foreach (var dir in Direction.directions) {
                var q = p + dir;
                if ((uint)q.X >= n || (uint)q.Y >= n || (uint)q.Z >= n) {
                    continue;
                }

                var nc = (q.Y * n + q.Z) * n + q.X;
                if (!float.IsInfinity(reach[nc])) {
                    continue;
                }

                if (float.IsInfinity(path[nc])) {
                    resist[nc] = getResist(world.getBlock(o.X + q.X, o.Y + q.Y, o.Z + q.Z)) *
                                 (0.7f + 0.6f * world.random.NextSingle());
                }

                var np = path[c] + PATH + resist[nc];
                if (np < path[nc]) {
                    path[nc] = np;
                    from[nc] = c;
                    var dist = (float)(new Vector3D(q.X, q.Y, q.Z) - origin).Length();
                    queue.Enqueue(nc, np + SPREAD * dist);
                }
            }
        }

        if (air > 0 && edge > 0) {
            vent /= air * edge * 0.375;
            var len = vent.Length();
            if (len > 1) {
                vent /= len;
            }
        }

        return edge;
    }

    private static float getResist(ushort block) {
        if (block == 0) {
            return 0;
        }

        if (Block.liquid[block]) {
            return LIQUID_RESIST;
        }

        if (Block.hardness[block] < 0) {
            return float.PositiveInfinity;
        }

        return Block.collision[block] ? (float)Block.hardness[block] : 0;
    }

    private static void hurt(World world, Vector3D pos, Vector3I o, int n, double power, Entity src) {
        var radius = power * 2;
        var reach = _reach!;
        var from = _from!;
        var victims = _victims ??= [];
        world.getEntitiesInBox(victims, new AABB(pos - new Vector3D(radius), pos + new Vector3D(radius)));

        foreach (var e in victims) {
            if (e == src || e is Player { gameMode.gameplay: false }) {
                continue;
            }

            // whichever part of it gets hit the hardest
            var best = -1;
            var y0 = e.aabb.y0 + 0.1;
            var y1 = e.aabb.y1 - 0.1;
            for (int i = 0; i < 3; i++) {
                var p = new Vector3D(e.position.X, y0 + (y1 - y0) * i * 0.5, e.position.Z).toBlockPos() - o;
                if ((uint)p.X >= n || (uint)p.Y >= n || (uint)p.Z >= n) {
                    continue;
                }

                var c = (p.Y * n + p.Z) * n + p.X;
                if (best < 0 || reach[c] < reach[best]) {
                    best = c;
                }
            }

            if (best < 0 || reach[best] >= radius) {
                continue;
            }

            var s = 1 - reach[best] / radius;

            // push it the way the blast was going
            var a = best;
            for (int i = 0; i < 3; i++) {
                a = from[a];
            }

            var d = unpack(best, n) - unpack(a, n);
            var dir = new Vector3D(d.X, d.Y, d.Z);
            if (reach[best] < 3) {
                // too close for that, the grid would be visible
                dir = (e.aabb.min + e.aabb.max) * 0.5 - pos;
            }

            dir = dir.normSafe(new Vector3D(0, 1, 0));

            if (e is ItemEntity item) {
                item.yeet(dir * (12 * s) + new Vector3D(0, 5 * s, 0));
                continue;
            }

            e.dmg((float)((s * s + s) / 2 * power * 30));
            var h = 24 * s * (1 - e.kbResist);
            e.knockback(new Vector3D(dir.X * h, (3 + 3 * dir.Y) * s * (1 - e.kbResist) + 1, dir.Z * h));
        }

        // don't keep dead shit alive
        victims.Clear();
    }

    private static void blow(World world, Vector3D pos, Vector3I o, int n, double power, float edge, Vector3D vent) {
        var reach = _reach!;
        var broken = _broken!;
        var rng = world.random;

        // remove everything before updating anything otherwise block updates happen in the middle of the crater
        foreach (var c in broken) {
            // reread the blockid, the other half of a door might be gone already
            // todo stupid hack, we could handle it better?
            var bp = o + unpack(c, n);
            var raw = world.getBlockRaw(bp);
            var id = raw.getID();
            if (id == 0) {
                continue;
            }

            // 0 in the middle, 1 at the edge of the crater
            var t = edge > 0 ? reach[c] / edge : 1;

            // blocks below the blast can't exactly fly down, so everything goes towards where the blast escaped
            var dir = (new Vector3D(bp.X + 0.5, bp.Y + 0.5, bp.Z + 0.5) - pos).normSafe(new Vector3D(0, 1, 0));
            dir += vent * 1.6;
            dir += new Vector3D(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * 0.6;
            var vel = dir * ((1.5 + 2 * (1 - t)) * power * (0.7 + 0.6 * rng.NextDouble()));

            // the middle gets pulverised
            Block.get(id)!.onExplode(world, bp.X, bp.Y, bp.Z, raw.getMetadata(), rng.NextSingle() < DROP_CHANCE * t, vel);
            world.setBlockSilent(bp.X, bp.Y, bp.Z, 0);
        }

        foreach (var c in broken) {
            var bp = o + unpack(c, n);
            world.blockUpdateNeighboursOnly(bp.X, bp.Y, bp.Z);
        }
    }
}