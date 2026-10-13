namespace ScreenBridge.Protocol;

public static class ProtocolConstants
{
    public const uint Magic = 0x31474253; // ASCII SBG1, little-endian
    public const ushort Version = 1;
    public const int HeaderSize = 32;
    public const int MaxPayloadSize = 16 * 1024 * 1024;
}

public enum PacketType : ushort
{
    Hello = 1,
    Capabilities = 2,
    VideoConfig = 3,
    VideoFrame = 4,
    PairingRequired = 5,
    PairingConfirm = 6,
    PairingResult = 7,
    TouchFrame = 8,
    StreamFeedback = 9,
    TimeSync = 10,
    UpdatePackage = 11,
    UpdateResult = 12,
    TouchpadContacts = 14,
    TouchpadFeedback = 15,
    SessionEnd = 16,
    MediaConfig = 17,
    MediaChunk = 18,
    MediaCommit = 19,
    MediaResult = 20,
    MediaMetrics = 21,
    VirtualDeckConfig = 22,
    VirtualDeckEvent = 23,
    VirtualDeckResult = 24,
    VirtualDeckState = 25,
}

[Flags]
public enum PacketFlags : uint
{
    None = 0,
    KeyFrame = 1,
}
