namespace ScreenBridge.Protocol;

/// <summary>Orders observations at their start, not at their async completion.</summary>
public sealed class VirtualDeckStateFlow
{
    public sealed record Read(string ButtonId, long Generation, long Sequence,
        DateTimeOffset ObservedAt, bool DuringCommand);

    private sealed class Slot
    {
        public long Generation, Accepted;
        public int Commands;
    }

    public sealed class Command : IDisposable
    {
        private VirtualDeckStateFlow? _owner;
        private readonly string _buttonId;
        internal Command(VirtualDeckStateFlow owner, string buttonId)
        { _owner = owner; _buttonId = buttonId; }
        public void Dispose()
        {
            VirtualDeckStateFlow? owner = Interlocked.Exchange(ref _owner, null);
            if (owner == null) return;
            lock (owner._gate)
            {
                Slot slot = owner.Get(_buttonId);
                slot.Commands--;
                slot.Generation++;
            }
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _session = Guid.NewGuid().ToString("N");
    private long _sequence;

    private Slot Get(string buttonId)
    {
        if (!_slots.TryGetValue(buttonId, out Slot? slot)) _slots.Add(buttonId, slot = new());
        return slot;
    }

    public Read BeginRead(string buttonId)
    {
        lock (_gate)
        {
            Slot slot = Get(buttonId);
            return new(buttonId, slot.Generation, ++_sequence, DateTimeOffset.UtcNow, slot.Commands != 0);
        }
    }

    public Command BeginCommand(string buttonId)
    {
        lock (_gate)
        {
            Slot slot = Get(buttonId);
            slot.Generation++;
            slot.Commands++;
            return new(this, buttonId);
        }
    }

    public bool Stamp(VirtualDeckState state, Read read, string source)
    {
        lock (_gate)
        {
            Slot slot = Get(read.ButtonId);
            if (read.DuringCommand || slot.Commands != 0 || read.Generation != slot.Generation
                || read.Sequence <= slot.Accepted || state.ButtonId != read.ButtonId) return false;
            slot.Accepted = read.Sequence;
            state.StateSession = _session;
            state.Sequence = read.Sequence;
            state.ObservedAt ??= read.ObservedAt;
            state.Source = state.Source.Length > 0 ? state.Source : source;
            if (!state.Enabled) { state.StateKnown = false; state.Quality = "unavailable"; }
            else if (!state.StateKnown && state.Quality == "confirmed") state.Quality = "unknown";
            if (state.Quality != "confirmed") state.StateKnown = false;
            return true;
        }
    }
}

/// <summary>A receiver is pinned to its connection; restart requires a new gate.</summary>
public sealed class VirtualDeckStateOrder
{
    private string _session = "";
    private readonly Dictionary<string, long> _sequences = new(StringComparer.OrdinalIgnoreCase);
    public bool Accept(VirtualDeckState state)
    {
        // Legacy senders are accepted only until a versioned stream starts.
        if (state.StateSession.Length == 0) return _session.Length == 0 && state.Sequence == 0;
        if (state.Sequence <= 0 || _session.Length > 0 && state.StateSession != _session) return false;
        string key = state.ButtonId.Length == 0 ? ":profile" : state.ButtonId;
        if (_sequences.TryGetValue(key, out long previous) && state.Sequence <= previous) return false;
        _session = state.StateSession;
        _sequences[key] = state.Sequence;
        return true;
    }
}
