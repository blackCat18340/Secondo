using System.Buffers.Binary;

namespace ScreenBridge.Protocol;

public sealed class PacketReader
{
    private readonly Stream _stream;
    private readonly byte[] _header = new byte[ProtocolConstants.HeaderSize];

    public PacketReader(Stream stream)
    {
        _stream = stream;
    }

    public async ValueTask<Packet> ReadAsync(CancellationToken cancellationToken)
    {
        await ReadExactlyAsync(_header, cancellationToken).ConfigureAwait(false);
        ParsedHeader parsed = ParseHeader(_header);

        if (parsed.Magic != ProtocolConstants.Magic)
        {
            throw new InvalidDataException(
                $"Invalid ScreenBridge magic 0x{parsed.Magic:x8}.");
        }
        if (parsed.Version != ProtocolConstants.Version)
        {
            throw new InvalidDataException(
                $"Unsupported ScreenBridge version {parsed.Version}.");
        }
        if (parsed.PayloadLength is < 0 or > ProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidDataException(
                $"Invalid payload size {parsed.PayloadLength}.");
        }

        byte[] payload = new byte[parsed.PayloadLength];
        await ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return new Packet(
            parsed.Type,
            parsed.Flags,
            parsed.Sequence,
            parsed.TimestampUs,
            payload);
    }

    private static ParsedHeader ParseHeader(byte[] bytes)
    {
        ReadOnlySpan<byte> header = bytes;
        return new ParsedHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(header),
            BinaryPrimitives.ReadUInt16LittleEndian(header[4..]),
            (PacketType)BinaryPrimitives.ReadUInt16LittleEndian(header[6..]),
            (PacketFlags)BinaryPrimitives.ReadUInt32LittleEndian(header[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(header[12..]),
            BinaryPrimitives.ReadUInt64LittleEndian(header[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(header[24..]));
    }

    private async ValueTask ReadExactlyAsync(
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await _stream
                .ReadAsync(buffer, offset, buffer.Length - offset, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("USB stream closed.");
            }
            offset += read;
        }
    }

    private readonly record struct ParsedHeader(
        uint Magic,
        ushort Version,
        PacketType Type,
        PacketFlags Flags,
        int PayloadLength,
        ulong Sequence,
        long TimestampUs);
}
