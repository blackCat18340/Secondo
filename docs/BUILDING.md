# Building ScreenBridge

## Requirements

- Windows 11
- .NET 10 SDK (the version selected by `global.json`)
- Visual Studio 2022 C++ build tools
- Windows 11 SDK/WDK
- JDK 17
- Android SDK platform and build-tools 35
- Inno Setup 6 or 7 when producing the single-file installer

The NVENC API header required by the native capture project is vendored under
`windows/native/ScreenBridge.Capture/third_party`.

## Android

```powershell
.\scripts\setup-android.ps1
.\scripts\build-android.ps1
```

The APK is written to:

```text
android/app/build/outputs/apk/debug/app-debug.apk
```

Install it with:

```powershell
.\scripts\install-android.ps1
```

USB debugging must be enabled because the production transport uses ADB
forwarding over the connected USB device.

The default package currently uses the debug-signed APK for alpha testing. Do
not use that APK for a production release. Configure a stable release keystore
outside this repository, back it up securely, and use the same key for every
future Android update. Keystores and signing properties are ignored by Git.

## Windows

Build the native DDA/NVENC capture:

```powershell
msbuild .\windows\native\ScreenBridge.Capture\ScreenBridge.Capture.vcxproj `
  /p:Configuration=Release /p:Platform=x64
```

Build the managed solution:

```powershell
dotnet msbuild .\windows\ScreenBridge.sln -restore `
  -p:Configuration=Release -m:1 -p:BuildInParallel=false
```

Create the complete application package:

```powershell
.\scripts\build-package.ps1
```

The package is written to `artifacts/ScreenBridge`. It contains the Windows
application, Host, DisplayAgent, native capture, ADB runtime, driver package,
Android APK, and quick-start guide. FFmpeg, libusb, UsbDk, and test sources are
not runtime dependencies.

Create the single-file Windows installer:

```powershell
.\scripts\build-installer.ps1 -Version 0.1.0
```

The installer and SHA-256 checksum are written to `artifacts/installer`. The
managed applications are published self-contained for `win-x64`, so end users
do not need to install .NET separately. Build output and installer payloads
remain ignored by Git; attach the final `.exe` and `.sha256` files to a GitHub
Release instead of committing them to the repository.

## Driver

Build `windows/driver/ScreenBridgeIdd.sln` for x64 Release with the WDK. Install
the resulting package from an elevated PowerShell window:

```powershell
.\scripts\install-driver.ps1
```

The managed DisplayAgent performs the one-time elevated creation of the
software display adapter when needed. The Windows UI owns the adapter's monitor
connectors and creates or removes them during the application session. A retail
release still requires Microsoft driver signing. The current alpha installer
trusts and installs the local WDK test certificate; never commit or distribute
the corresponding private key.

## Production signing

Before presenting a release as production-ready:

1. Sign the driver package through the Microsoft Hardware Developer Program.
2. Authenticode-sign the setup executable with a trusted code-signing
   certificate.
3. Replace the debug Android APK with a release APK signed by the project's
   stable Android key.
4. Verify the installer on a clean Windows 11 x64 machine.

All private keys, passwords, certificate files, and signing-property files must
stay outside the repository. Store CI values only in protected repository
secrets.
