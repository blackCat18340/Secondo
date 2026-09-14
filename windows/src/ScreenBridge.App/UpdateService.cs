using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ScreenBridge.App;

internal static class UpdateService
{
    private const string ReleasesApi =
        "https://api.github.com/repos/"
        + "blackCat18340/ScreenBridge-Releases/releases?per_page=20";
    private static readonly HttpClient Client = CreateClient();

    internal static async Task<ReleaseInfo> GetLatestReleaseAsync()
    {
        using HttpResponseMessage response =
            await Client.GetAsync(ReleasesApi);
        response.EnsureSuccessStatusCode();
        await using Stream content =
            await response.Content.ReadAsStreamAsync();
        using JsonDocument document =
            await JsonDocument.ParseAsync(content);
        ReleaseInfo? latest = null;
        foreach (JsonElement release in
                 document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean())
            {
                continue;
            }

            string? tagName =
                release.GetProperty("tag_name").GetString();
            string? pageUrl =
                release.GetProperty("html_url").GetString();
            if (string.IsNullOrWhiteSpace(tagName)
                || string.IsNullOrWhiteSpace(pageUrl))
            {
                continue;
            }

            var candidate = new ReleaseInfo(
                ParseVersion(tagName),
                tagName,
                new Uri(pageUrl, UriKind.Absolute));
            if (latest == null
                || candidate.Version > latest.Version)
            {
                latest = candidate;
            }
        }

        return latest
            ?? throw new InvalidDataException(
                "No public ScreenBridge release was found.");
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12),
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue(
                "ScreenBridge",
                ScreenBridgeVersion.Current));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue(
                "application/vnd.github+json"));
        return client;
    }

    private static Version ParseVersion(string tagName)
    {
        string normalized = tagName.Trim().TrimStart('v', 'V');
        int suffix = normalized.IndexOf(
            '-',
            StringComparison.Ordinal);
        if (suffix >= 0)
        {
            normalized = normalized[..suffix];
        }
        if (!Version.TryParse(normalized, out Version? version))
        {
            throw new InvalidDataException(
                $"Invalid release version: {tagName}");
        }

        return new Version(
            version.Major,
            version.Minor,
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
    }
}

internal sealed record ReleaseInfo(
    Version Version,
    string TagName,
    Uri PageUri);
