using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ScreenBridge.Host.Video;
using ScreenBridge.Windows.Diagnostics;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.Network;

internal sealed class NetworkVideoSender : IDisposable
{
    private const int PacingBatchSize = 8;
    private const int EncoderBudgetSafetyPercent = 99;

    private readonly Socket _socket;
    private readonly ulong _sessionId;
    private readonly long _configuredBitrate;
    private readonly int _framesPerSecond;
    private readonly AesGcm _cipher;
    private readonly HighResolutionWaiter _waiter = new();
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
    private bool _receiverQueuePressure;
    private long _wireBytesSinceReport;
    private long _droppedDatagramsSinceReport;
    private long _droppedDatagramsTotal;
    private long _lastDropWarningTimestamp;
    private int _encoderBitrateMbps;

    internal int EncoderBitrateMbps =>
        Volatile.Read(ref _encoderBitrateMbps);

    internal NetworkVideoSender(
        IPAddress remoteAddress,
        int remotePort,
        ulong sessionId,
        int bitrateMbps,
        int framesPerSecond,
        ReadOnlySpan<byte> videoKey)
    {
        _sessionId = sessionId;
        _configuredBitrate = bitrateMbps * 1_000_000L;
        _framesPerSecond = Math.Max(1, framesPerSecond);
        _targetParityShards = 2;
        _encoderBitrateMbps = CalculateEncoderBitrateMbps(
            _targetParityShards,
            receiverQueuePressure: false);
        _cipher = new AesGcm(
            videoKey,
            NetworkSecurity.GcmTagSize);
        _socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp)
        {
            SendBufferSize = 1024 * 1024,
            DontFragment = true,
        };
        SocketOptions.TrySetTrafficClass(_socket, 0x88);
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
        _framePacingBitsPerSecond =
            CalculateFramePacing(totalWireBytes);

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
            else if (_lossEwma >= 0.006)
            {
                requestedParity = 3;
                _healthyFeedbackIntervals = 0;
            }
            else if (_lossEwma >= 0.0015)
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
                requestedParity = _healthyFeedbackIntervals >= 3
                    ? Math.Max(1, _targetParityShards - 1)
                    : _targetParityShards;
            }
            // A full send queue on this machine needs the same backoff as a
            // full queue on the receiver, so both feed one pressure signal.
            bool localSendPressure = Interlocked.Exchange(
                ref _droppedDatagramsSinceReport,
                0) > 0;
            _receiverQueuePressure = queueDrops > 0;
            Volatile.Write(ref _targetParityShards, requestedParity);
            Volatile.Write(
                ref _encoderBitrateMbps,
                CalculateEncoderBitrateMbps(
                    requestedParity,
                    _receiverQueuePressure || localSendPressure));
        }
    }

    internal long ConsumeWireBytes()
    {
        return Interlocked.Exchange(ref _wireBytesSinceReport, 0);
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
        int sent;
        try
        {
            sent = _socket.Send(_segments, SocketFlags.None);
        }
        catch (SocketException error) when (IsTransientSendFailure(error))
        {
            // Back pressure from the local stack or the peer, not a broken
            // session. Video is lossy by design and the block carries FEC
            // parity, so the receiver absorbs a missing datagram. Dropping
            // one frame beats tearing the display down mid-game.
            RecordDroppedDatagram(error);
            SchedulePacing(expected);
            return;
        }
        if (sent != expected)
        {
            throw new IOException(
                $"UDP sent {sent} of {expected} bytes.");
        }
        Interlocked.Add(ref _wireBytesSinceReport, sent);
        SchedulePacing(sent);
    }

    /// <summary>
    /// True for the send failures a UDP sender is expected to ride out:
    /// the NDIS queue being full (WSAENOBUFS, common when a game saturates
    /// the adapter), the socket briefly refusing to block (WSAEWOULDBLOCK),
    /// and an ICMP port-unreachable from a receiver that has not finished
    /// binding (WSAECONNRESET).
    /// </summary>
    private static bool IsTransientSendFailure(SocketException error)
    {
        return error.SocketErrorCode
            is SocketError.NoBufferSpaceAvailable
                or SocketError.WouldBlock
                or SocketError.ConnectionReset;
    }

    private void RecordDroppedDatagram(SocketException error)
    {
        Interlocked.Increment(ref _droppedDatagramsSinceReport);
        long total = Interlocked.Increment(ref _droppedDatagramsTotal);

        // One line every five seconds: enough to see it in the log viewer,
        // not enough to drown the log when the adapter is saturated.
        long now = Stopwatch.GetTimestamp();
        long previous = Volatile.Read(ref _lastDropWarningTimestamp);
        if (now - previous < Stopwatch.Frequency * 5)
        {
            return;
        }
        if (Interlocked.CompareExchange(
                ref _lastDropWarningTimestamp,
                now,
                previous) != previous)
        {
            return;
        }
        DiagnosticLog.Warning(
            "VideoDatagramDropped",
            $"Dropped a video datagram ({error.SocketErrorCode}); "
                + $"{total} dropped so far. Lowering the encoder bitrate.");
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
        if (targetParity <= 0)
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

    private int CalculateEncoderBitrateMbps(
        int targetParity,
        bool receiverQueuePressure)
    {
        int parityShards = Math.Clamp(
            targetParity,
            1,
            NetworkVideoProtocol.MaximumParityShards);
        long numerator = checked(
            _configuredBitrate
            * NetworkVideoProtocol.EncodedShardSize
            * NetworkVideoProtocol.DataShardsPerBlock
            * EncoderBudgetSafetyPercent);
        long denominator = checked(
            NetworkVideoProtocol.MaximumDatagramSize
            * (NetworkVideoProtocol.DataShardsPerBlock
                + parityShards)
            * 100L);
        long videoBitsPerSecond = numerator / denominator;
        if (receiverQueuePressure)
        {
            videoBitsPerSecond = videoBitsPerSecond * 95 / 100;
        }
        return Math.Max(
            1,
            checked((int)(
                (videoBitsPerSecond + 500_000L)
                / 1_000_000L)));
    }

    private long CalculateFramePacing(long totalWireBytes)
    {
        double jitter;
        bool receiverQueuePressure;
        lock (_adaptationGate)
        {
            jitter = _jitterEwmaUs;
            receiverQueuePressure = _receiverQueuePressure;
        }

        // How much of a frame's own interval its packets are spread over,
        // so a frame does not arrive as one burst in the access point's
        // queue. Tightening this ladder to 50-92% was measured on a 144 Hz
        // Wi-Fi link and moved the receiver's assembly time by 0.1 ms, well
        // inside the run-to-run spread: at this frame size the wait is the
        // radio's own airtime, not the spacing we hand the socket. Left
        // where it was, because the conservative spacing is what keeps a
        // loaded or distant link from queueing up.
        int deliveryWindowPercent = receiverQueuePressure
            || jitter >= 8_000
                ? 96
                : jitter >= 3_000
                    ? 92
                    : jitter >= 1_000
                        ? 86
                        : 80;
        long requiredBitrate = checked(
            totalWireBytes
                * 8L
                * _framesPerSecond
                * 100L
                / deliveryWindowPercent);
        return Math.Min(
            _configuredBitrate,
            Math.Max(1_000_000L, requiredBitrate));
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
            if (remaining > Stopwatch.Frequency / 2_000
                && _waiter.Wait(remaining))
            {
                continue;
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
        _waiter.Dispose();
    }
}
