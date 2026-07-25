namespace ScreenBridge.Protocol;

public sealed record Packet(
    PacketType Type,
    PacketFlags Flags,
    ulong Sequence,
    long TimestampUs,
    byte[] Payload);
