using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Listening to a Yeelight bulb instead of asking it.
/// </summary>
/// <remarks>
/// A Yeelight speaks JSON-RPC on TCP 55443, one message per line, and on
/// that same connection it pushes a notification of its own accord whenever
/// a property changes:
///
///   {"method":"props","params":{"power":"on","bright":"50"}}
///
/// So the state of a bulb is something it tells us, and polling it was us
/// asking a question we had already been answered. It also costs: a bulb
/// allows four connections and sixty commands a minute on each, and reading
/// every two seconds spent half that budget confirming nothing had changed.
///
/// This optional TCP connection is independent of miIO control. Polling
/// decides reachability; a notification supplies fresh state when available.
/// </remarks>
internal static class YeelightNotifications
{
    private const int Port = 55443;

    /// <summary>
    /// Watch one bulb until cancelled, reporting every change it announces.
    /// </summary>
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
                // LAN notifications can be disabled or their connection
                // limit exhausted while miIO commands still work. Let the
                // normal reads confirm an outage before disabling controls.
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
                    // A single message is bounded; anything longer is noise.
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

    /// <summary>
    /// Fold the properties a bulb announced into what we know about it.
    /// </summary>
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
