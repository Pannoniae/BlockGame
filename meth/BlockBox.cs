using System.Runtime.CompilerServices;
using Molten;

namespace BlockGame.util;

/**
 * A box of blocks in the world. Every block in it has an index, so you can keep per-block data in flat arrays.
 * Cheaper than a dictionary if you touch most of the box, if you only need a few blocks just use a dictionary.
 * All positions are world positions.
 *
 * Order is YZX. idx() doesn't check bounds, use has() if you aren't sure!
 */
public readonly struct BlockBox(Vector3I min, Vector3I size) {
    public readonly Vector3I min = min;
    public readonly Vector3I size = size;

    /** how many blocks are in it */
    public int count => size.X * size.Y * size.Z;

    /** box with r blocks in each direction around the centre */
    public static BlockBox around(Vector3I centre, int r) {
        return new BlockBox(centre - new Vector3I(r, r, r), new Vector3I(2 * r + 1, 2 * r + 1, 2 * r + 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool has(Vector3I pos) {
        // negatives wrap around to huge
        return (uint)(pos.X - min.X) < (uint)size.X &&
               (uint)(pos.Y - min.Y) < (uint)size.Y &&
               (uint)(pos.Z - min.Z) < (uint)size.Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int idx(Vector3I pos) {
        return ((pos.Y - min.Y) * size.Z + (pos.Z - min.Z)) * size.X + (pos.X - min.X);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3I pos(int idx) {
        var (yz, x) = int.DivRem(idx, size.X);
        var (y, z) = int.DivRem(yz, size.Z);
        return new Vector3I(min.X + x, min.Y + y, min.Z + z);
    }
}