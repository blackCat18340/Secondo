using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Net.Http;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

internal sealed record XiaomiAccount
{
    public string UserId { get; init; } = string.Empty;
    public string Security { get; init; } = string.Empty;
    public string ServiceToken { get; init; } = string.Empty;
    public string Region { get; init; } = "auto";
    public string Agent { get; init; } = string.Empty;

    public bool IsLinked => UserId.Length > 0 && Security.Length > 0
        && ServiceToken.Length > 0;
}

internal sealed class XiaomiSignInRequiredException : InvalidOperationException
{
    internal XiaomiSignInRequiredException() : base(SmartHomeText.Pick(
        "小米登入已過期，請重新登入。", "Xiaomi sign-in expired. Sign in again.")) { }
}

internal sealed class XiaomiCloudClient : IDisposable
{
    internal sealed record QrLogin(Uri LoginUrl, Uri PollUrl, Uri ImageUrl, DateTimeOffset ExpiresAt);

    internal static readonly string[] Regions = ["tw", "sg", "cn", "de", "us", "ru", "in", "i2"];
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;
    private XiaomiAccount _account;

    internal XiaomiCloudClient(XiaomiAccount? account = null, HttpMessageHandler? handler = null)
    {
        _account = account ?? new XiaomiAccount
        {
            Agent = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()
                + " APP/com.xiaomi.mihome APPV/10.5.201",
        };
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            CookieContainer = _cookies,
            AllowAutoRedirect = false,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(_account.Agent.Length > 0
            ? _account.Agent : "ScreenBridge/0.9.0 APP/com.xiaomi.mihome APPV/10.5.201");
    }

    internal async Task<QrLogin> BeginLoginAsync(bool english, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>
        {
            ["_qrsize"] = "480",
            ["qs"] = "%3Fsid%3Dxiaomiio%26_json%3Dtrue",
            ["callback"] = "https://sts.api.io.mi.com/sts",
            ["_hasLogo"] = "false",
            ["sid"] = "xiaomiio",
            ["serviceParam"] = "",
            ["_locale"] = english ? "en_GB" : "zh_TW",
            ["_dc"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        };
        using var form = new FormUrlEncodedContent(fields);
        string query = await form.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        string body = await _http.GetStringAsync(
            "https://account.xiaomi.com/longPolling/loginUrl?" + query, timeout.Token)
            .ConfigureAwait(false);
        JsonElement response = Parse(body);
        Uri login = OfficialUri(Text(response, "loginUrl"), accountOnly: true);
        Uri poll = OfficialUri(Text(response, "lp"), accountOnly: true);
        int seconds = response.TryGetProperty("timeout", out JsonElement expiry)
            && int.TryParse(expiry.ToString(), out int parsed) ? Math.Clamp(parsed, 30, 600) : 180;
        Uri image = OfficialUri(Text(response, "qr"), accountOnly: true);
        return new QrLogin(login, poll, image, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    internal async Task<byte[]> QrImageAsync(QrLogin login, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await _http.GetAsync(login.ImageUrl, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Xiaomi did not return a QR image.");
        byte[] data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        if (data.Length > 512 * 1024) throw new InvalidOperationException("Xiaomi returned an oversized QR image.");
        return data;
    }

    internal async Task<XiaomiAccount> CompleteLoginAsync(
        QrLogin login, string region, CancellationToken cancellationToken)
    {
        if (region != "auto" && !Regions.Contains(region, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown Xiaomi region.", nameof(region));
        }
        while (DateTimeOffset.UtcNow < login.ExpiresAt)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            pollTimeout.CancelAfter(TimeSpan.FromSeconds(12));
            string body;
            try
            {
                using HttpResponseMessage response = await _http.GetAsync(
                    login.PollUrl, pollTimeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.RequestTimeout)
                {
                    continue;
                }
                response.EnsureSuccessStatusCode();
                body = await response.Content.ReadAsStringAsync(pollTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                continue;
            }
            JsonElement auth = Parse(body);
            string security = Text(auth, "ssecurity");
            string userId = Text(auth, "userId");
            if (security.Length == 0 || userId.Length == 0)
            {
                throw new TimeoutException(SmartHomeText.Pick(
                    "QR Code 已失效，請重新產生。", "The QR code expired. Generate a new one."));
            }

            Uri location = OfficialUri(Text(auth, "location"));
            using var exchangeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            exchangeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            for (int hop = 0; hop < 8; hop++)
            {
                using HttpResponseMessage response = await _http.GetAsync(
                    location, exchangeTimeout.Token).ConfigureAwait(false);
                if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
                {
                    foreach (string cookie in cookies)
                    {
                        _cookies.SetCookies(location, cookie);
                    }
                }
                string? token = _cookies.GetAllCookies().Cast<Cookie>()
                    .FirstOrDefault(cookie => cookie.Name == "serviceToken")?.Value;
                if (!string.IsNullOrEmpty(token))
                {
                    _account = _account with
                    {
                        UserId = userId,
                        Security = security,
                        ServiceToken = token,
                        Region = region,
                    };
                    return _account;
                }
                if ((int)response.StatusCode is >= 300 and < 400
                    && response.Headers.Location is Uri next)
                {
                    location = OfficialUri(new Uri(location, next).AbsoluteUri);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                break;
            }
            throw new InvalidOperationException(SmartHomeText.Pick(
                "小米未完成登入，請重新掃碼。", "Xiaomi did not complete sign-in. Scan a new code."));
        }
        throw new TimeoutException(SmartHomeText.Pick(
            "QR Code 已失效，請重新產生。", "The QR code expired. Generate a new one."));
    }

    internal async Task<JsonElement> CallAsync(
        string region, string path, object data, CancellationToken cancellationToken)
    {
        if (!_account.IsLinked)
        {
            throw new XiaomiSignInRequiredException();
        }
        if (!Regions.Contains(region, StringComparer.Ordinal) || !path.StartsWith("/", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid Xiaomi API path or region.");
        }
        var uri = new Uri("https://" + (region == "cn" ? "" : region + ".")
            + "api.io.mi.com/app" + path);
        string nonce = CreateNonce(DateTimeOffset.UtcNow, RandomNumberGenerator.GetBytes(8));
        string signedNonce = SignedNonce(_account.Security, nonce);
        Dictionary<string, string> fields = EncryptedFields(path, JsonSerializer.Serialize(data),
            _account.Security, nonce);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new FormUrlEncodedContent(fields),
        };
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        request.Headers.TryAddWithoutValidation("x-xiaomi-protocal-flag-cli", "PROTOCAL-HTTP2");
        request.Headers.TryAddWithoutValidation("MIOT-ENCRYPT-ALGORITHM", "ENCRYPT-RC4");
        request.Headers.TryAddWithoutValidation("Cookie", "userId=" + _account.UserId
            + "; serviceToken=" + _account.ServiceToken
            + "; yetAnotherServiceToken=" + _account.ServiceToken
            + "; locale=en_GB; timezone=GMT%2B08%3A00; is_daylight=0; dst_offset=0; channel=MI_APP_STORE");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new XiaomiSignInRequiredException();
        }
        response.EnsureSuccessStatusCode();
        string payload = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        string plain = payload.TrimStart().StartsWith('{') || payload.StartsWith("&&&START&&&", StringComparison.Ordinal)
            ? payload : Encoding.UTF8.GetString(Rc4Drop(Convert.FromBase64String(signedNonce),
                Convert.FromBase64String(payload)));
        JsonElement answer = Parse(plain);
        if (answer.TryGetProperty("code", out JsonElement code) && code.TryGetInt32(out int value) && value != 0)
        {
            if (value is -10000 or -10001 or -10002)
            {
                throw new XiaomiSignInRequiredException();
            }
            throw new InvalidOperationException(SmartHomeText.Pick(
                "小米雲端請求失敗，錯誤碼：", "Xiaomi cloud request failed. Code: ") + value);
        }
        return answer;
    }

    internal static Uri OfficialUri(string address, bool accountOnly = false)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || !uri.IsDefaultPort
            || !(uri.Host == "account.xiaomi.com" || uri.Host.EndsWith(".account.xiaomi.com", StringComparison.Ordinal)
                || (!accountOnly && (uri.Host == "api.io.mi.com"
                    || uri.Host.EndsWith(".api.io.mi.com", StringComparison.Ordinal)))))
        {
            throw new InvalidOperationException("Xiaomi returned an invalid sign-in address.");
        }
        return uri;
    }

    internal static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json.Replace("&&&START&&&", "", StringComparison.Ordinal));
        return document.RootElement.Clone();
    }

    internal static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? value.ToString() : string.Empty;

    internal static string CreateNonce(DateTimeOffset timestamp, byte[] random)
    {
        byte[] nonce = new byte[12];
        random.AsSpan(0, 8).CopyTo(nonce);
        BinaryPrimitives.WriteInt32BigEndian(nonce.AsSpan(8), checked((int)(timestamp.ToUnixTimeSeconds() / 60)));
        return Convert.ToBase64String(nonce);
    }

    internal static string SignedNonce(string security, string nonce) => Convert.ToBase64String(
        SHA256.HashData([.. Convert.FromBase64String(security), .. Convert.FromBase64String(nonce)]));

    internal static Dictionary<string, string> EncryptedFields(string path, string json, string security, string nonce)
    {
        string signedNonce = SignedNonce(security, nonce);
        var fields = new Dictionary<string, string> { ["data"] = json };
        fields["rc4_hash__"] = Signature(path, fields, signedNonce);
        foreach (string key in fields.Keys.ToArray())
        {
            fields[key] = Convert.ToBase64String(Rc4Drop(Convert.FromBase64String(signedNonce),
                Encoding.UTF8.GetBytes(fields[key])));
        }
        fields["signature"] = Signature(path, fields, signedNonce);
        fields["ssecurity"] = security;
        fields["_nonce"] = nonce;
        return fields;
    }

    private static string Signature(string path, Dictionary<string, string> fields, string signedNonce) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(string.Join('&',
            new[] { "POST", path }.Concat(fields.Select(field => field.Key + "=" + field.Value)).Append(signedNonce)))));

    // Xiaomi's account API specifies RC4 with the first 1024 output bytes discarded.
    internal static byte[] Rc4Drop(byte[] key, byte[] input)
    {
        if (key.Length == 0) throw new ArgumentException("RC4 key is empty.", nameof(key));
        byte[] state = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        int j = 0;
        for (int n = 0; n < 256; n++)
        {
            j = (j + state[n] + key[n % key.Length]) & 255;
            (state[n], state[j]) = (state[j], state[n]);
        }
        int i = 0;
        j = 0;
        byte[] output = new byte[input.Length];
        for (int n = -1024; n < input.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + state[i]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
            if (n >= 0) output[n] = (byte)(input[n] ^ state[(state[i] + state[j]) & 255]);
        }
        return output;
    }

    public void Dispose() => _http.Dispose();
}
