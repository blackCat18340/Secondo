# Spotify full-state probe

This is an isolated, read-only adapter for an existing Spicetify player. It is not included in ScreenBridge's installed app, and importing it does not start anything. No Spotify client files are modified.

It observes the underlying player's `update` event. That event includes context changes even when the song URI stays the same; listening only for `songchange` misses those changes. The adapter also captures queue revisions and item UIDs, rejects queues belonging to a previous track, and emits ordered observations with a connection epoch. Missing playback modes remain unknown.

Run the mock checks from the repository root:

```powershell
node experiments/spotify-bridge/read-state.test.mjs
```

The checks use a fake player and queue. They do not demonstrate compatibility with the user's installed Spotify/Spicetify versions or prove direct selection of an existing recommendation item.

Production integration still needs an explicitly enabled, authenticated loopback transport, account pairing, reconnect handling, and a real-client test. This adapter has no playback command path. Queue item UIDs are observations, not permission to issue an unverified jump command.

Upstream interfaces inspected: [full player update](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/src/jsHelper/spicetifyWrapper/player-events.js) and [player/queue types](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/globals.d.ts).
