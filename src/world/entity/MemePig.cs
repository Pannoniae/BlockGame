using BlockGame.util;
using BlockGame.world.item;
using Molten.DoublePrecision;

namespace BlockGame.world.entity;

public class MemePig : Mob {
    public MemePig(World world) : base(world, "meme_pig") {
        tex = "textures/entity/meme_pig.png";
        hp = 30;
    }

    public override AABB calcAABB(Vector3D pos) {
        return new AABB(
            pos.X - 0.5, pos.Y, pos.Z - 0.5,
            pos.X + 0.5, pos.Y + 1.2f, pos.Z + 0.5
        );
    }

    /*public override void getDrop(List<ItemStack> drops) {
    //    drops.Add(new ItemStack(Item.PORKCHOP, 1, 0));
    }
    */
    
}