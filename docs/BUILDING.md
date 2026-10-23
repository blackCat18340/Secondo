# Building ScreenBridge

**English** | [繁體中文](BUILDING.zh-TW.md)

Applies to **ScreenBridge 0.8.1**; Android `versionCode` is **53**.
See [release notes](RELEASE_NOTES.md).

This guide covers the Windows x64 application package, Android receiver,
IddCx display driver, UMDF virtual input driver, and single-file Windows
installer.

## Delivery verification

`build-installer.ps1` publishes one self-contained package and compiles that
exact payload. `package-manifest.json` records every file's SHA-256, the source
fingerprint, Build ID, and Android version code. The installer has a matching
`.exe.json` receipt and an `.exe.manifest.json` file list. Both remain beside
the installer after temporary packages are cleaned. Editing source during
packaging fails the build.

Regression checks run separately through `verify-acceptance.ps1`; they are not
an installer build gate. Its report separates build,
offline contracts, WPF render/handler checks, native-pointer checks, Android
unit tests, package integrity, installed files, and live device/account tests.
`Pass`, `Fail`, `Blocked`, and `NotRun` are distinct. A fixture is never counted
as a live Spotify or Android test.

```powershell
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly

# Optional, separate regression run after installation:
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\ScreenBridge-0.8.1-win-x64-setup.exe `
  -Installed 'C:\Program Files\ScreenBridge'
```

`install-local.ps1` runs the official installer, then compares the installed
manifest and all app files against that retained file list. It does not need
the temporary package directory. A file timestamp is not installation evidence.
The packaging receipt records `PackageIntegrity: "Pass"`,
`ContractGate: "NotRun"`, and `AcceptanceComplete: false`; it does not claim
that device or account tests passed. Add `-RequireComplete` only when requesting
a complete acceptance run: missing or blocked required evidence
returns exit code 2. Live evidence must identify this Build ID and source
fingerprint, declare `RunType: "live"`, and provide case IDs, statuses, and
hashed evidence files under `artifacts`; pass it using `-LiveEvidence`.

## Build Environment

Use a Windows 11 x64 development machine with:

- .NET SDK `10.0.302` or a compatible SDK selected by `global.json`
- Visual Studio 2022 with the MSVC v143 x64 C++ toolset
- MSVC Spectre-mitigated libraries
- Windows 11 SDK `10.0.26100`
- Windows Driver Kit for the Windows 11 SDK
- JDK 17
- Inno Setup 6 or 7 for installer generation
- The Rust stable toolchain, for the Spotify client-protocol helper
  (`rustup-init -y --profile minimal`; the MSVC toolset above is the linker
  it uses)

The native capture project uses C++20. The Android project targets API 35 and
requires Java 17.

## Prepare the Android Toolchain

From the repository root:

```powershell
.\scripts\setup-android.ps1
```

The script prepares these tools under `.tools`:

- Android command-line tools
- Android SDK Platform 35
- Android Build Tools 35.0.0
- Android Platform-Tools
- Gradle 8.9

It also writes `android/local.properties` with the repository-local SDK path.

## Build the Complete Application Package

The standard Release build is:

```powershell
.\scripts\build-package.ps1 -Version 0.8.1 -Configuration Release
```

`build-package.ps1` builds the Rust Spotify helper automatically. The full
installer command uses an isolated `artifacts/.build` workspace and removes
package staging plus Rust, .NET, Gradle, native, and driver intermediates on
both success and failure. It leaves only the installer, its packaging receipt,
and its file manifest under `artifacts/installer`. Put temporary test and render
outputs under `artifacts/.build`; preserve any evidence that is still needed
before clearing that directory. Pass `-KeepBuildIntermediates` to
`build-installer.ps1` only when diagnosing a build failure.

Soundboard injection uses `ScreenBridge.AudioAgent` and the native
`ScreenBridge.MicApo` component on the physical microphone. The package builds
both components; it does not create a virtual audio input device.
The service attaches the APO to the selected original microphone. Local effect
playback uses the Windows default output. Per-action gain is 0–200%; the
computer-wide soundboard master is 0–100% and does not alter microphone voice
gain. VB-CABLE is not part of the 0.8.1 package.

README demo videos and their covers under [`vid/`](../vid/README.md) are
documentation assets, not generated test output. Keep them during cleanup.

The script builds:

1. `ScreenBridge.Native`
2. `ScreenBridge.Capture`
3. `ScreenBridgeIdd` and `ScreenBridgeInput`
4. `ScreenBridge.MicApo`
5. The Android receiver
6. The managed Windows applications and agents
7. The distributable application layout

The output is written to:

```text
artifacts\ScreenBridge
```

Package layout:

| Path | Contents |
| --- | --- |
| `app\` | Windows UI and native display-control bridge |
| `app\display-agent\` | Elevated display adapter agent |
| `app\monitor-agent\` | Isolated hardware monitoring agent |
| `app\audio-agent\` | Audio service, microphone APO, and their self-contained runtime |
| `app\host\` | Host, native capture process, and oneVPL dispatcher |
| `app\tools\adb\` | Packaged Android Platform-Tools runtime |
| `android\` | ScreenBridge Android APK |
| `driver\` | IddCx and UMDF virtual input driver packages plus their test certificate |
| `scripts\` | Display/input driver and microphone APO installation and removal scripts |
| `licenses\` | Packaged third-party license files |

The application package embeds the signed
`android\app\build\outputs\apk\release\app-release.apk` as
`android\ScreenBridge-Android.apk`.

## Build Individual Components

### Android Receiver

Build the debug APK:

```powershell
.\scripts\build-android.ps1
```

Build the release APK:

```powershell
.\scripts\build-android.ps1 -Release
```

Release builds read `android\signing.properties`:

```properties
storeFile=../secrets/android/screenbridge-release.jks
storePassword=<keystore password>
keyAlias=screenbridge
keyPassword=<key password>
```

Keep the referenced keystore and `signing.properties` outside version control.
Every published APK must use the same signing key.

Outputs:

```text
android\app\build\outputs\apk\debug\app-debug.apk
android\app\build\outputs\apk\release\app-release.apk
```

### Native Windows Components

Run these commands from a Visual Studio Developer PowerShell:

```powershell
msbuild .\windows\native\ScreenBridge.Native\ScreenBridge.Native.vcxproj `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /m:1

msbuild .\windows\native\ScreenBridge.Capture\ScreenBridge.Capture.vcxproj `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /m:1

msbuild .\windows\driver\ScreenBridgeIdd.sln `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /p:Inf2CatUseLocalTime=true `
  /m:1
```

### Deck Icons

The deck icons are one file, `assets/deck-icons.json`, which the desktop
embeds and the Android client carries as an asset. They used to be Segoe
Fluent code points on Windows and hand-written Canvas routines on Android --
two sets of artwork for one set of names.

Validate the shared icon source after a change:

```powershell
& .\scripts\check-deck-icons.ps1
```

`scripts\check-deck-icons.ps1` fails if either platform grows an icon table
of its own again.

### Spotify Client-Protocol Helper

`rust/screenbridge-spotify` reads the playlists the Spotify Web API will not
list. Since February 2026 the Web API returns a playlist's items only to its
owner or a collaborator, and the public embed page that is left stops at 100
songs and carries no cover for any of them. Spotify's own clients do not use
the Web API for this, so neither does ScreenBridge: this is a small binary on
top of [librespot](https://github.com/librespot-org/librespot), the library
every open-source Spotify client is built on.

```powershell
cargo build --release --locked --manifest-path .\rust\screenbridge-spotify\Cargo.toml
```

`build-package.ps1` runs this command and copies the result next to the host.

Two things that cost an afternoon each if they are not written down:

- **`vergen` must stay on the 9.0 line.** librespot-core 0.8.0's build script
  mixes `vergen` with `vergen-gitcl`, and `vergen` 9.1 moved to
  `vergen-lib` 9.x while `vergen-gitcl` is still on `vergen-lib` 0.1.x. The
  build then fails with "the trait bound `vergen::feature::build::Build:
  vergen_lib::entries::Add` is not satisfied". `Cargo.lock` pins it; if the
  lock is regenerated, pin it again with
  `cargo update -p vergen --precise 9.0.6`.
- **The access token must carry the `streaming` scope.** Spotify's access
  point answers `Permission denied { Login failed with reason: Bad
  credentials }` without it, which looks like a bad token rather than a
  missing scope. `SpotifyClient.ProtocolScopes` holds librespot's own list.

### Managed Windows Components

```powershell
dotnet msbuild .\windows\ScreenBridge.sln `
  -restore `
  -p:Configuration=Release `
  -m:1 `
  -nr:false `
  -p:BuildInParallel=false
```

Build the native projects before the managed solution so the WPF application
can copy `ScreenBridge.Native.dll` into its output.

## Build the Windows Installer

Create the application package and installer:

```powershell
.\scripts\build-installer.ps1 -Version 0.8.1
```

The installer build:

1. Creates the Release application package.
2. Builds the signed Android Release APK.
3. Publishes the managed applications as self-contained `win-x64` files.
4. Adds the packaged runtime and third-party licenses.
5. Verifies the required payload.
6. Compiles the Inno Setup definition.

The output is:

```text
artifacts\installer\ScreenBridge-0.8.1-win-x64-setup.exe
```

The installer version argument controls the setup filename and installer
metadata. Keep it synchronized with the managed and Android version fields
listed below.

## Install the Packaged Driver

The installer performs driver installation automatically. For a locally built
application package, open an elevated PowerShell and run:

```powershell
powershell -ExecutionPolicy Bypass `
  -File .\artifacts\ScreenBridge\scripts\install-driver.ps1
```

Remove the locally packaged driver with:

```powershell
powershell -ExecutionPolicy Bypass `
  -File .\artifacts\ScreenBridge\scripts\uninstall-driver.ps1
```

The installation script stages both driver packages, trusts the current test
certificate, preserves existing ScreenBridge software-device identities
during upgrades, and verifies that the display and virtual input interfaces
are active.

## Version Update Checklist

Update every product version before producing a release:

| File | Field |
| --- | --- |
| `windows/Directory.Build.props` | Managed application version |
| `android/app/build.gradle.kts` | `versionName` and incremented `versionCode` |
| `scripts/build-installer.ps1` | Default installer version |
| `installer/ScreenBridge.iss` | Default `MyAppVersion` |
| `windows/src/ScreenBridge.App/AndroidPairingService.cs` | Packaged receiver version name and code |
| `README*.md`, `docs/*.md`, `protocol/PROTOCOL.md` | Product version, release behavior, and documentation links |

For 0.8.1 the managed version, Android `versionName`, packaged receiver name,
and installer defaults are all `0.8.1`; both Android version-code fields are
`53`. Protocol numbers are independent and are not bumped for a documentation
update. The [encoder GPU note](ENCODER_GPU.zh-TW.md) remains a design proposal.

Then build the installer with the same version:

```powershell
.\scripts\build-installer.ps1 -Version 0.8.1
```

## Release Signing

A signed public release requires:

1. A stable Android release keystore for the release APK
2. Microsoft signing for every distributed Windows driver package
3. Authenticode signing for the Windows setup executable
4. Installation and upgrade verification on a clean Windows 11 x64 machine

Store private keys, certificate passwords, and signing properties outside the
repository and provide them to automated builds through protected secrets.

## Release Verification

Before publishing an installer:

1. Install it on a clean Windows 11 x64 system.
2. Confirm that the ScreenBridge display adapter starts successfully.
3. Connect and pair an Android device through the packaged USB receiver flow.
4. Test one preset mode and the device's native landscape and portrait modes.
5. Verify H.264 and HEVC on supported hardware, the selected FPS, touch input,
   cursor visibility, and USB reconnect.
6. Keep the receiver Activity open on the same local network and verify that
   discovery appears, cross-host streaming ownership changes promptly, and
   the device disappears after the Activity is closed.
7. Exercise Wi-Fi with mild packet loss and verify clean recovered frames,
   bounded frame assembly, keyframe recovery, and encoder bitrate changes
   that follow the active FEC level without restarting capture.
8. Test multiple independent ScreenBridge displays and confirm that USB and
   Wi-Fi entries for one physical device cannot be assigned twice.
9. Install an older updater-capable receiver, confirm that Wi-Fi discovery
   reports its version, and complete the authenticated in-app update using the
   packaged APK.
10. Confirm that an unchanged desktop leaves the encoder idle.
11. Run a high-refresh-rate stream beside a GPU-intensive application and
   verify foreground frame rate plus physical keyboard and mouse input.
12. Add a touchpad, verify USB and Wi-Fi pointer movement, clicking, dragging,
    scrolling with inertia, two-finger browser back and forward navigation,
    zoom, palm rejection, and three- and four-finger gestures. Confirm that
    ordinary pointer movement never becomes a click or drag. Enable
    three-finger drag and verify it replaces three-finger app gestures, then
    confirm the device cannot be assigned to an active display. Open a UAC
    confirmation prompt and verify that pointer movement and clicking remain
    available.
13. Install the new version over the previous release.
14. Run the uninstaller and confirm that the application and driver are
   removed.
