using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// TP-Link's Kasa line, which answers anyone on the network.
/// </summary>
/// <remarks>
/// The wire format wraps JSON in an autokey XOR seeded with 171. It is
/// obfuscation, not encryption: there is no pairing, no token and no
/// authentication of any kind, so a strip reports its outlet names and switches
/// them for whoever asks. Discovery is UDP 9999; commands go over TCP 9999
/// behind a four-byte big-endian length, which the strips acknowledge reliably
/// where a datagram can be dropped.
/// </remarks>
internal static class KasaProtocol
{
    private const int Port = 9999;
    private const string SysInfo = "{\"system\":{\"get_sysinfo\":{}}}";

    internal static byte[] Obfuscate(string text)
    {
        byte[] source = Encoding.UTF8.GetBytes(text);
        byte[] result = new byte[source.Length];
        byte key = 171;
        for (int index = 0; index < source.Length; index++)
        {
            key = (byte)(key ^ source[index]);
            result[index] = key;
        }
        return result;
    }

    internal static string Clarify(ReadOnlySpan<byte> data)
    {
        byte[] result = new byte[data.Length];
        byte key = 171;
        for (int index = 0; index < data.Length; index++)
        {
            result[index] = (byte)(key ^ data[index]);
            key = data[index];
        }
        return Encoding.UTF8.GetString(result);
    }

    internal static async Task<List<SmartHomeDevice>> DiscoverAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        var found = new List<SmartHomeDevice>();
        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                Port,
                Obfuscate(SysInfo),
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            if (!seen.Add(from.ToString()))
            {
                continue;
            }
            found.AddRange(Parse(from.ToString(), Clarify(data)));
        }
        return found;
    }

    /// <summary>
    /// Turn one sysinfo reply into one device per outlet.
    /// </summary>
    /// <remarks>
    /// A strip is not one device to its owner. A KP303 reports three children,
    /// each separately named and separately switched, and a deck key wants the
    /// outlet called "落地燈", not outlet two of a power strip.
    /// </remarks>
    internal static List<SmartHomeDevice> Parse(string address, string json)
    {
        var found = new List<SmartHomeDevice>();
        JsonElement info;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("system", out JsonElement system)
                || !system.TryGetProperty("get_sysinfo", out JsonElement sysinfo))
            {
                return found;
            }
            info = sysinfo.Clone();
        }
        catch (JsonException)
        {
            return found;
        }

        string mac = Text(info, "mac", "mic_mac").Replace(":", "-").ToUpperInvariant();
        string model = Text(info, "model");
        string parentName = Text(info, "alias");
        string parentId = mac.Length > 0 ? mac : address;

        if (info.TryGetProperty("children", out JsonElement children)
            && children.ValueKind == JsonValueKind.Array
            && children.GetArrayLength() > 0)
        {
            string deviceId = Text(info, "deviceId");
            foreach (JsonElement child in children.EnumerateArray())
            {
                string childId = FullChildId(Text(child, "id"), deviceId);
                string name = Text(child, "alias");
                found.Add(new SmartHomeDevice(
                    Id: "kasa:" + parentId + ":" + childId,
                    Brand: "Kasa",
                    Name: name.Length > 0 ? name : parentName,
                    Model: model,
                    Address: address,
                    Capabilities: [SmartHomeCapabilities.Power("插孔")],
                    Readiness: SmartHomeReadiness.Ready,
                    Note: parentName.Length > 0 ? parentName : null)
                {
                    IsOn = Number(child, "state") == 1,
                });
            }
            return found;
        }

        var capabilities = new List<SmartHomeCapability>
        {
            SmartHomeCapabilities.Power(),
        };
        bool? on = Number(info, "relay_state") is int relay ? relay == 1 : null;
        int? brightness = Number(info, "brightness");
        string? lightMode = null;
        if (info.TryGetProperty("light_state", out JsonElement light))
        {
            // A Kasa bulb keeps its power in light_state and, while off, parks
            // the last colour under dft_on_state.
            capabilities.Add(SmartHomeCapabilities.Brightness());
            on = Number(light, "on_off") == 1;
            JsonElement source = light;
            if (on == false
                && light.TryGetProperty("dft_on_state", out JsonElement resting))
            {
                source = resting;
            }
            brightness = Number(source, "brightness");
            if (Number(source, "color_temp") is int kelvin)
            {
                lightMode = kelvin > 0 ? "white" : "rgb";
                capabilities.Add(SmartHomeCapabilities.ColourTemperature(
                    9000,
                    2500) with { Value = kelvin > 0 ? kelvin.ToString(CultureInfo.InvariantCulture) : null, CanRead = true });
            }
            if (Number(source, "hue") is int hue)
            {
                int rgb = Number(source, "color_temp") is > 0 and int temperature
                    ? ScreenBridge.Protocol.VirtualDeckColor.Temperature(temperature)
                    : ScreenBridge.Protocol.VirtualDeckColor.FromHsv(hue,
                        (Number(source, "saturation") ?? 100) / 100d, (brightness ?? 100) / 100d);
                capabilities.Add(SmartHomeCapabilities.Colour() with
                { Value = ScreenBridge.Protocol.VirtualDeckColor.Channels(rgb), CanRead = true });
            }
        }
        else if (brightness.HasValue)
        {
            capabilities.Add(SmartHomeCapabilities.Brightness());
        }

        found.Add(new SmartHomeDevice(
            Id: "kasa:" + parentId,
            Brand: "Kasa",
            Name: parentName.Length > 0 ? parentName : model,
            Model: model,
            Address: address,
            Capabilities: capabilities,
            Readiness: SmartHomeReadiness.Ready)
        {
            IsOn = on,
            Brightness = brightness,
            LightMode = lightMode,
        });
        return found;
    }

    /// <summary>Switch, dim, or read one device back.</summary>
    internal static async Task<string?> SendAsync(
        string address,
        string payload,
        CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(address, out IPAddress? parsed))
        {
            return null;
        }
        byte[] body = Obfuscate(payload);
        byte[] framed = new byte[4 + body.Length];
        BinaryPrimitivesWriteBigEndian(framed, body.Length);
        body.CopyTo(framed, 4);

        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Stream,
            ProtocolType.Tcp);
        try
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            window.CancelAfter(TimeSpan.FromSeconds(5));
            await socket.ConnectAsync(new IPEndPoint(parsed, Port), window.Token)
                .ConfigureAwait(false);
            _ = await socket.SendAsync(framed, SocketFlags.None, window.Token)
                .ConfigureAwait(false);

            byte[] header = new byte[4];
            if (!await ReadExactlyAsync(socket, header, window.Token)
                .ConfigureAwait(false))
            {
                return null;
            }
            int length = (header[0] << 24) | (header[1] << 16)
                | (header[2] << 8) | header[3];
            if (length is <= 0 or > 262144)
            {
                return null;
            }
            byte[] data = new byte[length];
            return await ReadExactlyAsync(socket, data, window.Token)
                .ConfigureAwait(false)
                ? Clarify(data)
                : null;
        }
        catch (Exception error) when (error is SocketException
            or OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static void BinaryPrimitivesWriteBigEndian(byte[] target, int value)
    {
        target[0] = (byte)(value >> 24);
        target[1] = (byte)(value >> 16);
        target[2] = (byte)(value >> 8);
        target[3] = (byte)value;
    }

    private static async Task<bool> ReadExactlyAsync(
        Socket socket,
        byte[] target,
        CancellationToken cancellationToken)
    {
        int filled = 0;
        while (filled < target.Length)
        {
            int read = await socket.ReceiveAsync(
                    target.AsMemory(filled),
                    SocketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);
            if (read <= 0)
            {
                return false;
            }
            filled += read;
        }
        return true;
    }

    /// <summary>
    /// Restore an outlet's full identifier.
    /// </summary>
    /// <remarks>
    /// The two transports disagree. Asked over TCP a strip returns each child's
    /// complete 42-character id; asked over UDP — which is how discovery asks —
    /// it abbreviates the same child to "00". A command carrying the short form
    /// is accepted, answered without an error, and then quietly ignored, so this
    /// looked exactly like a working switch that never moved.
    /// </remarks>
    internal static string FullChildId(string childId, string deviceId) =>
        childId.Length <= 2 && deviceId.Length > 0
            ? deviceId + childId
            : childId;

    /// <summary>
    /// Wrap a command for one outlet of a multi-outlet strip.
    /// </summary>
    internal static string ForChild(string? childId, string inner) =>
        string.IsNullOrEmpty(childId)
            ? "{" + inner + "}"
            : "{\"context\":{\"child_ids\":[" + JsonSerializer.Serialize(childId)
                + "]}," + inner + "}";

    internal static string SetRelay(string? childId, bool on) =>
        ForChild(
            childId,
            "\"system\":{\"set_relay_state\":{\"state\":"
                + (on ? "1" : "0") + "}}");

    internal static string SetBrightness(string? childId, int percent) =>
        ForChild(
            childId,
            "\"smartlife.iot.dimmer\":{\"set_brightness\":{\"brightness\":"
                + Math.Clamp(percent, 1, 100).ToString(CultureInfo.InvariantCulture)
                + "}}");

    internal static string SetBulb(bool? on, int? brightness)
    {
        var parts = new List<string>();
        if (on.HasValue)
        {
            parts.Add("\"on_off\":" + (on.Value ? "1" : "0"));
        }
        if (brightness.HasValue)
        {
            parts.Add("\"brightness\":" + Math.Clamp(brightness.Value, 1, 100)
                .ToString(CultureInfo.InvariantCulture));
        }
        parts.Add("\"ignore_default\":0");
        return "{\"smartlife.iot.smartbulb.lightingservice\":"
            + "{\"transition_light_state\":{" + string.Join(",", parts) + "}}}";
    }

    /// <summary>
    /// Set a bulb's white point, in kelvin.
    /// </summary>
    /// <remarks>
    /// Colour temperature and hue are the same field to a Kasa bulb: setting one
    /// clears the other. Saturation has to be sent as zero alongside, or a bulb
    /// currently showing red stays red at the new temperature.
    /// </remarks>
    internal static string SetColourTemperature(int kelvin) =>
        "{\"smartlife.iot.smartbulb.lightingservice\":"
            + "{\"transition_light_state\":{\"ignore_default\":1,\"on_off\":1,"
            + "\"color_temp\":" + Math.Clamp(kelvin, 2500, 9000)
                .ToString(CultureInfo.InvariantCulture)
            + ",\"hue\":0,\"saturation\":0}}}";

    /// <summary>Set a bulb's colour, which means clearing its temperature.</summary>
    internal static string SetColour((double Hue, double Saturation, double Value) colour) =>
        "{\"smartlife.iot.smartbulb.lightingservice\":"
            + "{\"transition_light_state\":{\"ignore_default\":1,\"on_off\":1,"
            + "\"color_temp\":0,\"hue\":"
            + ((int)Math.Round(colour.Hue * 360)).ToString(CultureInfo.InvariantCulture)
            + ",\"saturation\":"
            + ((int)Math.Round(colour.Saturation * 100)).ToString(CultureInfo.InvariantCulture)
            + ",\"brightness\":"
            + Math.Clamp((int)Math.Round(colour.Value * 100), 1, 100)
                .ToString(CultureInfo.InvariantCulture)
            + "}}}";

    internal static string SysInfoRequest => SysInfo;

    private static string Text(JsonElement element, params string[] names)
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

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int parsed)
                ? parsed
                : null;
}
