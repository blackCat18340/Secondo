using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Secondo.Host.SmartHome;

internal static class KeyedProtocols
{
    private const int MiioPort = 54321;

    internal static async Task<string?> MiioLocateAsync(
        SmartHomeLan lan,
        string deviceId,
        CancellationToken cancellationToken)
    {
        byte[] hello = [0x21, 0x31, 0x00, 0x20, .. Enumerable.Repeat((byte)0xFF, 28)];
        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(lan, MiioPort, hello, TimeSpan.FromSeconds(2), cancellationToken)
            .ConfigureAwait(false);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            if (data.Length >= 32 && data[0] == 0x21 && data[1] == 0x31
                && Convert.ToHexString(data, 8, 4).Equals(deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return from.ToString();
            }
        }
        return null;
    }

    internal static async Task<List<SmartHomeDevice>> MiioAsync(
        SmartHomeLan lan,
        SmartHomeSettings settings,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> tokens = settings.MiioTokens;
        byte[] hello = new byte[32];
        hello[0] = 0x21;
        hello[1] = 0x31;
        hello[3] = 0x20;
        for (int index = 4; index < 32; index++)
        {
            hello[index] = 0xFF;
        }

        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                MiioPort,
                hello,
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            if (data.Length < 32 || data[0] != 0x21 || data[1] != 0x31)
            {
                continue;
            }
            string deviceId = Convert.ToHexString(data.AsSpan(8, 4)).ToLowerInvariant();
            if (!seen.Add(deviceId))
            {
                continue;
            }

            ReadOnlySpan<byte> slot = data.AsSpan(16, 16);
            bool blank = true;
            foreach (byte value in slot)
            {
                if (value is not (0x00 or 0xFF))
                {
                    blank = false;
                    break;
                }
            }

            string? token = blank
                ? (tokens.TryGetValue(deviceId, out string? stored) ? stored : null)
                : Convert.ToHexString(slot).ToLowerInvariant();

            settings.MiioNames.TryGetValue(deviceId, out string? name);
            settings.MiioModels.TryGetValue(deviceId, out string? model);

            IReadOnlyList<SmartHomeCapability> capabilities = model is { Length: > 0 }
                ? await MiotSpec.ForModelAsync(model, cancellationToken)
                    .ConfigureAwait(false)
                : [];
            if (capabilities.Count == 0 && model is { Length: > 0 })
            {
                capabilities = SmartHomeCapabilities.LegacyMiio(model);
            }

            SmartHomeDevice device = new(
                Id: "miio:" + deviceId,
                Brand: "米家",
                Name: string.IsNullOrWhiteSpace(name)
                    ? SmartHomeText.Pick("米家裝置 ", "Mi device ") + deviceId
                    : name,
                Model: model ?? string.Empty,
                Address: from.ToString(),
                Capabilities: capabilities,
                Readiness: token != null
                    ? SmartHomeReadiness.Ready
                    : SmartHomeReadiness.NeedsCredential,
                Note: token != null ? null : SmartHomeText.Pick(
                    "登入小米帳號即可自動設定",
                    "sign in to Xiaomi to set up this device automatically"))
            {
                XiaomiLocalAvailable = true,
            };

            if (token != null)
            {
                device = await SmartHomeCommands.RefreshMiioAsync(
                        device,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            found.Add(device);
        }
        return found;
    }

    internal static async Task<List<SmartHomeDevice>> TuyaAsync(
        IReadOnlyDictionary<string, string> localKeys,
        CancellationToken cancellationToken)
    {
        var heard = new Dictionary<string, (IPAddress From, string Json)>(
            StringComparer.OrdinalIgnoreCase);
        var sockets = new List<Socket>();
        try
        {
            foreach (int port in (int[])[6666, 6667])
            {
                try
                {
                    var socket = new Socket(
                        AddressFamily.InterNetwork,
                        SocketType.Dgram,
                        ProtocolType.Udp);
                    socket.SetSocketOption(
                        SocketOptionLevel.Socket,
                        SocketOptionName.ReuseAddress,
                        true);
                    socket.Bind(new IPEndPoint(IPAddress.Any, port));
                    sockets.Add(socket);
                }
                catch (SocketException)
                {
                }
            }

            var listening = new List<Task>();
            foreach (Socket socket in sockets)
            {
                listening.Add(ListenAsync(socket, heard, cancellationToken));
            }
            await Task.WhenAll(listening).ConfigureAwait(false);
        }
        finally
        {
            foreach (Socket socket in sockets)
            {
                socket.Dispose();
            }
        }

        var found = new List<SmartHomeDevice>();
        foreach ((IPAddress from, string json) in heard.Values)
        {
            string gateway = Value(json, "gwId");
            if (gateway.Length == 0)
            {
                continue;
            }
            bool keyed = localKeys.ContainsKey(gateway);
            found.Add(new SmartHomeDevice(
                Id: "tuya:" + gateway,
                Brand: "Tuya",
                Name: SmartHomeText.Pick("Tuya 裝置 ", "Tuya device ") + (gateway.Length > 6 ? gateway[^6..] : gateway),
                Model: Value(json, "productKey"),
                Address: from.ToString(),
                Capabilities: keyed
                    ? [SmartHomeCapabilities.Power()]
                    : [],
                Readiness: keyed
                    ? SmartHomeReadiness.Ready
                    : SmartHomeReadiness.NeedsCredential,
                Note: keyed
                    ? null
                    : SmartHomeText.Pick("需要 localKey（協定 ", "needs a localKey (protocol ") + Value(json, "version") + SmartHomeText.Pick("）", ")")));
        }
        return found;
    }

    private static async Task ListenAsync(
        Socket socket,
        Dictionary<string, (IPAddress, string)> heard,
        CancellationToken cancellationToken)
    {
        var answers = new List<(IPAddress From, byte[] Data)>();

        await SmartHomeLan.CollectAsync(
                socket,
                answers,
                TimeSpan.FromSeconds(14),
                cancellationToken)
            .ConfigureAwait(false);

        foreach ((IPAddress from, byte[] data) in answers)
        {
            string? json = TuyaPayload(data);
            if (json != null && json.Contains("gwId", StringComparison.Ordinal))
            {
                heard[from.ToString()] = (from, json);
            }
        }
    }

    private static string? TuyaPayload(byte[] data)
    {
        if (data.Length < 32)
        {
            return null;
        }
        byte[] body = data[20..^8];
        string plain = Encoding.UTF8.GetString(body);
        if (plain.Contains("gwId", StringComparison.Ordinal))
        {
            return plain;
        }

        if (body.Length > 15 && body[0] == (byte)'3')
        {
            body = body[15..];
        }
        if (body.Length == 0 || body.Length % 16 != 0)
        {
            return null;
        }
        try
        {
            using var aes = Aes.Create();
            aes.Key = MD5.HashData(Encoding.ASCII.GetBytes("yGAdlopoPVldABfn"));
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.PKCS7;
            return Encoding.UTF8.GetString(
                aes.CreateDecryptor().TransformFinalBlock(body, 0, body.Length));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static string Value(string json, string name)
    {
        try
        {
            int start = json.IndexOf('{');
            int end = json.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                return string.Empty;
            }
            using JsonDocument document = JsonDocument.Parse(json[start..(end + 1)]);
            if (!document.RootElement.TryGetProperty(name, out JsonElement value))
            {
                return string.Empty;
            }
            return value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : value.ToString();
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    internal static async Task<List<SmartHomeDevice>> TapoAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        byte[] probe = new byte[16];
        probe[0] = 0x02;
        probe[3] = 0x01;

        List<(IPAddress From, byte[] Data)> answers = await SmartHomeLan
            .SweepAsync(
                lan,
                20002,
                probe,
                TimeSpan.FromSeconds(3),
                cancellationToken)
            .ConfigureAwait(false);

        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((IPAddress from, byte[] data) in answers)
        {
            string text = Encoding.UTF8.GetString(data);
            int start = text.IndexOf('{');
            if (start < 0)
            {
                continue;
            }
            string mac = Value(text[start..], "mac");
            string model = Value(text[start..], "device_model");
            string key = mac.Length > 0 ? mac : from.ToString();
            if (!seen.Add(key))
            {
                continue;
            }

            string nickname = Value(text[start..], "nickname");
            if (nickname.Length > 0)
            {
                try
                {
                    nickname = Encoding.UTF8.GetString(Convert.FromBase64String(nickname));
                }
                catch (FormatException)
                {
                }
            }

            found.Add(new SmartHomeDevice(
                Id: "tapo:" + key,
                Brand: "Tapo",
                Name: nickname.Length > 0
                    ? nickname
                    : (model.Length > 0 ? model : "Tapo") + " " + from,
                Model: model,
                Address: from.ToString(),
                Capabilities: [],
                Readiness: SmartHomeReadiness.NeedsCredential,
                Note: SmartHomeText.Pick("需要 TP-Link 帳號", "needs a TP-Link account")));
        }
        return found;
    }
}
