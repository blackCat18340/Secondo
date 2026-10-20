using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.Host.SmartHome;

/// <summary>What a key is asking a device to do.</summary>
internal sealed record SmartHomeRequest(
    SmartHomeCapability Capability,
    bool? Target = null,
    double? Level = null,
    string? Option = null);

/// <summary>
/// Turning a capability into the sentence its brand understands.
/// </summary>
/// <remarks>
/// Kept apart from discovery because this is where a mistake is expensive: a
/// wrongly worded command is accepted, acknowledged and ignored, which looks
/// exactly like a working key. <see cref="CanExecute"/> is the counterpart — it
/// states, per brand, which capabilities have a sentence here at all, and the
/// coverage check fails the build when a brand advertises a capability this file
/// cannot express.
/// </remarks>
internal static class SmartHomeCommands
{
    /// <summary>
    /// Does this brand have an implementation for this capability?
    /// </summary>
    /// <remarks>
    /// The answer has to be derivable without a device present, because the
    /// point is to catch an unimplemented control before it ships rather than
    /// when somebody presses it.
    /// </remarks>
    internal static bool CanExecute(string deviceId, string capabilityId)
    {
        string brand = deviceId.Split(':')[0];
        return brand switch
        {
            "kasa" => capabilityId is SmartHomeCapabilities.PowerId
                or SmartHomeCapabilities.BrightnessId
                or SmartHomeCapabilities.ColourTemperatureId
                or SmartHomeCapabilities.ColourId,

            "yeelight" or "wiz" => capabilityId is SmartHomeCapabilities.PowerId
                or SmartHomeCapabilities.BrightnessId
                or SmartHomeCapabilities.ColourTemperatureId
                or SmartHomeCapabilities.ColourId,

            "lifx" => capabilityId is SmartHomeCapabilities.PowerId
                or SmartHomeCapabilities.BrightnessId
                or SmartHomeCapabilities.ColourTemperatureId
                or SmartHomeCapabilities.ColourId,

            "shelly" or "tasmota" => capabilityId == SmartHomeCapabilities.PowerId,

            "switchbot" or "switchbot-ir" => capabilityId is
                SmartHomeCapabilities.PowerId
                or SmartHomeCapabilities.BrightnessId
                or SmartHomeCapabilities.ColourTemperatureId
                or SmartHomeCapabilities.ColourId
                or "press" or "position" or "tilt" or "humidity"
                or "lock" or "unlock"
                or "startClean" or "pause" or "dock"
                or "mode" or "fanSpeed" or "swing"
                or "volumeUp" or "volumeDown" or "channelUp" or "channelDown"
                or "play" or "stop"
                or "fanLow" or "fanMiddle" or "fanHigh"
                or "brighter" or "dimmer"
                or "acTemperature" or "acMode" or "acFan",

            // Every capability a Mi device has came out of its own published
            // spec, and the spec carries the identifiers needed to write it
            // back, so the whole family is covered by construction.
            "miio" => capabilityId.StartsWith("miot:", StringComparison.Ordinal)
                || capabilityId is SmartHomeCapabilities.PowerId
                    or SmartHomeCapabilities.BrightnessId,

            _ => false,
        };
    }

    internal static async Task<SmartHomeDevice?> ApplyAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        CancellationToken cancellationToken)
    {
        string[] parts = device.Id.Split(':');
        return parts[0] switch
        {
            "kasa" => await KasaAsync(device, request, parts, cancellationToken)
                .ConfigureAwait(false),
            "yeelight" => await YeelightAsync(device, request, cancellationToken)
                .ConfigureAwait(false),
            "wiz" => await WizAsync(device, request, cancellationToken)
                .ConfigureAwait(false),
            "lifx" => await LifxAsync(device, request, cancellationToken)
                .ConfigureAwait(false),
            "shelly" or "tasmota" => await HttpAsync(
                    device,
                    request,
                    parts[0],
                    cancellationToken)
                .ConfigureAwait(false),
            "switchbot" or "switchbot-ir" => await SwitchBotAsync(
                    device,
                    request,
                    parts,
                    cancellationToken)
                .ConfigureAwait(false),
            "miio" => await MiioAsync(device, request, parts, cancellationToken)
                .ConfigureAwait(false),
            _ => null,
        };
    }

    // ------------------------------------------------------------------- Kasa

    private static async Task<SmartHomeDevice?> KasaAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        string[] parts,
        CancellationToken cancellationToken)
    {
        string? child = parts.Length > 2 ? parts[2] : null;
        bool bulb = child == null
            && (device.Has(SmartHomeCapabilities.ColourId)
                || device.Has(SmartHomeCapabilities.ColourTemperatureId)
                || device.Model.StartsWith("KL", StringComparison.OrdinalIgnoreCase));

        string? payload = request.Capability.Id switch
        {
            SmartHomeCapabilities.PowerId => bulb
                ? KasaProtocol.SetBulb(request.Target, null)
                : KasaProtocol.SetRelay(child, request.Target ?? false),

            SmartHomeCapabilities.BrightnessId when request.Level is double level =>
                bulb
                    ? KasaProtocol.SetBulb(true, (int)Math.Round(level))
                    : KasaProtocol.SetBrightness(child, (int)Math.Round(level)),

            SmartHomeCapabilities.ColourTemperatureId when request.Level is double kelvin =>
                KasaProtocol.SetColourTemperature((int)Math.Round(kelvin)),

            SmartHomeCapabilities.ColourId when request.Option is string rgb =>
                KasaProtocol.SetColour(Hsv(rgb)),

            _ => null,
        };
        if (payload == null)
        {
            return null;
        }
        if (await KasaProtocol.SendAsync(device.Address, payload, cancellationToken)
            .ConfigureAwait(false) == null)
        {
            return null;
        }

        string? refreshed = await KasaProtocol.SendAsync(
                device.Address,
                KasaProtocol.SysInfoRequest,
                cancellationToken)
            .ConfigureAwait(false);
        if (refreshed == null)
        {
            return device;
        }
        return KasaProtocol.Parse(device.Address, refreshed)
            .FirstOrDefault(candidate => candidate.Id.Equals(
                device.Id,
                StringComparison.OrdinalIgnoreCase))
            ?? device;
    }

    // --------------------------------------------------------------- Yeelight

    private static async Task<SmartHomeDevice?> YeelightAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        CancellationToken cancellationToken)
    {
        string? method = null;
        string? arguments = null;
        switch (request.Capability.Id)
        {
            case SmartHomeCapabilities.PowerId:
                method = "set_power";
                arguments = "[\"" + ((request.Target ?? false) ? "on" : "off")
                    + "\",\"smooth\",300]";
                break;
            case SmartHomeCapabilities.BrightnessId when request.Level is double level:
                method = "set_bright";
                arguments = "[" + (int)Math.Round(level) + ",\"smooth\",300]";
                break;
            case SmartHomeCapabilities.ColourTemperatureId when request.Level is double kelvin:
                method = "set_ct_abx";
                arguments = "[" + (int)Math.Round(kelvin) + ",\"smooth\",300]";
                break;
            case SmartHomeCapabilities.ColourId when request.Option is string rgb:
                // Yeelight takes one packed integer, not three components.
                method = "set_rgb";
                arguments = "[" + Packed(rgb) + ",\"smooth\",300]";
                break;
        }
        if (method == null || arguments == null)
        {
            return null;
        }

        string payload = "{\"id\":1,\"method\":\"" + method + "\",\"params\":"
            + arguments + "}\r\n";
        string? answer = await SmartHomeLan.TcpAskAsync(
                IPAddress.Parse(device.Address),
                55443,
                payload,
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);
        if (answer == null || answer.Contains("\"error\"", StringComparison.Ordinal))
        {
            return null;
        }
        return Settled(device, request);
    }

    // -------------------------------------------------------------------- WiZ

    private static async Task<SmartHomeDevice?> WizAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        CancellationToken cancellationToken)
    {
        string? inner = request.Capability.Id switch
        {
            SmartHomeCapabilities.PowerId =>
                "\"state\":" + ((request.Target ?? false) ? "true" : "false"),

            SmartHomeCapabilities.BrightnessId when request.Level is double level =>
                "\"state\":true,\"dimming\":" + Math.Clamp((int)Math.Round(level), 10, 100),

            SmartHomeCapabilities.ColourTemperatureId when request.Level is double kelvin =>
                "\"state\":true,\"temp\":" + (int)Math.Round(kelvin),

            SmartHomeCapabilities.ColourId when request.Option is string rgb =>
                "\"state\":true," + Components(rgb),

            _ => null,
        };
        if (inner == null)
        {
            return null;
        }

        return await SendUdpAsync(
                device,
                "{\"method\":\"setPilot\",\"params\":{" + inner + "}}",
                38899,
                request,
                cancellationToken)
            .ConfigureAwait(false);
    }

    // ------------------------------------------------------------------- LIFX

    private static async Task<SmartHomeDevice?> LifxAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        CancellationToken cancellationToken)
    {
        byte[]? frame = null;
        switch (request.Capability.Id)
        {
            case SmartHomeCapabilities.PowerId:
            {
                byte[] payload = new byte[6];
                ushort power = (ushort)((request.Target ?? false) ? 65535 : 0);
                payload[0] = (byte)(power & 0xFF);
                payload[1] = (byte)(power >> 8);
                frame = BulbProtocols.LifxFrame(21, payload);
                break;
            }

            case SmartHomeCapabilities.BrightnessId when request.Level is double level:
                frame = BulbProtocols.LifxSetColour(
                    hue: null,
                    saturation: null,
                    brightness: level / 100.0,
                    kelvin: null);
                break;

            case SmartHomeCapabilities.ColourTemperatureId when request.Level is double kelvin:
                // White at a temperature means no saturation; leaving it would
                // keep whatever colour the bulb was last set to.
                frame = BulbProtocols.LifxSetColour(
                    hue: 0,
                    saturation: 0,
                    brightness: null,
                    kelvin: (int)Math.Round(kelvin));
                break;

            case SmartHomeCapabilities.ColourId when request.Option is string rgb:
            {
                (double hue, double saturation, double value) = Hsv(rgb);
                frame = BulbProtocols.LifxSetColour(
                    hue,
                    saturation,
                    value,
                    kelvin: 3500);
                break;
            }
        }
        if (frame == null)
        {
            return null;
        }

        try
        {
            using var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram,
                System.Net.Sockets.ProtocolType.Udp);
            _ = await socket.SendToAsync(
                    frame,
                    new IPEndPoint(IPAddress.Parse(device.Address), 56700),
                    cancellationToken)
                .ConfigureAwait(false);
            return Settled(device, request);
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException
            or FormatException or OperationCanceledException)
        {
            return null;
        }
    }

    // --------------------------------------------------------- Shelly/Tasmota

    private static async Task<SmartHomeDevice?> HttpAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        string brand,
        CancellationToken cancellationToken)
    {
        if (request.Capability.Id != SmartHomeCapabilities.PowerId)
        {
            return null;
        }
        bool on = request.Target ?? false;

        if (brand == "tasmota")
        {
            return await HttpGetAsync(
                    device.Address,
                    HttpDeviceProtocols.TasmotaCommand(on),
                    cancellationToken)
                .ConfigureAwait(false)
                ? Settled(device, request)
                : null;
        }

        // Gen2 answers the RPC form and gen1 the relay form; trying the newer
        // first costs one request on old hardware.
        if (await HttpGetAsync(
                device.Address,
                HttpDeviceProtocols.ShellyCommand(true, on),
                cancellationToken)
            .ConfigureAwait(false))
        {
            return Settled(device, request);
        }
        return await HttpGetAsync(
                device.Address,
                HttpDeviceProtocols.ShellyCommand(false, on),
                cancellationToken)
            .ConfigureAwait(false)
            ? Settled(device, request)
            : null;
    }

    // -------------------------------------------------------------- SwitchBot

    /// <summary>
    /// The command and parameter the hub is sent for one capability.
    /// </summary>
    /// <remarks>
    /// Separated so it can be read back and checked: an unrecognised command
    /// is accepted by the hub, reported as sent and quietly does nothing, so
    /// the only way to catch a wrong word is to look at the word.
    /// </remarks>
    internal static (string Command, string Parameter)? SwitchBotSentence(
        bool infrared,
        string deviceId,
        SmartHomeRequest request)
    {
        return request.Capability.Id switch
        {
            SmartHomeCapabilities.PowerId =>
                ((request.Target ?? false) ? "turnOn" : "turnOff", "default"),
            "press" => ("press", "default"),
            "lock" => ("lock", "default"),
            "unlock" => ("unlock", "default"),
            "pause" => (infrared ? "Pause" : "pause", "default"),
            "dock" => ("dock", "default"),
            "startClean" => ("startClean", "default"),

            SmartHomeCapabilities.BrightnessId when request.Level is double level =>
                ("setBrightness", ((int)Math.Round(level))
                    .ToString(CultureInfo.InvariantCulture)),

            SmartHomeCapabilities.ColourTemperatureId when request.Level is double kelvin =>
                ("setColorTemperature", ((int)Math.Round(kelvin))
                    .ToString(CultureInfo.InvariantCulture)),

            // SwitchBot wants hue, saturation and brightness joined by colons.
            SmartHomeCapabilities.ColourId when request.Option is string rgb =>
                ("setColor", SwitchBotColour(rgb)),

            "position" when request.Level is double position =>
                ("setPosition", "0,ff," + (int)Math.Round(position)),

            "tilt" when request.Level is double tilt =>
                ("setPosition", "0,ff," + (int)Math.Round(tilt)),

            "humidity" when request.Level is double humidity =>
                ("setMode", ((int)Math.Round(humidity))
                    .ToString(CultureInfo.InvariantCulture)),

            "fanSpeed" when request.Level is double speed =>
                ("setWindSpeed", ((int)Math.Round(speed))
                    .ToString(CultureInfo.InvariantCulture)),

            "mode" when request.Option is string mode => ("setMode", mode),

            "swing" => ("swing", "default"),

            // What the hub blinks at an appliance. The names are the API's own.
            "volumeUp" => ("volumeAdd", "default"),
            "volumeDown" => ("volumeSub", "default"),
            "channelUp" => ("channelAdd", "default"),
            "channelDown" => ("channelSub", "default"),
            "play" => ("Play", "default"),
            "stop" => ("Stop", "default"),
            "fanLow" => ("lowSpeed", "default"),
            "fanMiddle" => ("middleSpeed", "default"),
            "fanHigh" => ("highSpeed", "default"),
            "brighter" => ("brightnessUp", "default"),
            "dimmer" => ("brightnessDown", "default"),

            // An infrared air conditioner has one command, and it carries
            // temperature, mode and fan speed together: changing any of the
            // three means sending all three. The remote reports nothing back,
            // so the other two are whatever this deck set them to last.
            "acTemperature" or "acMode" or "acFan" =>
                ("setAll", AirConditioner(deviceId, request)),

            _ => null,
        };
    }

    private static async Task<SmartHomeDevice?> SwitchBotAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        string[] parts,
        CancellationToken cancellationToken)
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        string deviceId = parts.Length > 1 ? parts[1] : string.Empty;
        if (deviceId.Length == 0 || settings.SwitchBotToken.Length == 0)
        {
            return null;
        }

        // What the hub blinks at an appliance and what it sends to one of
        // its own devices are different vocabularies that happen to share
        // some words. The remote's media commands are capitalised — Play,
        // Pause, Stop — while a robot vacuum's are not, and a command the
        // hub does not recognise is accepted, reported as sent, and does
        // nothing: a key that looks like it works.
        bool infrared = parts[0] == "switchbot-ir";

        (string command, string parameter)? sentence =
            SwitchBotSentence(infrared, deviceId, request);
        if (sentence is not (string command, string parameter))
        {
            return null;
        }

        bool sent = await SwitchBotCloud.CommandAsync(
                deviceId,
                command,
                parameter,
                "command",
                settings.SwitchBotToken,
                settings.SwitchBotSecret,
                cancellationToken)
            .ConfigureAwait(false);
        return sent ? Settled(device, request) : null;
    }

    // ------------------------------------------------------------------- miIO

    private static async Task<SmartHomeDevice?> MiioAsync(
        SmartHomeDevice device,
        SmartHomeRequest request,
        string[] parts,
        CancellationToken cancellationToken)
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        string key = parts.Length > 1 ? parts[1] : string.Empty;
        settings.MiioTokens.TryGetValue(key, out string? token);
        // Knowing where to send it is what makes a command local, not whether
        // the device happened to answer the last scan. A bulb behind a smart
        // socket is offline every time the socket is off, and the record
        // saying so outlived the socket being switched back on: the key then
        // sent nothing at all, for as long as that record stood. The
        // handshake is the liveness test, and it costs one round trip.
        bool local = token != null
            && (device.XiaomiLocalAvailable || device.Address.Length > 0);

        if (local && YeelightMiio.Supports(device) && YeelightMiio.Command(request) is { } native)
        {
            string? nativeAnswer = await MiioLocal.CallAsync(device.Address, token!, native.Method,
                native.Parameters, cancellationToken).ConfigureAwait(false);
            if (MiioLocal.Accepted(nativeAnswer)) return Settled(device, request);
        }

        if (!request.Capability.Id.StartsWith("miot:", StringComparison.Ordinal))
        {
            (string Method, string Parameters)? legacy = request.Capability.Id switch
            {
                SmartHomeCapabilities.PowerId when request.Target is bool on =>
                    MiioLocal.PowerCommand(device.Model, on),
                SmartHomeCapabilities.BrightnessId when request.Level is double level =>
                    MiioLocal.BrightnessCommand(device.Model, (int)Math.Round(level)),
                _ => null,
            };
            if (legacy == null)
            {
                return null;
            }
            string? legacyAnswer = local ? await MiioLocal.CallAsync(
                    device.Address,
                    token!,
                    legacy.Value.Method,
                    legacy.Value.Parameters,
                    cancellationToken)
                .ConfigureAwait(false) : null;
            if (!MiioLocal.Accepted(legacyAnswer))
                legacyAnswer = await XiaomiCloud.InvokeAsync(device, legacy.Value.Method,
                    legacy.Value.Parameters, cancellationToken).ConfigureAwait(false);
            return MiioLocal.Accepted(legacyAnswer) ? Settled(device, request) : null;
        }

        // "miot:<siid>.<piid>" is a property; a trailing ".a" makes it an action.
        string body = request.Capability.Id["miot:".Length..];
        bool isAction = body.EndsWith(".a", StringComparison.Ordinal);
        if (isAction)
        {
            body = body[..^2];
        }
        string[] numbers = body.Split('.');
        if (numbers.Length < 2
            || !int.TryParse(numbers[0], out int siid)
            || !int.TryParse(numbers[1], out int iid))
        {
            return null;
        }

        string method;
        string arguments;
        string did = device.XiaomiDeviceId ?? key;
        if (isAction)
        {
            method = "action";
            arguments = "{\"did\":\"" + did + "\",\"siid\":" + siid
                + ",\"aiid\":" + iid + ",\"in\":[]}";
        }
        else
        {
            string value = request.Capability.Control switch
            {
                SmartHomeControl.Toggle => (request.Target ?? false) ? "true" : "false",
                SmartHomeControl.Choice => request.Option ?? "0",
                SmartHomeControl.Level when request.Level is double level =>
                    request.Capability.Format(level),
                _ => string.Empty,
            };
            if (value.Length == 0)
            {
                return null;
            }
            method = "set_properties";
            arguments = "[{\"did\":\"" + did + "\",\"siid\":" + siid
                + ",\"piid\":" + iid + ",\"value\":" + value + "}]";
        }

        // Cloud-linked actions use one route: repeating an unacknowledged action can execute it twice.
        if (isAction && device.XiaomiDeviceId != null)
        {
            string? cloudAnswer = await XiaomiCloud.InvokeAsync(device, method, arguments,
                cancellationToken).ConfigureAwait(false);
            return MiioLocal.Accepted(cloudAnswer) ? Settled(device, request) : null;
        }
        string? answer = local ? await MiioLocal.CallAsync(
                device.Address,
                token!,
                method,
                arguments,
                cancellationToken)
            .ConfigureAwait(false) : null;
        if (!isAction && !MiioLocal.Accepted(answer))
            answer = await XiaomiCloud.InvokeAsync(device, method, arguments,
                cancellationToken).ConfigureAwait(false);
        return MiioLocal.Accepted(answer) ? Settled(device, request) : null;
    }

    internal static async Task<SmartHomeDevice> RefreshMiioAsync(
        SmartHomeDevice device,
        CancellationToken cancellationToken)
    {
        string key = device.Id.Split(':').ElementAtOrDefault(1) ?? string.Empty;
        SmartHomeStore.Settings.MiioTokens.TryGetValue(key, out string? token);
        bool local = token != null && IPAddress.TryParse(device.Address, out _);

        if (device.Capabilities.Any(capability => capability.Id.StartsWith(
                "miot:", StringComparison.Ordinal)))
        {
            IReadOnlyDictionary<string, string> values = local && YeelightMiio.Supports(device)
                ? await YeelightMiio.ReadAsync(device, token!, cancellationToken).ConfigureAwait(false)
                : local ? await MiioLocal.ReadPropertiesAsync(
                    device.Address,
                    token!,
                    device.XiaomiDeviceId ?? key,
                    device.Capabilities,
                    cancellationToken)
                .ConfigureAwait(false) : new Dictionary<string, string>();
            bool answeredLocally = values.Count > 0;
            if (values.Count == 0 && device.XiaomiDeviceId != null)
            {
                string arguments = MiioLocal.PropertyArguments(device.XiaomiDeviceId,
                    device.Capabilities.Where(capability => capability.CanRead));
                if (arguments != "[]")
                {
                    string? answer = await XiaomiCloud.InvokeAsync(device, "get_properties", arguments,
                        cancellationToken).ConfigureAwait(false);
                    values = MiioLocal.ParseProperties(answer);
                }
            }
            SmartHomeDevice refreshed = ApplyValues(device, values);
            return values.Count == 0 ? refreshed with { Offline = true }
                : refreshed with
                {
                    XiaomiLocalAvailable = answeredLocally,
                    Note = null,
                    Offline = false,
                };
        }

        if (!local) return device;

        (bool? on, int? brightness) = await MiioLocal.ReadAsync(
                device.Address,
                token!,
                cancellationToken)
            .ConfigureAwait(false);
        var legacyValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (on is bool power)
        {
            legacyValues[SmartHomeCapabilities.PowerId] = power ? "true" : "false";
        }
        if (brightness is int level)
        {
            legacyValues[SmartHomeCapabilities.BrightnessId] =
                level.ToString(CultureInfo.InvariantCulture);
        }
        return ApplyValues(device, legacyValues);
    }

    internal static SmartHomeDevice ApplyValues(
        SmartHomeDevice device,
        IReadOnlyDictionary<string, string> values)
    {
        bool? power = device.IsOn;
        int? brightness = device.Brightness;
        IReadOnlyList<SmartHomeCapability> capabilities = [.. device.Capabilities.Select(capability =>
        {
            if (!values.TryGetValue(capability.Id, out string? value))
            {
                return capability;
            }
            if ((capability.Id == SmartHomeCapabilities.PowerId
                    || capability.Control == SmartHomeControl.Toggle)
                && bool.TryParse(value, out bool active))
            {
                power = active;
            }
            if (capability.Id == SmartHomeCapabilities.BrightnessId
                && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
            {
                brightness = level;
            }
            return capability with { Value = value };
        })];
        return device with
        {
            Capabilities = capabilities,
            IsOn = power,
            Brightness = brightness,
            LightMode = device.Model.StartsWith("yeelink.light.", StringComparison.OrdinalIgnoreCase)
                && capabilities.FirstOrDefault(c => c.PropertyType.Contains(":property:mode:", StringComparison.Ordinal)) is { } mode
                && values.ContainsKey(mode.Id) ? mode.Value switch { "1" or "3" => "rgb", "2" => "white", _ => device.LightMode } : device.LightMode,
        };
    }

    // ------------------------------------------------------------------ shared

    /// <summary>
    /// What the device is believed to be once the command was accepted.
    /// </summary>
    /// <remarks>
    /// Used where the brand acknowledges without reporting back. Kasa is read
    /// again instead, because it will, and a read beats an assumption.
    /// </remarks>
    private static SmartHomeDevice Settled(
        SmartHomeDevice device,
        SmartHomeRequest request)
    {
        string? value = request.Capability.Control switch
        {
            SmartHomeControl.Toggle when request.Target is bool target =>
                target ? "true" : "false",
            SmartHomeControl.Level when request.Level is double level =>
                request.Capability.Format(level),
            SmartHomeControl.Choice => request.Option,
            _ => null,
        };
        SmartHomeDevice settled = value == null
            ? device
            : ApplyValues(device, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [request.Capability.Id] = value,
            });
        if (request.Capability.Id == SmartHomeCapabilities.PowerId)
        {
            settled = settled with { IsOn = request.Target };
        }
        else if (request.Capability.Id == SmartHomeCapabilities.BrightnessId
            && request.Level is double level)
        {
            settled = settled with { IsOn = true, Brightness = (int)Math.Round(level) };
        }
        return settled;
    }

    private static async Task<SmartHomeDevice?> SendUdpAsync(
        SmartHomeDevice device,
        string payload,
        int port,
        SmartHomeRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            using var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram,
                System.Net.Sockets.ProtocolType.Udp);
            _ = await socket.SendToAsync(
                    System.Text.Encoding.ASCII.GetBytes(payload),
                    new IPEndPoint(IPAddress.Parse(device.Address), port),
                    cancellationToken)
                .ConfigureAwait(false);
            return Settled(device, request);
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException
            or FormatException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<bool> HttpGetAsync(
        string address,
        string path,
        CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(address, out IPAddress? parsed))
        {
            return false;
        }
        string? answer = await SmartHomeLan.TcpAskAsync(
                parsed,
                80,
                "GET " + path + " HTTP/1.1\r\nHost: " + address
                    + "\r\nConnection: close\r\n\r\n",
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);
        return answer != null
            && !answer.Contains(" 404 ", StringComparison.Ordinal)
            && !answer.Contains(" 401 ", StringComparison.Ordinal);
    }

    // ------------------------------------------------------------- colours

    internal static (int Red, int Green, int Blue) Rgb(string option)
    {
        string[] parts = option.Split(',');
        return parts.Length >= 3
            && int.TryParse(parts[0], out int red)
            && int.TryParse(parts[1], out int green)
            && int.TryParse(parts[2], out int blue)
                ? (Math.Clamp(red, 0, 255),
                    Math.Clamp(green, 0, 255),
                    Math.Clamp(blue, 0, 255))
                : (255, 255, 255);
    }

    internal static int Packed(string option)
    {
        (int red, int green, int blue) = Rgb(option);
        return (red << 16) | (green << 8) | blue;
    }

    private static string Components(string option)
    {
        (int red, int green, int blue) = Rgb(option);
        return "\"r\":" + red + ",\"g\":" + green + ",\"b\":" + blue;
    }

    /// <summary>
    /// Temperature, mode and fan speed, as one infrared command.
    /// </summary>
    /// <remarks>
    /// The remote is write-only: there is no reading back what the air
    /// conditioner is currently set to, and the hub refuses a partial command.
    /// So the last of each sent from here is remembered, and whichever one is
    /// being changed now replaces its own. The defaults are 25°, cooling, and
    /// let the unit pick its fan — what a remote reads when it is picked up.
    /// </remarks>
    private static string AirConditioner(string deviceId, SmartHomeRequest request)
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        string[] remembered =
            (settings.InfraredAirConditioners.TryGetValue(deviceId, out string? last)
                ? last
                : "25,2,1").Split(',');
        string temperature = remembered.Length > 0 ? remembered[0] : "25";
        string mode = remembered.Length > 1 ? remembered[1] : "2";
        string fan = remembered.Length > 2 ? remembered[2] : "1";

        switch (request.Capability.Id)
        {
            case "acTemperature" when request.Level is double degrees:
                temperature = ((int)Math.Round(degrees))
                    .ToString(CultureInfo.InvariantCulture);
                break;
            case "acMode" when request.Option is string chosenMode:
                mode = chosenMode;
                break;
            case "acFan" when request.Option is string chosenFan:
                fan = chosenFan;
                break;
        }

        settings.InfraredAirConditioners[deviceId] =
            temperature + "," + mode + "," + fan;
        SmartHomeStore.Save(settings);

        // The fourth field is the power state, and every one of these is a
        // thing you do to a running air conditioner.
        return temperature + "," + mode + "," + fan + ",on";
    }

    private static string SwitchBotColour(string option)
    {
        (double hue, double saturation, double value) = Hsv(option);
        return ((int)Math.Round(hue * 360)).ToString(CultureInfo.InvariantCulture)
            + ":" + ((int)Math.Round(saturation * 100)).ToString(CultureInfo.InvariantCulture)
            + ":" + ((int)Math.Round(value * 100)).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Red-green-blue to hue, saturation and value, each 0 to 1.
    /// </summary>
    /// <remarks>
    /// Bulbs overwhelmingly speak hue and saturation rather than components,
    /// because that is how a lamp thinks: a colour and how strongly to show it.
    /// </remarks>
    internal static (double Hue, double Saturation, double Value) Hsv(string option)
    {
        (int red8, int green8, int blue8) = Rgb(option);
        double red = red8 / 255.0;
        double green = green8 / 255.0;
        double blue = blue8 / 255.0;

        double max = Math.Max(red, Math.Max(green, blue));
        double min = Math.Min(red, Math.Min(green, blue));
        double span = max - min;

        double hue;
        if (span < 1e-9)
        {
            hue = 0;
        }
        else if (max == red)
        {
            hue = ((green - blue) / span % 6 + 6) % 6;
        }
        else if (max == green)
        {
            hue = ((blue - red) / span) + 2;
        }
        else
        {
            hue = ((red - green) / span) + 4;
        }

        return (hue / 6.0, max < 1e-9 ? 0 : span / max, max);
    }
}
