# Secondo Architecture

**English** | [繁體中文](ARCHITECTURE.zh-TW.md)

Applies to **Secondo 1.1.0**. See [GitHub Releases](https://github.com/blackCat18340/Secondo-Release/releases).

Secondo presents Android devices to Windows as independent IddCx
displays. Each active display has an isolated capture, encode, transport,
decode, and input session. A stream can use either a direct ADB USB tunnel or
the authenticated local Wi-Fi transport. Touchpad sessions carry raw
multi-contact input over the same pairing and transports. USB media panel
sessions transfer managed image or video assets without creating a Windows
display.

## System Overview

```mermaid
flowchart LR
    subgraph WINDOWS["Windows"]
        DWM["DWM"] --> IDD["Secondo IddCx monitor"]
        IDD --> DDA["DXGI Desktop Duplication"]
        DDA --> CURSOR["D3D11 desktop and cursor composition"]
        CURSOR --> NV12["D3D11 BGRA to NV12 conversion"]
        NV12 --> ENCODER["Display-GPU H.264 or HEVC encoder"]
        ENCODER --> PIPE["Named pipe"]
        PIPE --> HOST["Secondo Host"]
        LIBRARY["Managed media library"] --> HOST
        HOST --> WINTOUCH["Windows synthetic touch input"]
        HOST --> VHID["Secondo virtual HID pointer"]
        VHID --> HIDCLASS["Windows HID input stack"]
        HOST --> WINGESTURE["Windows wheel and gesture input"]
    end

    subgraph TRANSPORT["Transport"]
        HOST <--> USB["ADB-forwarded USB socket"]
        HOST <--> CONTROL["Authenticated encrypted TCP control and input"]
        HOST --> VIDEO["Authenticated encrypted paced UDP video"]
        VIDEO --> FEC["Bounded reorder and Reed-Solomon recovery"]
    end

    subgraph ANDROID["Android receiver"]
        USB --> CODEC["MediaCodec"]
        FEC --> CODEC
        CODEC --> SURFACE["SurfaceView"]
        DISPLAYTOUCH["Display touch contacts"] --> USB
        DISPLAYTOUCH --> CONTROL
        PAD["Raw touchpad contacts"] --> USB
        PAD --> CONTROL
        USB --> MEDIA["Media cache and panel view"]
    end
```

## Components

| Component | Responsibility |
| --- | --- |
| `Secondo.App` | WPF user interface, device discovery, display layout, pairing, settings, media library, and session lifecycle |
| `Secondo.Audio` | Soundboard decoding, effect playback through the Windows default output, and communication with the original-microphone injection service |
| `Secondo.AudioAgent` | Windows service that transfers effect PCM to the microphone APO |
| `Secondo.MicApo` | Native APO that mixes effects into the selected physical microphone |
| `Secondo.DeckPluginSdk` | Public contracts used by managed Virtual Deck plugins |
| `Secondo.DisplayAgent` | Elevated creation and probing of the software display adapter |
| `Secondo.Monitoring` | Hardware sensor collection and the named-pipe contract used to reach the elevated agent |
| `Secondo.MonitorAgent` | Elevated sensor sampling for the readings that require ring-0 access |
| `Secondo.Native` | Native bridge for software-device and driver control operations |
| `SecondoIdd` | IddCx adapter, monitor connectors, EDID generation, and display mode publication |
| `SecondoInput` | UMDF virtual HID mouse reports for touchpad pointer movement and buttons |
| `Secondo.Capture` | DDA capture, cursor composition, D3D11 conversion, and hardware H.264 or HEVC encoding |
| `Secondo.Host` | USB or Wi-Fi session setup, authenticated protocol handshake, video and media transfer, transport feedback, display-touch injection, and touchpad input injection |
| `Secondo.Protocol` | Packet framing, network security, UDP video framing, Reed-Solomon recovery, display-touch definitions, and raw touchpad contact frames |
| Android receiver | Discovery, pairing, transport authentication, packet recovery, MediaCodec decoding, media presentation, display-touch transmission, and raw touchpad contact sampling |

## Display Lifecycle

The display adapter has one stable software-device identity. The Display Agent
creates that adapter during installation or the first application startup, and
the Windows UI opens the driver's control interface for normal operation.

The UI owns up to four monitor slots. Adding a display assigns an available
connector index and sends the following identity data to the driver:

- Native width and height
- Physical width and height in millimeters
- Stable connector index
- Stable monitor container identity

The driver builds the monitor EDID from that data and publishes the native mode
alongside the built-in landscape and portrait modes. Windows can then attach
the monitor to the extended desktop through DisplayConfig.

Replacing an Android assignment keeps the Secondo slot stable. When the
new device changes the native dimensions or physical size, the UI replaces the
monitor identity for that slot, waits for the display topology to settle, and
restores the saved display state. Other active Secondo slots retain their
own monitor objects and streaming sessions.

When adding a virtual display while Wallpaper Engine is running with a stale
managed monitor map, `WallpaperEngineMonitorGuard` waits briefly for Wallpaper
Engine to flush its config and, if the new display is still missing, gracefully
restarts it in `-silent` mode so secondary-display wallpapers stay active.

## Display State

Secondo stores one record per connector in:

```text
%LOCALAPPDATA%\Secondo\display-settings.json
```

Each record contains:

- Desktop position
- Resolution and refresh rate
- Orientation and fixed-output mode
- Native resolution and physical size
- Encoder bitrate
- Video codec
- Low latency mode (`lowLatencyMode`: default Cap 3 vs low-latency Cap 2)
- Android device assignment
- Touch setting

The store also tracks the last selected refresh rate for each Android serial.
When a slot returns, Secondo restores its Windows layout and stream
settings. When a different device is assigned, native dimensions and the
device-specific refresh preference are adapted before the monitor is
reconnected.

Application preferences are stored in
`%LOCALAPPDATA%\Secondo\application-settings.json`. Windows pairing metadata is
stored in `%LOCALAPPDATA%\Secondo\pairing.json`, while the pairing tokens
themselves are stored in Windows Credential Manager (`CredentialVault`);
legacy plaintext tokens migrate automatically on startup. Unreadable or
version-mismatched settings files are quarantined rather than silently
overwritten.

Media panel definitions are stored in
`%LOCALAPPDATA%\Secondo\media-panel-settings.json`. Imported content is
kept in `%LOCALAPPDATA%\Secondo\media-library` so moving the source file
does not break an assigned panel.

## Stream Lifecycle

One `Secondo.Host` process is created for every active stream.

1. The UI validates the selected display and Android device.
2. Receiver capabilities provide native pixel dimensions, physical size, and
   maximum refresh rate.
3. The UI verifies pairing and obtains an authorized pairing token.
4. USB starts the receiver for the Android user's current profile and opens a
   dedicated ADB forwarding rule. Wi-Fi connects directly to the receiver's
   local TCP listener.
5. Windows sends `Hello`; Android authenticates the relationship and returns
   `Capabilities`.
6. A Wi-Fi session derives fresh directional control keys and a separate video
   key from the remembered pairing secret and fresh nonces. USB retains the
   existing direct packet stream.
7. Windows sends `VideoConfig` and starts the native capture process.
8. USB frames each selected-codec access unit as a `VideoFrame` packet.
   Wi-Fi encrypts each access unit once, divides it into UDP shards, and adds
   adaptive
   Reed-Solomon parity.
9. Android reorders and recovers network shards within a bounded deadline,
   authenticates the complete frame, and submits it to MediaCodec. Touch
   packets travel in the reverse control direction.
10. Receiver feedback reports loss, recovery, jitter, assembly time, queue
    drops, keyframe demand, and playout telemetry (including `recommendedRatePpm`
    for host–device crystal rate matching). The network sender smooths pacing
    from queue and jitter pressure, while parity follows actual transport loss
    and capture cadence tracks the panel's true refresh rate (±1000 ppm).
11. The sender recalculates the encoder bitrate when the active FEC level
    changes and reconfigures the hardware encoder without restarting capture.
12. Session shutdown cancels capture and closes only the selected stream's
    transport resources.

Every concurrent stream uses its own Host process, monitor path, receiver
assignment, and transport session. A USB stream additionally owns its ADB
forwarding port and Android serial; a Wi-Fi stream owns its TCP connection,
UDP port, random session identifier, and session keys.

## Capture and Encoding

### GPU Selection

The Host resolves the DXGI adapter that owns the selected virtual display.
`Secondo.Capture` creates independent capture and encoder D3D11 devices
on that adapter, so desktop duplication, color conversion, and encoding remain
on the display GPU. This is especially important on hybrid-GPU laptops.

Encoder selection follows the display adapter:

| Display GPU | Encoder |
| --- | --- |
| NVIDIA | NVENC |
| AMD | AMF (`AmfEncoder`) |
| Intel | oneVPL Quick Sync |
| Other supported adapters | Media Foundation hardware video encoder |

### Threading and Texture Ownership

Capture and encoding run on separate worker threads and separate D3D11
devices. A bounded pool of shared BGRA textures connects them. Each texture is
opened on both devices and synchronized with an `IDXGIKeyedMutex`, allowing
capture and conversion commands to be queued independently while each device
retains its own immediate context.

The capture worker:

1. Blocks in `IDXGIOutputDuplication::AcquireNextFrame`.
2. Updates cursor position and shape from DDA pointer metadata.
3. Copies the desktop directly into a pooled texture when no cursor overlay is
   required.
4. Uses a clean desktop cache only while cursor composition requires it.
5. Releases the texture to the encoder device and publishes only the newest
   completed frame.

The encoder worker:

1. Waits until a new capture surface is available.
2. Acquires ownership of the shared BGRA texture.
3. Converts it to NV12 with the encoder device's D3D11 video processor.
4. Returns the BGRA texture to the capture pool.
5. Submits the NV12 texture to the selected hardware encoder.
6. Writes each Annex-B access unit to the Host through a named pipe.

The capture worker limits active updates to the configured FPS. An unchanged
desktop remains idle until DDA reports a desktop or cursor update. The
condition-variable handoff wakes the encoder immediately for new content and
prevents a backlog of stale capture surfaces. A DDA timeout releases the
device before a short wait so an idle output cannot monopolize the D3D11
device lock.

On Intel GPUs, the NV12 texture is created as a shared D3D11 encoder surface
and imported by oneVPL. NVENC registers the D3D11 input resource directly.
The texture pool keeps resource allocation outside the per-frame path.

### Frame and Latency Policy

- A new connection starts with an IDR frame.
- H.264 SPS/PPS or HEVC VPS/SPS/PPS are repeated before every IDR.
- The configured FPS is an upper bound. Encoding remains idle while the output
  is unchanged.
- Encoded reference frames remain ordered through the Host and Android
  decoder.
- Socket and decoder queues remain bounded to apply backpressure near the
  source.
- On Android, `FramePacingScheduler` pre-arms a `Choreographer` callback on an
  `URGENT_DISPLAY` thread and releases decoded surfaces onto the physical VSync
  grid. Default mode uses a 3-frame output queue (Cap 3) with adaptive jitter
  headroom for smooth cadence; enabling the per-display **Low latency** toggle
  uses a 2-frame queue (Cap 2) for lower interactive latency.
- `PlayoutTelemetry` tracks the panel's actual VSync period and sends
  `recommendedRatePpm` (±1000 ppm) back in `StreamFeedback`; `NativeCaptureSource`
  forwards `rate_ppm` adjustments to `Secondo.Capture` to eliminate long-term
  clock drift.
- `CpuTopologyScheduler` (backed by JNI `cpu_affinity.cpp`) inspects sysfs CPU
  topology and `cpuset` at runtime to pin decoder, MediaCodec, and VSync
  threads to non-Prime big cores without device-specific tables, and restores
  every thread's affinity when the session stops.
- For 60 FPS streams, Android prefers a 2× integer refresh multiple (120 Hz)
  when supported by the panel to avoid tight 60 Hz latch stalls at high
  resolutions.
- Android control-channel AES-256-GCM encryption runs through platform JCA
  (`ControlChannelCrypto` / `AndroidOpenSSL` ARMv8 Crypto) instead of pure Dart.

### Foreground Workload Coexistence

The capture worker uses `THREAD_PRIORITY_HIGHEST` and the encoder worker uses
`THREAD_PRIORITY_ABOVE_NORMAL`. DDA waits for actual display updates, the
shared surface queue retains only the newest completed frame, and idle periods
leave the hardware encoder unscheduled. These policies prevent a stream from
accumulating GPU work behind a foreground game.

## Transport

### USB

The Host addresses every ADB operation with the selected Android serial. It
starts the receiver activity, waits for the per-user bridge socket, and creates
an ADB forward from a dedicated loopback TCP port to that socket.

The connection carries Secondo packet framing in both directions:

- Windows to Android: handshake, video configuration, encoded access units,
  and media panel content
- Android to Windows: capabilities, pairing responses, and touch frames

The packet format is defined in [`docs/PROTOCOL.md`](PROTOCOL.md).

### Local Wi-Fi

The Android receiver advertises its stable device identity on the local IPv4
network with nonce-bound UDP discovery responses. The Windows UI merges that
identity with the corresponding USB entry when both transports are available.
Selection and ownership are keyed by the physical device identity, not by its
transport label. Discovery responses also report the installed receiver
version and supported network-update protocol.

The Android Activity owns the UDP discovery socket, TCP control listener,
presentation, pairing prompts, decoding surface, and touch input. Local Wi-Fi
discovery is available only while the receiver Activity is running.

An active receiver answers discovery requests with a streaming flag derived
directly from the authorized stream session. Windows refreshes this ownership
state independently from ADB enumeration, keeps the device in every selector,
marks it as busy, and only allows the display that already owns the local
session to select it. The Android receiver rejects additional USB or network
sessions while one session is active, so another host cannot replace the
current stream.

Before the receiver is installed, the Windows settings dialog can start a
tokenized local HTTP endpoint on TCP port 28185 and render its APK URL as a QR
code. The endpoint serves only the APK embedded in the Windows installation and
exists only while the download dialog is open. The installer allows this port
from the local subnet and removes the rule during uninstallation.

An older updater-capable receiver can obtain the APK embedded in the Windows
installation through a dedicated authenticated session. The connection reuses
the remembered pairing secret, derives fresh directional AES-256-GCM keys, and
accepts only the Secondo package signed by the installed receiver's
certificate. Android's native package installer stages the APK and requires
the device user to approve installation.

The network data plane separates latency-sensitive traffic:

| Channel | Contents | Reliability policy |
| --- | --- | --- |
| Encrypted TCP control | Handshake, capabilities, video configuration, time synchronization, feedback, and touch | Ordered and reliable |
| Encrypted UDP video | H.264 or HEVC access units split into 1,156-byte shards | Bounded reordering, Reed-Solomon recovery, then drop and request an IDR |

The UDP datagram size is capped at 1,200 bytes to avoid IP fragmentation on
normal local networks. Each group contains up to 16 data shards. The sender
starts with two parity shards and selects between one and four from receiver
loss feedback. Datagram pacing spreads a frame across most of its frame
interval, and the selected bitrate caps the complete encrypted UDP stream,
including parity and headers. The encoder receives the remaining budget after
the current parity ratio and datagram headers are accounted for. Receiver
feedback changes the parity level immediately under loss and gradually returns
capacity to the encoder after healthy intervals. On Windows, a network session also keeps the
connected WLAN interface in media-streaming mode until the session closes.

The receiver keeps at most four frame assemblies and uses a deadline derived
from the target FPS, bounded between 2 and 8 milliseconds. A late or
unrecoverable reference frame is discarded; dependent frames are held until a
new IDR arrives. These bounds prioritize current visual state over eventual
delivery of stale video.

## Pairing

Windows has a stable `hostId`. A new relationship begins with a pairing
connection that shows the same six-digit code on both endpoints. Windows and
Android independently decide whether to persist the returned 256-bit token.

USB pairing uses the direct ADB tunnel. Network pairing creates ephemeral
P-256 ECDH keys on both endpoints and derives the displayed six-digit
short-authentication string from the full handshake transcript. The pairing
token remains encrypted with an AES-256-GCM key derived from that exchange
throughout network delivery.

A remembered Wi-Fi stream uses the token as a pre-shared secret. HMAC proofs
authenticate both endpoints, and HKDF-SHA256 derives new host-to-device,
device-to-host, and video keys from fresh 256-bit nonces for every connection.
Control packet headers are authenticated as associated data and payloads use
AES-256-GCM. Video frames use independent AES-256-GCM authentication and
encryption before fragmentation and FEC. Failed authentication terminates the
affected session.

## Touch Input

The Android receiver converts MotionEvent contacts into normalized
`TouchFrame` packets. A frame carries up to ten contacts with contact IDs,
coordinates, pressure, and down, move, up, or cancel state.

The Host maps normalized coordinates to the selected virtual display's current
desktop bounds and submits them through the Windows synthetic pointer API.
Single-contact input also updates the Windows mouse position so the hardware
cursor remains visible in the captured display.

Video transmission and touch reception run as independent asynchronous tasks.
USB shares a full-duplex forwarded socket; Wi-Fi uses its TCP control channel
for touch and a separate UDP channel for video. Touch packets are small and do
not wait for video encoding or frame writes. Physical Windows keyboard and
mouse input remains exclusively on the normal Windows input path.

## Touchpad Mode

The Windows UI creates one persistent touchpad accessory independently of the
four virtual-display slots. The same physical Android identity cannot be used
by a display and touchpad session at the same time, even when it appears
through both USB and Wi-Fi.

Android maps up to five pointers to stable contact IDs and sends ordered
`TouchpadContacts` frames containing physical coordinates, pressure, contact
geometry, confidence, and 100-microsecond scan time. Historical
MotionEvent samples are retained in a bounded asynchronous queue so the Host
receives the device's available touch sampling rate without blocking the UI
thread.

The Host performs gesture recognition in hundredths of an inch, using the
touch hardware's reported resolution when available. It rejects palms,
applies speed-adaptive pointer filtering without mouse-event coalescing, and
separates movement from tap or double-tap drag using physical-distance
thresholds. Pointer and button events are delivered through the
`SecondoInput` UMDF HID minidriver and the Windows HID input stack, so
they remain usable on elevated and secure Windows surfaces. The Host also
generates high-resolution
two-finger scrolling with decaying inertia, direction-latched horizontal
navigation through Windows browser back and forward input, pinch zoom, task
view, app switching, virtual-desktop switching, and optional three-finger drag
through the Windows input path. Confirmed clicks, drag latches, and
multi-finger gestures are returned to Android before haptic feedback is
produced.

## Media Panel Mode

The Windows UI can store multiple named media panels. Each panel has its own
USB Android assignment, media asset, orientation, scaling mode, focal offset,
and automatic-start setting. A physical Android device can belong to only one
panel and cannot be shared with an active display or touchpad session.

Imported JPG, PNG, GIF, WebP, MP4, and WebM files are copied into the local
media library and limited to 512 MiB. The Host sends the asset descriptor,
`designAspect`, fonts (when supported), and SHA-256 hashes during configuration.
The receiver fits layers and widgets inside `designAspect` so layouts stay
aligned across screens with different aspect ratios, reuses matching cached
assets or receives uncached files in bounded protocol packets, verifies lengths
and hashes, and presents the composition in a dedicated full-screen media view.
Media transfer does not start desktop capture, D3D11 conversion, hardware
encoding, or the Secondo low-latency video decoder.

A layout can also carry monitoring widgets, which draw live hardware readings
instead of a file. While such a panel runs, the Host samples the requested
sensors once a second and sends them as `MediaMetrics`.

Most readings come from the Host process itself. CPU temperature, power, and
clock, along with the storage metrics, need ring-0 access, so those are sampled
by `Secondo.MonitorAgent` instead: the Host starts it elevated, hands it
the requested metric names over a per-session named pipe whose client process
identity it verifies, and tears it down with the panel. The prompt appears only
when a layout actually asks for one of those readings.

Sensors are treated as optional throughout. A metric the machine does not
expose, a reading that fails, a declined elevation prompt, or an agent that
dies mid-session all resolve to an absent value, which the receiver draws as an
em dash. Monitoring never ends a panel, and a stale reading is never repeated.

An assigned panel can start when its USB device appears. Startup is retried a
bounded number of times, while stopping a panel manually suppresses automatic
restart for the current application run.

Monitoring widgets glow the same on the PC and on the phone. The editor
(`MediaGlow.cs`) and the receiver (`glowAlpha` in
`mobile/lib/ui/media_widget.dart`) compute the glow with one CPU algorithm
instead of the WPF and Flutter blur effects, which handle colour and blur
width differently. A test vector shared by `MediaPanelChecks.cs` and
`mobile/test/media_glow_test.dart` keeps the two identical; change both or
neither. On the phone the glow is worked out off the UI thread one widget at a
time, and the previous glow stays until the new one is ready, so a reading
never stalls an animated layer.

## Virtual Deck Mode

Virtual Deck is a separate accessory mode and does not create a Windows
display or video stream. The Windows editor stores profiles containing paged
grids of icon-first controls; each control can span multiple rows or columns,
remain pinned across pages, and execute conditional action lists grouped by
short press, double press, and long press. An action's `press` field selects
its group. Desktop **Key Size** scales the opening overlay and its keys
together; editor zoom and the Android layout are independent of that setting.
At connection time, the Host sends the complete layout plus content-addressed
key images to Android. Android draws the glass control surface locally,
performs folder, back, page, and toggle changes locally, and sends only stable
button IDs and toggle state back to the Host.

The Host executes actions from its trusted local layout rather than accepting
commands or paths from Android. Virtual Deck shares the normal Secondo
pairing, USB/Wi-Fi transport, and physical-device assignment rules, so one
Android device cannot be active in another Secondo mode at the same time.
Foreground-process, audio, and hardware-sensor watchers emit
`VirtualDeckState` updates
through the same serialized packet writer as the input loop. The update can
change the active profile or a key's title, enabled state, active state, icon,
colour, live values, ranges, units, and trend history. Hardware keys discover
the sensors exposed by LibreHardwareMonitor rather than being limited to the
fixed Media Panel metric list. One collector serves all monitoring keys in a
deck session; missing readings disable only their keys and are never replayed
as current values. The editor first lists sensors available without elevation.
Its explicit full scan asks the isolated Monitor Agent for the complete catalog,
including sensors that require ring-0 hardware access; the main UI remains
unelevated. PNG, JPEG, SVG, animated GIF, and animated WebP assets share the
media-panel cache and are verified by length and SHA-256 before activation.

The desktop overlay consumes the same layout, monitoring state, and action
executor without an Android connection.

Spotify track lists follow the Windows player's reported playback context,
reading its playlist or current queue through the Windows account connection.
The Host keeps track URIs and playlist positions
locally and sends opaque row IDs, display metadata, and thumbnail URLs.
Selections resolve against that cache, validate playlist positions, and target
the local Windows Spotify player. Desktop lists use recycled, virtualized rows;
Android draws visible rows with native touch scrolling. Both cache thumbnails
and retain scroll position across playback-state updates. A playing row has a
distinct background. Approaching the bottom requests the next playlist page;
repainting or refreshing the same rows does not repeat that request.
An opaque context ID resets scrolling on playlist changes. Cached selections
are checked against current playback before an action can restart an old list.

When Windows reports a new track or resumed playback, the shared player cache
uses a bounded eight-second startup window. While the player response is
empty, requests can refresh after 500 ms instead of retaining the usual
30-second cache. Consumers still share one in-flight read and respect rate
limits. A confirmed local player ends the window immediately; the track list
shows its existing loading state while context is being fetched.

Since February 2026 Spotify's Web API returns a playlist's tracks only to its
owner or a collaborator. Secondo reads other playlists over Spotify's client
protocol with `secondo-spotify.exe` (built on librespot), which receives the
access token on stdin. The public embed page is used only for covers: as a
playlist source it stopped at 100 songs and could return a different order
than the listener sees (`SpotifyEmbedPlaylist.cs`).

## Soundboard audio

`Secondo.Audio` decodes sound assets and sends effect samples both to the
Windows default playback device and, through the `SecondoAudio` service,
to the selected microphone's endpoint APO. The EFX APO mixes effect samples
with the microphone capture stream. Voice applications continue to select
that physical microphone; no virtual cable or replacement input is required.

Each sound action stores its own 0–200% gain. A separate 0–100% soundboard
master is stored with the microphone selection in
`%LOCALAPPDATA%\Secondo\soundboard.json`, not in the shared deck layout.
The effect contribution is `sample × key gain × master gain` on both output
paths. The master also affects active sounds and leaves microphone voice gain
unchanged. The APO clamps the final mixed samples to the valid output range.

Deck settings contain the microphone and master controls. The sound action
sheet contains per-action gain and play/stop choices; the Sounds library also
offers **Stop all sounds**.

## Deck state contract

Deck observations carry `stateSession`, `sequence`, `source`, `quality`, and
`observedAt`. Receivers reject duplicate, older, and retired-connection states.
Read tickets are acquired before asynchronous OBS/monitoring reads. Commands
invalidate readings that began before or during execution. Android also checks
the originating transport before applying a queued UI callback. New receivers
advertise `virtualDeckStateVersion: 1`; older receivers must update.

Confirmed ON/OFF, pending (`…`), and unknown/stale (`—`) are different states.
Failed reads retain cached content without confirming its current playback
state. Drag previews are separate from canonical observations.

Spotify's per-user broker owns the shared playback cache and controls. Native
Windows readings drive playback state; cloud data supplies playlist context,
Tracks, and library membership. `Secondo.Host --spotify-capabilities`
inspects prerequisites without Web API requests. It distinguishes configured
paths from verified local capabilities and reports cooldown/unavailable reasons.
Context-only changes remain polled; no realtime context guarantee is advertised.
The current recommendation-queue selector remains unavailable because the
documented player API does not select an existing queue entry directly.
See [Spotify playback requests](https://developer.spotify.com/documentation/web-api/reference/start-a-users-playback)
and [queue retrieval](https://developer.spotify.com/documentation/web-api/reference/get-queue).

## Smart Home

Secondo is its own smart-home layer: `windows/src/Secondo.Host/SmartHome/`
controls each brand's devices over their local network protocols. A vendor
account is used only where a device's local key has to be fetched from it
(Xiaomi) or where no local route exists (SwitchBot, whose Bot is Bluetooth
behind a Wi-Fi hub and whose official API is free). Nothing depends on a paid
tier or a subscription.

A scan sweeps every supported brand at once and reports each device with its
own name and state, in three tiers: controllable now, found but needing a key,
and identified only. A new brand is one probe returning
`List<SmartHomeDevice>`, registered in `SmartHome.ScanAsync`.

## Diagnostics

`Secondo.App`, `Secondo.Host`, and `Secondo.DisplayAgent` write
JSON Lines files under `%LOCALAPPDATA%\Secondo\Logs`. Each process writes
through a bounded queue on a background task. Capture and input threads never
wait for the log file.

Entries carry a run ID and, where applicable, the stream session ID, display
slot, hashed device ID, and transport. Host output, native capture failures,
driver probes, session changes, and aggregated stream metrics use the same
format. The settings dialog can filter entries by severity, component,
session, transport, time, or text and export the filtered result.

The Android receiver reports frame-ready, MediaCodec decode, and presentation
times separately, so the Wi-Fi metrics tell decoder work apart from waiting in
the Android output queue and for the display refresh.

Log files rotate at 5 MiB. Files older than seven days are removed, and the
directory is capped at 50 MiB. Pairing tokens, device serials, touch
coordinates, key presses, and frame contents are never recorded.
