# Building ScreenBridge

**English** | [繁體中文](BUILDING.zh-TW.md)

Windows and mobile source version: **0.9.0**. Flutter receiver build: **62**.
Run the commands below from the repository root on Windows 11 x64.

## Prerequisites



- .NET SDK selected by [global.json](../global.json), currently `10.0.302`
- Visual Studio 2022 with MSVC v143 x64 and Spectre-mitigated libraries
- Windows 11 SDK `10.0.26100` and the matching Windows Driver Kit
- JDK 17, with `javac` on `PATH`
- Rust stable with the MSVC target
- Inno Setup 6 or 7

Prepare the repository-local Android tools and pinned Flutter SDK:

```powershell
.\scripts\setup-android.ps1
.\scripts\setup-flutter.ps1
```



## Android release signing

The Windows installer includes a signed Android release APK. Before building
it, create `secrets/android/signing.properties` next to your own keystore:

```properties
storeFile=screenbridge-release.jks
storePassword=<keystore password>
keyAlias=screenbridge
keyPassword=<key password>
```

Keep the keystore and signing properties outside version control. Use the
same signing key for subsequent APK updates.

## Build the Windows installer

```powershell
.\scripts\build-installer.ps1 -Version 0.9.0
```

This builds the Windows applications and agents, native capture and
microphone APO, display and input drivers, Rust Spotify helper, and Android
receiver. The five managed programs are published for `win-x64` and share
one private .NET runtime in `app\dotnet`, which they find relative to
themselves; nothing depends on a .NET install on the user's machine.

Output:

```text
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe.json
artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe.manifest.json
```

The JSON files record the installer hash and packaged file hashes. Keep them
beside the installer for installation verification. Packaging checks file
integrity; regression and device tests run separately.

The installer build cleans its staging directories and build intermediates
on success or failure. Use `-KeepBuildIntermediates` when diagnosing a build
failure.

## Install or verify locally

Run the installer and verify the installed files:

```powershell
.\scripts\install-local.ps1
```

Verify an existing installation against the saved manifest:

```powershell
.\scripts\install-local.ps1 -VerifyOnly
```

The installer handles driver and audio-service setup. Windows prompts for
elevation during installation. The driver projects use test signing for local
development; public distribution requires production driver and installer
signing.

## Build without an installer

Create the application package under `artifacts/ScreenBridge`:

```powershell
.\scripts\build-package.ps1 -Version 0.9.0 -Configuration Release
```

The package contains `app/`, `android/`, `driver/`, `scripts/`, `licenses/`,
and `package-manifest.json`. It includes the microphone APO and audio service
under `app/audio-agent/`.

Build only the Android receiver:

```powershell
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release
```

The APKs are written to `mobile/build/app/outputs/flutter-apk/app-debug.apk`
and `mobile/build/app/outputs/flutter-apk/app-release.apk`, respectively.
The debug build does not require release signing properties.

The mobile receiver is built from [`mobile/`](../mobile/README.md). Its Android
project uses SDK 36 and the Gradle wrapper checked into `mobile/android/`.
For iPhone/iPad, use the root `codemagic.yaml` workflows on a macOS runner;
the mobile build guide describes unsigned compilation and TestFlight signing.

Build only the Spotify helper, using the checked-in dependency lock:

```powershell
cargo build --release --locked --manifest-path .\rust\screenbridge-spotify\Cargo.toml
```



## Optional checks

Validate the shared Deck icons after editing `assets/deck-icons.json`:

```powershell
.\scripts\check-deck-icons.ps1
```

Run acceptance checks separately after installation:

```powershell
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\ScreenBridge-0.9.0-win-x64-setup.exe `
  -Installed 'C:\Program Files\ScreenBridge'
```



## Updating the version

Keep these values aligned before building a release:


| File                                                    | Value                                       |
| ------------------------------------------------------- | ------------------------------------------- |
| `windows/Directory.Build.props`                         | Managed application version                 |
| `mobile/pubspec.yaml`                                   | `version`: name and incremented build code  |
| `windows/src/ScreenBridge.App/AndroidPairingService.cs` | Packaged receiver version name and code     |
| `scripts/build-installer.ps1`                           | Default installer version                   |
| `scripts/install-local.ps1`                             | Default installer filename                  |
| `installer/ScreenBridge.iss`                            | Default `MyAppVersion`                      |


Update the README and release notes to match. Product and protocol versions
are managed independently.
