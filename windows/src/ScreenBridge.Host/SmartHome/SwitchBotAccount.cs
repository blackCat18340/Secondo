using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

internal static class SwitchBotAccount
{
    private const string AccountApi = "https://account.api.switchbot.net";
    // SwitchBot publishes no OAuth flow for anyone but itself, so one-click
    // sign-in works by presenting that application's own credentials and
    // unwrapping the reply with the fixed key it encrypts with. Those four
    // values are SwitchBot's, not this project's, so they are supplied per
    // machine from switchbot.secrets.props and are not in the repository.
    // A build without that file still runs; it just has no sign-in to offer.
    private static readonly string OAuthClientId = SwitchBotSecrets.ClientId;
    private static readonly string OAuthClientSecret = SwitchBotSecrets.ClientSecret;
    private static readonly string CredentialKey = SwitchBotSecrets.CredentialKey;
    private static readonly string CredentialIv = SwitchBotSecrets.CredentialIv;

    /// <summary>Whether this build was given what sign-in needs.</summary>
    internal static bool CanSignIn =>
        OAuthClientId.Length > 0 && OAuthClientSecret.Length > 0
        && CredentialKey.Length == 16 && CredentialIv.Length == 16;

    private static readonly HashSet<string> Regions = new(
        ["us", "eu", "as"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    internal sealed record OAuthResult(
        bool Succeeded,
        string Token,
        string Secret,
        string? Problem);

    internal static async Task<OAuthResult> ExchangeAsync(
        string code,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        if (!CanSignIn)
        {
            return Failed(SmartHomeText.Pick(
                "這個版本沒有附帶 SwitchBot 登入所需的憑證。",
                "This build was not given the credentials SwitchBot sign-in needs."));
        }
        try
        {
            JsonElement exchange = await PostFormAsync(
                    AccountApi + "/merchant/v1/oauth/token",
                    new Dictionary<string, string>
                    {
                        ["client_id"] = OAuthClientId,
                        ["client_secret"] = OAuthClientSecret,
                        ["redirect_uri"] = redirectUri,
                        ["grant_type"] = "authorization_code",
                        ["code"] = code,
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            string? accessToken = Find(exchange, "access_token");
            if (accessToken == null)
            {
                return Failed(SmartHomeText.Pick(
                    "SwitchBot 沒有傳回登入權杖。",
                    "SwitchBot returned no sign-in token."));
            }

            string region = "us";
            try
            {
                JsonElement user = await PostJsonAsync(
                        AccountApi + "/account/api/v1/user/userinfo",
                        "{}",
                        accessToken,
                        cancellationToken)
                    .ConfigureAwait(false);
                string? found = Find(user, "botRegion");
                if (found != null && Regions.Contains(found))
                {
                    region = found;
                }
            }
            catch (HttpRequestException)
            {
                // The US endpoint is the documented fallback when account info
                // cannot be read.
            }

            string endpoint = "https://wonderlabs." + region
                + ".api.switchbot.net/wonder/openapi/openUser/token";
            JsonElement credentials = await PostJsonAsync(
                    endpoint,
                    "{\"operation\":\"get\",\"version\":2}",
                    accessToken,
                    cancellationToken)
                .ConfigureAwait(false);
            string? encryptedToken = Find(credentials, "token");
            string? encryptedSecret = Find(credentials, "secretKey");
            if (encryptedToken == null || encryptedSecret == null)
            {
                return Failed(SmartHomeText.Pick(
                    "SwitchBot 沒有傳回 Open API 金鑰。",
                    "SwitchBot returned no Open API credentials."));
            }

            return new OAuthResult(
                true,
                Decrypt(encryptedToken),
                Decrypt(encryptedSecret),
                null);
        }
        catch (OperationCanceledException)
        {
            return Failed(SmartHomeText.Pick(
                "SwitchBot 登入逾時。",
                "SwitchBot sign-in timed out."));
        }
        catch (Exception error) when (error is HttpRequestException
            or JsonException
            or CryptographicException
            or FormatException
            or IOException)
        {
            return Failed(SmartHomeText.Pick(
                "SwitchBot 登入失敗：",
                "SwitchBot sign-in failed: ") + error.Message);
        }
    }

    private static OAuthResult Failed(string problem) =>
        new(false, string.Empty, string.Empty, problem);

    private static async Task<JsonElement> PostFormAsync(
        string url,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(values);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = content,
        };
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> PostJsonAsync(
        string url,
        string json,
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await Client
            .SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "HTTP " + (int)response.StatusCode);
        }
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static string Decrypt(string hexCipher)
    {
        using Aes aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.UTF8.GetBytes(CredentialKey);
        aes.IV = Encoding.UTF8.GetBytes(CredentialIv);
        using ICryptoTransform decryptor = aes.CreateDecryptor();
        byte[] cipher = Convert.FromHexString(hexCipher);
        byte[] plain = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
        return Convert.ToHexString(plain).ToLowerInvariant();
    }

    private static string? Find(JsonElement element, string name)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.NameEquals(name)
                        && property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        return property.Value.GetString();
                    }
                    if (Find(property.Value, name) is string nested)
                    {
                        return nested;
                    }
                }
                return null;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (Find(item, name) is string nested)
                    {
                        return nested;
                    }
                }
                return null;
            default:
                return null;
        }
    }
}
