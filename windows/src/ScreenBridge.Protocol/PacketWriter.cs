using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace ScreenBridge.Protocol;

public sealed class PacketWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private AesGcm? _cipher;
    private ulong _sequence;

    public PacketWriter(Stream stream)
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
            ulong sequence = _sequence++;
            int wirePayloadLength = payload.Length
                + (_cipher == null ? 0 : NetworkSecurity.GcmTagSize);
            byte[] header = new byte[ProtocolConstants.HeaderSize];
            FillHeader(
                header,
                type,
                flags,
                wirePayloadLength,
                sequence);
            ReadOnlyMemory<byte> wirePayload = payload;
            byte[]? encryptedPayload = null;
            if (_cipher != null)
            {
                encryptedPayload = EncryptPayload(
                    sequence,
                    header,
                    payload.Span);
                wirePayload = encryptedPayload;
            }
            await _stream
                .WriteAsync(header.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (!wirePayload.IsEmpty)
            {
                await _stream
                    .WriteAsync(wirePayload, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private byte[] EncryptPayload(
        ulong sequence,
        byte[] header,
        ReadOnlySpan<byte> plaintext)
    {
        byte[] encrypted = new byte[
            plaintext.Length + NetworkSecurity.GcmTagSize];
        Span<byte> nonce = stackalloc byte[NetworkSecurity.GcmNonceSize];
        nonce.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], sequence);
        _cipher!.Encrypt(
            nonce,
            plaintext,
            encrypted.AsSpan(0, plaintext.Length),
            encrypted.AsSpan(
                plaintext.Length,
                NetworkSecurity.GcmTagSize),
            header);
        return encrypted;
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

    public void Dispose()
    {
        _cipher?.Dispose();
        _writeGate.Dispose();
    }
}
