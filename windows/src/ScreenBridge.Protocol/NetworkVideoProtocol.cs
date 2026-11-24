using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

namespace ScreenBridge.Protocol;

public static class NetworkVideoProtocol
{
    public const uint Magic = 0x314E4253;
    public const ushort Version = 2;
    public const int HeaderSize = 44;
    public const int MaximumDatagramSize = 1_200;
    public const int EncodedShardSize =
        MaximumDatagramSize - HeaderSize;
    public const int MaximumFragmentPayload =
        EncodedShardSize;
    public const int MaximumFrameSize = ProtocolConstants.MaxPayloadSize;
    public const int DataShardsPerBlock = 16;
    public const int MaximumParityShards = 4;
    public const uint ParityFlag = 0x8000_0000;

    /// <summary>
    /// Native receivers send hexadecimal text; early Flutter receivers sent
    /// the unsigned number. Accept both without losing any of its 64 bits.
    /// </summary>
    public static bool TryReadSessionId(JsonElement value, out ulong sessionId)
    {
        sessionId = 0;
        return value.ValueKind switch
        {
            JsonValueKind.String => ulong.TryParse(value.GetString(),
                NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out sessionId),
            JsonValueKind.Number => value.TryGetUInt64(out sessionId),
            _ => false,
        };
    }

    public static void FillFrameNonce(
        Span<byte> destination,
        ulong sessionId,
        uint frameId)
    {
        if (destination.Length < NetworkSecurity.GcmNonceSize)
        {
            throw new ArgumentException(
                "The frame nonce destination is too small.",
                nameof(destination));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination,
            frameId);
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination[4..],
            sessionId);
    }

    public static void FillFrameAssociatedData(
        Span<byte> destination,
        ulong sessionId,
        uint frameId,
        int frameLength,
        long timestampUs,
        int fragmentCount,
        uint frameFlags)
    {
        if (destination.Length < 40)
        {
            throw new ArgumentException(
                "The frame associated-data destination is too small.",
                nameof(destination));
        }
        destination[..40].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination,
            Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination[4..],
            Version);
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination[8..],
            sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination[16..],
            frameId);
        BinaryPrimitives.WriteInt32LittleEndian(
            destination[20..],
            frameLength);
        BinaryPrimitives.WriteInt64LittleEndian(
            destination[24..],
            timestampUs);
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination[32..],
            frameFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination[36..],
            checked((ushort)fragmentCount));
    }
}
