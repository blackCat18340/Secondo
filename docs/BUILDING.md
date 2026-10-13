# Building ScreenBridge

**English** | [繁體中文](BUILDING.zh-TW.md)

This guide covers the Windows x64 application package, Android receiver,
IddCx display driver, UMDF virtual input driver, and single-file Windows
installer.

## Delivery verification

`build-installer.ps1` publishes one self-contained package and compiles that
exact payload. `package-manifest.json` records every file's SHA-256, the source
fingerprint, Build ID, and Android version code. The installer has a matching
`.exe.json` receipt. Editing source during packaging fails the build.

The installer build runs `verify-acceptance.ps1`. Its report separates build,
offline contracts, WPF render/handler checks, native-pointer checks, Android
unit tests, package integrity, installed files, and live device/account tests.
`Pass`, `Fail`, `Blocked`, and `NotRun` are distinct. A fixture is never counted
as a live Spotify or Android test.

```powershell
.\scripts\verify-acceptance.ps1 -Package artifacts\ScreenBridge `
  -Installer artifacts\installer\ScreenBridge-0.8.1-win-x64-setup.exe
.\scripts\install-local.ps1
.\scripts\install-local.ps1 -VerifyOnly
```

`install-local.ps1` runs the official installer, then compares the installed
manifest and all app files. A file timestamp is not installation evidence.
Use `-RequireComplete` for a release gate: missing or blocked required evidence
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
.\scripts\build-package.ps1 -Configuration Release
```

The standard package excludes the development `ScreenBridgeAudio` kernel
driver. To build it for a local driver-development machine, add
`-IncludeDevelopmentAudioDriver`. Do not publish that variant until its driver
package has Microsoft production signing for Secure Boot systems.

The script builds:

1. `ScreenBridge.Native`
2. `ScreenBridge.Capture`
3. `ScreenBridgeIdd` and `ScreenBridgeInput`
4. The managed Windows solution
5. The Android receiver
6. The distributable application layout

The output is written to:

```text
artifacts\ScreenBridge
```

Package layout:

| Path | Contents |
| --- | --- |
| `app\` | Windows UI and native display-control bridge |
| `app\display-agent\` | Elevated display adapter agent |
| `app\host\` | Host, native capture process, and oneVPL dispatcher |
| `app\tools\adb\` | Packaged Android Platform-Tools runtime |
| `android\` | ScreenBridge Android APK |
| `driver\` | IddCx and UMDF virtual input driver packages plus their test certificate |
| `scripts\` | Driver installation and removal scripts |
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
| `windows/src/ScreenBridge.App/AndroidPairingService.cs` | Packaged receiver and pairing protocol version |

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
