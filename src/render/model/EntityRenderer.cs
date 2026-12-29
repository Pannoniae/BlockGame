using BlockGame.GL;
using BlockGame.util;
using BlockGame.util.stuff;
using BlockGame.world;
using BlockGame.world.entity;
using Entity = BlockGame.world.entity.Entity;

namespace BlockGame.render.model;

/** Renders an entity with its associated model. Optionally applies effects like being hit, etc. */
public interface EntityRenderer<out T> where T : Entity {

    /**
     * We originally had pos/rot here in addition to scale but I kinda realised you can just 1. use the matrix stack for that if you want to modify 2. get it from the entity itself
     */
    public void render(MatrixStack mat, Entity e, float scale, double interp) {

    }
}

public static class EntityRenderers {
    private static readonly XUList<EntityRenderer<Entity>> renderers = Registry.ENTITIES.track<EntityRenderer<Entity>>();

    public static readonly FastInstantDrawEntity ide = new(2048);

    static EntityRenderers() {
        ide.setup();
    }

    public static void preLoad() {

    }

    /** Register a renderer for an entity type */
    public static void register(int entityID, EntityRenderer<Entity> renderer) {
        renderers[entityID] = renderer;
    }

    /** Get renderer for an entity type */
    public static EntityRenderer<Entity> get(int entityID) {
        return renderers[entityID];
    }

    /** hot reload all entity models by recreating them */
    public static void reloadAll() {
        register(Entities.COW, new MobRenderer<Cow>(new CowModel()));
        register(Entities.PIG, new MobRenderer<Pig>(new PigModel(8)));
        register(Entities.ZOMBIE, new MobRenderer<Zombie>(new ZombieModel()));
        register(Entities.EYE, new MobRenderer<DemonEye>(new EyeModel()));
        register(Entities.PLAYER, new PlayerRenderer());
        register(Entities.ITEM_ENTITY, new ItemEntityRenderer());
        register(Entities.FALLING_BLOCK, new FallingBlockEntityRenderer());
        register(Entities.ARROW, new ArrowEntityRenderer());
        register(Entities.SNOWBALL, new SnowballEntityRenderer());
        register(Entities.GRENADE, new GrenadeEntityRenderer());
        register(Entities.TNT, new TNTEntityRenderer());
        register(Entities.MUMMY, new MobRenderer<Mummy>(new MummyModel()));
        register(Entities.DODO, new MobRenderer<Dodo>(new DodoModel()));
        register(Entities.BIGEYE, new MobRenderer<BigEye>(new BigEyeModel()));
        register(Entities.BOA, new MobRenderer<Boa>(new BoaModel()));
        register(Entities.MEME_PIG, new MobRenderer<MemePig>(new MemePigModel(8)));
    }
}