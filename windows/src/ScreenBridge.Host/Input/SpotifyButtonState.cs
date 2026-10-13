using ScreenBridge.Protocol;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    /// <summary>
    /// Whether a deck holds a key whose state only Spotify's servers know.
    /// </summary>
    /// <remarks>
    /// Everything a listener actually watches -- title, artist, cover,
    /// position, play state, shuffle, repeat -- comes from the Windows media
    /// session for nothing. Three things do not: which playlist is playing
    /// (a "play" key lights up when its own playlist is the one running),
    /// whether the track is in the library (a "like" key), and the track
    /// list, and Spotify's own device volume. The Windows mixer is a
    /// separate gain and must never substitute for Spotify volume.
    /// </remarks>
    internal static bool NeedsApiMetadata(IEnumerable<VirtualDeckButton> keys) => keys.Any(key =>
        key.Control == VirtualDeckButton.TrackListControl || ButtonOperation(key) is "play" or "like"
            || IsVolumeButton(key));

    private static bool IsVolumeButton(VirtualDeckButton key) => ButtonOperation(key) is "volume" or "volumeup" or "volumedown";

    internal static string ButtonOperation(VirtualDeckButton key)
    {
        VirtualDeckAction? action = key.Actions.FirstOrDefault(action =>
            action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase));
        return action != null
            ? action.GetSetting("operation", action.Value).Trim().ToLowerInvariant()
            : key.Value.Trim().ToLowerInvariant();
    }

    internal static VirtualDeckState StateForButton(
        VirtualDeckButton key, SpotifySnapshot snapshot, bool liked, string idle = "Spotify idle")
    {
        string operation = ButtonOperation(key);
        var state = new VirtualDeckState { ButtonId = key.Id, Enabled = true,
            Source = snapshot.Source, Quality = snapshot.Quality, ObservedAt = snapshot.ObservedAt,
            StateKnown = snapshot.Quality == "confirmed" };
        switch (operation)
        {
            case "nowplaying":
                state.Active = snapshot.Playing;
                state.Title = snapshot.Title.Length > 0 ? snapshot.Title : idle;
                state.Subtitle = snapshot.Artist;
                state.IconData = snapshot.Art;
                state.Progress = snapshot.Progress;
                break;
            case "shuffle":
                state.Active = snapshot.Shuffle;
                state.StateKnown &= snapshot.ShuffleKnown;
                break;
            case "repeat":
                state.Active = snapshot.Repeat;
                state.StateKnown &= snapshot.RepeatKnown;
                state.Icon = snapshot.RepeatMode == "track" ? "repeatone" : "spotifyrepeat";
                break;
            case "like":
                state.Active = snapshot.TrackId.Length > 0 && liked;
                state.StateKnown &= !snapshot.TrackId.StartsWith("local:", StringComparison.Ordinal);
                break;
            case "playpause":
            case "":
                state.Active = snapshot.Playing;
                state.Icon = snapshot.Playing ? "pause" : "play";
                break;
            case "play":
                state.Source = "spotify-web-api";
                state.StateKnown &= snapshot.ContextKnown;
                VirtualDeckAction? action = key.Actions.FirstOrDefault(action =>
                    action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase));
                string? uri = action == null ? null : PlayableUri(action.GetSetting("uri"));
                state.Active = snapshot.Playing && uri != null
                    && uri.Equals(snapshot.Context, StringComparison.OrdinalIgnoreCase);
                break;
            case "volume":
            case "volumeup":
            case "volumedown":
                state.Source = "spotify-web-api";
                state.Quality = snapshot.VolumeQuality;
                state.ObservedAt = snapshot.VolumeObservedAt;
                state.StateKnown = snapshot.Volume >= 0 && snapshot.VolumeQuality == "confirmed";
                state.Enabled = snapshot.VolumeSupported && snapshot.Volume >= 0;
                if (snapshot.Volume >= 0) state.Level = Math.Clamp(snapshot.Volume / 100.0, 0, 1);
                break;
        }
        return state;
    }
}
