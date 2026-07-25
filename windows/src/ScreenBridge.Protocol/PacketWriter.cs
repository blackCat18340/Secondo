using System.Buffers.Binary;
using System.Diagnostics;

namespace ScreenBridge.Protocol;

public sealed class PacketWriter
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private ulong _sequence;

    public PacketWriter(Stream stream)
    {
        _stream = stream;
    }

    public async ValueTask WriteAsync(
        PacketType type,
        ReadOnlyMemory<byte> payload,
        PacketFlags flags,
        CancellationToken cancellationToken)
    {
        if (payload.Length > ProtocolConstants.MaxPayloadSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"Payload exceeds {ProtocolConstants.MaxPayloadSize} bytes.");
        }

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[] header = new byte[ProtocolConstants.HeaderSize];
            FillHeader(header, type, flags, payload.Length, _sequence++);
            await _stream
                .WriteAsync(header.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (!payload.IsEmpty)
            {
                await _stream
                    .WriteAsync(payload, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static void FillHeader(
        byte[] packet,
        PacketType type,
        PacketFlags flags,
        int payloadLength,
        ulong sequence)
    {
        Span<byte> header = packet.AsSpan(0, ProtocolConstants.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header, ProtocolConstants.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], ProtocolConstants.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)type);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)flags);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], payloadLength);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], sequence);
        BinaryPrimitives.WriteInt64LittleEndian(header[24..], MonotonicMicroseconds());
    }

    private static long MonotonicMicroseconds()
    {
        return Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
    }
}
