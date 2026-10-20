using System.Text.Json;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    /// <summary>
    /// A cover from Spotify's public oEmbed answer, for the keys that show
    /// one.
    /// </summary>
    /// <remarks>
    /// A playlist's or a song's artwork is a few hundred bytes here, with no
    /// token and no Web API quota, where the API route costs a request per
    /// key and answers 403 for a playlist belonging to somebody else.
    ///
    /// This file used to read whole playlists off the embed page as well.
    /// That is gone: the page caps at a hundred songs, carries no cover for
    /// any of them, and for a playlist Spotify assembles for one listener it
    /// returns a different order than that listener sees. A list that holds
    /// the right songs in the wrong order cannot be told apart from a
    /// working one, so playlists the Web API refuses are read over the
    /// client protocol or not at all.
    /// </remarks>
    private static readonly HttpClient EmbedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>Off in the offline checks, which must not reach the network.</summary>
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
            // One key's cover is not worth arguing about: a refusal leaves
            // the key with the icon it already has.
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

    /// <summary>The album cover an oEmbed answer carries, if it carries one.</summary>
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
