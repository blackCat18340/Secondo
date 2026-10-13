import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { createProbe, readState } from "./read-state.mjs";

let cloudRequests = 0;
const forbidden = () => { cloudRequests++; throw new Error("Network/playback mutation is forbidden in this read-only probe."); };
const events = new EventEmitter();
const item = { uri: "spotify:track:same", uid: "item-1", name: "Same song", artists: [{ name: "Artist" }] };
const state = { item, hasContext: true, context: { uri: "spotify:playlist:first" }, isPaused: false, repeat: 1, shuffle: false };
const spicetify = { Player: { data: state, origin: { _events: events }, play: forbidden, next: forbidden },
    CosmosAsync: { get: forbidden, post: forbidden }, Queue: { track: item, nextTracks: [], prevTracks: [], queueRevision: "r1" } };
const messages = [];
const probe = createProbe(spicetify, value => messages.push(value), "connection-a");
probe.start(); probe.start();
assert.equal(events.listenerCount("update"), 1);
assert.equal(messages.length, 1);
assert.equal(messages[0].repeatMode, "context");
const switched = { ...state, context: { uri: "spotify:playlist:not-on-a-button" } };
spicetify.Player.data = switched;
events.emit("update", { data: switched });
await Promise.resolve();
assert.equal(messages.at(-1).contextUri, switched.context.uri);
assert.equal(messages.at(-1).track.uri, item.uri); // Same song; no songchange required.
spicetify.Queue = { ...spicetify.Queue, queueRevision: "r2", nextTracks: [
    { contextTrack: { ...item, uid: "duplicate-1" } }, { contextTrack: { ...item, uid: "duplicate-2" } }] };
events.emit("update", { data: switched });
await Promise.resolve();
assert.equal(messages.at(-1).queueRevision, "r2");
assert.deepEqual(messages.at(-1).next.map(row => row.uid), ["duplicate-1", "duplicate-2"]);
const count = messages.length;
events.emit("update", { data: switched }); events.emit("update", { data: switched });
await Promise.resolve();
assert.equal(messages.length, count); // Duplicate full states and bursts coalesce.
spicetify.Queue.track = { ...item, uid: "previous-current" };
assert.equal(readState(spicetify).queueKnown, false);
assert.equal(readState(spicetify).queueRevision, "");
spicetify.Player.data = { ...switched, repeat: 2 };
probe.refresh();
assert.equal(messages.at(-1).repeatMode, "track"); // Never flips through OFF.
assert.equal(readState({ Player: { data: null }, Queue: null }).playing, null);
assert.equal(readState({ Player: { data: {} }, Queue: null }).repeatMode, null);
assert.deepEqual(messages.map(message => message.sequence), messages.map((_, index) => index + 1));
probe.stop();
assert.equal(events.listenerCount("update"), 0);
events.emit("update", { data: state });
await Promise.resolve();
assert.equal(messages.length, count + 1);
assert.equal(cloudRequests, 0);
const stoppedCount = messages.length;
probe.start();
events.emit("update", { data: null });
await Promise.resolve();
assert.equal(messages.at(-1).playing, null); // Explicit null must not restore the previous Player.data.
assert.equal(messages.at(-1).track, null);
assert.equal(messages.length, stoppedCount + 2);
probe.stop();
assert.throws(() => createProbe({ Player: {} }, forbidden, "connection"), /unavailable/);
console.log("PASS: read-only full-state probe; same-song context, queue revisions, duplicate UIDs, ordering, unknown modes, teardown. Web API requests: 0.");
