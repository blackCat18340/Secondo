using System.Net.Http.Headers;

namespace Secondo.Host.Input;

internal static partial class SpotifyClient
{
    internal static string[] RequiredScopes =>
        Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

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
