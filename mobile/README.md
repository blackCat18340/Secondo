# Secondo mobile receiver

Flutter receiver for Android, iPhone and iPad. Windows remains the host.
The shared Dart code handles pairing, encrypted control packets, Wi-Fi video
assembly/FEC, touch input, Virtual Deck and media panels. Android uses MediaCodec;
iOS uses AVSampleBufferDisplayLayer with H.264/HEVC hardware decoding.

## Build on Windows

From the repository root:

```powershell
.\scripts\setup-flutter.ps1
.\scripts\setup-android.ps1
.\scripts\build-android.ps1
.\scripts\build-android.ps1 -Release
```

Flutter is pinned to **3.47.8**, Dart **3.13.7**. Android requires API 30 or newer;
iPhone and iPad require iOS/iPadOS 15 or newer. The release APK uses the existing
`secrets/android/signing.properties` identity and application ID `com.secondo.client`,
so an update preserves app data. Pairing must be confirmed again after migrating
from the Java receiver; its stable device ID is retained.

APKs are under `mobile/build/app/outputs/flutter-apk/`. The Windows packaging
script includes the Flutter release APK. Flutter APKs exceed the old single-packet
Wi-Fi update limit; install them through USB or the Windows QR download window.
iOS uses TestFlight or another Apple-signed distribution method.

The waiting screen keeps the original receiver layout: app icon, name and a
single Windows connection prompt. Licenses and pairing reset are in the overflow
menu. Connected modes fill the screen; disconnect from Windows or use Android Back.
The app artwork is `assets/secondo.png` (full-bleed 1024 px, used for iOS,
legacy Android and the waiting screen) plus `assets/brand/secondo.ico` and
`assets/brand/secondo-android-foreground.png`. After replacing them, run
`.\scripts\update-app-icons.ps1` to regenerate Windows, Android and iOS icons.

## iPhone and iPad without a local Mac

Import this repository in Codemagic and select a workflow from
[`codemagic.yaml`](../codemagic.yaml):

- `ios-compile`: compiles an unsigned device app on a Mac runner. This checks
  compilation; its unsigned `.app` cannot be installed on an iPhone.
- `ios-testflight`: builds a signed IPA and sends it to TestFlight. Add an App Store
  Connect integration named **ScreenBridge App Store Connect**, register
  `com.secondo.client` in your Apple developer account and App Store Connect,
  and enable automatic distribution signing in Codemagic. Keep credentials in
  Codemagic; they do not belong in this repository.
- `android`: analyzes, tests and builds a debug APK.

Open Secondo on the mobile device, allow local network access, and select it
in Secondo on Windows. Confirm the same pairing code on both devices.
The Windows session selects display, touchpad, media or Deck mode. Bonjour
advertises `_secondo._tcp`; Wi-Fi control uses TCP 28183 and encrypted video
uses an ephemeral UDP port. Keep the app in the foreground. Backgrounding ends the
session; reopening advertises the receiver again.

Android USB keeps the existing ADB endpoint. The iOS receiver exposes the same TCP
listener; Windows Apple USB/usbmux transport is not implemented, so iPhone/iPad
connections use Wi-Fi. MP4 is supported for iOS media panels; WebM panels must
be converted to MP4 first.

## Verification

```powershell
$env:PUB_CACHE = (Resolve-Path .tools\pub-cache).Path
Push-Location mobile
..\.tools\flutter\bin\flutter.bat analyze --no-pub --fatal-infos
..\.tools\flutter\bin\flutter.bat test --no-pub
Pop-Location
```

The Dart tests cover P-256 ECDH agreement, pairing and session key derivation,
AES-256-GCM control-channel crypto, fragmented/replayed TCP packets, verified
asset transfer, encrypted Virtual Deck sessions, gesture dispatch, media panel
layout/glow rendering, and mobile/tablet geometry. Set `SB_CAPTURE_UI=1` when
running `test/ui_test.dart` to capture Flutter renders under
`artifacts/flutter-ui/`.

Android JVM unit tests under `mobile/android/app/src/test/java/com/secondo/client/`
cover `ControlChannelCrypto`, `CpuTopologyScheduler`, and `FramePacingScheduler`.

A local Windows machine cannot compile the iOS runner; iOS builds and device
validation run through the Codemagic workflows in [`codemagic.yaml`](../codemagic.yaml).
