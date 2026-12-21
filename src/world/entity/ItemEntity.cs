using BlockGame.main;
using BlockGame.util;
using BlockGame.util.xNBT;
using BlockGame.world.block;
using Molten;
using Molten.DoublePrecision;

namespace BlockGame.world.entity;

/**
 * Floating items/blocks on the ground.
 */
public class ItemEntity : Entity {
    public const double size = 0.25;

    public ItemEntity(World world) : base(world, "item") {
        // custom gravity in updatePhysics; block interaction stays on for liquids
        flags &= ~EFlag.GRAVITY;

    }

    /** item entities don't block block placement */
    public override bool blocksPlacement => false;

    /** funny number */
    public const int DESPAWN = 36900;

    public ItemStack stack;
    public int age;
    public int plotArmour = 30; // half a second

    /** funny sine wave */
    public float hover;

    /** flying from an explosion: no air drag, bounces. until it settles down */
    public bool fling;

    private const double BOUNCE = 0.4;
    

    // ============ LIFECYCLE HOOKS ============

    protected override void updateVisualTimers(double dt) {
        base.updateVisualTimers(dt);
        age++;
    }

    protected override bool shouldContinueUpdate(double dt) {
        plotArmour--;

        if (age >= DESPAWN) {
            remove();
            return false;
        }

        return true;
    }

    protected override void updatePhysics(double dt) {
        // custom item physics - lighter gravity, terminal velocity, player attraction

        // block interactions (lava/fire damage, liquid push, etc)
        interactBlock(dt);

        // apply gravity
        if (!onGround) {
            velocity.Y -= (fling ? 20 : 10) * dt;
        }

        // terminal velocity
        if (velocity.Y < -20.0) {
            velocity.Y = -20.0;
        }

        // find nearby players for attraction
        // todo optimise this lol

        // don't apply attraction, it will desync and make you think you picked it up when you didn't
        if (world.isServer) {
            var nearbyPlayer = findNearestPlayer();
            if (nearbyPlayer != null) {
                applyPlayerAttraction(nearbyPlayer, dt);
            }
        }

        // velocity already applied
        velocity += accel * dt;
        clamp(dt);

        // collision + movement
        var v = velocity;
        collide(dt);

        if (fling) {
            bounce(v);
        }

        // if stuck in a block, try to get unstuck
        if (isStuckInBlock()) {
            yeet();
        }

        // friction
        if (!fling) {
            applyFriction();
        }

        clamp(dt);
    }

    public void yeet(Vector3D vel) {
        velocity += vel;
        fling = true;
        onGround = false;
    }

    /** v = velocity before the collision ate it */
    private void bounce(Vector3D v) {
        if (inLiquid) {
            fling = false;
            return;
        }

        if (collx) {
            velocity.X = -v.X * BOUNCE;
        }

        if (collz) {
            velocity.Z = -v.Z * BOUNCE;
        }

        if (!onGround || v.Y > 0) {
            return;
        }

        if (v.Y > -3) {
            fling = false;
            return;
        }

        velocity.Y = -v.Y * BOUNCE;
        velocity.X *= 0.6;
        velocity.Z *= 0.6;
        onGround = false;
    }

    /** If stuck in a block, apply velocity towards nearest escape */
    public void yeet() {
        var currentPos = position.toBlockPos();
        var nearestAir = findNearestAirBlock(currentPos);

        if (nearestAir.HasValue) {
            // apply velocity towards the nearest air block
            var dir = (Vector3D)nearestAir.Value + new Vector3D(0.5, 0.5, 0.5) - position;
            var escape = dir.normSafe(new Vector3D(0, 1, 0)) * 2;
            velocity = escape;
        }
        else {
            // fallback: push up
            velocity.Y = 2;
        }
    }

    /** Find the nearest air block within a 3x3x3 area */
    private Vector3I? findNearestAirBlock(Vector3I centre) {
        Vector3I? nearest = null;
        double nearestDist = double.MaxValue;

        // go up first!!
        var checkPos = centre + new Vector3I(0, 1, 0);
        var block = world.getBlock(checkPos);

        // if this block is air (not solid)
        if (!Block.collision[block]) {
            var dist = (checkPos - centre).LengthSquared();
            if (dist < nearestDist) {
                nearest = checkPos;
                nearestDist = dist;
            }
        }

        // check 3x3x3 area around current position
        for (int dx = -1; dx <= 1; dx++) {
            for (int dy = -1; dy <= 1; dy++) {
                for (int dz = -1; dz <= 1; dz++) {

                    // don't go diagonal
                    if (int.Abs(dx) + int.Abs(dy) + int.Abs(dz) != 1) {
                        continue;
                    }

                    checkPos = centre + new Vector3I(dx, dy, dz);
                    block = world.getBlock(checkPos);

                    // if this block is air (not solid)
                    if (!Block.collision[block]) {
                        var dist = (checkPos - centre).LengthSquared();
                        if (dist < nearestDist) {
                            nearest = checkPos;
                            nearestDist = dist;
                        }
                    }
                }
            }
        }

        return nearest;
    }

    [ThreadStatic] private static List<Player>? _players;

    private Player? findNearestPlayer() {
        if (plotArmour > 0) {
            return null; // no attraction during grace period
        }

        // every item, every tick
        var entities = _players ??= [];
        var min = position.toBlockPos() - new Vector3I(2, 2, 2);
        var max = position.toBlockPos() + new Vector3I(2, 2, 2);
        world.getPlayersInBox(entities, min, max);

        Player? nearest = null;
        double nearestDist = double.MaxValue;

        foreach (var entity in entities) {
            var pp = entity.nomnomPos();
            var dist = (position - pp).Length();
            if (dist < nearestDist && dist <= 2.0) {
                nearest = entity;
                nearestDist = dist;
            }
        }

        return nearest;
    }

    private void applyPlayerAttraction(Player player, double dt) {
        var pp = player.nomnomPos();
        var toPlayer = pp - position;
        var distSq = toPlayer.LengthSquared();

        if (distSq < 0.001) {
            return;
        }

        var dist = Math.Sqrt(distSq);
        var dir = toPlayer / dist;

        double strength;
        if (dist <= 4.0) {
            var a = (4.0 - dist);
            strength = 22.0 * a * a * a;
        }
        else {
            return;
        }

        velocity += dir * strength * dt;
    }

    private bool isStuckInBlock() {
        var blockPos = position.toBlockPos();
        var block = world.getBlock(blockPos);
        return Block.collision[block] && Block.fullBlock[block];
    }

    public override AABB calcAABB(Vector3D pos) {
        return AABB.fromSize(
            new Vector3D(pos.X - size / 2, pos.Y, pos.Z - size / 2),
            new Vector3D(size, size, size)
        );
    }

    /** Try to be picked up by the given player. Returns true if the player's inventory changed (could be a partial pickup). */
    public bool pickup(Player player) {
        if (plotArmour > 0 || !canPickup(player)) {
            return false;
        }

        var before = stack.quantity;
        if (player.inventory.addItem(stack)) {
            remove();
            return true;
        }

        return stack.quantity != before;
    }

    private bool canPickup(Player player) {
        // check distance
        var pp = player.nomnomPos();
        var distance = (position - pp).Length();
        return distance <= 0.8; // pickup radius
    }

    public override void syncState() {
        base.syncState();
        state.setInt(EntityState.ITEM_QUANTITY, stack.quantity);
    }

    public override void applyState() {
        base.applyState();
        var qty = state.getInt(EntityState.ITEM_QUANTITY, stack.quantity);
        if (qty > 0 && stack != ItemStack.EMPTY) {
            stack.quantity = qty;
        }
    }

    public override void dmg(double damage, Entity source) {
        // items take knockback but no damage from attacks
        base.dmg(damage, source);
        hp = 100;
    }

    protected override void onDeath() {
        remove();
    }

    private void remove() {
        active = false;
    }

    protected override void readx(NBTCompound data) {
        if (data.has("stack")) {
            stack = ItemStack.fromTag(data.getCompoundTag("stack"));
        }
        if (data.has("age")) {
            age = data.getInt("age");
        }
        if (data.has("plotArmour")) {
            plotArmour = data.getInt("plotArmour");
        }
    }

    public override void writex(NBTCompound data) {
        var stackData = new NBTCompound("stack");
        stack.write(stackData);
        data.add(stackData);
        data.addInt("age", age);
        data.addInt("plotArmour", plotArmour);
    }
}
