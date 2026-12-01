using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ScreenBridge.Monitoring;

public static class HardwareMetricKeys
{
    public const string SensorPrefix = "sensor:";
    public const int MaximumRequestedMetrics = 128;
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly<string>([
        "cpu.usage", "cpu.temperature", "cpu.power", "cpu.clock",
        "gpu.usage", "gpu.temperature", "gpu.power", "gpu.clock", "gpu.memory.usage",
        "memory.usage", "memory.used", "memory.available", "storage.temperature", "storage.usage",
        "network.download", "network.upload", "battery.level",
    ]);

    public static string[] Validate(IEnumerable<string> metrics)
    {
        string[] result = metrics.Where(metric => !string.IsNullOrWhiteSpace(metric))
            .Select(metric => metric.Trim())
            .Distinct(StringComparer.Ordinal).ToArray();
        if (result.Length == 0 || result.Length > MaximumRequestedMetrics
            || result.Any(metric => !IsSupported(metric)))
        {
            throw new InvalidDataException("The monitoring request contains unsupported metrics.");
        }
        return result;
    }

    public static bool IsDynamic(string metric) =>
        metric.StartsWith(SensorPrefix, StringComparison.Ordinal);

    public static bool IsSupported(string metric)
    {
        if (All.Contains(metric, StringComparer.Ordinal))
        {
            return true;
        }
        if (!IsDynamic(metric) || metric.Length > 512)
        {
            return false;
        }
        ReadOnlySpan<char> encoded = metric.AsSpan(SensorPrefix.Length);
        return encoded.Length is > 0 and <= 480
            && encoded.IndexOfAnyExcept(
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_".AsSpan()) < 0;
    }

    public static string ForSensor(string identifier)
    {
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(identifier))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return SensorPrefix + encoded;
    }
}

public sealed record HardwareSensorDescriptor(
    string Key,
    string Name,
    string Hardware,
    string Group,
    string Type,
    string Unit,
    double Minimum,
    double Maximum);

public static class HardwareMetricsProtocol
{
    public const string PipePrefix = "ScreenBridge.Monitoring.";
    public const byte SampleRequest = 1;
    public const byte CatalogRequest = 2;
    private const int MaximumPayloadLength = 1024 * 1024;

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length == 0 || payload.Length > MaximumPayloadLength)
        {
            throw new InvalidDataException("The monitoring message is too large.");
        }
        byte[] packet = new byte[sizeof(int) + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet, payload.Length);
        payload.CopyTo(packet, sizeof(int));
        await stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaximumPayloadLength)
        {
            throw new InvalidDataException("The monitoring message length is invalid.");
        }
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload, new JsonSerializerOptions { MaxDepth = 4 })
            ?? throw new InvalidDataException("The monitoring message is empty.");
    }
}
