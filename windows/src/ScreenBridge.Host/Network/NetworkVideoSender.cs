using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ScreenBridge.Host.Video;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.Network;

internal sealed class NetworkVideoSender : IDisposable
{
    private const int PacingBatchSize = 8;

    private readonly Socket _socket;
    private readonly ulong _sessionId;
    private readonly bool _fecEnabled;
    private readonly long _configuredBitrate;
    private readonly long _frameBudgetTicks;
    private readonly AesGcm _cipher;
    private readonly byte[] _header =
        new byte[NetworkVideoProtocol.HeaderSize];
    private readonly List<ArraySegment<byte>> _segments = new(2);
    private readonly object _adaptationGate = new();

    private uint _frameId;
    private long _nextSendTimestamp;
    private long _framePacingBitsPerSecond;
    private int _packetsSincePacing;
    private int _targetParityShards;
    private int _healthyFeedbackIntervals;
    private double _lossEwma;
    private double _jitterEwmaUs;

    internal NetworkVideoSender(
        IPAddress remoteAddress,
        int remotePort,
        ulong sessionId,
        int bitrateMbps,
        int framesPerSecond,
        bool fecEnabled,
        ReadOnlySpan<byte> videoKey)
    {
        _sessionId = sessionId;
        _fecEnabled = fecEnabled;
        _configuredBitrate = bitrateMbps * 1_000_000L;
        _frameBudgetTicks = Math.Max(
            1,
            Stopwatch.Frequency * 72L
                / Math.Max(1, framesPerSecond)
                / 100L);
        _targetParityShards = fecEnabled ? 2 : 0;
        _cipher = new AesGcm(
            videoKey,
            NetworkSecurity.GcmTagSize);
        _socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp)
        {
            SendBufferSize = 4 * 1024 * 1024,
            DontFragment = true,
        };
        TrySetTrafficClass(_socket, 0x88);
        _socket.Connect(new IPEndPoint(remoteAddress, remotePort));
    }

    internal void Send(
        EncodedAccessUnit accessUnit,
        CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> frame = accessUnit.Data;
        if (frame.IsEmpty
            || frame.Length > NetworkVideoProtocol.MaximumFrameSize)
        {
            throw new InvalidDataException(
                $"Invalid encoded frame size {frame.Length}.");
        }
        if (!MemoryMarshal.TryGetArray(
                frame,
                out ArraySegment<byte> frameArray)
            || frameArray.Array == null)
        {
            frameArray = new ArraySegment<byte>(frame.ToArray());
        }

        int encryptedLength = checked(
            frame.Length + NetworkSecurity.GcmTagSize);
        int fragmentCount = checked(
            (encryptedLength
                + NetworkVideoProtocol.MaximumFragmentPayload - 1)
                / NetworkVideoProtocol.MaximumFragmentPayload);
        if (fragmentCount > ushort.MaxValue)
        {
            throw new InvalidDataException(
                "Encoded frame requires too many UDP fragments.");
        }

        int targetParity = Volatile.Read(ref _targetParityShards);
        int parityDatagrams = CountParityDatagrams(
            fragmentCount,
            targetParity);
        long totalWireBytes = encryptedLength
            + (long)fragmentCount
                * NetworkVideoProtocol.HeaderSize
            + (long)parityDatagrams
                * NetworkVideoProtocol.MaximumDatagramSize;
        long adaptivePacing = CalculateAdaptivePacing(targetParity);
        long frameDeadlinePacing = checked(
            totalWireBytes * 8L * Stopwatch.Frequency
                / _frameBudgetTicks);
        _framePacingBitsPerSecond = Math.Clamp(
            Math.Max(adaptivePacing, frameDeadlinePacing),
            30_000_000L,
            1_000_000_000L);

        uint frameFlags = accessUnit.IsKeyFrame
            ? (uint)PacketFlags.KeyFrame
            : 0;
        long timestampUs = MonotonicMicroseconds();
        uint currentFrameId = _frameId++;

        byte[] encryptedFrame = ArrayPool<byte>.Shared.Rent(
            encryptedLength);
        try
        {
            EncryptFrame(
                frameArray,
                frame.Length,
                currentFrameId,
                timestampUs,
                fragmentCount,
                frameFlags,
                encryptedFrame);
            var encryptedSegment = new ArraySegment<byte>(
                encryptedFrame,
                0,
                encryptedLength);
            for (int blockStart = 0;
                 blockStart < fragmentCount;
                 blockStart += NetworkVideoProtocol.DataShardsPerBlock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int dataShards = Math.Min(
                    NetworkVideoProtocol.DataShardsPerBlock,
                    fragmentCount - blockStart);
                int parityShards = CalculateParityShards(
                    dataShards,
                    targetParity);
                SendBlock(
                    encryptedSegment,
                    encryptedLength,
                    frame.Length,
                    currentFrameId,
                    timestampUs,
                    blockStart,
                    fragmentCount,
                    dataShards,
                    parityShards,
                    frameFlags,
                    cancellationToken);
            }
            Pace(force: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(encryptedFrame);
        }
    }

    internal void ApplyFeedback(
        long receivedFragments,
        long lostFragments,
        long droppedFrames,
        long queueDrops,
        long jitterP95Us)
    {
        if (!_fecEnabled)
        {
            return;
        }
        double sampleLoss = lostFragments <= 0
            ? 0
            : lostFragments
                / (double)Math.Max(
                    1,
                    receivedFragments + lostFragments);
        lock (_adaptationGate)
        {
            _lossEwma = _lossEwma == 0
                ? sampleLoss
                : _lossEwma * 0.75 + sampleLoss * 0.25;
            _jitterEwmaUs = _jitterEwmaUs == 0
                ? jitterP95Us
                : _jitterEwmaUs * 0.75 + jitterP95Us * 0.25;

            int requestedParity;
            long transportDrops = Math.Max(
                0,
                droppedFrames - queueDrops);
            if (transportDrops > 0
                || _lossEwma >= 0.02)
            {
                requestedParity = 4;
                _healthyFeedbackIntervals = 0;
            }
            else if (_lossEwma >= 0.006
                     || _jitterEwmaUs >= 4_000)
            {
                requestedParity = 3;
                _healthyFeedbackIntervals = 0;
            }
            else if (_lossEwma >= 0.0015
                     || _jitterEwmaUs >= 2_000)
            {
                requestedParity = 2;
                _healthyFeedbackIntervals = 0;
            }
            else if (queueDrops > 0)
            {
                requestedParity = 1;
                _healthyFeedbackIntervals = 0;
            }
            else
            {
                _healthyFeedbackIntervals++;
                requestedParity = _healthyFeedbackIntervals >= 5
                    ? 1
                    : Math.Max(2, _targetParityShards);
            }
            Volatile.Write(ref _targetParityShards, requestedParity);
        }
    }

    private void SendBlock(
        ArraySegment<byte> encryptedFrame,
        int encryptedLength,
        int frameLength,
        uint frameId,
        long timestampUs,
        int blockStart,
        int fragmentCount,
        int dataShards,
        int parityShards,
        uint frameFlags,
        CancellationToken cancellationToken)
    {
        int totalShards = dataShards + parityShards;
        var shards = new byte[totalShards][];
        try
        {
            for (int index = 0; index < totalShards; index++)
            {
                shards[index] = ArrayPool<byte>.Shared.Rent(
                    NetworkVideoProtocol.EncodedShardSize);
                Array.Clear(
                    shards[index],
                    0,
                    NetworkVideoProtocol.EncodedShardSize);
            }

            for (int localIndex = 0;
                 localIndex < dataShards;
                 localIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int fragmentIndex = blockStart + localIndex;
                int frameOffset = checked(
                    fragmentIndex
                    * NetworkVideoProtocol.MaximumFragmentPayload);
                int payloadLength = Math.Min(
                    NetworkVideoProtocol.MaximumFragmentPayload,
                    encryptedLength - frameOffset);
                Array.Copy(
                    encryptedFrame.Array!,
                    encryptedFrame.Offset + frameOffset,
                    shards[localIndex],
                    0,
                    payloadLength);
                FillHeader(
                    frameId,
                    frameLength,
                    timestampUs,
                    fragmentIndex,
                    fragmentCount,
                    frameFlags,
                    dataShards,
                    parityShards,
                    localIndex);
                SendDatagram(shards[localIndex], payloadLength);
            }

            if (parityShards == 0)
            {
                return;
            }
            ReedSolomon.EncodeParity(
                shards,
                dataShards,
                parityShards,
                NetworkVideoProtocol.EncodedShardSize);
            for (int parityIndex = 0;
                 parityIndex < parityShards;
                 parityIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int shardIndex = dataShards + parityIndex;
                FillHeader(
                    frameId,
                    frameLength,
                    timestampUs,
                    blockStart,
                    fragmentCount,
                    frameFlags | NetworkVideoProtocol.ParityFlag,
                    dataShards,
                    parityShards,
                    shardIndex);
                SendDatagram(
                    shards[shardIndex],
                    NetworkVideoProtocol.EncodedShardSize);
            }
        }
        finally
        {
            foreach (byte[]? shard in shards)
            {
                if (shard != null)
                {
                    ArrayPool<byte>.Shared.Return(shard);
                }
            }
        }
    }

    private void EncryptFrame(
        ArraySegment<byte> frame,
        int frameLength,
        uint frameId,
        long timestampUs,
        int fragmentCount,
        uint frameFlags,
        byte[] destination)
    {
        Span<byte> nonce = stackalloc byte[NetworkSecurity.GcmNonceSize];
        NetworkVideoProtocol.FillFrameNonce(
            nonce,
            _sessionId,
            frameId);
        Span<byte> associatedData = stackalloc byte[40];
        NetworkVideoProtocol.FillFrameAssociatedData(
            associatedData,
            _sessionId,
            frameId,
            frameLength,
            timestampUs,
            fragmentCount,
            frameFlags);
        _cipher.Encrypt(
            nonce,
            frame.Array!.AsSpan(frame.Offset, frameLength),
            destination.AsSpan(0, frameLength),
            destination.AsSpan(
                frameLength,
                NetworkSecurity.GcmTagSize),
            associatedData);
    }

    private void SendDatagram(byte[] payload, int payloadLength)
    {
        _segments.Clear();
        _segments.Add(new ArraySegment<byte>(_header));
        _segments.Add(new ArraySegment<byte>(
            payload,
            0,
            payloadLength));
        int expected = NetworkVideoProtocol.HeaderSize + payloadLength;
        int sent = _socket.Send(_segments, SocketFlags.None);
        if (sent != expected)
        {
            throw new IOException(
                $"UDP sent {sent} of {expected} bytes.");
        }
        SchedulePacing(sent);
    }

    private void FillHeader(
        uint frameId,
        int frameLength,
        long timestampUs,
        int fragmentIndex,
        int fragmentCount,
        uint flags,
        int dataShards,
        int parityShards,
        int shardIndex)
    {
        Span<byte> header = _header;
        BinaryPrimitives.WriteUInt32LittleEndian(
            header,
            NetworkVideoProtocol.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header[4..],
            NetworkVideoProtocol.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header[6..],
            NetworkVideoProtocol.HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(
            header[8..],
            _sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(
            header[16..],
            frameId);
        BinaryPrimitives.WriteInt32LittleEndian(
            header[20..],
            frameLength);
        BinaryPrimitives.WriteInt64LittleEndian(
            header[24..],
            timestampUs);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header[32..],
            checked((ushort)fragmentIndex));
        BinaryPrimitives.WriteUInt16LittleEndian(
            header[34..],
            checked((ushort)fragmentCount));
        BinaryPrimitives.WriteUInt32LittleEndian(
            header[36..],
            flags);
        header[40] = checked((byte)dataShards);
        header[41] = checked((byte)parityShards);
        header[42] = checked((byte)shardIndex);
        header[43] = 0;
    }

    private int CountParityDatagrams(
        int fragmentCount,
        int targetParity)
    {
        int total = 0;
        for (int blockStart = 0;
             blockStart < fragmentCount;
             blockStart += NetworkVideoProtocol.DataShardsPerBlock)
        {
            int dataShards = Math.Min(
                NetworkVideoProtocol.DataShardsPerBlock,
                fragmentCount - blockStart);
            total += CalculateParityShards(
                dataShards,
                targetParity);
        }
        return total;
    }

    private int CalculateParityShards(
        int dataShards,
        int targetParity)
    {
        if (!_fecEnabled || targetParity <= 0)
        {
            return 0;
        }
        return Math.Clamp(
            (dataShards * targetParity
                + NetworkVideoProtocol.DataShardsPerBlock - 1)
                / NetworkVideoProtocol.DataShardsPerBlock,
            1,
            NetworkVideoProtocol.MaximumParityShards);
    }

    private long CalculateAdaptivePacing(int parityShards)
    {
        double loss;
        double jitter;
        lock (_adaptationGate)
        {
            loss = _lossEwma;
            jitter = _jitterEwmaUs;
        }
        double overhead = 1.0 + parityShards
            / (double)NetworkVideoProtocol.DataShardsPerBlock;
        double multiplier = loss >= 0.01 || jitter >= 6_000
            ? 1.20
            : jitter >= 2_000
                ? 1.35
                : 1.55;
        return checked((long)(
            _configuredBitrate * overhead * multiplier));
    }

    private void SchedulePacing(int bytes)
    {
        long now = Stopwatch.GetTimestamp();
        if (_nextSendTimestamp == 0
            || now - _nextSendTimestamp > Stopwatch.Frequency / 20)
        {
            _nextSendTimestamp = now;
        }
        _nextSendTimestamp += checked(
            bytes * 8L * Stopwatch.Frequency
            / _framePacingBitsPerSecond);
        _packetsSincePacing++;
        Pace(force: false);
    }

    private void Pace(bool force)
    {
        if (!force && _packetsSincePacing < PacingBatchSize)
        {
            return;
        }
        _packetsSincePacing = 0;
        while (true)
        {
            long remaining =
                _nextSendTimestamp - Stopwatch.GetTimestamp();
            if (remaining <= 0)
            {
                return;
            }
            if (remaining > Stopwatch.Frequency * 3 / 2_000)
            {
                Thread.Sleep(1);
            }
            else if (remaining > Stopwatch.Frequency / 4_000)
            {
                Thread.Yield();
            }
            else
            {
                Thread.SpinWait(32);
            }
        }
    }

    private static void TrySetTrafficClass(Socket socket, int value)
    {
        try
        {
            socket.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.TypeOfService,
                value);
        }
        catch (SocketException)
        {
        }
    }

    private static long MonotonicMicroseconds()
    {
        return Stopwatch.GetTimestamp()
            * 1_000_000L
            / Stopwatch.Frequency;
    }

    public void Dispose()
    {
        _cipher.Dispose();
        _socket.Dispose();
    }
}
