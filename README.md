# Secondo (Source)

**English** | [繁體中文](README.zh-TW.md)

Private source repository for **Secondo** — a Windows 11 host application and
Flutter mobile receiver (`Android`, `iOS`) that turn a phone or tablet into a
Windows display, virtual deck, USB media panel, or touchpad over USB or local
Wi-Fi with no cloud account.

- **Current version**: `1.1.0` (Android build `86`) — see [Release Notes](docs/RELEASE_NOTES.md)
- **Public downloads & user-facing README**:
  [blackCat18340/Secondo-Release](https://github.com/blackCat18340/Secondo-Release)
  (source copies kept in [docs/release-readme/](docs/release-readme/README.md);
  **no source code goes to the public release repository**)

## Repository Layout

| Path | Responsibility |
|---|---|
| `windows/src/` | Managed Windows apps and libraries: WPF UI (`Secondo.App`), session/streaming host (`Secondo.Host`), wire protocol (`Secondo.Protocol`), audio/monitoring/display libraries & agents (`Secondo.Audio`, `Secondo.AudioAgent`, `Secondo.DisplayAgent`, `Secondo.Monitoring`, `Secondo.MonitorAgent`, `Secondo.Windows`, `Secondo.DeckPluginSdk`) |
| `windows/driver/` | Virtual display driver (`SecondoIdd`, IddCx) and virtual HID input driver (`SecondoInput`) |
| `windows/native/` | Native C++ DXGI + NVENC/AMF/QSV capture (`Secondo.Capture`), microphone APO (`Secondo.MicApo`), and native helpers (`Secondo.Native`) |
| `windows/tests/` | Automated checks and UI preview harnesses (`Secondo.DisplayCheck`, `Secondo.DeckPreview`, `Secondo.AudioCheck`, `Secondo.SpotifyCheck`, `Secondo.SmartHomeScan`) |
| `mobile/` | Flutter receiver (`lib/`), Android Java/Kotlin/C++ decoder, VSync pacing, CPU topology & JCA crypto (`android/`), iOS runner (`ios/`), and Dart/JVM tests (`test/`, `android/app/src/test/`) |
| `rust/secondo-spotify/` | Rust helper for local Spotify client-protocol integration |
| `protocol/` | Wire protocol specification ([PROTOCOL.md](protocol/PROTOCOL.md)) |
| `installer/` & `scripts/` | Inno Setup definition (`Secondo.iss`) and build, signing, driver, install, and verification scripts |
| `assets/` | App icons, deck icon definitions, brand guidelines, and public README cover banners (`assets/banner*.webp`) |
| `docs/` | Architecture, build workflow, design decisions, performance log, recording notes, release notes, and public README source (`docs/release-readme/`) |

Git-ignored local directories created during development:

- `.tools/` — repository-local Android SDK (`setup-android.ps1`), pinned Flutter SDK (`setup-flutter.ps1`), pub cache, and bundled fonts
- `secrets/` — Android release keystore (`screenbridge-release.jks`) and `secrets/android/signing.properties`
- `artifacts/` — packaged builds, installers, manifests, test renders, and benchmark reports

## Prerequisites & Setup

Run all commands from the repository root on **Windows 11 x64**:

- .NET SDK pinned by [global.json](global.json) (`10.0.302`)
- Visual Studio 2022 with MSVC v143 x64 and Spectre-mitigated libraries
- Windows 11 SDK (`10.0.26100`) and matching Windows Driver Kit (WDK)
- JDK 17 (`javac` on `PATH`), Rust stable (`x86_64-pc-windows-msvc`), and Inno Setup 6 or 7

Bootstrap the local Android and Flutter toolchains:

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```

## Build & Local Install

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
2. Update [docs/RELEASE_NOTES.md](docs/RELEASE_NOTES.md),
   [docs/RELEASE_NOTES.zh-TW.md](docs/RELEASE_NOTES.zh-TW.md), and the public
   README copies in [docs/release-readme/](docs/release-readme/README.md).
3. Run tests and build `artifacts\installer\Secondo-<version>-win-x64-setup.exe`.
4. Commit and tag `v<version>` in this private repo (`blackCat18340/Secondo`).
5. Copy **only** `docs/release-readme/README.md`,
   `docs/release-readme/README.zh-TW.md`, `THIRD_PARTY_NOTICES.md`, and
   `assets/banner*.webp` to `blackCat18340/Secondo-Release`, then publish GitHub
   Release `v<version>` with the installer executable.

## License

All rights reserved. Third-party components and licenses are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
