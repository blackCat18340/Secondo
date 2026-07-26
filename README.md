<p align="center">
  <img src="docs/assets/screenbridge-icon.png"
       alt="ScreenBridge icon"
       width="180">
</p>

<h1 align="center">ScreenBridge</h1>

<p align="center">
  <strong>把 Android 裝置變成 Windows 的有線 USB 外接螢幕。</strong><br>
  Turn an Android device into a wired USB external display for Windows.
</p>

ScreenBridge extends the Windows desktop to an Android device through a direct
USB connection. It does not depend on ParsecVDisplay and does not send video
through the LAN.

## Installing a release

Download `ScreenBridge-<version>-win-x64-setup.exe` from the matching GitHub
Release. The installer contains the Windows application, .NET 10 runtime, ADB
runtime, Android APK, virtual display driver, and uninstaller. Users do not
need Visual Studio, the .NET SDK, Android SDK, or Inno Setup. A Start menu
shortcut is always created, and the desktop-shortcut option is selected by
default.

The current 0.x package is an alpha build for Windows 11 x64 with a supported
hardware H.264 encoder. It requests administrator access because it installs
the virtual display driver. The driver is currently test-signed and the
installer is not yet Authenticode-signed, so this package is not a
production-trusted release.

Android USB debugging must be enabled. If the receiver is missing, the Windows
application asks the user before installing the bundled APK over the selected
USB connection.

## Source and release files

This repository is the source of truth. Generated packages under `artifacts/`,
downloaded SDKs, local settings, logs, signing keys, certificates, and user
pairing data are excluded from Git. GitHub Releases contain only the compiled
installer.

The installer does not copy the source tree or signing secrets onto a user's
computer. However, managed .NET assemblies can be decompiled, so keeping the
GitHub repository private does not make distributed application logic
impossible to inspect.

The production path is intentionally single-purpose:

```text
ScreenBridge IddCx display
  -> DXGI Desktop Duplication with cursor metadata
  -> D3D11 color conversion
  -> vendor-native hardware H.264 encoding
  -> ADB forwarding over the connected USB device
  -> Android MediaCodec
  -> fullscreen SurfaceView
```

Default mode:

- 2560 × 1600 at 120 Hz
- H.264 hardware encoding through NVENC, Intel oneVPL Quick Sync, or a
  hardware Media Foundation encoder selected for the display GPU
- Android hardware low-latency decoder
- Four compact landscape presets from Full HD through 2560 × 1600, matching
  portrait variants, and 50/60/90/120/144/165 Hz choices
- Automatic Android orientation and refresh-rate selection for each stream
- Up to four independent virtual displays and USB streams
- Four stable monitor slots that restore their last Windows layout and
  per-stream resolution, refresh rate, bitrate, and Android assignment
- Simultaneous ADB data transfer and USB charging; the available charge rate
  remains controlled by the Android device, cable, and USB port
- User-confirmed Android APK installation over the selected USB device
- Six-digit first-connection pairing with independent remember choices on
  Windows and Android
- Persistent Windows notification-area icon with minimize/close-to-tray
  behavior and an explicit Exit command
- Aspect-preserving Android presentation that scales until either width or
  height fills the device without stretching or cropping

Repository layout:

- `android/` — fullscreen Android receiver and MediaCodec decoder
- `windows/driver/` — ScreenBridge IddCx virtual display driver
- `windows/native/` — native display controller, DDA capture, and GPU encoders
- `windows/src/` — Windows UI, display agent, host, and packet protocol
- `scripts/` — installation, build, and packaging scripts
- `docs/` — architecture and build instructions

See [docs/BUILDING.md](docs/BUILDING.md) and
[docs/QUICKSTART.txt](docs/QUICKSTART.txt). Third-party attribution is listed
in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## License status

No project-wide open-source license has been granted yet. Except for the
third-party components and Microsoft-derived driver portions identified in
`THIRD_PARTY_NOTICES.md`, the repository remains under default copyright until
the owner selects and adds a project license.

The driver is currently test-signed. Protected video may remain black because
Windows DRM/HDCP does not treat this virtual display as a protected output.
