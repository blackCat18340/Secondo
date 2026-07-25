using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace ScreenBridge.Host.Video;

internal sealed class NativeAccessUnitReader
{
    private const int HeaderSize = 8;
    private const int MaximumAccessUnitSize = 16 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly byte[] _header = new byte[HeaderSize];
    private byte[] _payload = new byte[4 * 1024 * 1024];

    internal NativeAccessUnitReader(Stream stream)
    {
        _stream = stream;
    }

    internal async IAsyncEnumerable<EncodedAccessUnit> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await ReadHeaderAsync(cancellationToken).ConfigureAwait(false))
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(
                _header.AsSpan(0, sizeof(uint))));
            if (size is <= 0 or > MaximumAccessUnitSize)
            {
                throw new InvalidDataException(
                    $"Native capture returned an invalid access-unit size: {size}.");
            }
            EnsureCapacity(size);
            await ReadExactlyAsync(
                    _payload.AsMemory(0, size),
                    cancellationToken)
                .ConfigureAwait(false);
            yield return new EncodedAccessUnit(
                _payload.AsMemory(0, size),
                (_header[4] & 1) != 0);
        }
    }

    private async Task<bool> ReadHeaderAsync(
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < _header.Length)
        {
            int read = await _stream
                .ReadAsync(
                    _header.AsMemory(offset, _header.Length - offset),
                    cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                {
                    return false;
                }
                throw new EndOfStreamException(
                    "Native capture closed in the middle of a frame header.");
            }
            offset += read;
        }
        return true;
    }

    private async Task ReadExactlyAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            int read = await _stream
                .ReadAsync(destination[offset..], cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    "Native capture closed in the middle of an encoded frame.");
            }
            offset += read;
        }
    }

    private void EnsureCapacity(int required)
    {
        if (_payload.Length >= required)
        {
            return;
        }
        int size = _payload.Length;
        while (size < required)
        {
            size = checked(size * 2);
        }
        _payload = new byte[size];
    }
}
