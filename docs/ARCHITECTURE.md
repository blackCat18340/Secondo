# ScreenBridge Architecture

ScreenBridge presents Android devices to Windows as independent IddCx displays.
Each active display has an isolated capture, encode, USB transport, decode,
and input session.

## System Overview

```mermaid
flowchart LR
    DWM["Windows DWM"] --> IDD["ScreenBridge IddCx monitor"]
    IDD --> DDA["DXGI Desktop Duplication"]
    DDA --> CURSOR["D3D11 desktop and cursor composition"]
    CURSOR --> NV12["D3D11 BGRA to NV12 conversion"]
    NV12 --> ENCODER["Display-GPU H.264 encoder"]
    ENCODER --> PIPE["Named pipe"]
    PIPE --> HOST["ScreenBridge Host"]
    HOST <--> ADB["ADB-forwarded USB socket"]
    ADB --> CODEC["Android MediaCodec"]
    CODEC --> SURFACE["SurfaceView"]
    SURFACE --> INPUT["Touch frames"]
    INPUT --> ADB
    HOST --> WININPUT["Windows synthetic touch input"]
```

## Components

| Component | Responsibility |
| --- | --- |
| `ScreenBridge.App` | WPF user interface, device discovery, display layout, pairing, settings, and stream lifecycle |
| `ScreenBridge.DisplayAgent` | Elevated creation and probing of the software display adapter |
| `ScreenBridge.Native` | Native bridge for software-device and driver control operations |
| `ScreenBridgeIdd` | IddCx adapter, monitor connectors, EDID generation, and display mode publication |
| `ScreenBridge.Capture` | DDA capture, cursor composition, D3D11 conversion, and hardware H.264 encoding |
| `ScreenBridge.Host` | USB session setup, protocol handshake, video forwarding, and touch injection |
| `ScreenBridge.Protocol` | Shared Windows packet framing and touch frame definitions |
| Android receiver | Pairing, capability reporting, MediaCodec decoding, presentation, and touch transmission |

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

Replacing an Android assignment keeps the ScreenBridge slot stable. When the
new device changes the native dimensions or physical size, the UI replaces the
monitor identity for that slot, waits for the display topology to settle, and
restores the saved display state. Other active ScreenBridge slots retain their
own monitor objects and streaming sessions.

## Display State

ScreenBridge stores one record per connector in:

```text
%LOCALAPPDATA%\ScreenBridge\display-settings.json
```

Each record contains:

- Desktop position
- Resolution and refresh rate
- Orientation and fixed-output mode
- Native resolution and physical size
- Encoder bitrate
- Android device assignment
- Touch setting

The store also tracks the last selected refresh rate for each Android serial.
When a slot returns, ScreenBridge restores its Windows layout and stream
settings. When a different device is assigned, native dimensions and the
device-specific refresh preference are adapted before the monitor is
reconnected.

Application preferences are stored in
`%LOCALAPPDATA%\ScreenBridge\application-settings.json`. Windows pairing data
is stored in `%LOCALAPPDATA%\ScreenBridge\pairing.json`.

## Stream Lifecycle

One `ScreenBridge.Host` process is created for every active stream.

1. The UI validates the selected display and Android device.
2. Receiver capabilities provide native pixel dimensions, physical size, and
   maximum refresh rate.
3. The UI verifies pairing and obtains an authorized pairing token.
4. The Host launches the receiver for the Android user's current profile.
5. A dedicated loopback TCP port is forwarded to the receiver's
   `localabstract` socket through ADB.
6. Windows sends `Hello`; Android validates the pairing token and returns
   `Capabilities`.
7. Windows sends `VideoConfig` and starts the native capture process.
8. Encoded H.264 access units are framed as `VideoFrame` packets.
9. Android decodes and presents the stream while touch packets travel in the
   reverse direction.
10. Session shutdown cancels capture, closes the socket, and removes the ADB
    forwarding rule for that stream.

Every concurrent stream uses its own Host process, ADB port, monitor path, and
Android serial.

## Capture and Encoding

### GPU Selection

The Host resolves the DXGI adapter that owns the selected virtual display.
`ScreenBridge.Capture` creates independent capture and encoder D3D11 devices
on that adapter, so desktop duplication, color conversion, and encoding remain
on the display GPU. This is especially important on hybrid-GPU laptops.

Encoder selection follows the display adapter:

| Display GPU | Encoder |
| --- | --- |
| NVIDIA | NVENC |
| Intel | oneVPL Quick Sync |
| Other supported adapters | Media Foundation hardware H.264 encoder |

### Threading and Texture Ownership

Capture and encoding run on separate worker threads and separate D3D11
devices. A bounded pool of shared BGRA textures connects them. Each texture is
opened on both devices and synchronized with an `IDXGIKeyedMutex`, allowing
capture and conversion commands to be queued independently without sharing an
immediate context.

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
- SPS and PPS are repeated before every IDR.
- The configured FPS is an upper bound. An unchanged output does not generate
  duplicate encoded frames.
- Encoded H.264 reference frames remain ordered through the Host and Android
  decoder.
- Socket and decoder queues are intentionally small to apply backpressure near
  the source.
- Android schedules Choreographer callbacks only while decoded output is
  waiting for presentation.
- Completed output is presented against the Android display's VSYNC timing.

### Foreground Workload Coexistence

The capture worker uses `THREAD_PRIORITY_HIGHEST` and the encoder worker uses
`THREAD_PRIORITY_ABOVE_NORMAL`, matching the latency-sensitive split without
raising the process or GPU scheduler to real-time priority. DDA waits for
actual display updates, the shared surface queue retains only the newest
completed frame, and idle time does not submit duplicate work to the hardware
encoder. These policies prevent a stream from accumulating GPU work behind a
foreground game.

## USB Transport

The Host addresses every ADB operation with the selected Android serial. It
starts the receiver activity, waits for the per-user bridge socket, and creates
an ADB forward from a dedicated loopback TCP port to that socket.

The connection carries ScreenBridge packet framing in both directions:

- Windows to Android: handshake, video configuration, and H.264 access units
- Android to Windows: capabilities, pairing responses, and touch frames

The packet format is defined in
[`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md).

## Pairing

Windows has a stable `hostId`. A new relationship begins with a pairing
connection that shows the same six-digit code on both endpoints. Windows and
Android independently decide whether to persist the returned 256-bit token.

A streaming connection includes the host identity and token in `Hello`.
Android validates them before returning `Capabilities` or accepting video
configuration. Session-only tokens are consumed by the authorized stream.

## Touch Input

The Android receiver converts MotionEvent contacts into normalized
`TouchFrame` packets. A frame carries up to ten contacts with contact IDs,
coordinates, pressure, and down, move, up, or cancel state.

The Host maps normalized coordinates to the selected virtual display's current
desktop bounds and submits them through the Windows synthetic pointer API.
Single-contact input also updates the Windows mouse position so the hardware
cursor remains visible in the captured display.

Video transmission and touch reception run as independent asynchronous tasks
over the same full-duplex USB socket. Touch packets are small and do not wait
for video encoding or frame writes. Physical Windows keyboard and mouse input
does not pass through ScreenBridge and is never intercepted by the Host.
