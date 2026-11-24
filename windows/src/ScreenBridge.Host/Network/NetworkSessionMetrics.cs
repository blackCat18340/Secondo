using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Network;

internal sealed class NetworkSessionMetrics
{
    private readonly PacketWriter _writer;
    private readonly Action _requestKeyFrame;
    private readonly Action<long, long, long, long, long>
        _applyTransportFeedback;
    private readonly object _gate = new();
    private double _clockOffsetUs;
    private long _bestRttUs = long.MaxValue;
    private long _bestSampleTimestamp;
    private double _readyLatencyMs;
    private double _presentLatencyMs;
    private double _decodeLatencyMs;
    private double _inputLatencyMs;
    private string _decoderName = string.Empty;
    private double _assemblyP95Ms;
    private double _jitterP95Ms;
    private long _recoveredFragments;
    private long _droppedFrames;
    private bool _hasClockOffset;
    private bool _hasFeedback;

    internal NetworkSessionMetrics(
        PacketWriter writer,
        Action requestKeyFrame,
        Action<long, long, long, long, long>
            applyTransportFeedback)
    {
        _writer = writer;
        _requestKeyFrame = requestKeyFrame;
        _applyTransportFeedback = applyTransportFeedback;
    }

    internal async Task RunClockSyncAsync(
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] payload = new byte[24];
            BinaryPrimitives.WriteInt64LittleEndian(
                payload,
                MonotonicMicroseconds());
            await _writer.WriteAsync(
                    PacketType.TimeSync,
                    payload,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);
            await Task.Delay(
                    TimeSpan.FromSeconds(1),
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    internal bool TryHandle(Packet packet)
    {
        switch (packet.Type)
        {
            case PacketType.TimeSync:
                HandleTimeSync(packet.Payload);
                return true;
            case PacketType.StreamFeedback:
                HandleFeedback(packet.Payload);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Fills the network fields of <paramref name="sample"/>. Returns it
    /// unchanged until the receiver has sent its first feedback packet.
    /// </summary>
    internal HostEvent Describe(HostEvent sample)
    {
        lock (_gate)
        {
            if (!_hasFeedback)
            {
                return sample;
            }
            return sample with
            {
                LatencyMs = _hasClockOffset ? _readyLatencyMs : null,
                // Absent from receivers built before this was reported, so
                // an older device simply leaves the row empty.
                PresentLatencyMs = _presentLatencyMs > 0
                    ? _presentLatencyMs
                    : null,
                DecodeLatencyMs = _decodeLatencyMs > 0
                    ? _decodeLatencyMs
                    : null,
                InputLatencyMs = _inputLatencyMs > 0
                    ? _inputLatencyMs
                    : null,
                JitterP95Ms = _jitterP95Ms,
                AssemblyP95Ms = _assemblyP95Ms,
                RecoveredFragments = _recoveredFragments > 0
                    ? _recoveredFragments
                    : null,
                DroppedFrames = _droppedFrames > 0 ? _droppedFrames : null,
            };
        }
    }

    private void HandleTimeSync(byte[] payload)
    {
        if (payload.Length != 24)
        {
            return;
        }
        long hostReceiveUs = MonotonicMicroseconds();
        ReadOnlySpan<byte> bytes = payload;
        long hostSendUs =
            BinaryPrimitives.ReadInt64LittleEndian(bytes);
        long receiverArrivalUs =
            BinaryPrimitives.ReadInt64LittleEndian(bytes[8..]);
        long receiverSendUs =
            BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
        long rttUs = Math.Max(
            0,
            (hostReceiveUs - hostSendUs)
                - (receiverSendUs - receiverArrivalUs));
        double offsetUs = (
            (receiverArrivalUs - hostSendUs)
            + (receiverSendUs - hostReceiveUs)
        ) / 2.0;

        lock (_gate)
        {
            long now = Stopwatch.GetTimestamp();
            bool resetWindow =
                _bestSampleTimestamp == 0
                || Stopwatch.GetElapsedTime(
                    _bestSampleTimestamp,
                    now) > TimeSpan.FromSeconds(10);
            if (resetWindow)
            {
                _bestRttUs = long.MaxValue;
            }
            if (rttUs <= _bestRttUs)
            {
                _bestRttUs = rttUs;
                _bestSampleTimestamp = now;
                _clockOffsetUs = offsetUs;
                _hasClockOffset = true;
            }
        }
    }

    private void HandleFeedback(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            long senderTimestampUs = ReadInt64(
                root,
                "senderTimestampUs");
            long readyTimestampUs = ReadInt64(
                root,
                "readyTimestampUs");
            bool requestKeyFrame =
                root.TryGetProperty(
                    "requestKeyFrame",
                    out JsonElement requestElement)
                && requestElement.ValueKind == JsonValueKind.True;
            long droppedFrames = ReadInt64(root, "droppedFrames");
            long queueDrops = ReadInt64(root, "queueDrops");
            long receivedFragments = ReadInt64(
                root,
                "receivedFragments");
            long lostFragments = ReadInt64(root, "lostFragments");
            long jitterP95Us = ReadInt64(root, "jitterP95Us");

            lock (_gate)
            {
                _assemblyP95Ms =
                    ReadInt64(root, "assemblyP95Us") / 1_000.0;
                _jitterP95Ms = jitterP95Us / 1_000.0;
                _recoveredFragments =
                    ReadInt64(root, "recoveredFragments");
                _droppedFrames = droppedFrames;
                long presentLatencyUs =
                    ReadInt64(root, "presentLatencyUs");
                // Same sanity window as the ready latency below: a decoder
                // restart or a clock step can produce a nonsense sample.
                if (presentLatencyUs is > 0 and < 500_000)
                {
                    _presentLatencyMs = presentLatencyUs / 1_000.0;
                }
                long decodeLatencyUs = ReadInt64(root, "decodeLatencyUs");
                if (decodeLatencyUs is > 0 and < 500_000)
                {
                    _decodeLatencyMs = decodeLatencyUs / 1_000.0;
                }
                long inputLatencyUs = ReadInt64(root, "inputLatencyUs");
                if (inputLatencyUs is > 0 and < 500_000)
                {
                    _inputLatencyMs = inputLatencyUs / 1_000.0;
                }
                // Reported once: which decoder the receiver was actually
                // given, which no other field says.
                string decoder =
                    root.TryGetProperty("decoderName", out JsonElement name)
                    && name.ValueKind == JsonValueKind.String
                        ? name.GetString() ?? string.Empty
                        : string.Empty;
                if (decoder.Length > 0 && decoder != _decoderName)
                {
                    _decoderName = decoder;
                    DiagnosticLog.Info(
                        "ReceiverDecoder",
                        $"The receiver is decoding with '{decoder}'.");
                }
                if (_hasClockOffset
                    && senderTimestampUs > 0
                    && readyTimestampUs > 0)
                {
                    double latencyMs = (
                        readyTimestampUs
                        - _clockOffsetUs
                        - senderTimestampUs
                    ) / 1_000.0;
                    if (latencyMs is >= 0 and < 500)
                    {
                        _readyLatencyMs = latencyMs;
                    }
                }
                _hasFeedback = true;
            }
            _applyTransportFeedback(
                receivedFragments,
                lostFragments,
                droppedFrames,
                queueDrops,
                jitterP95Us);
            if (requestKeyFrame || droppedFrames > 0)
            {
                _requestKeyFrame();
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static long ReadInt64(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.TryGetInt64(out long result)
                ? result
                : 0;
    }

    private static long MonotonicMicroseconds()
    {
        return Stopwatch.GetTimestamp()
            * 1_000_000L
            / Stopwatch.Frequency;
    }
}
