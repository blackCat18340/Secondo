using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// The open-firmware families that expose themselves over plain HTTP.
/// </summary>
/// <remarks>
/// Shelly, Tasmota and ESPHome all ship with the web interface open and no
/// password, so one GET returns the name its owner gave it and the relay state.
/// Only addresses already known to have port 80 open are asked, which keeps this
/// to a handful of requests instead of 254.
/// </remarks>
internal static class HttpDeviceProtocols
{
    internal static async Task<List<SmartHomeDevice>> DiscoverAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<IPAddress> candidates = await WithOpenWebPortAsync(
                lan,
                cancellationToken)
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        foreach (IPAddress address in candidates)
        {
            SmartHomeDevice? device =
                await ShellyAsync(address, cancellationToken).ConfigureAwait(false)
                ?? await TasmotaAsync(address, cancellationToken).ConfigureAwait(false);
            if (device != null)
            {
                found.Add(device);
            }
        }
        return found;
    }

    /// <summary>Which addresses are listening on port 80 at all.</summary>
    private static async Task<IReadOnlyList<IPAddress>> WithOpenWebPortAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        var open = new List<IPAddress>();

        // Throttled rather than all at once. Opening 254 sockets in one breath
        // floods the adapter's send queue and costs other probes their replies —
        // the mDNS answers went missing exactly this way.
        using var slots = new SemaphoreSlim(32);
        var pending = new List<Task<IPAddress?>>();
        foreach (IPAddress host in lan.Hosts)
        {
            pending.Add(ThrottledAsync(host, slots, cancellationToken));
        }
        foreach (IPAddress? result in await Task.WhenAll(pending).ConfigureAwait(false))
        {
            if (result != null)
            {
                open.Add(result);
            }
        }
        return open;

        static async Task<IPAddress?> ThrottledAsync(
            IPAddress host,
            SemaphoreSlim slots,
            CancellationToken cancellationToken)
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ProbeAsync(host, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ = slots.Release();
            }
        }

        static async Task<IPAddress?> ProbeAsync(
            IPAddress host,
            CancellationToken cancellationToken)
        {
            using var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Tcp);
            try
            {
                using var window = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
                window.CancelAfter(TimeSpan.FromMilliseconds(400));
                await socket.ConnectAsync(new IPEndPoint(host, 80), window.Token)
                    .ConfigureAwait(false);
                return host;
            }
            catch (Exception error) when (error is System.Net.Sockets.SocketException
                or OperationCanceledException or ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private static async Task<string?> GetAsync(
        IPAddress address,
        string path,
        CancellationToken cancellationToken)
    {
        string request =
            "GET " + path + " HTTP/1.1\r\n"
            + "Host: " + address + "\r\n"
            + "Connection: close\r\n"
            + "User-Agent: ScreenBridge\r\n\r\n";
        string? answer = await SmartHomeLan.TcpAskAsync(
                address,
                80,
                request,
                TimeSpan.FromSeconds(2),
                cancellationToken)
            .ConfigureAwait(false);
        if (answer == null)
        {
            return null;
        }
        int blank = answer.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return blank >= 0 ? answer[(blank + 4)..] : answer;
    }

    /// <summary>Shelly, both the gen1 REST form and the gen2 RPC form.</summary>
    private static async Task<SmartHomeDevice?> ShellyAsync(
        IPAddress address,
        CancellationToken cancellationToken)
    {
        string? identity = await GetAsync(address, "/shelly", cancellationToken)
            .ConfigureAwait(false);
        if (identity == null || !identity.Contains('{'))
        {
            return null;
        }

        JsonElement root;
        try
        {
            using JsonDocument document = JsonDocument.Parse(Body(identity));
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        string mac = String(root, "mac");
        string model = String(root, "model", "type", "app");
        if (mac.Length == 0 && model.Length == 0)
        {
            return null;
        }

        // Gen2 keeps the name and the switch state behind an RPC call; gen1 puts
        // them in /settings and /status.
        bool secondGeneration = root.TryGetProperty("gen", out JsonElement gen)
            && gen.TryGetInt32(out int generation)
            && generation >= 2;

        string name = model;
        bool? on = null;
        if (secondGeneration)
        {
            string? status = await GetAsync(
                    address,
                    "/rpc/Shelly.GetStatus",
                    cancellationToken)
                .ConfigureAwait(false);
            string? config = await GetAsync(
                    address,
                    "/rpc/Shelly.GetConfig",
                    cancellationToken)
                .ConfigureAwait(false);
            on = FindBool(status, "output");
            name = FindString(config, "name") ?? name;
        }
        else
        {
            string? status = await GetAsync(address, "/status", cancellationToken)
                .ConfigureAwait(false);
            string? settings = await GetAsync(address, "/settings", cancellationToken)
                .ConfigureAwait(false);
            on = FindBool(status, "ison");
            name = FindString(settings, "name") ?? name;
        }

        return new SmartHomeDevice(
            Id: "shelly:" + (mac.Length > 0 ? mac : address.ToString()),
            Brand: "Shelly",
            Name: string.IsNullOrWhiteSpace(name) ? "Shelly " + address : name,
            Model: model,
            Address: address.ToString(),
            Capabilities: [SmartHomeCapabilities.Power()],
            Readiness: SmartHomeReadiness.Ready)
        {
            IsOn = on,
        };
    }

    /// <summary>Tasmota and the ESPHome builds that answer the same command.</summary>
    private static async Task<SmartHomeDevice?> TasmotaAsync(
        IPAddress address,
        CancellationToken cancellationToken)
    {
        string? status = await GetAsync(
                address,
                "/cm?cmnd=Status%200",
                cancellationToken)
            .ConfigureAwait(false);
        if (status == null || !status.Contains("Status", StringComparison.Ordinal))
        {
            return null;
        }

        string name = FindString(status, "DeviceName")
            ?? FindString(status, "FriendlyName")
            ?? string.Empty;
        string mac = FindString(status, "Mac") ?? string.Empty;
        string model = FindString(status, "Module") ?? "Tasmota";
        bool? on = FindString(status, "POWER") is string power
            ? power.Equals("ON", StringComparison.OrdinalIgnoreCase)
            : null;

        return new SmartHomeDevice(
            Id: "tasmota:" + (mac.Length > 0 ? mac : address.ToString()),
            Brand: "Tasmota",
            Name: name.Length > 0 ? name : "Tasmota " + address,
            Model: model,
            Address: address.ToString(),
            Capabilities: [SmartHomeCapabilities.Power()],
            Readiness: SmartHomeReadiness.Ready)
        {
            IsOn = on,
        };
    }

    private static string Body(string text)
    {
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : "{}";
    }

    private static string String(JsonElement element, params string[] names)
    {
        foreach (string name in names)
        {
            if (element.TryGetProperty(name, out JsonElement value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }
        }
        return string.Empty;
    }

    /// <summary>
    /// Pull one named value out of a reply without modelling the whole shape.
    /// </summary>
    /// <remarks>
    /// These firmwares nest the same field at different depths between versions
    /// and between a switch and a bulb, so a search beats a fixed path.
    /// </remarks>
    private static string? FindString(string? json, string name)
    {
        if (json == null)
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(Body(json));
            return Walk(document.RootElement, name) is JsonElement found
                && found.ValueKind == JsonValueKind.String
                    ? found.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool? FindBool(string? json, string name)
    {
        if (json == null)
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(Body(json));
            return Walk(document.RootElement, name) is JsonElement found
                && found.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? found.GetBoolean()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Walk(JsonElement element, string name)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.NameEquals(name))
                    {
                        return property.Value;
                    }
                    if (Walk(property.Value, name) is JsonElement nested)
                    {
                        return nested;
                    }
                }
                return null;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (Walk(item, name) is JsonElement nested)
                    {
                        return nested;
                    }
                }
                return null;
            default:
                return null;
        }
    }

    internal static string TasmotaCommand(bool on) =>
        "/cm?cmnd=Power%20" + (on ? "On" : "Off");

    internal static string ShellyCommand(bool secondGeneration, bool on) =>
        secondGeneration
            ? "/rpc/Switch.Set?id=0&on=" + (on ? "true" : "false")
            : "/relay/0?turn=" + (on ? "on" : "off");

    internal static string Percent(int value) =>
        Math.Clamp(value, 0, 100).ToString(CultureInfo.InvariantCulture);
}
