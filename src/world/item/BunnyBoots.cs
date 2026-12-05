using BlockGame.util.stuff;

namespace BlockGame.world.item;

public class BunnyBoots : Item {
    public readonly double cap;

    public BunnyBoots(string name, double cap) : base(name) {
        this.cap = cap;
    }

    protected override void onRegister(int id) {
        Registry.ITEMS.accessory[id] = true;
    }
}
