using System.Numerics;
using BlockGame.main;
using BlockGame.net;
using BlockGame.net.packet;
using BlockGame.net.srv;
using BlockGame.render;
using BlockGame.util;
using BlockGame.util.log;
using BlockGame.util.xNBT;
using BlockGame.world.block;
using BlockGame.world.chunk;
using BlockGame.world.item;
using JetBrains.Annotations;
using LiteNetLib;
using Molten;
using Molten.DoublePrecision;

namespace BlockGame.world.entity;

// this is better than the prev virtuals but the entitys are still kinda slopcoded. anyone knows how to fix?
[Flags]
public enum EFlag : ushort {
    PREV_VARS = 1 << 0,
    PHYSICS = 1 << 1,
    GRAVITY = 1 << 2,
    COLLISION = 1 << 3,
    FRICTION = 1 << 4,
    BLOCK_INTERACTION = 1 << 5,
    ENTITY_COLLISION = 1 << 6,
    BODY_ROTATION = 1 << 7,
    FOOTSTEPS = 1 << 8,
    FALL_DAMAGE = 1 << 9,
    ANIMATION = 1 << 10,
    DAMAGE_NUMBERS = 1 << 11,

    DEFAULT = PREV_VARS | PHYSICS | GRAVITY | COLLISION | FRICTION | BLOCK_INTERACTION,

    /** deadass walks around, gets hurt, falls over, RIP */
    MOB = DEFAULT | ENTITY_COLLISION | BODY_ROTATION | FOOTSTEPS | FALL_DAMAGE | ANIMATION | DAMAGE_NUMBERS
}

public partial class Entity(World world, string type) : Persistent {
    public const int MAX_SWING_TICKS = 20;
    public const int AIR_HIT_CD = 20;

    // physics constants
    public const double GRAVITY = 30;
    public const double MAX_ACCEL = 50;
    public const double JUMP_SPEED = 10;
    public const double LIQUID_SWIM_UP_SPEED = 0.45;
    public const double LIQUID_SURFACE_BOOST = 0.2;
    public const double MAX_VSPEED = 200;
    public const double FRICTION = 0.80;
    public const double AIR_FRICTION = 0.80;
    public const double FLY_FRICTION = 0.85;
    public const double VERTICAL_FRICTION = 0.99;
    public const double LIQUID_FRICTION = 0.92;
    public const double EPSILON_GROUND_CHECK = 0.01;
    public const double GROUND_MOVE_SPEED = 0.75;
    public const double AIR_MOVE_SPEED = 0.5;
    public const double AIR_FLY_SPEED = 1.75;
    public const double LIQUID_MOVE_SPEED = 0.2;
    public const double SNEAK_FACTOR = 0.28;
    public const double STEP_HEIGHT = 0.51;

    public string type = type;
    public int id = World.nextID();

    public string name;

    public World world = world;

    /** does this entity blocks block placement? */
    public virtual bool blocksPlacement => true;

    /** is entity deleted?
     * Status update: we shouldn't use this!! it's stupid and HAS TO BE CHECKED EVERYWHERE
     */
    public bool active = true;

    /** is player walking on (colling with) ground */
    public bool onGround;

    /** is the player in the process of jumping */
    public bool jumping;

    public bool sneaking;

    public bool hasmovement = world.isServer;

    /** entity positions are at feet */
    public Vector3D prevPosition;

    public Vector3D position;
    public Vector3D prevVelocity;
    public Vector3D velocity;
    public Vector3D accel;

    /** X Y Z */
    public Vector3 rotation;

    public Vector3 prevRotation;

    public Vector3 bodyRotation;
    public Vector3 prevBodyRotation;

    // slightly above so it doesn't think it's under the player
    public Vector3D feetPosition;


    /// <summary>
    /// Which direction the entity faces (horizontally only)
    /// </summary>
    public virtual Vector3D hfacing {
        get {
            var cameraDirection = Vector3.Zero;
            cameraDirection.X = MathF.Sin(Meth.deg2rad(rotation.Y));
            cameraDirection.Y = 0;
            cameraDirection.Z = MathF.Cos(Meth.deg2rad(rotation.Y));
            var v = Vector3.Normalize(cameraDirection);
            return new Vector3D(v.X, v.Y, v.Z);
        }
    }

    public AABB aabb;

    public ushort blockAtFeet;
    public bool inLiquid;
    public bool wasInLiquid;
    public bool onLadder;

    // TODO implement some MovementState system so movement constants don't have to be duplicated...
    // it would store a set of values for acceleration, drag, friction, maxspeed, etc...

    public bool collx;
    public bool collz;

    /// <summary>
    /// This number is lying to you.
    /// </summary>
    public double totalTraveled;

    public double prevTotalTraveled;

    public double hp = 100;
    public bool dead = false;
    public int dmgTime = 0; // ticks remaining on damage tint

    public int fireTicks = 0; // ticks remaining on fire

    public int iframes;
    public int invulnerability = 30; // the base
    public double lastDmg;

    public List<Effect> effects = [];

    public bool flyMode;
    public bool noClip;

    protected List<AABB> collisions = [];

    public int airHitCD;

    public int swingTicks;
    public bool swinging;

    /// 0 to 1
    public double prevSwingProgress;

    public double swingProgress;

    // animation state
    public float apos;
    public float papos;

    public float aspeed;
    public float paspeed;

    private readonly List<Vector3I> neighbours = new(26);

    /** Is it in a valid chunk?
     * STATUS UPDATE: We have a genius idea, we just store it in the bottommost/topmost chunk if out of bounds
     * This way the entity will almost never be out of world except if the chunk is unloaded or teleported far away or something
     */
    public bool inWorld;

    /** We kept losing track of which chunk the entity was in, so fuck it let's just store it */
    public SubChunkCoord subChunkCoord;

    [ThreadStatic] private static List<ItemStack>? _dropList;
    protected static List<ItemStack> dropList => _dropList ??= [];

    // riding system
    public Entity? mount; // what this entity is riding
    public Entity? rider; // who is riding this entity
    public string tex;

    // network state sync
    public readonly EntityState state = new();

    protected EFlag flags = EFlag.DEFAULT;

    protected bool needsPrevVars => (flags & EFlag.PREV_VARS) != 0;
    protected bool needsPhysics => (flags & EFlag.PHYSICS) != 0;
    protected bool needsGravity => (flags & EFlag.GRAVITY) != 0;
    protected bool needsCollision => (flags & EFlag.COLLISION) != 0;
    protected bool needsFriction => (flags & EFlag.FRICTION) != 0;
    protected bool needsBlockInteraction => (flags & EFlag.BLOCK_INTERACTION) != 0;
    protected bool needsEntityCollision => (flags & EFlag.ENTITY_COLLISION) != 0;
    protected bool needsBodyRotation => (flags & EFlag.BODY_ROTATION) != 0;
    protected bool needsFootsteps => (flags & EFlag.FOOTSTEPS) != 0;
    protected bool needsFallDamage => (flags & EFlag.FALL_DAMAGE) != 0;
    protected bool needsAnimation => (flags & EFlag.ANIMATION) != 0;
    protected bool needsDamageNumbers => (flags & EFlag.DAMAGE_NUMBERS) != 0;

    [ThreadStatic] private static List<Entity>? _nearby;

    /** per-tick box queries. don't nest: whatever queries inside a loop over this clobbers it */
    protected static List<Entity> nearby => _nearby ??= [];

    public bool isRiding() => mount != null;
    public bool hasRider() => rider != null;

    public ChunkCoord getChunk(Vector3D pos) {
        var blockPos = pos.toBlockPos();
        return World.getChunkPos(new Vector2I(blockPos.X, blockPos.Z));
    }

    public ChunkCoord getChunk() {
        var blockPos = position.toBlockPos();
        return World.getChunkPos(new Vector2I(blockPos.X, blockPos.Z));
    }

    [Pure]
    public virtual AABB calcAABB(Vector3D pos) {
        return new AABB(
            pos.X - 0.3, pos.Y, pos.Z - 0.3,
            pos.X + 0.3, pos.Y + 1.8, pos.Z + 0.3
        );
    }

    /**
     * Light to render the entity with, packed. If it's clipping into a block (extrapolation overshoots, arrows stick into walls),
     * the light there is 0, so take the brightest neighbour instead of turning black.
     */
    public byte getRenderLight() {
        var pos = calcAABB(position).centre.toBlockPos();
        var l = world.getLightC(pos.X, pos.Y, pos.Z);
        if (!Block.fullBlock[world.getBlock(pos)]) {
            return l;
        }

        var sky = l & 15;
        var block = l >> 4;
        foreach (var dir in Direction.directions) {
            var n = pos + dir;
            var nl = world.getLightC(n.X, n.Y, n.Z);
            sky = int.Max(sky, nl & 15);
            block = int.Max(block, nl >> 4);
        }

        return (byte)(sky | block << 4);
    }

    public virtual void teleport(Vector3D pos) {
        position = pos;
        prevPosition = pos;
        velocity = Vector3D.Zero;
        kbVel = Vector3D.Zero;
        prevVelocity = Vector3D.Zero;
    }

    // ============ LIFECYCLE:tm: ============

    public void update(double dt) {
        if (needsPrevVars) {
            savePrevVars();
        }

        if (world.isServer) {
            // despawn/ death timers, false = removed or dead, nothing else to do
            if (!shouldContinueUpdate(dt)) {
                return;
            }

            updateTimers(dt);
        }

        if (hasmovement) {
            if (!dead) {
                prePhysics(dt);

                if (isRiding()) {
                    syncToMount();
                }
                else if (needsPhysics) {
                    updatePhysics(dt);
                }
            }
        }
        else if (world.isClient) {
            interpolate(dt);
        }

        if (world.isClient) {
            updateVisual(dt);
        }

        postPhysics(dt);

        if (Game.devMode) {
            nonan();
        }
    }

    private void nonan() {
        if (double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z) &&
            double.IsFinite(velocity.X) && double.IsFinite(velocity.Y) && double.IsFinite(velocity.Z)) {
            return;
        }
        Log.error($"Entity {id} ({type}) is NaN: pos={position} vel={velocity} accel={accel}");
    }

    /**
     * Full physics pipeline
     */
    protected virtual void updatePhysics(double dt) {
        collx = false;
        collz = false;

        // entity collision
        if (needsEntityCollision) {
            handleEntityPushing(dt);
        }

        // block interactions (liquid push, etc)
        if (needsBlockInteraction) {
            interactBlock(dt);
        }

        // gravity
        if (needsGravity) {
            updateGravity(dt);
        }

        // apply acceleration
        velocity += accel * dt;
        clamp(dt);

        // update block at feet
        blockAtFeet = world.getBlock(feetPosition.toBlockPos());

        // collision + movement
        if (needsCollision) {
            collide(dt);
        }
        else {
            // no collision, just move
            position += velocity * dt;
        }

        // fall damage check
        if (needsFallDamage) {
            checkFallDamage(dt);
        }

        // friction
        if (needsFriction) {
            applyFriction();
            clamp(dt);
        }
    }

    // ============ LIFECYCLE HOOKS ============

    /**
     * Early exit checks. Return false to skip rest of update.
     * Override to add death animations, despawn logic, etc.
     */
    protected virtual bool shouldContinueUpdate(double dt) {
        return true;
    }

    /**
     * Store previous state for interpolation.
     * Override to add more vars (camera bob, swing progress, etc).
     */
    protected virtual void savePrevVars() {
        prevPosition = position;
        prevVelocity = velocity;
        prevRotation = rotation;
        prevBodyRotation = bodyRotation;
        prevTotalTraveled = totalTraveled;
        wasInLiquid = inLiquid;
        prevSwingProgress = swingProgress;
        papos = apos;
        paspeed = aspeed;
    }

    /** client only */
    protected virtual void updateVisual(double dt) {
        updateVisualTimers(dt);

        if (iframes > 0) {
            iframes--;
        }

        // countdowns for the UI
        updateEffects();
    }

    protected virtual void updateVisualTimers(double dt) {
        updateSwing();

        // the damage half lives in updateFire
        if (fireTicks > 0) {
            fireTicks--;
        }

        if (dmgTime > 0) {
            dmgTime--;
        }
    }

    /** server only / gameplay logic */
    protected virtual void updateTimers(double dt) {
        updateVisualTimers(dt);

        updateFire(dt);
        updateEffects();

        if (iframes > 0) {
            iframes--;
        }

        // void
        if (position.Y < -64) {
            dmg(20);
            iframes = 60;
        }

        if (position.Y < -128) {
            die();
        }
    }

    /**
     * Update fire status and apply fire damage
     */
    protected virtual void updateFire(double dt) {
        if (fireTicks > 0) {
            // apply fire damage once per second (60 ticks)
            if (fireTicks % 60 == 0) {
                dmg(1);
            }
        }
    }

    /**
     * Update active effects - tick each effect and remove expired ones.
     */
    protected virtual void updateEffects() {
        for (int i = effects.Count - 1; i >= 0; i--) {
            var effect = effects[i];

            effect.tick(this);
            effect.age();

            if (effect.isExpired()) {
                effects.RemoveAt(i);
            }
        }
    }

    /**
     * Add an effect to this entity.
     */
    public virtual void addEffect(Effect effect) {
        effects.Add(effect);
    }

    /**
     * Remove first effect of given type.
     */
    public virtual void removeEffect(int effectID) {
        for (int i = 0; i < effects.Count; i++) {
            if (effects[i].getID() == effectID) {
                effects.RemoveAt(i);
                return;
            }
        }
    }

    /**
     * Check if entity has an effect of given type.
     */
    public bool hasEffect(int effectID) {
        foreach (var effect in effects) {
            if (effect.getID() == effectID) {
                return true;
            }
        }
        return false;
    }

    /**
     * Get first effect of given type, or null.
     */
    public Effect? getEffect(int effectID) {
        foreach (var effect in effects) {
            if (effect.getID() == effectID) {
                return effect;
            }
        }
        return null;
    }

    /**
     * AI/input sets velocities and forces before physics.
     * Override for mob AI or player input.
     */
    protected virtual void prePhysics(double dt) {
    }

    /**
     * Post-physics updates (animation, body rotation, effects).
     * Override for entity-specific post-physics behaviour.
     */
    protected virtual void postPhysics(double dt) {
        // update feet position
        feetPosition = new Vector3D(position.X, position.Y + 0.05, position.Z);

        // update AABB
        aabb = calcAABB(position);

        // body rotation
        if (needsBodyRotation) {
            updateBodyRotation(dt);
        }

        // animation
        if (needsAnimation) {
            updateAnimation(dt);
        }

        // footsteps
        if (needsFootsteps) {
            updateFootsteps(dt);
        }
    }

    // ============ PHYSICS SYSTEMS ============

    /**
     * Handle interactions with the block the entity is standing in.
     */
    public virtual void interactBlock(double dt) {
        // get blocks in aabb
        var min = aabb.min.toBlockPos();
        var max = aabb.max.toBlockPos();
        World.getBlocksInBox(neighbours, min, max);

        onLadder = false;

        // check if any of them are liquid and accumulate push forces
        inLiquid = false;
        Vector3D push = Vector3D.Zero;
        int liquid = 0;
        bool inWater = false;
        bool inFire = false;
        bool inLava = false;
        bool splashing = false;

        foreach (var pos in neighbours) {
            var block = world.getBlock(pos);
            var blockInstance = Block.blocks[block]!;

            // handle regular interactions (non-push effects)
            blockInstance.interact(world, pos.X, pos.Y, pos.Z, this);

            // check for fire/water/lava
            if (block == Block.FIRE.id) {
                inFire = true;
            }

            if (block == Block.WATER.id) {
                inWater = true;
            }

            if (block == Block.LAVA.id) {
                inLava = true;
            }

            // accumulate push forces for liquids
            if (Block.liquid[block]) {
                inLiquid = true;
                var pushForce = blockInstance.push(world, pos.X, pos.Y, pos.Z, this);
                if (pushForce != Vector3D.Zero) {
                    push += pushForce;
                    liquid++;
                }

                // if water, splash
                if (block == Block.WATER.id) {
                    splashing = true;
                }
            }
        }

        // splash particles/sound
        if (inWater && !wasInLiquid && splashing && world.isClient) {
            world.particles.add(new WaterParticle(
                world,
                new Vector3D(
                    position.X + (Game.clientRandom.NextSingle() - 0.5) * 0.6,
                    aabb.y0,
                    position.Z + (Game.clientRandom.NextSingle() - 0.5) * 0.6
                )
            ));
            Game.snd.play(
                "misc/splash",
                position,
                1.0f,
                // this shit is loud!!!!
                volume: 0.05f
            );
        }

        if (inLava) {
            fireTicks = Math.Max(fireTicks, 300);
        }

        if (inFire) {
            fireTicks = Math.Max(fireTicks, 160);
        }

        // guess what, standing in the dick forest makes you choke on it!
        if (inFire || inLava) {
            dmg(3);
        }

        if (inWater && fireTicks > 0) {
            fireTicks = 0;
        }

        if (liquid > 0 && push != Vector3D.Zero) {
            // limit maximum push strength to prevent entity getting stuck
            const double maxPushStrength = 5.6;
            push = Vector3D.Normalize(push) * maxPushStrength;


            velocity += push * dt;
        }
    }

    /** damage without knockback (fall damage, fire, etc) */
    public virtual void dmg(float damage) {
        applyDmg(damage, null);
    }

    /** damage with knockback from src */
    public virtual void dmg(double damage, Entity source) {
        applyDmg(damage, source);
    }

    /**
     * server only
     */
    private void applyDmg(double damage, Entity? source) {
        if (dead || !world.isServer) {
            return;
        }

        double actual;
        if (iframes > 0) {
            // a bigger hit during iframes lands the difference. and knocks you around again, because that's funny
            if (damage <= lastDmg) {
                return;
            }

            actual = damage - lastDmg;
        }
        else {
            actual = damage;
        }

        hp -= actual;
        lastDmg = damage;
        iframes = invulnerability;
        dmgTime = 30;

        pendingHurt += actual;

        if (source != null || pendingHurt == actual) {
            pendingHurtSrc = source?.id ?? -1;
        }

        if (source != null) {
            knockback(knockbackFrom(source, damage));
        }

        if (hp <= 0) {
            die();
        }
    }

    public const double KB_BASE = 14;
    public const double KB_UP = 6;
    public const double KB_UP_MAX = 6;

    /**
     * per-tick decay of kbVel
     */
    public const double KB_DECAY = 0.91;
    public const double KB_DECAY_GROUND = 0.86;
    public const double KB_DECAY_LIQUID = 0.82;

    /** mobs stop pathing while kbVel is above this so they dont "jerk" */
    public const double KB_AI_LOCK = 2;

    /** 0 = full knockback, 1 = immovable */
    public double kbResist;

    /** horizontal knockback velocity */
    public Vector3D kbVel;

    public bool knocked => kbVel.X * kbVel.X + kbVel.Z * kbVel.Z > KB_AI_LOCK * KB_AI_LOCK;

    protected virtual Vector3D knockbackFrom(Entity src, double damage) {
        var dir = src is ProjectileEntity or SnowballEntity ? src.velocity.withoutY() : (position - src.position).withoutY();
        var len = dir.Length();

        // standing inside each other?
        dir = len > Constants.epsilon ? dir / len : src.hfacing;

        var k = 1 - kbResist;
        var h = (KB_BASE + double.Sqrt(damage * 2)) * k;
        return new Vector3D(dir.X * h, KB_UP * k, dir.Z * h);
    }
    
    public void impulse(Vector3D imp) {
        velocity.X *= 0.5;
        velocity.Z *= 0.5;
        kbVel.X = kbVel.X * 0.5 + imp.X;
        kbVel.Z = kbVel.Z * 0.5 + imp.Z;
        velocity.Y = double.Min(velocity.Y + imp.Y, double.Max(velocity.Y, KB_UP_MAX));
    }

    /** heal entity. server only */
    public virtual void heal(double amount) {
        if (!world.isServer) {
            return;
        }

        hp += amount;
        if (hp > 100) {
            hp = 100;
        }
    }

    /* server only i think? */
    public virtual void sethp(double amount) {
        hp = amount;
        if (hp > 100) {
            hp = 100;
        }
    }

    public void die() {
        if (dead) {
            return;
        }

        dead = true;
        onDeath();
    }

    protected virtual void onDeath() {
    }

    public virtual void onChunkChanged() {
    }

    /** returns items dropped when this entity dies. override to add drops. */
    public virtual void getDrop(List<ItemStack> drops) {
        // by default, entities drop nothing
    }

    /**
     * called when player right-clicks this entity with an item.
     * return true if interaction was handled, false otherwise.
     */
    public virtual bool interact(Player player, ItemStack stack) {
        return false;
    }

    public Vector3 interpRot(double interp) => Meth.lerpAngle(prevRotation, rotation, (float)interp);

    public Vector3 interpBodyRot(double interp) => Meth.lerpAngle(prevBodyRotation, bodyRotation, (float)interp);

    public double getSwingProgress(double dt) {
        var value = double.Lerp(prevSwingProgress, swingProgress, dt);
        // if it just finished swinging, lerp to 1
        if (prevSwingProgress != 0 && swingProgress == 0) {
            value = double.Lerp(prevSwingProgress, 1, dt);
        }

        return value;
    }

    public void updateSwing() {
        swingProgress = (double)swingTicks / MAX_SWING_TICKS;
        if (swinging) {
            swingTicks++;
            if (swingTicks >= MAX_SWING_TICKS) {
                swinging = false;
                swingTicks = 0;
            }
        }
        else {
            swingTicks = 0;
        }

        if (airHitCD > 0) {
            airHitCD--;
        }
    }

    public virtual void setSwinging(bool hit) {
        if (hit) {
            swinging = true;
            swingTicks = 0;

            // send swing action to server when starting swing (only for local player)
            if (!world.isServer && this == Game.player) {
                if (ClientConnection.instance != null && ClientConnection.instance.connected) {
                    ClientConnection.instance.send(
                        new EntityActionPacket {
                            entityID = id,
                            action = EntityActionPacket.Action.SWING
                        },
                        DeliveryMethod.ReliableOrdered
                    );
                }
            }
        }
        else {
            if (airHitCD == 0) {
                swinging = true;
                swingTicks = 0;
                airHitCD = AIR_HIT_CD;
                if (!world.isServer && this == Game.player) {
                    // send swing action to server when starting swing (only for local player)
                    if (ClientConnection.instance != null && ClientConnection.instance.connected) {
                        ClientConnection.instance.send(
                            new EntityActionPacket {
                                entityID = id,
                                action = EntityActionPacket.Action.SWING
                            },
                            DeliveryMethod.ReliableOrdered
                        );
                    }
                }
            }
        }

    }

    public Vector3 facing() {
        var cameraDirection = Vector3.Zero;
        cameraDirection.X = MathF.Sin(Meth.deg2rad(rotation.Y));
        cameraDirection.Y = 0;
        cameraDirection.Z = MathF.Cos(Meth.deg2rad(rotation.Y));

        return Vector3.Normalize(cameraDirection);
    }

    public Vector3 camFacing() {
        var cameraDirection = Vector3.Zero;
        cameraDirection.X = MathF.Cos(Meth.deg2rad(rotation.X)) * MathF.Sin(Meth.deg2rad(rotation.Y));
        cameraDirection.Y = MathF.Sin(Meth.deg2rad(rotation.X));
        cameraDirection.Z = MathF.Cos(Meth.deg2rad(rotation.X)) * MathF.Cos(Meth.deg2rad(rotation.Y));

        return Vector3.Normalize(cameraDirection);
    }

    // ============ STUBS ============

    /**
     * Entity pushing - entities push each other apart when overlapping
     */
    protected virtual void handleEntityPushing(double dt) {
        // expand AABB slightly to detect nearby entities
        var expandedAABB = new AABB(
            aabb.x0 - 0.2, aabb.y0 - 0.1, aabb.z0 - 0.2,
            aabb.x1 + 0.2, aabb.y1 + 0.1, aabb.z1 + 0.2
        );

        var nearby = Entity.nearby;
        world.getEntitiesInBox(nearby, expandedAABB);

        foreach (var other in nearby) {
            // skip self
            if (other.id == id) {
                continue;
            }

            // if other is not pushable, skip
            if (!other.needsEntityCollision) {
                continue;
            }

            // skip if either is riding/mounted
            if (isRiding() || hasRider() || other.isRiding() || other.hasRider()) {
                continue;
            }

            // check if AABBs actually overlap
            if (!AABB.isCollision(aabb, other.aabb)) {
                continue;
            }

            // calculate push direction (away from each other)
            var dx = position.X - other.position.X;
            var dz = position.Z - other.position.Z;
            var dist = double.Sqrt(dx * dx + dz * dz);

            // avoid divide by zero if entities at exact same pos
            if (dist < 0.01) {
                dx = (world.random.NextSingle() - 0.5) * 0.1;
                dz = (world.random.NextSingle() - 0.5) * 0.1;
                dist = double.Sqrt(dx * dx + dz * dz);
            }

            // normalise and apply push
            const double pushStrength = 0.15;
            var pushX = (dx / dist) * pushStrength;
            var pushZ = (dz / dist) * pushStrength;

            // push both entities apart


            velocity.X += pushX;
            velocity.Z += pushZ;

            // don't push item entities
            if (other is not ItemEntity) {
                other.velocity.X -= pushX;
                other.velocity.Z -= pushZ;
            }
        }
    }

    /**
     * Sync position to mount when riding
     */
    protected virtual void syncToMount() {
        if (mount != null) {
            position = mount.position;
            velocity = mount.velocity;
        }
    }

    /**
     * Check for fall damage based on fall velocity
     */
    protected virtual void checkFallDamage(double dt) {
        // no-op by default, mobs/player can override this?
    }

    /**
     * Update body rotation to smoothly follow head/movement
     * Override to customize body rotation behavior
     */
    protected virtual void updateBodyRotation(double dt) {
        // default: body follows head exactly
        bodyRotation = rotation;
    }

    /**
     * Update animation state (apos, aspeed) based on movement
     * Override to customize animation
     */
    protected virtual void updateAnimation(double dt) {
        var vel = velocity.withoutY();
        var target = (float)vel.Length() * 0.6f;
        target = Meth.clamp(target, 0f, 1f);

        // it jitters less?
        aspeed = float.Lerp(aspeed, target, 0.1f);

        // todo we'll need to reset apos periodically when stopping to avoid huge values
        apos += aspeed * (float)dt;
    }

    /**
     * Play footstep sounds when moving
     * Override to customise
     */
    protected virtual void updateFootsteps(double dt) {
    }

    public void knockback(Vector3D force) {
        if (hasmovement) {
            impulse(force);
        }
        else {
            pendingImpulse += force;
            hasImpulse = true;
        }
    }

    // ============ EVENTS ============
    /** damage landed this tick (summed) and who did the last of it, -1 = environment */
    public double pendingHurt;
    public int pendingHurtSrc = -1;

    /** knockback for a client-moved entity*/
    public Vector3D pendingImpulse;
    public bool hasImpulse;

    public void clearEvents() {
        pendingHurt = 0;
        pendingHurtSrc = -1;
        pendingImpulse = Vector3D.Zero;
        hasImpulse = false;
    }

    // ============ STATE SYNC ============

    /** sync entity fields to state buffer (server-side, before sending) */
    public virtual void syncState() {
        state.setBool(EntityState.ON_FIRE, fireTicks > 0);
        state.setBool(EntityState.SNEAKING, sneaking);
        state.setInt(EntityState.RIDING, mount?.id ?? -1);
        state.setBool(EntityState.DEAD, dead);
    }

    /** apply state buffer to entity fields (client-side, after receiving) */
    public virtual void applyState() {
        sneaking = state.getBool(EntityState.SNEAKING);
        fireTicks = state.getBool(EntityState.ON_FIRE) ? 300 : 0;

        dead = state.getBool(EntityState.DEAD);

        // riding sync
        int mountID = state.getInt(EntityState.RIDING, -1);
        if (mountID >= 0) {
            // todo mount handling later
            // find mount entity and set entity.mount
            var mount = world.getEntity(mountID);
            if (mount != null) {
                this.mount = mount;
                mount.rider = this;
            }
        }
        else if (mountID == -1 && this.mount != null) {
            // dismount
            mount.rider = null;
            mount = null;
        }
    }
}