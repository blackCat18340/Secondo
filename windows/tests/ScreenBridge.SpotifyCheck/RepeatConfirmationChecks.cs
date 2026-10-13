using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task RepeatConfirmationChecksAsync()
    {
        _playing = true; _paused = false; _localActive = true; _phoneActive = false;
        string previousTitle = _trackTitle;
        _trackTitle = "Repeat confirmation song";
        SpotifyClient.NotifyPlaybackChanged();
        _repeatMode = "off"; _repeatLagReads = 0;
        await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, false);
        var action = Action("repeat", null);
        var key = new VirtualDeckButton { Action = "spotify", Value = "repeat", Actions = [action] };
        var context = await SpotifyClient.ExecuteAsync(action, CancellationToken.None);
        Check("first repeat press enables context repeat", context is { Active: true, Icon: "spotifyrepeat" });
        // Set lag after the initial read of context and before the track PUT
        // by the fixture's command handler, so its read endpoint reports OFF
        // briefly even though the write has succeeded.
        _lagAfterRepeatWrite = true;
        try
        {
            var track = await SpotifyClient.ExecuteAsync(action, CancellationToken.None);
            Check("second repeat press stays ON and uses the single-track icon", track is { Active: true, Icon: "repeatone" });
            var transient = await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, false);
            Check("stale OFF reading does not flash repeat OFF on the receiver", transient != null
                && SpotifyClient.StateForButton(key, transient, false) is { Active: true, Icon: "repeatone" });
            Check("accepted repeat intent remains pending until the player confirms it", transient is { Quality: "pending" }
                && !SpotifyClient.StateForButton(key, transient, false).StateKnown);
            _playing = false;
            var empty = await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, false);
            _playing = true;
            Check("transient empty playback response does not turn accepted single-track repeat OFF", empty is { Repeat: true, RepeatMode: "track" });
            Check("an empty read cannot confirm repeat intent", empty is { Quality: "pending" });
            var confirmed = await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, false);
            Check("single-track repeat is confirmed by the player", confirmed is { Repeat: true, RepeatMode: "track", Quality: "confirmed" });
        }
        finally { _lagAfterRepeatWrite = false; _repeatLagReads = 0; _trackTitle = previousTitle; }
        var off = await SpotifyClient.ExecuteAsync(action, CancellationToken.None);
        Check("third repeat press deliberately turns repeat OFF", off is { Active: false, Icon: "spotifyrepeat" });
    }
    private static bool _lagAfterRepeatWrite;
}
