// Read-only capability probe. Importing this module does not connect, install,
// patch Spotify, call Cosmos/Web API, or issue playback commands.
const text = value => typeof value === "string" ? value : "";
const track = value => {
    const item = value?.contextTrack ?? value?.track ?? value;
    if (!item || typeof item !== "object") return null;
    return {
        uri: text(item.uri), uid: text(item.uid),
        title: text(item.name) || text(item.metadata?.title),
        artist: Array.isArray(item.artists) ? item.artists.map(artist => text(artist.name)).filter(Boolean).join(", ")
            : text(item.metadata?.artist_name),
        artworkUrl: text(item.metadata?.image_url) || text(item.metadata?.image_small_url),
    };
};

export function readState(spicetify, state = spicetify.Player.data, maximumRows = 512) {
    if (!Number.isInteger(maximumRows) || maximumRows < 1 || maximumRows > 512)
        throw new Error("The queue observation budget must be between 1 and 512 rows.");
    let queue;
    try { queue = spicetify.Queue; } catch { queue = null; }
    const current = track(state?.item);
    const queuedCurrent = track(queue?.track);
    // Never combine a new player observation with the previous track's queue.
    const queueKnown = !!current?.uri && current.uri === queuedCurrent?.uri
        && !!current.uid && current.uid === queuedCurrent?.uid && !!text(queue?.queueRevision)
        && Array.isArray(queue?.nextTracks) && Array.isArray(queue?.prevTracks);
    const rows = values => values.slice(0, maximumRows).map(track).filter(item => item?.uri);
    return {
        track: current,
        contextUri: text(state?.context?.uri),
        contextKnown: !!state && typeof state.hasContext === "boolean" && (!state.hasContext || !!text(state.context?.uri)),
        playing: typeof state?.isPaused === "boolean" ? !state.isPaused : null,
        shuffle: typeof state?.shuffle === "boolean" ? state.shuffle : null,
        repeatMode: state?.repeat === 0 ? "off" : state?.repeat === 1 ? "context" : state?.repeat === 2 ? "track" : null,
        queueKnown,
        queueRevision: queueKnown ? text(queue.queueRevision) : "",
        queueTruncated: queueKnown && (queue.nextTracks.length > maximumRows || queue.prevTracks.length > maximumRows),
        next: queueKnown ? rows(queue.nextTracks) : [],
        previous: queueKnown ? rows(queue.prevTracks) : [],
    };
}

export function createProbe(spicetify, publish, epoch) {
    if (typeof epoch !== "string" || !epoch.length) throw new Error("A connection epoch is required.");
    const events = spicetify?.Player?.origin?._events;
    if (!events?.addListener || !events?.removeListener) throw new Error("Full player update events are unavailable.");
    let running = false, signature = "", sequence = 0, pending = false, lastState;
    const emit = state => {
        if (!running) return;
        const value = readState(spicetify, state);
        const nextSignature = JSON.stringify(value);
        if (signature === nextSignature) return;
        // Mark delivered only after the sink accepts it, so a failed sink can retry.
        publish({ schema: 1, source: "spotify-local-bridge", epoch, sequence: ++sequence,
            observedAt: new Date().toISOString(), ...value });
        signature = nextSignature;
    };
    const updated = event => {
        lastState = event && "data" in event ? event.data : spicetify.Player.data;
        if (pending) return;
        pending = true;
        queueMicrotask(() => { pending = false; emit(lastState); });
    };
    return {
        start() {
            if (running) return;
            running = true; signature = "";
            events.addListener("update", updated);
            emit(spicetify.Player.data);
        },
        stop() { if (running) events.removeListener("update", updated); running = false; },
        refresh() { emit(spicetify.Player.data); },
    };
}
