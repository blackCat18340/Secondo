<p align="center">
  <img
    src="windows/src/ScreenBridge.App/Assets/ScreenBridge-Windows.png"
    alt="ScreenBridge"
    width="160">
</p>

<h1 align="center">ScreenBridge</h1>

<p align="center">
  <strong>Turn an Android device into a Windows external display over USB or local Wi-Fi.</strong>
</p>

<p align="center">
  <strong>English</strong> |
  <a href="README.zh-TW.md">繁體中文</a>
</p>

<p align="center">
  <a href="https://github.com/blackCat18340/ScreenBridge-Releases/releases/latest">Download</a>
</p>

ScreenBridge creates independent virtual displays in Windows, sends the
extended desktop to Android over USB or a local Wi-Fi network, and returns
touch input to Windows. An Android device can also act as a low-latency
touchpad, a USB media panel for persistent images, animations, and video, or
an icon-first Virtual Deck for Windows controls.
Each session has its own device assignment and pairing state.

## Features

### Virtual Displays

Create up to four independent Windows displays and assign each one to a
different Android device. Every display has its own resolution, refresh rate,
codec, bitrate, transport, orientation, and touch configuration.

- Native device resolution and landscape or portrait display modes
- `50`, `60`, `90`, `120`, `144`, and `165 FPS` options, capped by the
  receiver's native refresh rate
- DXGI Desktop Duplication and D3D11 processing with H.264 or HEVC hardware
  encoding
- Android MediaCodec hardware decoding with aspect-preserving presentation
- Direct touch input with Windows cursor feedback
- Independent USB or local Wi-Fi sessions

ScreenBridge has been tested on NVIDIA GeForce RTX 3070 Ti, NVIDIA GeForce
RTX 5080, and Intel Iris Xe Graphics. Achievable resolution and refresh rate
still depend on the hardware encoder, Android decoder, power mode, and link
quality.

**Virtual display demo**

https://github.com/user-attachments/assets/a8c16f68-1d61-40cc-97c3-aa55971791f8

### Touchpad

Use an Android touchscreen as a dedicated Windows touchpad without creating a
virtual display.

- Pointer acceleration, tap-to-click, tap-and-drag, and optional three-finger
  drag
- High-resolution two-finger scrolling, pinch zoom, and haptic feedback
- Browser back and forward navigation
- Three- and four-finger Windows gestures
- Palm rejection, physical-size calibration, and adaptive pointer filtering
- Virtual HID input on elevated Windows surfaces and secure confirmation
  prompts

### Media Panels

Turn one or more USB-connected Android devices into persistent media panels
for a PC case, desk, or other fixed installation. Media panels do not create a
Windows display or run the desktop video encoder.

- Multiple saved panels with persistent device assignments
- Managed image, animation, and video library
- Layered layouts with position, size, rotation, opacity, crop, and fit controls
- Hardware monitoring widgets for CPU, GPU, memory, storage, and network
  readings, updated once a second alongside the artwork
- Automatic startup and USB reconnect
- Independent content and layout for every panel

Readings the machine does not expose, and those whose elevation prompt is
declined, show as a dash; a panel never stops because a sensor is unavailable.

**Media panel demo**

https://github.com/user-attachments/assets/e3a7b35f-6b84-472d-9483-05761e4b38f4

### Virtual Deck

Build a paged, icon-first control surface without creating a virtual display
or video stream.

- Glass-style buttons with large icons and optional labels
- Editable button width and height within the deck grid, with overlap validation
- Drag-and-drop grid placement, nested pages, back navigation, and controls
  pinned across pages
- PNG, JPEG, SVG, animated GIF, and animated WebP key art with separate active
  appearances
- Ordered multi-actions with delays and conditions; hotkeys, text, launching,
  media, volume, sound, webhooks, OBS WebSocket, and Windows system actions
- Smart profiles that follow the foreground Windows application
- Spotify playback controls and a scrollable track list showing covers, artists,
  and a highlighted playing row. The list follows the Windows Spotify player's
  current playlist or queue; select an available playlist track to play it on the PC. List size, text size, cover size, and
  artist labels are adjustable on both the desktop deck and Android; playlist
  pages load automatically near the bottom
- Volume, brightness, MIDI CC, and compatible smart-home functions offer
  sliders or knobs in their settings
- Smart-home controls with inline RGB colour pickers (2 x 2 by default),
  colour-matched borders, linear brightness and colour-temperature faders,
  and green/red on/off indicators. Lights with both RGB and white-temperature
  controls offer a white/colour switch; white mode dims and disables the RGB palette
- Importable and exportable `.sbdeck` backups containing their key assets
- ScreenBridge-native `.sbplugin` actions, dynamic key state, and a .NET plugin
  SDK
- Live system-monitor keys with automatic sensor discovery, current/minimum/
  maximum/average readings, and three configurable colour thresholds. Key
  layouts include text, circles, linear bars, and sparklines. Hardware icons
  identify CPU, GPU, memory, and other sensor groups; the sensor name and unit
  stay consistent when a key is resized. An
  explicit full scan can elevate the isolated monitor agent to include sensors
  that require hardware access, without running the main app as administrator
- Standard `.streamDeckPlugin` package installation and Stream Deck WebSocket
  events for executable plugins, including live title, image, state, and
  per-action settings updates and embedded property inspectors
- A resizable, always-on-top desktop deck summoned at the pointer with
  `Ctrl+Shift+Space`
- The same USB or authenticated Wi-Fi connection used by other ScreenBridge
  modes

To connect Spotify Web API features, register your own Web API application in
the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard/create)
using your Spotify Premium account. Add `http://127.0.0.1:28187/spotify/` as its
Redirect URI, then enter that application's Client ID in ScreenBridge's
**Connect Spotify** dialog and authorise your account.

### Connections and Android Receiver Management

- Direct USB transport and low-latency local Wi-Fi transport
- Six-digit first-connection pairing with separate remember choices on
  Windows and Android
- Authenticated Wi-Fi pairing with encrypted control and video traffic
- Receiver discovery and user-confirmed installation over USB
- Local QR download for installing the Android receiver without a USB cable
- Receiver version discovery and authenticated in-app updates over Wi-Fi
- Persistent display, touchpad, media panel, and device assignments

### Performance and Diagnostics

- Event-driven capture and a bounded shared GPU texture pool that avoid
  duplicate idle frames and stale-frame backlogs
- Paced Wi-Fi video transport with packet reordering and adaptive Reed-Solomon
  packet-loss recovery
- End-to-end Wi-Fi metrics that separate transport, MediaCodec decode, and
  Android presentation latency
- Structured logs with severity, component, session, transport, time, and text
  filters in the Windows settings dialog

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
   the device to Windows with a data-capable cable. To install the receiver
   without USB, open **Settings > Android app > Get app** on Windows and scan
   the local QR code.
4. Open ScreenBridge and select `+`, then choose **Display**, **Touchpad**,
   **Media Panel**, or **Virtual Deck**.
5. For a display, choose the Android device and transport, resolution, frame
   rate, bitrate, codec, and touch setting. For a touchpad, choose the device
   and configure pointer, scrolling, clicking, and gesture behavior.
6. Start the display, touchpad, media panel, or Virtual Deck session.
   ScreenBridge prompts
   to install the receiver over USB when required. On the first connection,
   confirm the same pairing code on Windows and Android.

When Windows discovers an older receiver over Wi-Fi, it marks the device as
requiring an update. An updater-capable receiver can accept the packaged APK
through its authenticated encrypted connection; Android then presents the
required installation confirmation.

Closing the main window keeps ScreenBridge and active sessions in the Windows
notification area. Use the notification-area menu to reopen the window or
exit the application.

> [!NOTE]
> The installer uses test-signed ScreenBridge display and virtual input
> drivers.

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
shards. A bounded reordering window and adaptive Reed-Solomon parity recover
short bursts of packet loss while expired frame assemblies are discarded.
Receiver feedback smooths pacing and adjusts loss-driven parity while
keyframe requests restore decoding after an unrecoverable loss. The selected
network bitrate is the complete transport budget. The encoder budget is
recalculated from the active FEC level and protocol overhead, so a clean link
gives more bandwidth back to the video encoder while a lossy link reserves
additional recovery capacity. The receiver reports frame-ready, MediaCodec
decode, and presentation timing separately, distinguishing decoder work from
Android output-queue and display-refresh waiting.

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

## Developer Documentation

- [Build and signing workflow](docs/BUILDING.md)
- [Component ownership and data flow](docs/ARCHITECTURE.md)
- [Virtual Deck plugins](docs/VIRTUAL_DECK_PLUGINS.md)

## License

All rights to the original ScreenBridge source code are reserved. Third-party
components and their license terms are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
