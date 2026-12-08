<img src="assets/banner.webp" alt="Secondo: one Android device, four ways to use it" width="100%">

[Download](https://github.com/blackCat18340/Secondo-Release/releases/latest) · [Releases](https://github.com/blackCat18340/Secondo-Release/releases) · [Release Notes](docs/RELEASE_NOTES.md) · [Architecture](docs/ARCHITECTURE.md) · [Building](docs/BUILDING.md) · [繁體中文](README.zh-TW.md)

**Secondo** is a Windows 11 app with a Flutter companion app (`Android`, `iOS`)
that turns a phone or tablet into a Windows display, a virtual deck, a USB media
panel, or a touchpad. The PC and the device connect directly over USB or your
local network — no account, no cloud service.

- **Current version**: `1.1.0` (Android build `86`)
- **Public release repository**:
  [blackCat18340/Secondo-Release](https://github.com/blackCat18340/Secondo-Release)
  (user-facing README copies live in
  [docs/release-readme/](docs/release-readme/README.md); **no source code goes
  there**)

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
- control local smart lights (power, brightness, color temperature, color)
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

Measured on **Secondo 1.1.0** with an NVIDIA GeForce RTX 5080 (NVENC, HEVC,
50 Mbps) streaming to a Lenovo TB373FU tablet (Android 16, native
`2944 × 1840 @ 144 Hz`) over Wi-Fi. Panel FPS and drop rates come from OS-level
`SurfaceFlinger --latency` (`PresentFence`) with zero lost UDP fragments; decode
and display times are medians (P50) from frame enqueue to VSync present.

| Resolution | Target | Default FPS (Drops) | Default Decode + Display | Low-latency FPS (Drops) | Low-latency Decode + Display |
|---|---:|---:|---:|---:|---:|
| 1920 × 1080 | 60 FPS | 60.0 (0.27%) | 29.7 ms | 59.5 (0.82%) | 20.8 ms |
| 1920 × 1080 | 120 FPS | 119.2 (0.68%) | 22.8 ms | 116.6 (2.90%) | 15.5 ms |
| 1920 × 1080 | 144 FPS | 143.6 (0.23%) | 22.1 ms | 142.9 (0.68%) | 17.5 ms |
| 2560 × 1440 | 60 FPS | 60.0 (0.00%) | 27.9 ms | 59.6 (0.68%) | 21.7 ms |
| 2560 × 1440 | 120 FPS | 116.6 (2.85%) | 24.5 ms | 117.6 (2.04%) | 15.2 ms |
| 2560 × 1440 | 144 FPS | 143.4 (0.34%) | 22.8 ms | 142.9 (0.68%) | 17.5 ms |
| 2944 × 1840 (native) | 60 FPS | 59.9 (0.27%) | 30.1 ms | 59.1 (1.49%) | 23.1 ms |
| 2944 × 1840 (native) | 120 FPS | 118.0 (1.70%) | 24.2 ms | 118.8 (1.01%) | 21.9 ms |
| 2944 × 1840 (native) | 144 FPS | 143.9 (0.00%) | 24.2 ms | 141.2 (1.87%) | 15.2 ms |
| 3840 × 2160 | 60 FPS | 60.1 (0.00%) | 34.5 ms | 59.7 (0.81%) | 24.1 ms |
| 3840 × 2160 | 120 FPS | 118.2 (1.55%) | 25.4 ms | 118.5 (1.28%) | 20.3 ms |
| 3840 × 2160 | 144 FPS | 143.6 (0.17%) | 24.5 ms | 143.2 (0.51%) | 17.3 ms |

- **Default mode** (Cap 3 pacing buffer): **0.67%** average panel drops across
  all 12 points, **0.00%** drops at native `2944 × 1840 @ 144 FPS` and
  `4K @ 60 FPS`, and `0.38–0.66 ms` P99 frame-time jitter at 144 FPS.
- **Low latency mode** (Cap 2 buffer): **15.2–17.5 ms** decode-to-display at
  144 FPS and **20.8–24.1 ms** at 60 FPS (using 120 Hz panel cadence when
  supported), with **1.23%** average panel drops.
- PC-side NVENC encoding takes about **0.7–1.8 ms** (1080p to 4K) and Wi-Fi
  round trip is about **4 ms**.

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

## Repository Layout

| Path | Responsibility |
|---|---|
| `windows/src/` | Managed Windows apps and libraries: WPF UI (`Secondo.App`), streaming/session host (`Secondo.Host`), wire protocol (`Secondo.Protocol`), audio/monitoring/display libraries & agents (`Secondo.Audio`, `Secondo.AudioAgent`, `Secondo.DisplayAgent`, `Secondo.Monitoring`, `Secondo.MonitorAgent`, `Secondo.Windows`, `Secondo.DeckPluginSdk`) |
| `windows/driver/` | Virtual display driver (`SecondoIdd`, IddCx) and virtual HID input driver (`SecondoInput`) |
| `windows/native/` | Native C++ DXGI + NVENC/AMF/QSV capture (`Secondo.Capture`), microphone APO (`Secondo.MicApo`), and native helpers (`Secondo.Native`) |
| `windows/tests/` | Automated checks and UI preview harnesses (`Secondo.DisplayCheck`, `Secondo.DeckPreview`, `Secondo.AudioCheck`, `Secondo.SpotifyCheck`, `Secondo.SmartHomeScan`) |
| `mobile/` | Flutter receiver (`lib/`), Android Java/Kotlin/C++ decoder, VSync pacing, CPU topology & JCA crypto (`android/`), iOS runner (`ios/`), and Dart/JVM tests (`test/`, `android/app/src/test/`) |
| `rust/secondo-spotify/` | Rust helper for local Spotify client-protocol integration |
| `protocol/` | Wire protocol specification ([PROTOCOL.md](protocol/PROTOCOL.md)) |
| `installer/` & `scripts/` | Inno Setup definition (`Secondo.iss`) and build, signing, driver, install, and verification scripts |
| `assets/` | App icons, deck icon definitions, brand guidelines, and cover banners (`assets/banner*.webp`) |
| `docs/` | Architecture, build workflow, design decisions, performance log, recording notes, release notes, and public README source (`docs/release-readme/`) |

Git-ignored local directories created during development:

- `.tools/` — repository-local Android SDK (`setup-android.ps1`), pinned Flutter SDK (`setup-flutter.ps1`), pub cache, and bundled fonts
- `secrets/` — Android release keystore (`screenbridge-release.jks`) and `secrets/android/signing.properties`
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
.\scripts\build-installer.ps1 -Version 1.1.0

# Install locally and verify installed files against the manifest (prompts for UAC)
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly

# Application package only (artifacts/Secondo)
.\scripts\build-package.ps1 -Version 1.1.0 -Configuration Release

# Android receiver only (debug / signed release)
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release

# Rust Spotify helper only
cargo build --release --locked --manifest-path .\rust\secondo-spotify\Cargo.toml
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
| [protocol/PROTOCOL.md](protocol/PROTOCOL.md) | Wire protocol specification (TCP control, UDP video/FEC, pairing, telemetry) |
| [docs/DESIGN.md](docs/DESIGN.md) | UI/UX design preferences and product decisions |
| [docs/PERFORMANCE.md](docs/PERFORMANCE.md) | Native-resolution streaming requirement and benchmark history |
| [docs/RECORDING.md](docs/RECORDING.md) | Capturing footage on devices for covers and demos |
| [docs/RELEASE_NOTES.md](docs/RELEASE_NOTES.md) · [繁體中文](docs/RELEASE_NOTES.zh-TW.md) | Release changelog and measured performance tables |
| [mobile/README.md](mobile/README.md) | Flutter mobile receiver build and iOS/Codemagic notes |
| [docs/release-readme/README.md](docs/release-readme/README.md) · [繁體中文](docs/release-readme/README.zh-TW.md) | User-facing README synced to the public `Secondo-Release` repository |
| [AGENTS.md](AGENTS.md) | Repository working rules, legacy ScreenBridge compatibility names, and constraints |

## Publishing a Release

1. Align versions across all files listed in [docs/BUILDING.md](docs/BUILDING.md#updating-the-version)
   (always increment the Android build code when the receiver changes).
2. Update `README.md`, `README.zh-TW.md`, `docs/RELEASE_NOTES*.md`, and the
   public README copies in [docs/release-readme/](docs/release-readme/README.md).
3. Run tests and build `artifacts\installer\Secondo-<version>-win-x64-setup.exe`.
4. Commit and tag `v<version>` in this private repo (`blackCat18340/Secondo`).
5. Copy **only** `docs/release-readme/README.md`,
   `docs/release-readme/README.zh-TW.md`, `THIRD_PARTY_NOTICES.md`, and
   `assets/banner*.webp` to `blackCat18340/Secondo-Release`, then publish GitHub
   Release `v<version>` with the installer executable.

## License

All rights reserved. Third-party components and licenses are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
