using BlockGame.util;
using BlockGame.world.entity;
using BlockGame.world.item;
using Molten.DoublePrecision;

namespace BlockGame.world.block;

public class TNTBlock(string name) : Block(name) {
    /** Cube, but the bottom's U is mirrored so the grooves line up with the sides. */
    public static BlockModel makeModel(Block bl) {
        var model = BlockModel.makeCube(bl);
        var d = bl.uvs[4];
        model.faces[4] = new(1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 1, d + new UVPair(1, 0), d + new UVPair(0, 1), RawDirection.DOWN);
        return model;
    }

    /** light the fuse */
    public static void prime(World world, int x, int y, int z) {
        if (!world.isServer) {
            return;
        }

        world.setBlock(x, y, z, 0);
        var angle = world.random.NextDouble() * Math.PI * 2;
        spawn(world, x, y, z, TNTEntity.FUSE, new Vector3D(Math.Sin(angle) * 0.6, 5.5, Math.Cos(angle) * 0.6));
    }

    private static void spawn(World world, int x, int y, int z, int fuse, Vector3D vel) {
        var pos = new Vector3D(x + 0.5, y, z + 0.5);
        world.addEntity(new TNTEntity(world) {
            position = pos,
            prevPosition = pos,
            velocity = vel,
            fuse = fuse
        });
    }

    public override bool onUse(World world, int x, int y, int z, Player player) {
        var stack = player.inventory.getSelected();
        if (stack.id != Item.LIGHTER.id) {
            return false;
        }

        // the server syncs the inventory after this
        if (world.isServer) {
            player.inventory.setStack(player.inventory.selected, stack.damageItem(player, 1));
            prime(world, x, y, z);
        }

        return true;
    }

    public override void onExplode(World world, int x, int y, int z, byte metadata, bool drop, Vector3D vel) {
        spawn(world, x, y, z, TNTEntity.FUSE / 8 + world.random.Next(TNTEntity.FUSE / 4), vel * 0.7);
    }
}