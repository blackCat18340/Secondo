# Building Secondo

**English** | [繁體中文](BUILDING.zh-TW.md)

Windows and mobile source version: **1.1.0**. Flutter receiver build: **87**.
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
storeFile=<your-keystore>.jks
storePassword=<keystore password>
keyAlias=<key-alias>
keyPassword=<key password>
```

Keep the keystore and signing properties outside version control. Use the
same signing key for subsequent APK updates.

## Build the Windows installer

```powershell
.\scripts\build-installer.ps1 -Version 1.1.0
```

This builds the Windows applications and agents, native capture and
microphone APO, display and input drivers, Rust Spotify helper, and Android
receiver. The five managed programs are published for `win-x64` and share
one private .NET runtime in `app\dotnet`, which they find relative to
themselves; nothing depends on a .NET install on the user's machine.

Output:

```text
artifacts\installer\Secondo-1.1.0-win-x64-setup.exe
artifacts\installer\Secondo-1.1.0-win-x64-setup.exe.json
artifacts\installer\Secondo-1.1.0-win-x64-setup.exe.manifest.json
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

Create the application package under `artifacts/Secondo`:

```powershell
.\scripts\build-package.ps1 -Version 1.1.0 -Configuration Release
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
cargo build --release --locked --manifest-path .\windows\native\secondo-spotify\Cargo.toml
```



## Optional checks

Validate the shared Deck icons after editing `assets/deck-icons.json`:

```powershell
.\scripts\check-deck-icons.ps1
```

Run acceptance checks separately after installation:

```powershell
.\scripts\verify-acceptance.ps1 `
  -Installer artifacts\installer\Secondo-1.1.0-win-x64-setup.exe `
  -Installed 'C:\Program Files\Secondo'
```



## Working notes

- Run `build-installer.ps1` and `build-package.ps1` without redirecting
  stderr (`2>&1`, `*>`). Under Windows PowerShell 5.1 cargo's ordinary stderr
  output then becomes a terminating error, and the build fails although cargo
  succeeded.
- `build-installer.ps1` cleans `windows\src\Secondo.App\obj`. The next
  incremental build of `windows\tests\Secondo.DeckPreview` fails with BG1002
  (missing `.baml`); build it with `-t:Rebuild`, and delete that `obj` folder
  first if Rebuild still fails. Rebuild empties the harness's `bin`, so copy
  `Secondo.Native.dll` back from `C:\Program Files\Secondo\app\host\`
  afterwards. Search build output for errors instead of reading only its last
  lines.
- Deploy through the installer. The five programs share one private .NET in
  `app\dotnet` through app-relative launcher paths; plain `bin\Release` output
  starts on the machine's .NET instead, and mixing the two breaks start-up.
  The package also carries `android\`, `driver\`, `licenses\` and
  `scripts\`; the APK phones receive is `android\Secondo-Android.apk`. Copy
  those subfolders one by one, never `/MIR` the install root (that deletes
  `unins000.exe`). To see which runtime a launcher picked, set
  `COREHOST_TRACE=1` and `COREHOST_TRACEFILE` and look for "Using
  app-relative location".
- Writing under `C:\Program Files\Secondo` needs elevation. Without it,
  robocopy prints "Access is denied" and still exits 0, so check file times,
  not the exit code.
- The drivers are test-signed with a "Secondo Driver Test Signing"
  certificate, which `build-package.ps1` finds, or creates, in the builder's
  personal certificate store.

### Android receiver

- Use the repository's Flutter SDK in `.tools\flutter` (pub cache
  `.tools\pub-cache`).
- To look at the phone deck before shipping, run
  `SB_CAPTURE_UI=1 flutter test test/ui_test.dart` in `mobile`; it renders the
  deck to `artifacts\flutter-ui`. `scripts\build-android.ps1` builds the APK.
- If Gradle fails with "Could not close incremental caches", build with
  `--android-project-arg=kotlin.incremental=false`.
- Several Android devices may be attached; check `adb devices -l` before
  installing. To put the installed build's receiver on a phone at once:
  `adb install -r "C:\Program Files\Secondo\android\Secondo-Android.apk"`.
- `flutter test` renders with Skia, while phones use Impeller, whose blurs and
  per-frame costs differ. Judge rendering changes on a device: the
  DeckPreview scenario `panel-snapshot` draws your current media panel the
  editor's way for comparison with `adb exec-out screencap`, and
  `dumpsys SurfaceFlinger --latency` on the receiver's `SurfaceView` layer
  gives the phone's frame times. Reinstalling the receiver ends a running
  media panel, so restart it afterwards.

## Updating the version

Keep these values aligned before building a release:


| File                                                    | Value                                       |
| ------------------------------------------------------- | ------------------------------------------- |
| `windows/Directory.Build.props`                         | Managed application version                 |
| `mobile/pubspec.yaml`                                   | `version`: name and incremented build code  |
| `windows/src/Secondo.App/AndroidPairingService.cs` | Packaged receiver version name and code     |
| `scripts/build-installer.ps1`                           | Default installer version                   |
| `scripts/build-package.ps1`                             | Default package version                     |
| `scripts/install-local.ps1`                             | Default installer filename                  |
| `installer/Secondo.iss`                            | Default `MyAppVersion`                      |


Update `README.md`, `README.zh-TW.md`, and the GitHub Release notes to match.
Product and protocol versions are managed independently.

A changed receiver needs a new build code in `mobile/pubspec.yaml` and
`PackagedVersionCode` even when the version name stays the same: the desktop
sends the receiver only to phones with a lower version code.
