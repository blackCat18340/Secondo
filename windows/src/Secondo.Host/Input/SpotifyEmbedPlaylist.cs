using System.Text.Json;

namespace Secondo.Host.Input;

internal static partial class SpotifyClient
{
    private static readonly HttpClient EmbedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    internal static bool UseEmbedPlaylist = true;

    internal sealed record EmbedMetadata(string Title, string Cover);

    private static readonly SpotifyReadCache<EmbedMetadata?> EmbedMetadataReads = new(
        cacheMaxAge: item => item == null ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(1));

    internal static async Task<string> TargetNameAsync(string uri, CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<string>("targetName", uri, cancellationToken).ConfigureAwait(false);
        if (PlayableUri(uri) is not { } target) return "";
        var library = SpotifyDiskCache.Read<List<SpotifyPlaylist>>(
            AccountCacheScope(), "library", "rootlist", TimeSpan.FromDays(30));
        string? name = library?.FirstOrDefault(item => item.Uri.Equals(target, StringComparison.OrdinalIgnoreCase))?.Name;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return (await ReadEmbedMetadataAsync(target, cancellationToken).ConfigureAwait(false))?.Title ?? "";
    }

    private static async Task<string> ReadEmbedCoverAsync(string uri, CancellationToken cancellationToken = default) =>
        (await ReadEmbedMetadataAsync(uri, cancellationToken).ConfigureAwait(false))?.Cover ?? "";

    private static Task<EmbedMetadata?> ReadEmbedMetadataAsync(string uri, CancellationToken cancellationToken) =>
        !UseEmbedPlaylist ? Task.FromResult<EmbedMetadata?>(null)
        : EmbedMetadataReads.ReadAsync(uri, TimeSpan.FromHours(1),
            ct => FetchEmbedMetadataAsync(uri, ct), cancellationToken);

    private static async Task<EmbedMetadata?> FetchEmbedMetadataAsync(string uri, CancellationToken cancellationToken)
    {
        try
        {
            string[] parts = uri.Split(':');
            string link = "https://open.spotify.com/" + parts[^2] + "/" + parts[^1];
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(link));
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using HttpResponseMessage response = await EmbedHttp.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return ParseOembedMetadata(
                await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is HttpRequestException or JsonException
            || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static string ParseOembedCover(string json) => ParseOembedMetadata(json)?.Cover ?? "";

    internal static EmbedMetadata? ParseOembedMetadata(string json)
    {
        try
        {
            using JsonDocument answer = JsonDocument.Parse(json);
            string cover = String(answer.RootElement, "thumbnail_url");
            return new EmbedMetadata(String(answer.RootElement, "title").Trim(),
                cover.StartsWith("https://", StringComparison.Ordinal) ? cover : "");
        }
        catch (JsonException) { return null; }
    }

}
