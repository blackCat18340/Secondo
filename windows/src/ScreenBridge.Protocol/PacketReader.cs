using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ScreenBridge.Protocol;

public sealed class PacketReader : IDisposable
{
    private readonly Stream _stream;
    private readonly byte[] _header = new byte[ProtocolConstants.HeaderSize];
    private AesGcm? _cipher;
    private ulong _expectedSequence;

    public PacketReader(Stream stream)
    {
        _stream = stream;
    }

    public void EnableEncryption(ReadOnlySpan<byte> key)
    {
        if (_cipher != null)
        {
            throw new InvalidOperationException(
                "Packet encryption is already enabled.");
        }
        if (key.Length != NetworkSecurity.KeySize)
        {
            throw new ArgumentException(
                "Packet encryption requires a 256-bit key.",
                nameof(key));
        }
        _cipher = new AesGcm(key, NetworkSecurity.GcmTagSize);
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
        int maximumWirePayload = ProtocolConstants.MaxPayloadSize
            + (_cipher == null ? 0 : NetworkSecurity.GcmTagSize);
        if (parsed.PayloadLength is < 0
            || parsed.PayloadLength > maximumWirePayload)
        {
            throw new InvalidDataException(
                $"Invalid payload size {parsed.PayloadLength}.");
        }
        if (parsed.Sequence != _expectedSequence++)
        {
            throw new InvalidDataException(
                $"Unexpected ScreenBridge packet sequence {parsed.Sequence}.");
        }

        byte[] wirePayload = new byte[parsed.PayloadLength];
        await ReadExactlyAsync(wirePayload, cancellationToken)
            .ConfigureAwait(false);
        byte[] payload = DecryptPayload(parsed.Sequence, wirePayload);
        return new Packet(
            parsed.Type,
            parsed.Flags,
            parsed.Sequence,
            parsed.TimestampUs,
            payload);
    }

    private byte[] DecryptPayload(
        ulong sequence,
        byte[] wirePayload)
    {
        if (_cipher == null)
        {
            return wirePayload;
        }
        if (wirePayload.Length < NetworkSecurity.GcmTagSize)
        {
            throw new InvalidDataException(
                "Encrypted ScreenBridge packet is shorter than its tag.");
        }

        int plaintextLength =
            wirePayload.Length - NetworkSecurity.GcmTagSize;
        byte[] plaintext = new byte[plaintextLength];
        Span<byte> nonce = stackalloc byte[NetworkSecurity.GcmNonceSize];
        nonce.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], sequence);
        try
        {
            _cipher.Decrypt(
                nonce,
                wirePayload.AsSpan(0, plaintextLength),
                wirePayload.AsSpan(
                    plaintextLength,
                    NetworkSecurity.GcmTagSize),
                plaintext,
                _header);
            return plaintext;
        }
        catch (AuthenticationTagMismatchException error)
        {
            throw new InvalidDataException(
                "ScreenBridge control packet authentication failed.",
                error);
        }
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
                throw new EndOfStreamException(
                    "ScreenBridge transport closed.");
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

    public void Dispose()
    {
        _cipher?.Dispose();
    }
}
