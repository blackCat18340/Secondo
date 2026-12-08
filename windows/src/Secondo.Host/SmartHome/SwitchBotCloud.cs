using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Secondo.Host.SmartHome;

internal static class SwitchBotCloud
{
    private const string Root = "https://api.switch-bot.com/v1.1";

    private const string LegacyRoot = "https://api.switch-bot.com/v1.0";

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static HttpRequestMessage Sign(
        HttpMethod method,
        string path,
        string token,
        string secret,
        string? body = null)
    {
        bool signed = secret.Length > 0;
        var request = new HttpRequestMessage(
            method,
            (signed ? Root : LegacyRoot) + path);
        request.Headers.TryAddWithoutValidation("Authorization", token);

        if (signed)
        {
            string stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                .ToString(CultureInfo.InvariantCulture);
            string nonce = Guid.NewGuid().ToString();
            using var mac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            string signature = Convert.ToBase64String(
                mac.ComputeHash(Encoding.UTF8.GetBytes(token + stamp + nonce)));
            request.Headers.TryAddWithoutValidation("sign", signature);
            request.Headers.TryAddWithoutValidation("t", stamp);
            request.Headers.TryAddWithoutValidation("nonce", nonce);
        }

        if (body != null)
        {
            request.Content = new StringContent(
                body,
                Encoding.UTF8,
                "application/json");
        }
        return request;
    }

    private static async Task<JsonElement?> CallAsync(
        HttpMethod method,
        string path,
        string token,
        string secret,
        string? body,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = Sign(method, path, token, secret, body);
            using HttpResponseMessage response = await Client
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string text = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("body", out JsonElement payload))
            {
                return null;
            }
            return payload.Clone();
        }
        catch (Exception error) when (error is HttpRequestException
            or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    internal static async Task<List<SmartHomeDevice>> DiscoverAsync(
        string token,
        string secret,
        CancellationToken cancellationToken)
    {
        var found = new List<SmartHomeDevice>();
        if (token.Length == 0)
        {
            return found;
        }

        JsonElement? body = await CallAsync(
                HttpMethod.Get,
                "/devices",
                token,
                secret,
                null,
                cancellationToken)
            .ConfigureAwait(false);
        if (body is not JsonElement payload)
        {
            return found;
        }

        if (payload.TryGetProperty("deviceList", out JsonElement devices)
            && devices.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement device in devices.EnumerateArray())
            {
                string id = Text(device, "deviceId");
                string type = Text(device, "deviceType");
                if (id.Length == 0)
                {
                    continue;
                }
                found.Add(new SmartHomeDevice(
                    Id: "switchbot:" + id,
                    Brand: "SwitchBot",
                    Name: Text(device, "deviceName"),
                    Model: type,
                    Address: string.Empty,
                    Capabilities: CapabilitiesFor(type),
                    Readiness: SmartHomeReadiness.Ready,
                    Note: Text(device, "hubDeviceId").Length > 0 ? SmartHomeText.Pick("經由 Hub", "via Hub") : null));
            }
        }

        if (payload.TryGetProperty("infraredRemoteList", out JsonElement remotes)
            && remotes.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement remote in remotes.EnumerateArray())
            {
                string id = Text(remote, "deviceId");
                if (id.Length == 0)
                {
                    continue;
                }
                found.Add(new SmartHomeDevice(
                    Id: "switchbot-ir:" + id,
                    Brand: "SwitchBot",
                    Name: Text(remote, "deviceName"),
                    Model: Text(remote, "remoteType"),
                    Address: string.Empty,
                    Capabilities: InfraredCapabilitiesFor(Text(remote, "remoteType")),
                    Readiness: SmartHomeReadiness.Ready,
                    Note: SmartHomeText.Pick("紅外線", "Infrared")));
            }
        }

        await FillStateAsync(found, token, secret, cancellationToken)
            .ConfigureAwait(false);
        return found;
    }

    private static async Task FillStateAsync(
        List<SmartHomeDevice> devices,
        string token,
        string secret,
        CancellationToken cancellationToken)
    {
        for (int index = 0; index < devices.Count; index++)
        {
            SmartHomeDevice device = devices[index];

            bool reports = device.Capabilities.Any(
                capability => capability.Control == SmartHomeControl.Reading);
            if (!device.Id.StartsWith("switchbot:", StringComparison.Ordinal)
                || (!device.Switchable && !reports))
            {
                continue;
            }
            JsonElement? status = await CallAsync(
                    HttpMethod.Get,
                    "/devices/" + device.Id["switchbot:".Length..] + "/status",
                    token,
                    secret,
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (status is not JsonElement state)
            {
                continue;
            }
            devices[index] = device with
            {
                IsOn = Text(state, "power") is string power && power.Length > 0
                    ? power.Equals("on", StringComparison.OrdinalIgnoreCase)
                    : null,
                Brightness = state.TryGetProperty("brightness", out JsonElement level)
                    && level.TryGetInt32(out int percent)
                        ? percent
                        : null,

                Capabilities =
                [
                    .. device.Capabilities.Select(capability =>
                        capability.Id == SmartHomeCapabilities.PowerId && Text(state, "power") is "on" or "off"
                            ? capability with { Value = Text(state, "power") == "on" ? "true" : "false" }
                        : capability.Control == SmartHomeControl.Reading
                        && Reading(state, capability.Id) is string reading
                            ? capability with { Value = reading }
                            : capability),
                ],
            };
        }
    }

    internal static async Task<SmartHomeDevice> ReadStateAsync(SmartHomeDevice device, CancellationToken cancellationToken)
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        if (settings.SwitchBotToken.Length == 0) return device;
        var devices = new List<SmartHomeDevice> { device };
        await FillStateAsync(devices, settings.SwitchBotToken, settings.SwitchBotSecret, cancellationToken).ConfigureAwait(false);
        return devices[0];
    }

    internal static IReadOnlyList<SmartHomeCapability> CapabilitiesFor(string type) =>
        type switch
        {
            "Bot" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("press", SmartHomeText.Pick("按一下", "Press"), SmartHomeControl.Action),
            ],

            "Plug" or "Plug Mini (US)" or "Plug Mini (JP)" or "Relay Switch 1"
                or "Relay Switch 1PM" => [SmartHomeCapabilities.Power()],

            "Color Bulb" or "Strip Light" or "Strip Light 3"
                or "Ceiling Light" or "Ceiling Light Pro" or "Floor Lamp" =>
            [
                SmartHomeCapabilities.Power(),
                SmartHomeCapabilities.Brightness(),
                SmartHomeCapabilities.ColourTemperature(6500, 2700),
                SmartHomeCapabilities.Colour(),
            ],

            "Curtain" or "Curtain3" or "Roller Shade" =>
            [
                SmartHomeCapabilities.Power(SmartHomeText.Pick("開合", "Open / close")),
                new SmartHomeCapability("position", SmartHomeText.Pick("位置", "Position"), SmartHomeControl.Level)
                {
                    Minimum = 0,
                    Maximum = 100,
                    Unit = "%",
                },
            ],

            "Blind Tilt" =>
            [
                SmartHomeCapabilities.Power(SmartHomeText.Pick("開合", "Open / close")),
                new SmartHomeCapability("tilt", SmartHomeText.Pick("角度", "Tilt"), SmartHomeControl.Level)
                {
                    Minimum = 0,
                    Maximum = 100,
                    Unit = "%",
                },
            ],

            "Lock" or "Smart Lock" or "Smart Lock Pro" or "Lock Lite"
                or "Lock Ultra" =>
            [
                new SmartHomeCapability("lock", SmartHomeText.Pick("上鎖", "Lock"), SmartHomeControl.Action)
                {
                    Consequential = true,
                },
                new SmartHomeCapability("unlock", SmartHomeText.Pick("解鎖", "Unlock"), SmartHomeControl.Action)
                {
                    Consequential = true,
                },
            ],

            "Humidifier" or "Humidifier2" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("humidity", SmartHomeText.Pick("濕度", "Humidity"), SmartHomeControl.Level)
                {
                    Minimum = 0,
                    Maximum = 100,
                    Unit = "%",
                },
            ],

            "Robot Vacuum Cleaner S1" or "Robot Vacuum Cleaner S1 Plus"
                or "Robot Vacuum Cleaner S10" or "Robot Vacuum Cleaner S20"
                or "K10+" or "K10+ Pro" =>
            [
                new SmartHomeCapability("startClean", SmartHomeText.Pick("開始清掃", "Start cleaning"), SmartHomeControl.Action)
                {
                    Consequential = true,
                },
                new SmartHomeCapability("pause", SmartHomeText.Pick("暫停", "Pause"), SmartHomeControl.Action),
                new SmartHomeCapability("dock", SmartHomeText.Pick("回充電座", "Return to dock"), SmartHomeControl.Action),
            ],

            "Air Purifier" or "Air Purifier VOC" or "Air Purifier Table VOC"
                or "Air Purifier PM2.5" or "Air Purifier Table PM2.5" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("mode", SmartHomeText.Pick("模式", "Mode"), SmartHomeControl.Choice)
                {
                    Options =
                    [
                        new SmartHomeOption("1", SmartHomeText.Pick("一般", "Normal")),
                        new SmartHomeOption("2", SmartHomeText.Pick("自動", "Auto")),
                        new SmartHomeOption("3", SmartHomeText.Pick("睡眠", "Sleep")),
                        new SmartHomeOption("4", SmartHomeText.Pick("強力", "Pet")),
                    ],
                },
            ],

            "Circulator Fan" or "Battery Circulator Fan" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("fanSpeed", SmartHomeText.Pick("風速", "Fan speed"), SmartHomeControl.Level)
                {
                    Minimum = 1,
                    Maximum = 100,
                },
                new SmartHomeCapability("swing", SmartHomeText.Pick("擺動", "Swing"), SmartHomeControl.Action),
            ],

            "Evaporative Humidifier" or "Evaporative Humidifier (Auto-refill)" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("humidity", SmartHomeText.Pick("濕度", "Humidity"), SmartHomeControl.Level)
                {
                    Minimum = 0,
                    Maximum = 100,
                    Unit = "%",
                },
                .. Readings(Temperature, Humidity),
            ],

            "Garage Door Opener" =>
            [
                SmartHomeCapabilities.Power(SmartHomeText.Pick("開合", "Open / close")),
            ],

            "Meter" or "MeterPlus" or "Meter Pro" or "WoIOSensor"
                or "Hub 2" or "Hub 3" =>
                Readings(Temperature, Humidity, Battery),

            "Meter Pro CO2" =>
                Readings(Temperature, Humidity, CarbonDioxide, Battery),

            "Contact Sensor" =>
                Readings(
                    new SmartHomeCapability("openState", SmartHomeText.Pick("門窗", "Contact"), SmartHomeControl.Reading),
                    Battery),

            "Motion Sensor" =>
                Readings(
                    new SmartHomeCapability("moveDetected", SmartHomeText.Pick("偵測到移動", "Motion"), SmartHomeControl.Reading),
                    Battery),

            "Water Detector" or "Water Leak Detector" =>
                Readings(
                    new SmartHomeCapability("status", SmartHomeText.Pick("漏水", "Leak"), SmartHomeControl.Reading),
                    Battery),

            _ => [],
        };

    internal static IReadOnlyList<SmartHomeCapability> InfraredCapabilitiesFor(
        string remoteType) =>
        remoteType switch
        {
            "Air Conditioner" or "DIY Air Conditioner" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("acTemperature", SmartHomeText.Pick("溫度", "Temperature"), SmartHomeControl.Level)
                {
                    Minimum = 16,
                    Maximum = 30,
                    Unit = "°C",
                },
                new SmartHomeCapability("acMode", SmartHomeText.Pick("模式", "Mode"), SmartHomeControl.Choice)
                {
                    Options =
                    [
                        new SmartHomeOption("1", SmartHomeText.Pick("自動", "Auto")),
                        new SmartHomeOption("2", SmartHomeText.Pick("冷氣", "Cool")),
                        new SmartHomeOption("3", SmartHomeText.Pick("除濕", "Dry")),
                        new SmartHomeOption("4", SmartHomeText.Pick("送風", "Fan")),
                        new SmartHomeOption("5", SmartHomeText.Pick("暖氣", "Heat")),
                    ],
                },
                new SmartHomeCapability("acFan", SmartHomeText.Pick("風速", "Fan speed"), SmartHomeControl.Choice)
                {
                    Options =
                    [
                        new SmartHomeOption("1", SmartHomeText.Pick("自動", "Auto")),
                        new SmartHomeOption("2", SmartHomeText.Pick("弱", "Low")),
                        new SmartHomeOption("3", SmartHomeText.Pick("中", "Medium")),
                        new SmartHomeOption("4", SmartHomeText.Pick("強", "High")),
                    ],
                },
            ],

            "TV" or "DIY TV" or "IPTV" or "DIY IPTV" or "Set Top Box"
                or "DIY Set Top Box" =>
            [
                SmartHomeCapabilities.Power(),
                VolumeUp, VolumeDown,
                new SmartHomeCapability("channelUp", SmartHomeText.Pick("下一台", "Channel up"), SmartHomeControl.Action),
                new SmartHomeCapability("channelDown", SmartHomeText.Pick("上一台", "Channel down"), SmartHomeControl.Action),
            ],

            "DVD" or "DIY DVD" or "Speaker" or "DIY Speaker" =>
            [
                SmartHomeCapabilities.Power(),
                VolumeUp, VolumeDown,
                new SmartHomeCapability("play", SmartHomeText.Pick("播放", "Play"), SmartHomeControl.Action),
                new SmartHomeCapability("pause", SmartHomeText.Pick("暫停", "Pause"), SmartHomeControl.Action),
                new SmartHomeCapability("stop", SmartHomeText.Pick("停止", "Stop"), SmartHomeControl.Action),
            ],

            "Fan" or "DIY Fan" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("swing", SmartHomeText.Pick("擺頭", "Swing"), SmartHomeControl.Action),
                new SmartHomeCapability("fanLow", SmartHomeText.Pick("弱風", "Low"), SmartHomeControl.Action),
                new SmartHomeCapability("fanMiddle", SmartHomeText.Pick("中風", "Medium"), SmartHomeControl.Action),
                new SmartHomeCapability("fanHigh", SmartHomeText.Pick("強風", "High"), SmartHomeControl.Action),
            ],

            "Light" or "DIY Light" =>
            [
                SmartHomeCapabilities.Power(),
                new SmartHomeCapability("brighter", SmartHomeText.Pick("調亮", "Brighter"), SmartHomeControl.Action),
                new SmartHomeCapability("dimmer", SmartHomeText.Pick("調暗", "Dimmer"), SmartHomeControl.Action),
            ],

            _ => [SmartHomeCapabilities.Power()],
        };

    private static SmartHomeCapability VolumeUp => new(
        "volumeUp",
        SmartHomeText.Pick("音量 +", "Volume up"),
        SmartHomeControl.Action);

    private static SmartHomeCapability VolumeDown => new(
        "volumeDown",
        SmartHomeText.Pick("音量 −", "Volume down"),
        SmartHomeControl.Action);

    private static SmartHomeCapability Temperature => new(
        "temperature",
        SmartHomeText.Pick("溫度", "Temperature"),
        SmartHomeControl.Reading) { Unit = "°C" };

    private static SmartHomeCapability Humidity => new(
        "humidity",
        SmartHomeText.Pick("濕度", "Humidity"),
        SmartHomeControl.Reading) { Unit = "%" };

    private static SmartHomeCapability Battery => new(
        "battery",
        SmartHomeText.Pick("電量", "Battery"),
        SmartHomeControl.Reading) { Unit = "%" };

    private static SmartHomeCapability CarbonDioxide => new(
        "CO2",
        SmartHomeText.Pick("二氧化碳", "CO₂"),
        SmartHomeControl.Reading) { Unit = "ppm" };

    private static IReadOnlyList<SmartHomeCapability> Readings(
        params SmartHomeCapability[] readings) => readings;

    private static string? Reading(JsonElement status, string field)
    {
        if (!status.TryGetProperty(field, out JsonElement value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.ToString(),
            JsonValueKind.String => value.GetString(),
            JsonValueKind.True => SmartHomeText.Pick("是", "Yes"),
            JsonValueKind.False => SmartHomeText.Pick("否", "No"),
            _ => null,
        };
    }

    internal static async Task<bool> CommandAsync(
        string deviceId,
        string command,
        string parameter,
        string commandType,
        string token,
        string secret,
        CancellationToken cancellationToken)
    {
        string body = JsonSerializer.Serialize(new
        {
            command,
            parameter,
            commandType,
        });
        JsonElement? result = await CallAsync(
                HttpMethod.Post,
                "/devices/" + deviceId + "/commands",
                token,
                secret,
                body,
                cancellationToken)
            .ConfigureAwait(false);
        return result != null;
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
}
