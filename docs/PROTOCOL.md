# Secondo Wire Protocol

Applies to **Secondo 1.1.0** (Android version code **86**).
See [GitHub Releases](https://github.com/blackCat18340/Secondo-Release/releases). Product and protocol versions
are independent.

Secondo uses the same 32-byte packet framing for USB and Wi-Fi control
traffic. USB also carries encoded video in that stream. Wi-Fi keeps control
and input on TCP and sends authenticated video frames through a separate UDP
protocol.

All integers are little-endian unless stated otherwise. The current control
protocol version is `1`; the current network video protocol version is `2`.

## Control Packet

Each packet starts with this header:


| Offset | Size | Field                                      |
| ------ | ---- | ------------------------------------------ |
| 0      | 4    | Magic, ASCII `SBG1`                        |
| 4      | 2    | Protocol version (`1`)                     |
| 6      | 2    | Packet type                                |
| 8      | 4    | Flags                                      |
| 12     | 4    | Wire payload length                        |
| 16     | 8    | Monotonically increasing sequence          |
| 24     | 8    | Sender monotonic timestamp in microseconds |


The maximum plaintext payload is 16 MiB. Sequence numbers begin at zero in
each direction for every connection.


| Value | Name                | Direction          | Payload                                           |
| ----- | ------------------- | ------------------ | ------------------------------------------------- |
| 1     | `Hello`             | Windows to Android | UTF-8 JSON                                        |
| 2     | `Capabilities`      | Android to Windows | UTF-8 JSON                                        |
| 3     | `VideoConfig`       | Windows to Android | UTF-8 JSON                                        |
| 4     | `VideoFrame`        | Windows to Android | One Annex-B H.264 or HEVC access unit on USB only |
| 5     | `PairingRequired`   | Android to Windows | UTF-8 JSON                                        |
| 6     | `PairingConfirm`    | Windows to Android | UTF-8 JSON                                        |
| 7     | `PairingResult`     | Android to Windows | UTF-8 JSON                                        |
| 8     | `TouchFrame`        | Android to Windows | Compact touch-contact frame                       |
| 9     | `StreamFeedback`    | Android to Windows | UTF-8 JSON                                        |
| 10    | `TimeSync`          | Bidirectional      | Three 64-bit monotonic timestamps                 |
| 11    | `UpdatePackage`     | Windows to Android | Signed Secondo APK                           |
| 12    | `UpdateResult`      | Android to Windows | UTF-8 JSON                                        |
| 14    | `TouchpadContacts`  | Android to Windows | Raw touchpad contact frame                        |
| 15    | `TouchpadFeedback`  | Windows to Android | Confirmed touchpad action                         |
| 16    | `SessionEnd`        | Windows to Android | Empty payload                                     |
| 17    | `MediaConfig`       | Windows to Android | UTF-8 JSON                                        |
| 18    | `MediaChunk`        | Windows to Android | Raw media bytes                                   |
| 19    | `MediaCommit`       | Windows to Android | Empty payload                                     |
| 20    | `MediaResult`       | Android to Windows | UTF-8 JSON                                        |
| 21    | `MediaMetrics`      | Windows to Android | UTF-8 JSON                                        |
| 22    | `VirtualDeckConfig` | Windows to Android | UTF-8 JSON                                        |
| 23    | `VirtualDeckEvent`  | Android to Windows | UTF-8 JSON                                        |
| 24    | `VirtualDeckResult` | Android to Windows | UTF-8 JSON                                        |
| 25    | `VirtualDeckState`  | Windows to Android | UTF-8 JSON                                        |


Flag bit 0 marks an IDR/keyframe. UDP network video additionally uses bit 31
to mark parity shards.

## USB Transport

USB creates a dedicated ADB forward from a Windows loopback TCP port to the
receiver's Android `localabstract` socket. Handshake, configuration, video,
touch, and pairing packets use the control packet format directly. Every
active stream owns a separate forwarding rule and Android serial.

`VideoConfig` contains `mime`, `width`, `height`, `fps`, `bitrate`, `annexB`,
and the optional boolean `lowLatencyMode` (default `false` selects the 3-frame
pacing queue; `true` selects the 2-frame low-latency queue). H.264 SPS/PPS or
HEVC VPS/SPS/PPS are repeated in-band before every IDR.

## Wi-Fi Discovery

Windows broadcasts:

```text
SECONDO_DISCOVER_V2 <random nonce>
```

to UDP port `28182`. Android returns JSON containing protocol `2`, the same
nonce, its stable device identity and display capabilities, and its TCP
control port. It also reports `versionCode`, `versionName`,
`networkUpdateVersion`, and `virtualDeckProtocol`. Windows accepts only
responses that contain the
request nonce and merges USB and Wi-Fi entries that share the same device
identity.

## Wi-Fi Pairing and Session Security

The first Wi-Fi pairing uses ephemeral ECDH over NIST P-256. Both endpoints
derive keys with HKDF-SHA256 from the ECDH shared secret and a transcript that
binds:

- Host and device identities
- Host and device 256-bit nonces
- Both encoded ephemeral public keys

The displayed six-digit short-authentication string is derived independently
on both endpoints from that transcript. The Windows confirmation includes an
HMAC proof. After the Android user approves the request, Android returns a
random 256-bit pairing token encrypted with AES-256-GCM plus a separate result
proof. Remember choices remain independent on Windows and Android.

A remembered Wi-Fi session authenticates the stored pairing token through
HMAC proofs. Windows sends a fresh nonce and HMAC host proof. Android verifies
it, returns a fresh nonce and HMAC device proof, and both endpoints derive
three independent 256-bit session keys with HKDF-SHA256:

- Windows-to-Android control
- Android-to-Windows control
- UDP video

After `Capabilities`, control payloads are encrypted with AES-256-GCM. The
32-byte packet header is authenticated as associated data. The 96-bit nonce is
four zero bytes followed by the packet sequence. Direction-specific keys make
the nonce space independent in each direction.

The cryptographic scheme identifiers are:

```text
sb-ecdh-p256-aes256-gcm-v2
sb-psk-aes256-gcm-v2
```



## Wi-Fi Receiver Update

An updater-capable receiver accepts a `Hello` packet with purpose `update`
after pairing has been established. The session uses the same bidirectional
HMAC authentication and fresh AES-256-GCM keys as a streaming session.
Windows sends the APK embedded in its installation as `UpdatePackage`, and
Android returns `UpdateResult` after validating and staging it.

Android accepts only a newer APK with the Secondo package name and the
same signing certificate as the installed receiver. The Android package
installer always requires device-user approval before replacing the app.

## Wi-Fi Video

One H.264 or HEVC access unit is authenticated and encrypted with AES-256-GCM
before fragmentation. Encrypting once per frame keeps cryptographic setup off the
per-datagram path while authenticating the complete frame and its metadata.
The 96-bit nonce is the 32-bit frame ID followed by the 64-bit random session
ID.

The frame associated data contains:


| Offset | Size | Field                            |
| ------ | ---- | -------------------------------- |
| 0      | 4    | Network video magic              |
| 4      | 2    | Network video version            |
| 6      | 2    | Reserved                         |
| 8      | 8    | Session ID                       |
| 16     | 4    | Frame ID                         |
| 20     | 4    | Plaintext frame length           |
| 24     | 8    | Sender timestamp in microseconds |
| 32     | 4    | Frame flags                      |
| 36     | 2    | Fragment count                   |
| 38     | 2    | Reserved                         |


The encrypted frame is divided into 1,156-byte data shards. Each UDP datagram
is at most 1,200 bytes and begins with this 44-byte header:


| Offset | Size | Field                                          |
| ------ | ---- | ---------------------------------------------- |
| 0      | 4    | Magic, ASCII `SBN1`                            |
| 4      | 2    | Version (`2`)                                  |
| 6      | 2    | Header size (`44`)                             |
| 8      | 8    | Random session ID                              |
| 16     | 4    | Frame ID                                       |
| 20     | 4    | Plaintext frame length                         |
| 24     | 8    | Sender timestamp in microseconds               |
| 32     | 2    | Data fragment index, or block start for parity |
| 34     | 2    | Total data fragment count                      |
| 36     | 4    | Frame flags                                    |
| 40     | 1    | Data shards in this block                      |
| 41     | 1    | Parity shards in this block                    |
| 42     | 1    | Local data or parity shard index               |
| 43     | 1    | Reserved                                       |


The sender groups up to 16 data shards and creates between one and four
systematic Reed-Solomon parity shards over GF(256). The initial target is two
parity shards per full block. Receiver loss, recovery, queue, and jitter
feedback adjusts that target while sender pacing distributes datagrams across
the frame budget.

Android keeps a small ordered set of incomplete frames. It waits between 2 and
8 milliseconds, based on the configured FPS, for reordering and recovery.
After an unrecoverable loss or authentication failure, the receiver drops the
frame, requests an IDR, and resumes decoder submission from the requested IDR.

### Stream Feedback (`StreamFeedback`)

The receiver periodically sends a JSON `StreamFeedback` packet over the
encrypted TCP control channel so the Host can adjust FEC parity, pacing, and
capture cadence:

- **Transport & recovery**: `receivedFragments`, `lostFragments`,
  `recoveredFragments`, `droppedFrames`, `queueDrops`, `jitterP95Us`,
  `assemblyP95Us`, `requestKeyFrame`, `senderTimestampUs`, `readyTimestampUs`.
- **Decoder & pipeline timing**: `decoderName`, `inputLatencyUs`,
  `decodeLatencyUs`, `presentLatencyUs`.
- **Playout telemetry (`playout` object)**: `feedbackEpoch`, `feedbackSeq`,
  `recommendedRatePpm` (clamped by the Host to `[-1000, +1000]` ppm for
  crystal-rate matching against the panel's true refresh period),
  `conservationValid`, `decodedOutputFrames`, `releasedOutputFrames`,
  `droppedOutputFrames`, `overwrittenOutputFrames`, `lateDroppedOutputFrames`,
  `ageDroppedOutputFrames`, `lifecycleDiscardedFrames`, `releaseFailedFrames`,
  `queueUnderflows`, `recoveryEvents`, `rebufferEvents`,
  `effectiveTargetBufferUs`, and `schedulerState`.

The Host accepts `recommendedRatePpm` only when `(feedbackEpoch, feedbackSeq)`
advances monotonically, and resets rate adjustment back to `0` if feedback
becomes stale.

## Touch Frame

`TouchFrame` starts with an action byte (`0` down, `1` move, `2` up,
`3` cancel), the changed contact ID (`255` for move or cancel), and a
little-endian 16-bit contact count.

Each contact is eight bytes: ID, reserved, normalized X, normalized Y, and
pressure. Coordinates use the full unsigned 16-bit range and pressure uses
`0..1024`. At most ten contacts are sent.

## Touchpad Contact Frame

Touchpad capability version 4 uses `TouchpadContacts`. The six-byte header
contains the action, changed contact ID, little-endian 16-bit scan time,
contact count, and one reserved byte. Actions and changed-contact rules match
`TouchFrame`. Scan time uses 100-microsecond units and wraps at 16 bits.

Each contact is ten bytes: a stable ID from `0..4`, flags, physical X,
physical Y, contact width, contact height, and pressure. Flag bit 0 is
confidence; a cleared bit marks a probable palm. Coordinates, width, and
height use hundredths of an inch, and pressure uses `0..1024`. Down and up
frames include the changed contact. Historical Android samples are sent in
order as move frames.

`TouchpadFeedback` contains one byte. Values 1, 2, and 3 confirm a click,
drag latch, or multi-finger gesture. Android produces haptic feedback only
after this confirmation, so tactile feedback matches the action accepted by
Windows.

`SessionEnd` closes an authorized display, touchpad, media panel, or Virtual
Deck session.
The Android receiver immediately releases its active resources and returns to
the waiting state.

## Media Panel Transfer

A media panel uses the USB control stream with `Hello.purpose` set to
`media`. The hello descriptor contains the panel name, the canvas
orientation, the target size, and a `layers` array. Each layer carries its
MIME type, byte length, SHA-256 hash, and its geometry: `centerX`/`centerY`
place the layer centre as a share of the canvas, `width` is a share of the
canvas **width** only, and `cover` fills the canvas and crops instead. A
layer's height is derived from the decoded asset's own proportions, so
turning the panel never stretches anything. A layout holds at most 12
layers, drawn bottom first.

Android reports media protocol version `2`, `mediaFonts: 1` when it accepts
bundled layout fonts, and, in `Capabilities`, a `mediaCachedHashes` array
naming the assets it already holds. Version `1` receivers understand only a
single file and are refused with a message asking the user to update the
Android app.

`MediaConfig` carries `name`, `orientation`, `designAspect` (the reference
aspect ratio used by the receiver to fit layers and widgets consistently across
screen ratios), `backgroundColor`, `layers` (with per-layer `cached`, `fit`,
`opacity`, and `rotation` fields), `widgets`, and (when `mediaFonts >= 1`)
`fonts` (`family`, `mime`, `length`, `sha256`, `cached`). Windows then sends
each uncached layer and font in declared order as ordered `MediaChunk` packets
followed by an empty `MediaCommit`; the receiver counts commits against the
uncached entries in that same order. Android accepts JPG, PNG, GIF, WebP, MP4,
and WebM files up to 512 MiB each, verifies every entry's length and SHA-256
hash, activates the whole composition at once, and returns a single
`MediaResult`. Assets and fonts are cached by content hash, so an asset shared
between layouts transfers only once. `SessionEnd` closes the media panel
session and returns the receiver to its waiting state.

A layout may also carry monitoring widgets, which name the hardware readings
they display rather than referencing a file. When at least one non-text widget
is present, Windows sends `MediaMetrics` once a second for as long as the panel
runs:

```json
{ "timestamp": 1758000000000, "values": { "cpu.usage": 42.0, "gpu.temperature": 67.0 } }
```

`values` carries only the metrics that could actually be read. A key is absent
whenever the machine does not expose that sensor, the reading failed, or the
user declined the elevation prompt the CPU temperature, power, clock, and
storage metrics require; the receiver draws an em dash for anything missing. A
panel whose sensors are entirely unavailable still runs and still shows its
layout - monitoring never ends a session, and a stale reading is never
repeated.

## Virtual Deck

The receiver must advertise `virtualDeckStateVersion: 1` in addition to the
layout protocol version. State packets include `stateSession` (connection
epoch), a positive `sequence`, `source`, `quality`, and `observedAt` (UTC).
Sequences are checked per button, with profile changes using a separate slot.
Once an epoch is established, older/duplicate sequences, a different epoch,
and unversioned updates are rejected until the connection is replaced.
Receiver wall clocks are not used for ordering.

`quality` is `confirmed`, `pending`, `unknown`, `stale`, or `unavailable`.
Only enabled, known, confirmed states produce an ON/OFF indication. Pending
shows `…`; unknown/stale/unavailable shows `—`. Local press and seek previews
do not change the underlying confirmed state. Producer-side read generations
prevent a pre-command asynchronous read from overwriting a newer command.



A Virtual Deck connection uses `Hello.purpose` set to `deck`. Android returns
`virtualDeckProtocol: 3` in `Capabilities`, along with
`virtualDeckColorPicker: true` when it supports inline RGB controls and
`virtualDeckTrackList: true` when it supports Spotify track lists. Windows then sends one
`VirtualDeckConfig` document containing the grid size, profiles, pages,
buttons, and referenced key images. A profile may name a Windows application;
the Host sends a profile state change when that application becomes the
foreground process. Each button carries a globally stable ID, grid position
and span, optional title, normal and active appearance, pinned state, and an
action list. An action may include a delay, a condition, and `press` set to
`single` (the default), `double`, or `long`. Grid dimensions are bounded by the
shared layout model to 1–100 columns and rows. The layout's `keyScale` affects
the Windows desktop overlay only; Android and the editor use their own sizing.

The optional layout `displayLanguage` field is `en-US` or `zh-TW`. Windows
sets it from the selected app language; the Host uses it for built-in device
state labels. Layouts without the field default to English.

A button's `icon` is either the name of a built-in glyph or `asset:<id>`,
naming an entry in the config's `assets` array:

```json
{ "id": "…", "mime": "image/png", "length": 8192, "sha256": "…", "cached": false }
```

Images follow the config in declared order, each streamed as `MediaChunk`
packets terminated by an empty `MediaCommit` - the same pair the media panel
uses, since to the transport they mean only "here are bytes" and "that is all
of them", and a deck session carries no media of its own. Anything the
receiver already holds is marked `cached` and skipped by both sides. The cache
is keyed on content hash alone and shared with media panel assets, so one
picture used across several keys, several decks, or a media panel transfers
once. Android accepts the layout with a `VirtualDeckResult` once every image
has arrived, and only then does the session become ready.

Deck capabilities include `mediaCachedHashes`, just as Media Panel capabilities do.
The receiver follows each config asset's `cached` flag for the entire transfer,
including when identical content appears under different asset IDs. A cache entry
created during this transfer does not change the declared packet order. Windows
reads `VirtualDeckResult` while sending images so a receiver's rejection reason
is preserved even if the connection closes before the image upload completes.

The local layout's asset library contains both key images and soundboard clips.
The Host verifies their declared format, file size, and SHA-256 before activation.
Only referenced images enter `VirtualDeckConfig.assets` and the image transfer;
soundboard clips are played by Windows when their button action runs. Effects
are also mixed into the selected original microphone through its APO.
Per-action `settings.volume` is a percentage from 0 to 200. The soundboard
master and microphone selection are computer-local audio settings, not
receiver configuration or microphone audio sent over the Deck connection.

Pressing a control sends a `VirtualDeckEvent` with the button ID, a `press`
event, and its new toggle state. Double and long presses use `event: "double"`
and `event: "long"`; the normal `press` event selects the `single` action group.
The Host resolves that ID against its own copy of the layout and executes the
matching actions. If a double/long group has no assigned actions, the executor
falls back to the single group. Built-in actions cover
hotkeys, text, application, file and URL launching, media and volume keys,
system actions, sound, HTTP webhooks, OBS WebSocket requests, and delays;
retained Secondo Deck plugins can add more. The plugin manager button is
currently hidden in the UI, and DRM-protected Marketplace packages are
unsupported.
Page and back actions are local to the receiver.

Controls declare `control` as `key`, `dial`, `fader`, `color`, or `trackList`. A fader or
dial sends `{ "buttonId": "…", "event": "level", "level": 73 }`, with a
level from 0 to 100. An RGB picker sends
`{ "buttonId": "…", "event": "color", "color": "#FF00A0" }` during dragging,
at most once every 80 ms, and sends the final changed value on release.
The Host keeps only the latest pending value for each control, so slow devices
do not accumulate stale colours. It validates the button's control type and its
configured RGB capability before executing the selection. RGB buttons default
to a 2 x 2 span; both colour and colour-temperature controls use the selected
colour for the key border. Colour-temperature controls carry their supported
`minimum` and `maximum` in kelvin.

Lights exposing both RGB and colour temperature may also offer a `lightMode`
toggle. Switching to white restores the white temperature; switching to RGB
restores the last RGB colour. In known white mode the RGB control receives
`enabled: false`; both receivers disable input and dim its face.

A `trackList` control carries `trackFontSize` (10–36), `trackCoverSize`
(24–80), and `trackShowArtist`. Its `VirtualDeckState.trackList` contains
`contextId`, `rows`, `hasMore`, `message`, and `error`. The opaque `contextId`
changes with the Windows Spotify player's playback context; receivers reset
scrolling when it changes. Lists follow the active playlist automatically or
use the current queue when playback has no playlist context. Each row contains an opaque `id`,
`title`, `artist`, HTTPS `imageUrl`, and `current`, `playing`, `next`, and
`enabled` flags. Receivers cache Spotify CDN thumbnails and preserve their
scroll position when playback state changes.
Receivers highlight the row with both `current` and `playing` set, without
visible state labels. They request the next page near the bottom of the list,
once per row set until more rows arrive or the user scrolls away and returns.

Selecting a row sends `{ "buttonId": "…", "event": "track", "trackId": "…" }`.
The Host resolves the row ID against its cached queue or playlist and targets
the local Windows Spotify player. Playlist selections validate the original
item position before playback. `trackId: "more"` requests the next playlist
page. Track URIs, OAuth tokens, and executable commands are not accepted from
the receiver. Playlist rows do not predict the next track when shuffle may
change the order; the queue source uses Spotify's reported next item.

`VirtualDeckState` can select a profile or update a button's enabled, active,
title, built-in icon, Base64 PNG icon, and colour fields. `level` reports the
current fader position from 0 to 1, or -1
when unavailable. Toggle controls use green/red borders and ON/OFF labels.
Packet writes are serialized, so profile monitoring, system-state monitoring, plugin results,
and the input loop may update the receiver concurrently without interleaving
wire frames.
