using System.Net.Http.Headers;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    /// <summary>
    /// One request to Spotify, uncached, with the status and the whole reply
    /// handed back as text.
    /// </summary>
    /// <remarks>
    /// For the diagnostic modes only. A status code on its own says a
    /// playlist was refused but not why, and the difference between a scope
    /// the app never asked for and a playlist Spotify no longer exposes is
    /// the difference between a fix and a dead end. Everything the deck does
    /// goes through the cached, rate-limit-aware path; nothing here is on it.
    /// </remarks>
    /// <summary>The permissions this build asks Spotify for, for the probes.</summary>
    internal static string[] RequiredScopes =>
        Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>One write to Spotify, uncached, with its reply as text.</summary>
    internal static async Task<string> RawWriteAsync(string path, string body, CancellationToken cancellationToken)
    {
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Put, ApiBase + path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (int)response.StatusCode + " " + text;
    }

    internal static async Task<string> RawReadAsync(string path, CancellationToken cancellationToken)
    {
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http
            .SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        string text = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        return (int)response.StatusCode + " " + text;
    }
}
