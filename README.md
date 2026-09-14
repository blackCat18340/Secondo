<p align="center">
  <img
    src="docs/assets/screenbridge-icon.png"
    alt="ScreenBridge"
    width="160">
</p>

<h1 align="center">ScreenBridge</h1>

<p align="center">
  <strong>Turn an Android device into a Windows external display over USB or local Wi-Fi.</strong>
</p>

<p align="center">
  <a href="https://github.com/blackCat18340/ScreenBridge-Releases/releases/latest">Download</a>
  |
  <a href="docs/BUILDING.md">Build Guide</a>
  |
  <a href="docs/ARCHITECTURE.md">Architecture</a>
</p>

ScreenBridge creates independent virtual displays in Windows, sends the
extended desktop to Android over USB or a local Wi-Fi network, and returns
touch input to Windows. An Android device can also act as a low-latency
touchpad or a USB media panel for persistent images, animations, and video.
Each session has its own device assignment and pairing state.

## Features

- Up to four independent virtual displays streaming to four Android devices
- Native device resolution plus landscape and portrait variants of
  `2560 x 1600`, `2560 x 1440`, `1920 x 1200`, and `1920 x 1080`
- `50`, `60`, `90`, `120`, `144`, and `165 FPS` options capped by the
  selected device's native refresh rate
- Low-latency DXGI Desktop Duplication, D3D11 processing, and selectable
  H.264 or HEVC hardware encoding
- Event-driven capture and a bounded shared GPU texture pool that avoid
  encoding duplicate idle frames or building a stale-frame backlog
- Android MediaCodec hardware decoding with automatic orientation and
  aspect-preserving presentation
- Direct USB transport and low-latency local Wi-Fi transport
- Authenticated Wi-Fi pairing, encrypted control and video traffic, short
  packet reordering, and adaptive Reed-Solomon packet-loss recovery
- Android touch input with Windows cursor feedback
- Dedicated touchpad mode with pointer acceleration, tap-to-click,
  tap-and-drag, two-finger scrolling, browser back and forward navigation,
  pinch zoom, haptic feedback, three- or four-finger Windows gestures, and
  optional three-finger drag
- Multiple saved media panels with a managed content library, crop and fit
  controls, USB reconnect, and automatic startup
- Virtual HID pointer and button reports that remain available on elevated
  Windows surfaces and secure confirmation prompts
- Six-digit first-connection pairing with independent remember choices on
  Windows and Android
- Receiver discovery and user-confirmed installation over USB
- Local QR transfer for installing the Android receiver without a USB cable
- Receiver version discovery and authenticated in-app APK transfer over Wi-Fi
- Persistent display, touchpad, media panel, and device assignments
- Structured diagnostic logs with severity, component, session, transport,
  time, and text filters in the Windows settings dialog
- End-to-end Wi-Fi metrics that separate transport, MediaCodec decode, and
  Android presentation latency

## Requirements

- Windows 11 x64
- Android 11 or later
- A GPU with hardware H.264 encoding support; HEVC requires hardware support
  on both the Windows GPU and Android receiver
- A data-capable USB connection with Android USB debugging, or both endpoints
  connected to the same local IPv4 network
- Administrator access for driver installation

For Wi-Fi, use a direct 5 GHz or 6 GHz local connection with low channel
contention. Laptop power mode and GPU driver settings directly affect the
available frame rate.

## Install and Start

1. Download the latest `ScreenBridge-<version>-win-x64-setup.exe` from
   [ScreenBridge Releases](https://github.com/blackCat18340/ScreenBridge-Releases/releases/latest).
2. Run the installer. Setup installs the ScreenBridge display and virtual
   input drivers, then offers desktop and Start menu shortcuts.
3. For Wi-Fi, open the Android receiver and keep it open while Windows
   discovers or streams to it. Connect both endpoints to the same local
   network. For USB, enable Developer options and USB debugging, then connect
   the device to Windows with a data-capable cable.
   To install the receiver without USB, open **Settings > Android app > Get
   app** on Windows and scan the local QR code.
4. Open ScreenBridge and select `+`, then choose **Display**, **Touchpad**, or
   **Media Panel**.
5. For a display, choose the Android device and transport, resolution, frame
   rate, bitrate, codec, and touch setting. For a touchpad, choose the device
   and configure pointer, scrolling, clicking, and gesture behavior.
6. Start the display, touchpad, or media panel session. ScreenBridge prompts
   to install the receiver over USB when required. On the first connection,
   confirm the same pairing code on Windows and Android.

When Windows discovers an older receiver over Wi-Fi, it marks the device as
requiring an update. An updater-capable receiver can accept the packaged APK
through its authenticated encrypted connection; Android then presents the
required installation confirmation.

Closing the main window keeps ScreenBridge and active streams in the Windows
notification area. Use the notification-area menu to reopen the window or
exit the application.

> [!NOTE]
> The current `0.x` line is an alpha release and installs a test-signed
> ScreenBridge display and virtual input drivers.

## Performance and Input Behavior

The configured FPS is a maximum update rate. ScreenBridge submits a frame only
when DXGI reports new desktop or cursor content, so a static desktop can report
less than the selected FPS without reducing motion smoothness.

Capture and encoding run on independent D3D11 devices and worker threads
connected by a bounded shared-texture pool. The encoder always consumes the
newest completed surface and recycles stale surfaces. This keeps latency
bounded while leaving GPU time available to games and other applications.

Physical keyboards and mice remain on the normal Windows input path. Android
touch packets travel back through an independent asynchronous control path and
are mapped to Windows synthetic touch input. Single-contact interaction also
updates the Windows cursor on the selected virtual display.

Touchpad mode sends ordered high-rate contact samples with stable contact IDs,
position, pressure, contact size, confidence, and sample time over the paired
USB or encrypted Wi-Fi control channel. The Host applies physical-size
calibration, palm rejection, adaptive low-latency pointer filtering,
deliberate tap and drag thresholds, high-resolution scrolling with inertia,
direction-latched browser back and forward navigation, pinch zoom, and
three- or four-finger Windows gestures. Optional three-finger drag provides
direct item and window movement in place of three-finger app gestures.

The Wi-Fi path keeps control and input on an authenticated AES-256-GCM TCP
channel. H.264 or HEVC frames use a separate paced UDP channel, are
authenticated and encrypted once per frame, and are divided into small
shards. A bounded
reordering window and adaptive Reed-Solomon parity recover short bursts of
packet loss while expired frame assemblies are discarded. Receiver feedback
smooths pacing and adjusts loss-driven parity while keyframe requests restore
decoding after an unrecoverable loss. The selected network bitrate is the
complete transport budget. The encoder budget is recalculated from the active
FEC level and protocol overhead, so a clean link gives more bandwidth back to
the video encoder while a lossy link reserves additional recovery capacity.
The receiver reports frame-ready, MediaCodec decode, and presentation timing
separately, so decoder work can be distinguished from Android output-queue and
display-refresh waiting.

## Streaming Pipeline

```mermaid
flowchart LR
    Desktop["Windows desktop"] --> Display["ScreenBridge IddCx<br>virtual display"]
    Display --> Capture["DXGI Desktop Duplication"]
    Capture --> Convert["D3D11 BGRA to NV12"]
    Convert --> Encode["GPU H.264 or HEVC encoder"]
    Encode --> Host["ScreenBridge Host"]
    Host --> USB["ADB USB tunnel"]
    Host --> WiFi["Encrypted TCP control<br>and paced UDP video"]
    USB --> Decode["Android MediaCodec"]
    WiFi --> Decode
    Decode --> Surface["Fullscreen SurfaceView"]
    Surface --> Touch["Windows touch injection"]
    Touch --> Desktop
    Pad["Android touchpad mode"] --> PadInput["Raw multi-contact input"]
    PadInput --> Host
    Host --> Desktop
    Media["Media panel library"] --> Host
    Host --> Panel["Android media panel"]
```

The Windows capture process selects an encoder for the GPU that owns the
virtual display:

- NVIDIA: NVENC
- Intel: oneVPL Quick Sync
- Other supported GPUs: a Media Foundation hardware video encoder

Every display stream binds one virtual display to one Android device and owns
an independent capture, encode, transport, and decode session. USB and Wi-Fi
identities for the same physical device are deduplicated so one receiver
cannot be assigned to multiple active sessions. Media panels use USB file
transfer and the Android media renderer without creating a Windows display or
running the video encoder.

## Repository Layout

| Path | Purpose |
| --- | --- |
| `android/` | Android receiver, MediaCodec decoder, media panel, display touch sender, and raw touchpad contact sender |
| `windows/driver/` | IddCx virtual display and UMDF virtual input drivers |
| `windows/native/` | Display control, D3D11 capture, and hardware encoding |
| `windows/src/` | Windows UI, Display Agent, Host, protocol, and shared code |
| `protocol/` | ScreenBridge wire protocol |
| `installer/` | Windows installer definition |
| `scripts/` | Environment setup, build, packaging, and driver scripts |
| `docs/` | Build and architecture documentation |

## Build from Source

The build requires:

- Windows 11 x64
- .NET 10 SDK
- Visual Studio 2022 C++ Build Tools
- Windows 11 SDK and Windows Driver Kit
- JDK 17
- Inno Setup 6 or 7 for the Windows installer

```powershell
git clone https://github.com/blackCat18340/ScreenBridge.git
cd ScreenBridge

.\scripts\setup-android.ps1
.\scripts\build-package.ps1
.\scripts\build-installer.ps1
```

Build outputs:

- Application package: `artifacts/ScreenBridge`
- Windows installer: `artifacts/installer`

`setup-android.ps1` prepares Android SDK 35 and Gradle under `.tools`.
`build-package.ps1` builds the Windows applications, native capture process,
IddCx driver, and Android receiver. `build-installer.ps1` produces the Windows
x64 setup executable.

See [docs/BUILDING.md](docs/BUILDING.md) for the complete build and signing
workflow and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for component
ownership and data flow.

## License

All rights to the original ScreenBridge source code are reserved. Third-party
components and their license terms are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
