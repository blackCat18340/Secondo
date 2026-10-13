namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    private static string CachedApiPath(string key)
    {
        string[] fields = key.Split('\n');
        return fields.Length >= 3 ? fields[2].Split('?')[0] : "";
    }

    private static void InvalidatePlaybackReads(bool includeQueue) => ApiReads.Invalidate(key =>
        CachedApiPath(key) == "me/player" || includeQueue && CachedApiPath(key) == "me/player/queue");

    private static void InvalidateChangedResource(string path)
    {
        string resource = path.Split('?')[0];
        // Volume does not change the track, context, queue or library. Keep
        // their cache; a visible fader invalidates the shared player once
        // after its final sample settles, not after each intermediate PUT.
        if (resource == "me/player/volume") return;
        if (resource == "me/player" || resource.StartsWith("me/player/", StringComparison.Ordinal))
            InvalidatePlaybackReads(resource is "me/player" or "me/player/play" or "me/player/next"
                or "me/player/previous" or "me/player/shuffle" or "me/player/queue");
        else if (resource is "me/tracks" or "me/library")
            ApiReads.Invalidate(key => CachedApiPath(key).StartsWith("me/tracks", StringComparison.Ordinal)
                || CachedApiPath(key).StartsWith("me/library", StringComparison.Ordinal));
    }
}
