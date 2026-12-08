using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Secondo.Protocol;
using Secondo.Windows.Diagnostics;

namespace Secondo.Host.Network;

internal sealed class NetworkSessionMetrics
{
    private const double RateSlewPpmPerSec = 300.0;
    private const double RateStaleTimeoutSec = 3.0;

    private readonly PacketWriter _writer;
    private readonly Action _requestKeyFrame;
    private readonly Action<long, long, long, long, long>
        _applyTransportFeedback;
    private readonly Action<int>? _applyRatePpm;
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
    private double _recommendedRatePpm;
    private double _appliedRatePpm;
    private int _lastFeedbackEpoch = int.MinValue;
    private long _lastFeedbackSeq = -1;
    private long _lastRateFeedbackTicks;
    private long _lastRateStepTicks;
    private bool _hasClockOffset;
    private bool _hasFeedback;

    internal NetworkSessionMetrics(
        PacketWriter writer,
        Action requestKeyFrame,
        Action<long, long, long, long, long>
            applyTransportFeedback,
        Action<int>? applyRatePpm = null)
    {
        _writer = writer;
        _requestKeyFrame = requestKeyFrame;
        _applyTransportFeedback = applyTransportFeedback;
        _applyRatePpm = applyRatePpm;
        long now = Stopwatch.GetTimestamp();
        _lastRateFeedbackTicks = now;
        _lastRateStepTicks = now;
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
                Monotonic.Microseconds());
            await _writer.WriteAsync(
                    PacketType.TimeSync,
                    payload,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);
            StepRateSync(Stopwatch.GetTimestamp());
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
        long hostReceiveUs = Monotonic.Microseconds();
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
        long nowTicks = Stopwatch.GetTimestamp();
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
                if (root.TryGetProperty("playout", out JsonElement playoutElement)
                    && playoutElement.ValueKind == JsonValueKind.Object)
                {
                    int epoch = playoutElement.TryGetProperty("feedbackEpoch", out JsonElement epEl)
                        && epEl.TryGetInt32(out int epVal)
                        ? epVal
                        : 0;
                    long seq = playoutElement.TryGetProperty("feedbackSeq", out JsonElement sqEl)
                        && sqEl.TryGetInt64(out long sqVal)
                        ? sqVal
                        : 0;
                    if (playoutElement.TryGetProperty("recommendedRatePpm", out JsonElement ppmEl)
                        && ppmEl.TryGetDouble(out double ppmVal)
                        && double.IsFinite(ppmVal))
                    {
                        bool freshFeedback = epoch > _lastFeedbackEpoch
                            || (epoch == _lastFeedbackEpoch && seq > _lastFeedbackSeq);
                        if (freshFeedback)
                        {
                            _lastFeedbackEpoch = epoch;
                            _lastFeedbackSeq = seq;
                            _recommendedRatePpm = Math.Clamp(ppmVal, -1_000.0, 1_000.0);
                            _lastRateFeedbackTicks = nowTicks;
                        }
                    }
                }
                _hasFeedback = true;
            }

            StepRateSync(nowTicks);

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

    private void StepRateSync(long nowTicks)
    {
        if (_applyRatePpm == null)
        {
            return;
        }
        int nextPpm;
        lock (_gate)
        {
            double dt = Math.Clamp(
                Stopwatch.GetElapsedTime(_lastRateStepTicks, nowTicks).TotalSeconds,
                0.0,
                1.0);
            _lastRateStepTicks = nowTicks;
            double staleSec = Stopwatch.GetElapsedTime(_lastRateFeedbackTicks, nowTicks).TotalSeconds;
            double desired = staleSec > RateStaleTimeoutSec ? 0.0 : _recommendedRatePpm;
            double maxDelta = RateSlewPpmPerSec * dt;
            double diff = desired - _appliedRatePpm;
            if (Math.Abs(diff) <= maxDelta)
            {
                _appliedRatePpm = desired;
            }
            else
            {
                _appliedRatePpm += Math.Sign(diff) * maxDelta;
            }
            nextPpm = (int)Math.Round(_appliedRatePpm);
        }
        _applyRatePpm(nextPpm);
    }

    private static long ReadInt64(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.TryGetInt64(out long result)
                ? result
                : 0;
    }
}
