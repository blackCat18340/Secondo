using System.Buffers;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Secondo.Host.SmartHome;

internal static class YeelightNotifications
{
    private const int Port = 55443;

    internal static async Task WatchAsync(
        string deviceId,
        Func<SmartHomeDevice?> find,
        Action<SmartHomeDevice> changed,
        CancellationToken cancellationToken,
        int port = Port)
    {
        TimeSpan backoff = TimeSpan.FromSeconds(2);
        while (!cancellationToken.IsCancellationRequested)
        {
            SmartHomeDevice? device = find();
            if (device == null || device.Address.Length == 0)
            {
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
                continue;
            }
            try
            {
                await ListenAsync(device.Address, port, deviceId, find, changed, cancellationToken)
                    .ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(2);
            }
            catch (Exception error) when (error is SocketException or IOException
                or JsonException or ObjectDisposedException)
            {
            }
            if (cancellationToken.IsCancellationRequested) break;
            await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 30));
        }
    }

    private static async Task ListenAsync(
        string address,
        int port,
        string deviceId,
        Func<SmartHomeDevice?> find,
        Action<SmartHomeDevice> changed,
        CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
        using NetworkStream stream = client.GetStream();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);
        var line = new StringBuilder();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0) return;
                foreach (char letter in Encoding.UTF8.GetString(buffer, 0, read))
                {
                    if (letter == '\n')
                    {
                        Announce(line.ToString(), deviceId, find, changed);
                        line.Clear();
                        continue;
                    }
                    if (letter != '\r') line.Append(letter);
                    if (line.Length > 8192) line.Clear();
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void Announce(
        string message,
        string deviceId,
        Func<SmartHomeDevice?> find,
        Action<SmartHomeDevice> changed)
    {
        _ = deviceId;
        if (message.Length == 0) return;
        Dictionary<string, string> properties;
        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            if (!document.RootElement.TryGetProperty("method", out JsonElement method)
                || method.GetString() != "props"
                || !document.RootElement.TryGetProperty("params", out JsonElement values)
                || values.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            properties = values.EnumerateObject()
                .ToDictionary(entry => entry.Name, entry => entry.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return;
        }
        if (find() is not { } device) return;
        changed(Apply(device, properties));
    }

    internal static SmartHomeDevice Apply(
        SmartHomeDevice device,
        IReadOnlyDictionary<string, string> properties)
    {
        var capabilityValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SmartHomeCapability capability in device.Capabilities)
        {
            string? name = PropertyName(capability);
            if (name == null || !properties.TryGetValue(name, out string? raw)) continue;
            if (name == "power")
            {
                if (raw is not ("on" or "off")) continue;
                raw = raw == "on" ? "true" : "false";
            }
            else if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double number) || !double.IsFinite(number))
            {
                continue;
            }
            capabilityValues[capability.Id] = raw;
        }
        SmartHomeDevice updated = device with
        {
            Capabilities = [.. device.Capabilities.Select(capability =>
                capabilityValues.TryGetValue(capability.Id, out string? value)
                    ? capability with { Value = value }
                    : capability)],
            Offline = false,
            Note = null,
        };
        if (properties.TryGetValue("power", out string? power) && power is "on" or "off")
            updated = updated with { IsOn = power == "on" };
        if (properties.TryGetValue("bright", out string? bright)
            && int.TryParse(bright, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
            updated = updated with { Brightness = Math.Clamp(level, 0, 100) };
        if (properties.TryGetValue("color_mode", out string? colourMode))
            updated = updated with { LightMode = colourMode == "2" ? "white" : "rgb" };
        return updated;
    }

    private static string? PropertyName(SmartHomeCapability capability) =>
        capability.IsColour ? "rgb"
        : capability.IsColourTemperature ? "ct"
        : capability.PropertyType.Contains(":property:on:", StringComparison.Ordinal) ? "power"
        : capability.PropertyType.Contains(":property:brightness:", StringComparison.Ordinal) ? "bright"
        : null;
}
