using Molten.DoublePrecision;

namespace BlockGame.net.packet;

/**
 * S→C: 0x25 - something exploded, sends only the particles + sound without a block update
 */
public struct ExplosionPacket : Packet {
    public Vector3D position;
    public float power;

    public byte channel => 0;

    public void write(PacketBuffer buf) {
        buf.writeVec3D(position);
        buf.writeFloat(power);
    }

    public void read(PacketBuffer buf) {
        position = buf.readVec3D();
        power = buf.readFloat();
    }
}