using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Talking to a Mi device on the network, once its token is known.
/// </summary>
/// <remarks>
/// Every packet is a 32-byte header followed by the command encrypted under a
/// key derived from the token, and the header carries the device's own clock
/// reading. That reading is not optional: a device rejects, in silence, any
/// packet whose stamp has drifted from its own.
///
/// Reading it costs a round trip, so doing it before every command made each
/// key press two round trips instead of one — the difference between a light
/// that answers and a light that thinks about it. The clock is a second
/// counter, so once read it can be carried forward by the time elapsed since.
/// The reading is kept for a minute and thrown away the moment a command goes
/// unanswered, which is also what a device looks like when its clock has moved
/// out from under us.
/// </remarks>
internal static class MiioLocal
{
    private const int Port = 54321;
    private static int _requestId = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100000);

    /// <summary>How long a remembered clock reading stays usable.</summary>
    private static readonly TimeSpan ClockLifetime = TimeSpan.FromSeconds(60);

    /// <summary>What one exchange waits for, by whether a clock is known.</summary>
    internal static readonly TimeSpan RememberedWait = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan GreetingWait = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Long enough for a remembered clock to fail and the handshake to be
    /// said again.
    /// </summary>
    /// <remarks>
    /// A bulb on a switched socket comes back with its clock restarted, so
    /// the remembered reading is wrong and the retry from the handshake is
    /// the only thing that reaches it. Given less than this the retry is
    /// cancelled mid-handshake, the read comes back empty, and a bulb that
    /// is powered and answering is reported offline on every poll.
    /// </remarks>
    internal static readonly TimeSpan RefreshBudget =
        RememberedWait + GreetingWait + AnswerWait + TimeSpan.FromSeconds(1);

    private sealed record DeviceClock(uint DeviceId, uint Stamp, long ReadAt);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DeviceClock> Clocks = new();

    /// <summary>The device's clock now, if we read it recently enough.</summary>
    private static DeviceClock? KnownClock(string address)
    {
        if (!Clocks.TryGetValue(address, out DeviceClock? clock)) return null;
        TimeSpan age = TimeSpan.FromMilliseconds(Environment.TickCount64 - clock.ReadAt);
        if (age < TimeSpan.Zero || age > ClockLifetime)
        {
            Clocks.TryRemove(address, out _);
            return null;
        }
        return clock;
    }

    private static (byte[] Key, byte[] Iv) Derive(byte[] token)
    {
        byte[] key = MD5.HashData(token);
        byte[] seed = new byte[key.Length + token.Length];
        key.CopyTo(seed, 0);
        token.CopyTo(seed, key.Length);
        return (key, MD5.HashData(seed));
    }

    internal static byte[] Encrypt(byte[] token, string payload)
    {
        (byte[] key, byte[] iv) = Derive(token);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        byte[] clear = Encoding.UTF8.GetBytes(payload);
        return aes.CreateEncryptor().TransformFinalBlock(clear, 0, clear.Length);
    }

    internal static string Decrypt(byte[] token, byte[] cipher)
    {
        (byte[] key, byte[] iv) = Derive(token);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        return Encoding.UTF8.GetString(
            aes.CreateDecryptor().TransformFinalBlock(cipher, 0, cipher.Length));
    }

    /// <summary>
    /// Build one packet, including the checksum that stands in for a signature.
    /// </summary>
    /// <remarks>
    /// The checksum is an MD5 over the header with the token written where the
    /// checksum will go, then the encrypted body. Without the token nobody can
    /// produce a packet the device accepts, which is the whole of the scheme.
    /// </remarks>
    internal static byte[] Frame(
        byte[] token,
        uint deviceId,
        uint stamp,
        byte[] body)
    {
        byte[] packet = new byte[32 + body.Length];
        packet[0] = 0x21;
        packet[1] = 0x31;
        packet[2] = (byte)(packet.Length >> 8);
        packet[3] = (byte)packet.Length;
        Write(packet, 8, deviceId);
        Write(packet, 12, stamp);
        token.CopyTo(packet, 16);
        body.CopyTo(packet, 32);

        byte[] checksum = MD5.HashData(packet);
        checksum.CopyTo(packet, 16);
        return packet;
    }

    private static void Write(byte[] target, int at, uint value)
    {
        target[at] = (byte)(value >> 24);
        target[at + 1] = (byte)(value >> 16);
        target[at + 2] = (byte)(value >> 8);
        target[at + 3] = (byte)value;
    }

    private static uint Read(ReadOnlySpan<byte> source) =>
        ((uint)source[0] << 24) | ((uint)source[1] << 16)
            | ((uint)source[2] << 8) | source[3];

    /// <summary>Send one command and return the device's answer.</summary>
    internal static async Task<string?> CallAsync(
        string address,
        string token,
        string method,
        string parameters,
        CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(address, out IPAddress? parsed)
            || token.Length != 32)
        {
            return null;
        }
        byte[] key;
        try
        {
            key = Convert.FromHexString(token);
        }
        catch (FormatException)
        {
            return null;
        }

        // A remembered clock saves a round trip. If the command it is used
        // for goes unanswered, the reading is stale: forget it and say the
        // whole thing again from the handshake.
        string? answered = await ExchangeAsync(
            parsed, key, method, parameters, KnownClock(address), cancellationToken)
            .ConfigureAwait(false);
        if (answered != null) return answered;
        if (KnownClock(address) == null) return null;
        Clocks.TryRemove(address, out _);
        return await ExchangeAsync(
            parsed, key, method, parameters, null, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<string?> ExchangeAsync(
        IPAddress parsed,
        byte[] key,
        string method,
        string parameters,
        DeviceClock? known,
        CancellationToken cancellationToken)
    {
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);
        var endpoint = new IPEndPoint(parsed, Port);
        byte[] buffer = new byte[4096];
        string address = parsed.ToString();

        try
        {
            uint deviceId;
            uint stamp;
            if (known != null)
            {
                deviceId = known.DeviceId;
                // The device counts seconds, so carry the reading forward.
                stamp = known.Stamp
                    + (uint)((Environment.TickCount64 - known.ReadAt) / 1000);
            }
            else
            {
                byte[] hello = new byte[32];
                hello[0] = 0x21;
                hello[1] = 0x31;
                hello[3] = 0x20;
                for (int index = 4; index < 32; index++)
                {
                    hello[index] = 0xFF;
                }
                _ = await socket.SendToAsync(hello, endpoint, cancellationToken)
                    .ConfigureAwait(false);

                SocketReceiveFromResult greeting = await socket
                    .ReceiveFromAsync(buffer, SocketFlags.None, endpoint, cancellationToken)
                    .AsTask()
                    .WaitAsync(GreetingWait, cancellationToken)
                    .ConfigureAwait(false);
                if (greeting.ReceivedBytes < 32)
                {
                    return null;
                }
                deviceId = Read(buffer.AsSpan(8, 4));
                stamp = Read(buffer.AsSpan(12, 4));
                Clocks[address] = new DeviceClock(deviceId, stamp, Environment.TickCount64);
            }

            string payload = "{\"id\":"
                + Interlocked.Increment(ref _requestId)
                + ",\"method\":" + JsonSerializer.Serialize(method)
                + ",\"params\":" + parameters + "}";
            byte[] packet = Frame(key, deviceId, stamp, Encrypt(key, payload));
            _ = await socket.SendToAsync(packet, endpoint, cancellationToken)
                .ConfigureAwait(false);

            SocketReceiveFromResult answer = await socket
                .ReceiveFromAsync(buffer, SocketFlags.None, endpoint, cancellationToken)
                .AsTask()
                .WaitAsync(known != null ? RememberedWait : AnswerWait, cancellationToken)
                .ConfigureAwait(false);
            return answer.ReceivedBytes > 32
                ? Decrypt(key, buffer[32..answer.ReceivedBytes])
                : null;
        }
        catch (Exception error) when (error is SocketException or TimeoutException
            or CryptographicException or OperationCanceledException
            or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// What to say to a given model.
    /// </summary>
    /// <remarks>
    /// Xiaomi has two generations of vocabulary. The older line — anything
    /// yeelink, and most philips lights — takes named methods like set_power.
    /// Newer hardware speaks MIoT, where everything is a numbered property on a
    /// numbered service, and the numbers differ per model. The named methods are
    /// tried first and MIoT is the fallback, because a device that does not
    /// recognise a method says so rather than misbehaving.
    /// </remarks>
    internal static (string Method, string Parameters) PowerCommand(
        string model,
        bool on)
    {
        if (model.StartsWith("yeelink.", StringComparison.OrdinalIgnoreCase))
        {
            return ("set_power",
                "[\"" + (on ? "on" : "off") + "\",\"smooth\",500]");
        }
        if (model.StartsWith("philips.", StringComparison.OrdinalIgnoreCase))
        {
            return ("set_power", "[\"" + (on ? "on" : "off") + "\"]");
        }
        return ("set_power", "[\"" + (on ? "on" : "off") + "\"]");
    }

    internal static (string Method, string Parameters) BrightnessCommand(
        string model,
        int percent)
    {
        int level = Math.Clamp(percent, 1, 100);
        string text = level.ToString(CultureInfo.InvariantCulture);
        return model.StartsWith("yeelink.", StringComparison.OrdinalIgnoreCase)
            ? ("set_bright", "[" + text + ",\"smooth\",500]")
            : ("set_bright", "[" + text + "]");
    }

    internal static string PropertyArguments(
        string deviceId,
        IEnumerable<SmartHomeCapability> capabilities)
    {
        var requests = new List<object>();
        foreach (SmartHomeCapability capability in capabilities)
        {
            if (!TryProperty(capability.Id, out int siid, out int piid))
            {
                continue;
            }
            requests.Add(new { did = deviceId, siid, piid });
        }
        return JsonSerializer.Serialize(requests);
    }

    internal static bool TryProperty(string capabilityId, out int siid, out int piid)
    {
        siid = 0;
        piid = 0;
        if (!capabilityId.StartsWith("miot:", StringComparison.Ordinal)
            || capabilityId.EndsWith(".a", StringComparison.Ordinal))
        {
            return false;
        }
        string[] parts = capabilityId["miot:".Length..].Split('.');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out siid)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out piid);
    }

    /// <summary>Read every readable MIoT property in one local request.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>> ReadPropertiesAsync(
        string address,
        string token,
        string deviceId,
        IEnumerable<SmartHomeCapability> capabilities,
        CancellationToken cancellationToken)
    {
        string arguments = PropertyArguments(
            deviceId,
            capabilities.Where(capability => capability.CanRead));
        if (arguments == "[]")
        {
            return new Dictionary<string, string>();
        }
        string? answer = await CallAsync(
                address,
                token,
                "get_properties",
                arguments,
                cancellationToken)
            .ConfigureAwait(false);
        return ParseProperties(answer);
    }

    internal static IReadOnlyDictionary<string, string> ParseProperties(string? answer)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (answer == null)
        {
            return values;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(answer);
            if (!document.RootElement.TryGetProperty("result", out JsonElement result)
                || result.ValueKind != JsonValueKind.Array)
            {
                return values;
            }
            foreach (JsonElement item in result.EnumerateArray())
            {
                if (!item.TryGetProperty("siid", out JsonElement service)
                    || !item.TryGetProperty("piid", out JsonElement property)
                    || !item.TryGetProperty("value", out JsonElement value)
                    || (item.TryGetProperty("code", out JsonElement code)
                        && code.TryGetInt32(out int status) && status != 0))
                {
                    continue;
                }
                values["miot:" + service.GetInt32().ToString(CultureInfo.InvariantCulture)
                    + "." + property.GetInt32().ToString(CultureInfo.InvariantCulture)] =
                    value.ValueKind == JsonValueKind.String
                        ? value.GetString() ?? string.Empty
                        : value.GetRawText();
            }
        }
        catch (JsonException)
        {
        }
        return values;
    }

    /// <summary>Read power and brightness back, where the model reports them.</summary>
    internal static async Task<(bool? On, int? Brightness)> ReadAsync(
        string address,
        string token,
        CancellationToken cancellationToken)
    {
        string? answer = await CallAsync(
                address,
                token,
                "get_prop",
                "[\"power\",\"bright\"]",
                cancellationToken)
            .ConfigureAwait(false);
        if (answer == null)
        {
            return (null, null);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(answer);
            if (!document.RootElement.TryGetProperty("result", out JsonElement result)
                || result.ValueKind != JsonValueKind.Array
                || result.GetArrayLength() == 0)
            {
                return (null, null);
            }
            JsonElement[] values = [.. result.EnumerateArray()];
            bool? on = values[0].ValueKind == JsonValueKind.String
                ? values[0].GetString()?.Equals("on", StringComparison.OrdinalIgnoreCase)
                : null;
            int? brightness = values.Length > 1
                && int.TryParse(
                    values[1].ToString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int level)
                    ? level
                    : null;
            return (on, brightness);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>Did the device accept the command?</summary>
    internal static bool Accepted(string? answer)
    {
        if (answer == null)
        {
            return false;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(answer);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("error", out _)
                || !root.TryGetProperty("result", out JsonElement result))
            {
                return false;
            }
            if (result.ValueKind != JsonValueKind.Array)
            {
                return result.ValueKind != JsonValueKind.Object
                    || !result.TryGetProperty("code", out JsonElement actionCode)
                    || (actionCode.TryGetInt32(out int actionStatus) && actionStatus == 0);
            }
            foreach (JsonElement item in result.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("code", out JsonElement code)
                    && code.TryGetInt32(out int status)
                    && status != 0)
                {
                    return false;
                }
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
