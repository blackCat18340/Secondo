using System.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    private sealed record SeekConfirmation(string Identity, double Position, long Expires);
    private static SeekConfirmation? _seekConfirmation;

    private static void ConfirmSeekCommand(System.Text.Json.JsonElement player, int target)
    {
        if (!player.TryGetProperty("item", out var item) || !item.TryGetProperty("duration_ms", out var length)
            || !length.TryGetInt32(out int duration) || duration <= 0) return;
        Volatile.Write(ref _seekConfirmation, new(Track(item) + "\n" + Artist(item), target / (double)duration,
            Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency));
    }

    private static SpotifySnapshot ReconcileSeek(SpotifySnapshot snapshot)
    {
        SeekConfirmation? pending = Volatile.Read(ref _seekConfirmation);
        if (pending == null) return snapshot;
        if (pending.Identity != snapshot.Title + "\n" + snapshot.Artist || Math.Abs(snapshot.Progress - pending.Position) <= .02)
        {
            Interlocked.CompareExchange(ref _seekConfirmation, null, pending);
            return snapshot;
        }
        if (Stopwatch.GetTimestamp() >= pending.Expires)
        {
            Interlocked.CompareExchange(ref _seekConfirmation, null, pending);
            return snapshot with { Quality = "stale" };
        }
        // Keep the provider's actual position. Only the view draws the requested
        // position; accepting PUT does not confirm that the player sought.
        return snapshot with { Quality = "pending" };
    }

    private sealed record RepeatConfirmation(string Mode, long Expires);
    private static RepeatConfirmation? _repeatConfirmation;
    internal static bool LocalCommandPending => PlaybackGate.CurrentCount == 0;
    internal static bool PlaybackCommandInFlight => SpotifyBroker.CommandPending;

    private static void ConfirmRepeatCommand(string mode) => Volatile.Write(ref _repeatConfirmation,
        new(mode, Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency));

    private static bool CloudConfirmationPending =>
        Volatile.Read(ref _seekConfirmation) is { } seek && Stopwatch.GetTimestamp() < seek.Expires
        || Volatile.Read(ref _repeatConfirmation) is { } repeat && Stopwatch.GetTimestamp() < repeat.Expires;

    private static string ReconcileRepeat(string actual)
    {
        RepeatConfirmation? pending = Volatile.Read(ref _repeatConfirmation);
        if (pending == null) return actual;
        if (actual == pending.Mode || Stopwatch.GetTimestamp() >= pending.Expires)
        {
            Interlocked.CompareExchange(ref _repeatConfirmation, null, pending);
            return actual;
        }
        // Retain the requested mode while reconciliation is pending. This is
        // command intent, not a confirmed reading; the snapshot marks it so.
        return pending.Mode;
    }
}
