using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// The bulb brands that answer without a key, and say what they are called and
/// whether they are lit.
/// </summary>
internal static class BulbProtocols
{
    // ---------------------------------------------------------------- Yeelight

    /// <summary>
    /// Yeelight speaks its own dialect of SSDP on 1982 and packs the whole
    /// state into the reply headers.
    /// </summary>
    /// <remarks>
    /// LAN control has to be switched on once in the app; before that the bulb
    /// stays silent here, which is why a bulb known to be lit can be missing.
    /// </remarks>
    internal static async Task<List<SmartHomeDevice>> YeelightAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        const string search =
            "M-SEARCH * HTTP/1.1\r\n"
            + "HOST: 239.255.255.250:1982\r\n"
            + "MAN: \"ssdp:discover\"\r\n"
            + "ST: wifi_bulb\r\n\r\n";

        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                1982,
                Encoding.ASCII.GetBytes(search),
                TimeSpan.FromSeconds(3),
                cancellationToken,
                [IPAddress.Parse("239.255.255.250")])
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            Dictionary<string, string> headers = Headers(
                Encoding.UTF8.GetString(data));
            if (!headers.TryGetValue("id", out string? id))
            {
                continue;
            }
            if (!seen.Add(id))
            {
                continue;
            }
            headers.TryGetValue("name", out string? name);
            headers.TryGetValue("model", out string? model);
            headers.TryGetValue("support", out string? support);

            // The bulb lists the methods it accepts, so the controls follow
            // what it says rather than what its model name suggests.
            var capabilities = new List<SmartHomeCapability>
            {
                SmartHomeCapabilities.Power(),
            };
            if (support == null || support.Contains("set_bright", StringComparison.Ordinal))
            {
                capabilities.Add(SmartHomeCapabilities.Brightness());
            }
            if (support != null && support.Contains("set_ct_abx", StringComparison.Ordinal))
            {
                capabilities.Add(SmartHomeCapabilities.ColourTemperature(6500, 1700));
            }
            if (support != null && support.Contains("set_rgb", StringComparison.Ordinal))
            {
                capabilities.Add(SmartHomeCapabilities.Colour());
            }

            found.Add(new SmartHomeDevice(
                Id: "yeelight:" + id,
                Brand: "Yeelight",
                Name: string.IsNullOrWhiteSpace(name)
                    ? (model ?? "Yeelight") + " " + Tail(id)
                    : name,
                Model: model ?? string.Empty,
                Address: from.ToString(),
                Capabilities: capabilities,
                Readiness: SmartHomeReadiness.Ready)
            {
                IsOn = headers.TryGetValue("power", out string? power)
                    ? power.Equals("on", StringComparison.OrdinalIgnoreCase)
                    : null,
                LightMode = headers.GetValueOrDefault("color_mode") switch { "1" or "3" => "rgb", "2" => "white", _ => null },
                Brightness = headers.TryGetValue("bright", out string? bright)
                    && int.TryParse(bright, out int level)
                        ? level
                        : null,
            });
        }
        return found;
    }

    private static Dictionary<string, string> Headers(string text)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in text.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return headers;
    }

    private static string Tail(string value) =>
        value.Length > 4 ? value[^4..] : value;

    // -------------------------------------------------------------------- WiZ

    /// <summary>
    /// WiZ answers a plain JSON datagram on 38899 with its full pilot state.
    /// </summary>
    /// <remarks>
    /// There is no name in the local protocol — the room label lives only in
    /// the app's cloud — so the module name and the tail of the MAC stand in.
    /// </remarks>
    internal static async Task<List<SmartHomeDevice>> WizAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                38899,
                Encoding.ASCII.GetBytes("{\"method\":\"getPilot\",\"params\":{}}"),
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            JsonElement result;
            try
            {
                using JsonDocument document = JsonDocument.Parse(data);
                if (!document.RootElement.TryGetProperty(
                        "result",
                        out JsonElement value))
                {
                    continue;
                }
                result = value.Clone();
            }
            catch (JsonException)
            {
                continue;
            }

            string mac = result.TryGetProperty("mac", out JsonElement macValue)
                ? macValue.GetString() ?? string.Empty
                : string.Empty;
            if (mac.Length == 0 || !seen.Add(mac))
            {
                continue;
            }

            var capabilities = new List<SmartHomeCapability>
            {
                SmartHomeCapabilities.Power(),
                SmartHomeCapabilities.Brightness(),
            };
            if (result.TryGetProperty("temp", out _))
            {
                capabilities.Add(SmartHomeCapabilities.ColourTemperature(6500, 2200));
            }
            if (result.TryGetProperty("r", out _))
            {
                capabilities.Add(SmartHomeCapabilities.Colour());
            }

            found.Add(new SmartHomeDevice(
                Id: "wiz:" + mac,
                Brand: "WiZ",
                Name: "WiZ " + Tail(mac),
                Model: result.TryGetProperty("moduleName", out JsonElement module)
                    ? module.GetString() ?? string.Empty
                    : string.Empty,
                Address: from.ToString(),
                Capabilities: capabilities,
                Readiness: SmartHomeReadiness.Ready)
            {
                IsOn = result.TryGetProperty("state", out JsonElement state)
                    && state.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? state.GetBoolean()
                        : null,
                LightMode = result.TryGetProperty("temp", out JsonElement temp) && temp.TryGetInt32(out int temperature)
                    ? temperature > 0 ? "white" : "rgb" : null,
                Brightness = result.TryGetProperty("dimming", out JsonElement dim)
                    && dim.TryGetInt32(out int level)
                        ? level
                        : null,
            });
        }
        return found;
    }

    internal static string WizCommand(bool? on, int? brightness)
    {
        var parts = new List<string>();
        if (on.HasValue)
        {
            parts.Add("\"state\":" + (on.Value ? "true" : "false"));
        }
        if (brightness.HasValue)
        {
            // The firmware rejects anything under 10 and simply stays put.
            parts.Add("\"dimming\":" + Math.Clamp(brightness.Value, 10, 100)
                .ToString(CultureInfo.InvariantCulture));
        }
        return "{\"method\":\"setPilot\",\"params\":{" + string.Join(",", parts) + "}}";
    }

    // ------------------------------------------------------------------- LIFX

    private const int LifxPort = 56700;
    private const ushort LifxGetColor = 101;
    private const ushort LifxLightState = 107;

    /// <summary>
    /// LIFX is binary, unauthenticated, and answers GetColor with the label and
    /// the power in the same packet.
    /// </summary>
    internal static async Task<List<SmartHomeDevice>> LifxAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                LifxPort,
                LifxFrame(LifxGetColor),
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            if (data.Length < 36 + 52
                || BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(32, 2))
                    != LifxLightState)
            {
                continue;
            }
            string serial = Convert.ToHexString(data.AsSpan(8, 6));
            if (!seen.Add(serial))
            {
                continue;
            }
            ReadOnlySpan<byte> payload = data.AsSpan(36);
            ushort brightness = BinaryPrimitives.ReadUInt16LittleEndian(
                payload.Slice(4, 2));
            ushort power = BinaryPrimitives.ReadUInt16LittleEndian(
                payload.Slice(10, 2));
            string label = Encoding.UTF8
                .GetString(payload.Slice(12, 32))
                .TrimEnd('\0');

            found.Add(new SmartHomeDevice(
                Id: "lifx:" + serial,
                Brand: "LIFX",
                Name: label.Length > 0 ? label : "LIFX " + Tail(serial),
                Model: string.Empty,
                Address: from.ToString(),
                Capabilities: [
                    SmartHomeCapabilities.Power(),
                    SmartHomeCapabilities.Brightness(),
                    SmartHomeCapabilities.ColourTemperature(9000, 1500),
                    SmartHomeCapabilities.Colour(),
                ],
                Readiness: SmartHomeReadiness.Ready)
            {
                IsOn = power > 0,
                Brightness = (int)Math.Round(brightness / 65535.0 * 100),
            });
        }
        return found;
    }

    /// <summary>
    /// A SetColor packet, leaving untouched whatever was not asked for.
    /// </summary>
    /// <remarks>
    /// LIFX has no way to set one component: SetColor carries hue, saturation,
    /// brightness and kelvin together, so anything not being changed has to be
    /// sent back at its current value. The caller passes null for those and the
    /// last values read in the scan are reused, which is why a brightness change
    /// does not silently wash the colour out.
    /// </remarks>
    internal static byte[] LifxSetColour(
        double? hue,
        double? saturation,
        double? brightness,
        int? kelvin)
    {
        byte[] payload = new byte[13];

        // Byte 0 is reserved; the fields start at 1.
        Write(payload, 1, hue ?? _lastHue);
        Write(payload, 3, saturation ?? _lastSaturation);
        Write(payload, 5, brightness ?? _lastBrightness);
        BinaryPrimitives.WriteUInt16LittleEndian(
            payload.AsSpan(7, 2),
            (ushort)Math.Clamp(kelvin ?? _lastKelvin, 1500, 9000));

        // Transition in a quarter second, as milliseconds.
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(9, 4), 250);

        _lastHue = hue ?? _lastHue;
        _lastSaturation = saturation ?? _lastSaturation;
        _lastBrightness = brightness ?? _lastBrightness;
        _lastKelvin = kelvin ?? _lastKelvin;
        return LifxFrame(102, payload);
    }

    private static double _lastHue;
    private static double _lastSaturation;
    private static double _lastBrightness = 1.0;
    private static int _lastKelvin = 3500;

    private static void Write(byte[] target, int at, double unit) =>
        BinaryPrimitives.WriteUInt16LittleEndian(
            target.AsSpan(at, 2),
            (ushort)Math.Round(Math.Clamp(unit, 0, 1) * 65535));

    /// <summary>Build a 36-byte LIFX header addressed to every bulb.</summary>
    internal static byte[] LifxFrame(ushort type, byte[]? payload = null)
    {
        payload ??= [];
        byte[] frame = new byte[36 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(0, 2), (ushort)frame.Length);

        // 1024 is the protocol number; the addressable and tagged bits mark this
        // as a broadcast to every device rather than to one serial.
        BinaryPrimitives.WriteUInt16LittleEndian(
            frame.AsSpan(2, 2),
            1024 | (1 << 12) | (1 << 13));
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), 0x5342_4E44);

        // Byte 22 carries res_required in its low bit; byte 23 is the sequence.
        frame[22] = 1;
        frame[23] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(32, 2), type);
        payload.CopyTo(frame, 36);
        return frame;
    }
}
