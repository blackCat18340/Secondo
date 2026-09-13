# ScreenBridge Wire Protocol

ScreenBridge uses the same 32-byte packet framing for USB and Wi-Fi control
traffic. USB also carries encoded video in that stream. Wi-Fi keeps control
and input on TCP and sends authenticated video frames through a separate UDP
protocol.

All integers are little-endian unless stated otherwise. The current control
protocol version is `1`; the current network video protocol version is `2`.

## Control Packet

Each packet starts with this header:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | Magic, ASCII `SBG1` |
| 4 | 2 | Protocol version (`1`) |
| 6 | 2 | Packet type |
| 8 | 4 | Flags |
| 12 | 4 | Wire payload length |
| 16 | 8 | Monotonically increasing sequence |
| 24 | 8 | Sender monotonic timestamp in microseconds |

The maximum plaintext payload is 16 MiB. Sequence numbers begin at zero in
each direction for every connection.

| Value | Name | Direction | Payload |
| ---: | --- | --- | --- |
| 1 | `Hello` | Windows to Android | UTF-8 JSON |
| 2 | `Capabilities` | Android to Windows | UTF-8 JSON |
| 3 | `VideoConfig` | Windows to Android | UTF-8 JSON |
| 4 | `VideoFrame` | Windows to Android | One Annex-B H.264 or HEVC access unit on USB only |
| 5 | `PairingRequired` | Android to Windows | UTF-8 JSON |
| 6 | `PairingConfirm` | Windows to Android | UTF-8 JSON |
| 7 | `PairingResult` | Android to Windows | UTF-8 JSON |
| 8 | `TouchFrame` | Android to Windows | Compact touch-contact frame |
| 9 | `StreamFeedback` | Android to Windows | UTF-8 JSON |
| 10 | `TimeSync` | Bidirectional | Three 64-bit monotonic timestamps |
| 11 | `UpdatePackage` | Windows to Android | Signed ScreenBridge APK |
| 12 | `UpdateResult` | Android to Windows | UTF-8 JSON |
| 14 | `TouchpadContacts` | Android to Windows | Raw touchpad contact frame |
| 15 | `TouchpadFeedback` | Windows to Android | Confirmed touchpad action |
| 16 | `SessionEnd` | Windows to Android | Empty payload |
| 17 | `MediaConfig` | Windows to Android | UTF-8 JSON |
| 18 | `MediaChunk` | Windows to Android | Raw media bytes |
| 19 | `MediaCommit` | Windows to Android | Empty payload |
| 20 | `MediaResult` | Android to Windows | UTF-8 JSON |

Flag bit 0 marks an IDR/keyframe. UDP network video additionally uses bit 31
to mark parity shards.

## USB Transport

USB creates a dedicated ADB forward from a Windows loopback TCP port to the
receiver's Android `localabstract` socket. Handshake, configuration, video,
touch, and pairing packets use the control packet format directly. Every
active stream owns a separate forwarding rule and Android serial.

`VideoConfig` contains `mime`, `width`, `height`, `fps`, `bitrate`, and
`annexB`. H.264 SPS/PPS or HEVC VPS/SPS/PPS are repeated in-band before every
IDR.

## Wi-Fi Discovery

Windows broadcasts:

```text
SCREENBRIDGE_DISCOVER_V2 <random nonce>
```

to UDP port `28182`. Android returns JSON containing protocol `2`, the same
nonce, its stable device identity and display capabilities, and its TCP
control port. It also reports `versionCode`, `versionName`, and
`networkUpdateVersion`. Windows accepts only responses that contain the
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

Android accepts only a newer APK with the ScreenBridge package name and the
same signing certificate as the installed receiver. The Android package
installer always requires device-user approval before replacing the app.

## Wi-Fi Video

One H.264 or HEVC access unit is authenticated and encrypted with AES-256-GCM
before fragmentation. Encrypting once per frame keeps cryptographic setup off the
per-datagram path while authenticating the complete frame and its metadata.
The 96-bit nonce is the 32-bit frame ID followed by the 64-bit random session
ID.

The frame associated data contains:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | Network video magic |
| 4 | 2 | Network video version |
| 6 | 2 | Reserved |
| 8 | 8 | Session ID |
| 16 | 4 | Frame ID |
| 20 | 4 | Plaintext frame length |
| 24 | 8 | Sender timestamp in microseconds |
| 32 | 4 | Frame flags |
| 36 | 2 | Fragment count |
| 38 | 2 | Reserved |

The encrypted frame is divided into 1,156-byte data shards. Each UDP datagram
is at most 1,200 bytes and begins with this 44-byte header:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | Magic, ASCII `SBN1` |
| 4 | 2 | Version (`2`) |
| 6 | 2 | Header size (`44`) |
| 8 | 8 | Random session ID |
| 16 | 4 | Frame ID |
| 20 | 4 | Plaintext frame length |
| 24 | 8 | Sender timestamp in microseconds |
| 32 | 2 | Data fragment index, or block start for parity |
| 34 | 2 | Total data fragment count |
| 36 | 4 | Frame flags |
| 40 | 1 | Data shards in this block |
| 41 | 1 | Parity shards in this block |
| 42 | 1 | Local data or parity shard index |
| 43 | 1 | Reserved |

The sender groups up to 16 data shards and creates between one and four
systematic Reed-Solomon parity shards over GF(256). The initial target is two
parity shards per full block. Receiver loss, recovery, queue, and jitter
feedback adjusts that target while sender pacing distributes datagrams across
the frame budget.

Android keeps a small ordered set of incomplete frames. It waits between 2 and
8 milliseconds, based on the configured FPS, for reordering and recovery.
After an unrecoverable loss or authentication failure, the receiver drops the
frame, requests an IDR, and resumes decoder submission from the requested IDR.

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

`SessionEnd` closes an authorized display, touchpad, or media panel session.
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

Android reports media protocol version `2` and, in `Capabilities`, a
`mediaCachedHashes` array naming the assets it already holds. Version `1`
receivers understand only a single file and are refused with a message
asking the user to update the Android app.

`MediaConfig` repeats the layout with a per-layer `cached` flag. Windows then
sends each uncached layer in declared order as ordered `MediaChunk` packets
followed by an empty `MediaCommit`; the receiver counts commits against the
uncached layers in that same order. Android accepts JPG, PNG, GIF, WebP, MP4,
and WebM files up to 512 MiB each, verifies every layer's length and SHA-256
hash, activates the whole composition at once, and returns a single
`MediaResult`. Assets are cached by content hash, so a sticker shared between
layouts transfers only once. `SessionEnd` closes the media panel session and
returns the receiver to its waiting state.
