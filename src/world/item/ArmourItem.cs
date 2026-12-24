using BlockGame.GL;
using BlockGame.main;
using BlockGame.util.stuff;

namespace BlockGame.world.item;

/**
 * Wearable armour. <see cref="type"/> is the armour slot offset (matches PlayerInventory.ARMOUR_*),
 * <see cref="mtex"/> is the model texture drawn over the player.
 */
public class ArmourItem : Item {
    public const int HELMET = 0;
    public const int CHEST = 1;
    public const int BOOTS = 2;

    public readonly int type;
    public readonly string mtex;

    public ArmourItem(string name, int type, string mtex) : base(name) {
        this.type = type;
        this.mtex = mtex;
    }

    /** client-only. get() caches by path so this is one dict lookup */
    public BTexture2D tex3d => Game.textures.get(mtex);

    protected override void onRegister(int id) {
        Registry.ITEMS.armour[id] = true;
    }
}
