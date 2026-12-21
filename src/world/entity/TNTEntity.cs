using BlockGame.render;
using BlockGame.util;
using BlockGame.util.xNBT;
using Molten.DoublePrecision;

namespace BlockGame.world.entity;

/** TNT with a lit fuse */
public class TNTEntity : Entity {
    // 4sec
    public const int FUSE = 240;

    public const double POWER = 4;

    // slightly smaller than a block
    private const double size = 0.98;

    /** ticks left (both sides) */
    public int fuse = FUSE;

    public TNTEntity(World world) : base(world, "tnt") {
        kbResist = 0.5;
    }

    public override AABB calcAABB(Vector3D pos) {
        return AABB.fromSize(
            new Vector3D(pos.X - size / 2, pos.Y, pos.Z - size / 2),
            new Vector3D(size, size, size)
        );
    }

    // floatier than everything else, otherwise the hop looks stiff
    protected override void updateGravity(double dt) {
        base.updateGravity(dt);
        accel.Y *= 16 / GRAVITY;
    }

    protected override double hfriction(double f) => onGround ? f : 0.98;

    protected override bool shouldContinueUpdate(double dt) {
        if (fuse > 0) {
            return true;
        }

        active = false;
        Explosion.explode(world, position + new Vector3D(0, size / 2, 0), POWER, this);
        return false;
    }

    protected override void updateVisualTimers(double dt) {
        base.updateVisualTimers(dt);
        fuse--;
    }

    protected override void updateVisual(double dt) {
        base.updateVisual(dt);

        if (fuse % 4 == 0) {
            world.particles.add(new ArrowParticle(world, position + new Vector3D(0, size + 0.1, 0)));
        }
    }

    // can't be killed, only shoved around
    public override void dmg(float damage) {
    }

    public override void dmg(double damage, Entity source) {
        if (world.isServer) {
            knockback(knockbackFrom(source, damage));
        }
    }

    protected override void readx(NBTCompound data) {
        if (data.has("fuse")) {
            fuse = data.getInt("fuse");
        }
    }

    public override void writex(NBTCompound data) {
        data.addInt("fuse", fuse);
    }
}