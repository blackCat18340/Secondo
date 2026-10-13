using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    private static readonly object LocalObservationGate = new();
    private static CancellationTokenSource? _localObservation;
    private static int _localObservers;
    private static readonly object ChangeSignalGate = new();
    private static TaskCompletionSource _changed = NewChangeSignal();
    private static TaskCompletionSource NewChangeSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // One native event waiter per backend, shared by all its visible decks.
    internal static IDisposable ObserveLocalChanges()
    {
        lock (LocalObservationGate)
        {
            if (_localObservers++ == 0)
            {
                _localObservation = new();
                _ = ObserveLocalChangesAsync(LocalMedia, _localObservation.Token);
            }
        }
        return new LocalObservationLease();
    }

    private sealed class LocalObservationLease : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (LocalObservationGate)
                if (--_localObservers == 0)
                {
                    _localObservation!.Cancel();
                    _localObservation.Dispose();
                    _localObservation = null;
                }
        }
    }

    private static async Task ObserveLocalChangesAsync(ISpotifyLocalMedia media, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await media.WaitForChangeAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                // Playback, repeat and timeline events must not invalidate
                // cloud metadata. The next read detects an actual new track.
                NotifyPlaybackChanged(invalidateApi: false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        { DiagnosticLog.Warning("SpotifyLocalEventsUnavailable", $"Local Spotify event notifications stopped: {error.GetType().Name}."); }
    }

    private static void SignalPlaybackChange()
    {
        TaskCompletionSource prior;
        lock (ChangeSignalGate) { prior = _changed; _changed = NewChangeSignal(); }
        prior.TrySetResult();
    }

    internal static async Task<bool> WaitForPlaybackChangeAsync(long revision, CancellationToken ct)
    {
        Task wait;
        lock (ChangeSignalGate)
        {
            if (revision != Interlocked.Read(ref _playbackRevision)) return true;
            wait = _changed.Task;
        }
        try { await wait.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false); return true; }
        catch (TimeoutException) { return false; }
    }
}
