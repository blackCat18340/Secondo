<img src="assets/banner.webp" alt="Secondo: one Android device, four ways to use it" width="100%">

<p align="center">
  <a href="https://github.com/blackCat18340/Secondo/releases/latest">
    <img src="assets/readme/download-en.svg" height="44" alt="Download">
  </a>
  &nbsp;&nbsp;
  <a href="README.zh-TW.md">
    <img src="assets/readme/lang-zh.svg" height="44" alt="繁體中文">
  </a>
</p>

**Secondo** is a Windows 11 app with a Flutter companion app (`Android`, `iOS`)
that turns a phone or tablet into a Windows display, a virtual deck, a USB media
panel, or a touchpad. The PC and the device connect directly over USB or your
local network — no account, no cloud service.

## Features

### Display

Adds the Android device as a Windows display, up to four of them. It runs at the
device's native resolution and up to 165 FPS depending on the device's screen,
with a per-display **Low latency** toggle when you prefer faster interactive
response over a deeper smoothing buffer. Direct touch input maps back to Windows. 

### Virtual Deck

Keys, dials, and sliders arranged across pages that can switch automatically
with the active Windows app. A single key supports short press, long press, and
double press, and can:

- open apps, type text, send shortcuts, and control OBS
- control Spotify playback and volume
- play sound effects, optionally mixed into your microphone via the Mic APO
- control smart lights and home devices (power, brightness, color temperature, color, and more — local-first across TP-Link Kasa, Yeelight, WiZ, LIFX, Shelly, Tasmota, Xiaomi, and SwitchBot)
- display live CPU, GPU, and other hardware sensor readings
 
The deck can also run on the Windows desktop as an always-on-top window.

### Media Panel

A USB-connected device displays images, GIFs, video, and live CPU, GPU, memory,
storage, and network readings for a PC case or desk. Includes 20 preset layouts,
automatic startup, and automatic USB reconnect. USB only.

### Touchpad

Uses the device as a dedicated Windows precision touchpad with no virtual
display: tap, drag, two-finger scroll and zoom, and three- and four-finger
Windows gestures.

## Performance

Measured on Secondo 1.1.0 with an NVIDIA GeForce RTX 5080 (NVENC, HEVC, 50 Mbps)
streaming to a Lenovo TB373FU tablet (native 2944 × 1840, 144 Hz) over Wi-Fi.
Each cell shows measured panel FPS and median (P50) decode-to-display latency on
the tablet, recorded via Android SurfaceFlinger with zero lost UDP packets.

### Default mode

3-frame pacing buffer for smooth cadence (0.67% average drops across all 12
modes; 0.00% at native 2944 × 1840, 144 Hz and 4K, 60 Hz).

| Resolution | 60 Hz | 120 Hz | 144 Hz |
|---|---:|---:|---:|
| **1920 × 1080** | 60.0 FPS · 29.7 ms | 119.2 FPS · 22.8 ms | 143.6 FPS · 22.1 ms |
| **2560 × 1440** | 60.0 FPS · 27.9 ms | 116.6 FPS · 24.5 ms | 143.4 FPS · 22.8 ms |
| **2944 × 1840** (native) | 59.9 FPS · 30.1 ms | 118.0 FPS · 24.2 ms | 143.9 FPS · 24.2 ms |
| **3840 × 2160** | 60.1 FPS · 34.5 ms | 118.2 FPS · 25.4 ms | 143.6 FPS · 24.5 ms |

### Low latency mode

2-frame buffer enabled per display in Display Settings for faster response
(1.23% average drops across all 12 modes).

| Resolution | 60 Hz | 120 Hz | 144 Hz |
|---|---:|---:|---:|
| **1920 × 1080** | 59.5 FPS · 20.8 ms | 116.6 FPS · 15.5 ms | 142.9 FPS · 17.5 ms |
| **2560 × 1440** | 59.6 FPS · 21.7 ms | 117.6 FPS · 15.2 ms | 142.9 FPS · 17.5 ms |
| **2944 × 1840** (native) | 59.1 FPS · 23.1 ms | 118.8 FPS · 21.9 ms | 141.2 FPS · 15.2 ms |
| **3840 × 2160** | 59.7 FPS · 24.1 ms | 118.5 FPS · 20.3 ms | 143.2 FPS · 17.3 ms |

PC-side NVENC encoding takes 0.7–1.8 ms (1080p to 4K), and Wi-Fi round trip is
about 4 ms. When supported by the panel, 60 FPS streams use 120 Hz integer
cadence.

## Install

1. Download `Secondo-<version>-win-x64-setup.exe` from
   [Releases](https://github.com/blackCat18340/Secondo/releases/latest) and run
   it. Setup asks for administrator access to install the drivers.
2. In Secondo, open **Settings › Android app › Get app** and scan the QR code
   with the device to install the app. Over USB, turn on USB debugging and
   Secondo offers to install it for you.
3. Open the Android app. In Secondo, select **+** and choose **Display**,
   **Virtual Deck**, **Media Panel**, or **Touchpad**.
4. Pick the device and start. On the first connection, check that both screens
   show the same six-digit code.

Closing the main window keeps Secondo running in the notification area.

<details>
<summary>Optional: connect Spotify</summary>

With your Spotify Premium account, create a Web API app in the
[Spotify Developer Dashboard](https://developer.spotify.com/dashboard/create),
add `http://127.0.0.1:28187/spotify/` as its Redirect URI, then enter its
Client ID in Secondo's **Connect Spotify** dialog.

</details>

## Runtime Requirements

- Windows 11 x64 (administrator access required for driver setup)
- Android 11 or later
- Hardware H.264 encoder GPU (HEVC requires hardware support on both PC GPU and
  Android device); tested on RTX 3070 Ti, RTX 5080, and Intel Iris Xe Graphics
- USB data cable with USB debugging enabled, or shared local network (5/6 GHz)

> [!IMPORTANT]
> The display (`SecondoIdd`) and virtual input (`SecondoInput`) drivers are
> test-signed. Setup installs the Secondo driver certificate into Trusted Root
> and Trusted Publishers, and uninstalling Secondo removes it.

## Troubleshooting

- **The Android app says "Could not start. Please retry.":** Another app holds
  its network ports (TCP 28183, UDP 28182), such as an older ScreenBridge
  install. Force-stop or uninstall it, then open Secondo again.
- **Windows does not find the device over Wi-Fi:** Keep the Android app in the
  foreground and put both devices on the same network. Guest networks usually
  isolate clients from each other.
- **A USB device does not appear:** Use a data cable, enable USB debugging, and
  accept the USB debugging prompt on the device.
- **Anything else:** Open **Settings › Diagnostic logs › View logs** to filter
  and export logs.

## Repository Layout

| Path | Responsibility |
|---|---|
| `windows/src/` | Managed Windows apps and libraries: WPF UI (`Secondo.App`), streaming/session host (`Secondo.Host`), wire protocol (`Secondo.Protocol`), audio/monitoring/display libraries & agents (`Secondo.Audio`, `Secondo.AudioAgent`, `Secondo.DisplayAgent`, `Secondo.Monitoring`, `Secondo.MonitorAgent`, `Secondo.Windows`, `Secondo.DeckPluginSdk`) |
| `windows/driver/` | Virtual display driver (`SecondoIdd`, IddCx) and virtual HID input driver (`SecondoInput`) |
| `windows/native/` | Native C++ DXGI + NVENC/AMF/QSV capture (`Secondo.Capture`), microphone APO (`Secondo.MicApo`), native helpers (`Secondo.Native`), and the Rust Spotify client-protocol helper (`secondo-spotify`) |
| `windows/tests/` | Automated checks and UI preview harnesses (`Secondo.DisplayCheck`, `Secondo.DeckPreview`, `Secondo.AudioCheck`, `Secondo.SpotifyCheck`) |
| `mobile/` | Flutter receiver (`lib/`), Android Java/Kotlin/C++ decoder, VSync pacing, CPU topology & JCA crypto (`android/`), iOS runner (`ios/`), and Dart/JVM tests (`test/`, `android/app/src/test/`) |
| `installer/` & `scripts/` | Inno Setup definition (`Secondo.iss`) and build, signing, driver, install, and verification scripts |
| `assets/` | App icons, deck icon definitions, media panel presets, and cover banners (`assets/banner*.webp`) |
| `docs/` | Architecture, build workflow, and wire protocol specification |

Git-ignored local directories created during development:

- `.tools/` — repository-local Android SDK (`setup-android.ps1`), pinned Flutter SDK (`setup-flutter.ps1`), pub cache, and bundled fonts
- `secrets/` — Android release keystore and `secrets/android/signing.properties`
- `artifacts/` — packaged builds, installers, manifests, test renders, and benchmark reports

## Build & Local Install

Run from the repository root on **Windows 11 x64**. Build prerequisites:

- .NET SDK pinned by [global.json](global.json) (`10.0.302`)
- Visual Studio 2022 with MSVC v143 x64 and Spectre-mitigated libraries
- Windows 11 SDK (`10.0.26100`) and matching Windows Driver Kit (WDK)
- JDK 17 (`javac` on `PATH`), Rust stable (`x86_64-pc-windows-msvc`), and Inno Setup 6 or 7

Bootstrap the local Android and Flutter toolchains once:

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```

> [!NOTE]
> Run `build-installer.ps1` and `build-package.ps1` **without redirecting
> stderr** (`2>&1`, `*>`). Under Windows PowerShell 5.1, Cargo progress output
> on stderr turns into a terminating error.

```powershell
# Full Windows installer (bundles all Windows apps, drivers, native/Rust helpers, and signed Android APK)
.\scripts\build-installer.ps1 -Version 1.1.2

# Install locally and verify installed files against the manifest (prompts for UAC)
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly

# Application package only (artifacts/Secondo)
.\scripts\build-package.ps1 -Version 1.1.2 -Configuration Release

# Android receiver only (debug / signed release)
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release

# Rust Spotify helper only
cargo build --release --locked --manifest-path .\windows\native\secondo-spotify\Cargo.toml
```

Always deploy to `C:\Program Files\Secondo` via the installer so all five .NET
processes share the bundled private runtime (`app\dotnet`) and packaged APK
(`android\Secondo-Android.apk`). See [docs/BUILDING.md](docs/BUILDING.md) for
signing setup, driver certificates, and troubleshooting notes.

## Checks & Tests

```powershell
# Display streaming protocol, pacing & crypto checks
dotnet run --project windows/tests/Secondo.DisplayCheck/Secondo.DisplayCheck.csproj -c Release

# Windows UI / Deck / Media Panel preview checks (pass scenario name)
dotnet run --project windows/tests/Secondo.DeckPreview/Secondo.DeckPreview.csproj -c Release -- <scenario>

# Flutter static analysis and unit/widget tests (uses repository-local Flutter SDK)
$env:PUB_CACHE = (Resolve-Path .tools\pub-cache).Path
Push-Location mobile
..\.tools\flutter\bin\flutter.bat analyze --no-pub --fatal-infos
..\.tools\flutter\bin\flutter.bat test --no-pub
Pop-Location

# Shared deck icon consistency check
.\scripts\check-deck-icons.ps1
```

Android JVM unit tests live under `mobile/android/app/src/test/java/com/secondo/client/`.

## Documentation

| Document | Description |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · [繁體中文](docs/ARCHITECTURE.zh-TW.md) | System architecture, processes, transport, drivers, and smart-home local routes |
| [docs/BUILDING.md](docs/BUILDING.md) · [繁體中文](docs/BUILDING.zh-TW.md) | Toolchains, signing, packaging, local deployment, and version-bump checklist |
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | Wire protocol specification (TCP control, UDP video/FEC, pairing, telemetry) |
| [mobile/README.md](mobile/README.md) | Flutter mobile receiver build and iOS/Codemagic notes |

## License

Secondo's original source code is licensed under the [MIT License](LICENSE).
Portions of `windows/driver/` derived from Microsoft's Windows Driver Samples
remain under the Microsoft Public License ([MS-PL](windows/driver/LICENSE)).
Third-party components and licenses are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
