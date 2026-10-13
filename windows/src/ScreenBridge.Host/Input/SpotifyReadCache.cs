using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace ScreenBridge.Host.Input;

/// <summary>Coalesces reads, optionally backs off failures, and never caches cancellation.</summary>
internal sealed class SpotifyReadCache<T>(int capacity = 128, Func<T, bool>? cacheWhen = null,
    Func<T, TimeSpan>? cacheMaxAge = null, Func<Exception, TimeSpan>? failureDelay = null)
{
    private sealed class Entry
    {
        internal T Value = default!;
        internal long Updated;
        internal long Generation = -1;
        internal long Version, StoredVersion;
        internal DateTimeOffset ObservedAt;
        internal Flight? Pending;
        internal ExceptionDispatchInfo? Error;
        internal long ErrorAt, ErrorGeneration, ErrorVersion;
        internal TimeSpan ErrorDelay;
    }

    private sealed class Flight(long generation, long version)
    {
        internal readonly long Generation = generation, Version = version;
        internal readonly TaskCompletionSource<T> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Cancellation = new();
        internal int Readers;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private long _generation;

    internal void Invalidate() => Interlocked.Increment(ref _generation);

    internal void Invalidate(Func<string, bool> matches)
    {
        lock (_sync)
            foreach (var pair in _entries)
                if (matches(pair.Key)) pair.Value.Version++;
    }

    internal DateTimeOffset? ObservedAt(string key)
    {
        lock (_sync) return _entries.TryGetValue(key, out Entry? entry) && entry.Updated != 0 ? entry.ObservedAt : null;
    }

    // A completed reader may belong to a retired flight. Its caller must
    // publish the accepted entry, not the obsolete response it received.
    // No age check: even a just-read null response is a valid observation.
    internal bool TryReadCurrent(string key, out T value, out DateTimeOffset observedAt)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out Entry? entry) && entry.Updated != 0
                && entry.Generation == Interlocked.Read(ref _generation)
                && entry.StoredVersion == entry.Version)
            {
                value = entry.Value;
                observedAt = entry.ObservedAt;
                return true;
            }
        }
        value = default!;
        observedAt = default;
        return false;
    }

    // A verified command response is also the next observer's reading. Retire
    // older flights so they cannot replace it when they eventually complete.
    internal void Store(string key, T value, DateTimeOffset observedAt)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                Trim(Math.Max(1, capacity) - 1);
                _entries.Add(key, entry = new());
            }
            entry.Version++;
            entry.Value = value;
            entry.Updated = Stopwatch.GetTimestamp();
            entry.ObservedAt = observedAt;
            entry.Generation = Interlocked.Read(ref _generation);
            entry.StoredVersion = entry.Version;
            entry.Error = null;
        }
    }

    internal bool TryRead(string key, TimeSpan maxAge, out T value)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out Entry? entry)
                && entry.Generation == Interlocked.Read(ref _generation)
                && entry.StoredVersion == entry.Version && entry.Updated != 0
                && IsFresh(entry, maxAge))
            {
                value = entry.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    internal Task<T> ReadAsync(string key, TimeSpan maxAge,
        Func<Task<T>> fetch, CancellationToken cancellationToken) =>
        ReadAsync(key, maxAge, _ => fetch(), cancellationToken);

    internal async Task<T> ReadAsync(string key, TimeSpan maxAge,
        Func<CancellationToken, Task<T>> fetch, CancellationToken cancellationToken,
        bool supersedePending = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entry entry;
        Flight flight;
        bool start = false;
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out entry!))
            {
                Trim(Math.Max(1, capacity) - 1);
                _entries.Add(key, entry = new());
            }
            long generation = Interlocked.Read(ref _generation);
            if (maxAge > TimeSpan.Zero && entry.Updated != 0 && entry.Generation == generation
                && entry.StoredVersion == entry.Version && IsFresh(entry, maxAge))
                return entry.Value;
            if (entry.Error != null && entry.ErrorGeneration == generation && entry.ErrorVersion == entry.Version
                && Stopwatch.GetElapsedTime(entry.ErrorAt) < entry.ErrorDelay)
                entry.Error.Throw();
            bool matchingPending = entry.Pending is { } pending && pending.Generation == generation && pending.Version == entry.Version
                && !pending.Result.Task.IsCompleted && !pending.Cancellation.IsCancellationRequested;
            if (matchingPending && !supersedePending)
                flight = entry.Pending!;
            else
            {
                // A user command may need a fresh answer without waiting for
                // a stalled background read. Retire that flight's cache
                // version; its existing readers still receive their result.
                if (matchingPending) entry.Version++;
                entry.Pending = flight = new(generation, entry.Version);
                start = true;
            }
            flight.Readers++;
        }
        if (start) _ = FetchAsync(entry, flight, fetch);
        try { return await flight.Result.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        finally
        {
            lock (_sync)
            {
                if (--flight.Readers == 0 && !flight.Result.Task.IsCompleted)
                    _ = flight.Cancellation.CancelAsync();
            }
        }
    }

    private bool IsFresh(Entry entry, TimeSpan maxAge)
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(entry.Updated);
        return elapsed < maxAge && (cacheMaxAge == null || elapsed < cacheMaxAge(entry.Value));
    }

    private async Task FetchAsync(Entry entry, Flight flight, Func<CancellationToken, Task<T>> fetch)
    {
        try
        {
            T value = await fetch(flight.Cancellation.Token).ConfigureAwait(false);
            flight.Cancellation.Token.ThrowIfCancellationRequested();
            if (cacheWhen?.Invoke(value) != false)
            {
                lock (_sync)
                {
                    if (flight.Generation == Interlocked.Read(ref _generation) && flight.Version == entry.Version)
                    {
                        entry.Value = value;
                        entry.Updated = Stopwatch.GetTimestamp();
                        entry.ObservedAt = DateTimeOffset.UtcNow;
                        entry.Generation = flight.Generation;
                        entry.StoredVersion = flight.Version;
                        entry.Error = null;
                    }
                }
            }
            flight.Result.TrySetResult(value);
        }
        catch (OperationCanceledException error) { flight.Result.TrySetCanceled(error.CancellationToken); }
        catch (Exception error)
        {
            TimeSpan delay = failureDelay?.Invoke(error) ?? TimeSpan.Zero;
            if (delay > TimeSpan.Zero)
                lock (_sync)
                    if (flight.Generation == Interlocked.Read(ref _generation) && flight.Version == entry.Version)
                    {
                        entry.Error = ExceptionDispatchInfo.Capture(error);
                        entry.ErrorAt = Stopwatch.GetTimestamp();
                        entry.ErrorGeneration = flight.Generation; entry.ErrorVersion = flight.Version;
                        entry.ErrorDelay = delay;
                    }
            flight.Result.TrySetException(error);
        }
        finally
        {
            lock (_sync)
            {
                if (entry.Pending == flight) entry.Pending = null;
                Trim(Math.Max(1, capacity));
            }
        }
    }

    private void Trim(int limit)
    {
        while (_entries.Count > limit)
        {
            var oldest = _entries.Where(pair => pair.Value.Pending == null)
                .OrderBy(pair => pair.Value.Updated).FirstOrDefault();
            if (oldest.Key == null) break;
            _entries.Remove(oldest.Key);
        }
    }
}

internal sealed class SpotifyRateLimitException(TimeSpan retryAfter, SpotifyApiLimit? limit = null)
    : InvalidOperationException(limit?.Description ?? $"Spotify is temporarily rate limiting ScreenBridge. Try again in {Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds))} seconds.")
{
    internal TimeSpan RetryAfter { get; } = retryAfter;
    internal SpotifyApiLimit? Limit { get; } = limit;
}
