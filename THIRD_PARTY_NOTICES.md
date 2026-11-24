# Third-party notices

This inventory applies to **ScreenBridge 0.9.0**.
ScreenBridge includes or is built with the following third-party components.
This file does not change the license of ScreenBridge's original code.

## Microsoft Windows Driver Samples

Portions of the ScreenBridge Windows display and virtual input drivers are
derived from Microsoft's Windows Driver Samples.

Those portions retain their
Microsoft copyright notice and are distributed under the Microsoft Public
License (MS-PL). A complete copy is included at `windows/driver/LICENSE` in
source distributions and as `driver/LICENSE-MS-PL.txt` in application
packages.

Source: <https://github.com/microsoft/Windows-driver-samples>

## NVIDIA Video Codec SDK header

`windows/native/ScreenBridge.Capture/third_party/ffnvcodec/nvEncodeAPI.h`
contains NVIDIA's NVENC API declarations. Its copyright and permissive license
notice are retained at the top of that file.

## Intel oneVPL

The Intel Quick Sync encoding path includes Intel's oneVPL API headers and
Windows dispatcher, distributed under the MIT License. Its license and
third-party notices are included under `licenses/onevpl` in application
packages.

Source: <https://github.com/intel/libvpl>

## AMD Advanced Media Framework

The AMD encoding path includes AMF's API headers under
`windows/native/ScreenBridge.Capture/third_party/amf`, distributed under the
MIT License. The AMF runtime itself is not redistributed: it ships with the
AMD display driver and is loaded only when one is present. The licence is
included under `licenses/amf` in application packages.

Source: <https://github.com/GPUOpen-LibrariesAndSDKs/AMF>

## Android Debug Bridge

The packaged ADB runtime comes from Android SDK Platform-Tools. Its accompanying
`NOTICE.txt` is distributed beside `adb.exe` under `app/tools/adb`.

## QRCoder

The Windows application uses QRCoder to render local Android APK download
links as QR codes. QRCoder is distributed under the MIT License. Its complete
license is included under `licenses/qrcoder` in application packages.

Source: <https://github.com/Shane32/QRCoder>

## Microsoft WebView2 SDK

The retained Virtual Deck property-inspector host uses the Microsoft WebView2
SDK for plugin settings pages. The plugin manager entry is hidden in 0.9.0;
the SDK remains a packaged dependency. It is distributed under its three-clause
BSD license, included under `licenses/webview2` in application packages.

Source: <https://developer.microsoft.com/microsoft-edge/webview2/>

## NAudio

Virtual Deck soundboard playback uses NAudio 3.1.0, distributed under the MIT
License. Its complete license is included under `licenses/naudio` in
application packages.

Source: <https://github.com/naudio/NAudio>

## Hardware monitoring

Media Panel and Virtual Deck use LibreHardwareMonitorLib 0.9.6, DiskInfoToolkit,
RAMSPDToolkit-NDD, and BlackSharp.Core under MPL-2.0. The monitoring runtime
also includes HidSharp and Mono.Posix.NETStandard. Licenses, component
notices, and source links are included under `licenses/monitoring` in
application packages and `windows/src/ScreenBridge.Monitoring/third_party`
in source distributions.

Source: <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor>

## .NET

The single-file Windows installer contains the Microsoft .NET runtime for
self-contained execution. The applicable `LICENSE.txt` and
`ThirdPartyNotices.txt` from the installed .NET distribution are copied into
`licenses/dotnet` by the installer build.

## Inno Setup

The Windows setup executable is produced with Inno Setup. Inno Setup is a build
tool and its compiler is not checked into this repository. Commercial users
should review the current Inno Setup licensing terms before producing releases.

Source: <https://jrsoftware.org/isinfo.php>

## Smart home maker logos

Xiaomi QR sign-in and account API handling adapt the account protocol from
[Xiaomi Cloud Tokens Extractor](https://github.com/PiotrMachowski/Xiaomi-cloud-tokens-extractor),
Copyright (c) 2020 Piotr Machowski, under the MIT License. The license and source
notice are included in `licenses/xiaomi-tokens`.

The smart home setup screen lists the makers ScreenBridge can talk to and shows
each one's logo so the list can be read at a glance. Those logos are the
trademarks of their respective owners and are used only to identify the maker
whose devices ScreenBridge works with. No endorsement, sponsorship or
affiliation is claimed or implied, and none of these companies is involved with
this project.

The artwork is taken from the Home Assistant brands collection, which gathers it
for the same purpose. The files live under
`windows/src/ScreenBridge.App/Assets/Brands`. Any owner who would rather their
mark were not used here can have it removed: the setup screen falls back to a
plain tile for any maker with no artwork, so removing a file is the whole change.

Source: <https://github.com/home-assistant/brands>

## librespot

The Spotify client-protocol helper in `rust/screenbridge-spotify` is built
on librespot (<https://github.com/librespot-org/librespot>), licensed under
the MIT License. librespot is an independent reimplementation of the Spotify
client protocol and is not affiliated with or endorsed by Spotify AB.

## Flutter mobile receiver

The Android and iOS receiver uses Flutter and Dart (BSD-style licenses),
`bonsoir` (MIT), `pointycastle` (Bouncy Castle license), `flutter_secure_storage`
(BSD 3-Clause), `flutter_svg` (MIT), and the Flutter `path_provider` and
`video_player` packages (BSD-style licenses). Flutter embeds the resolved
dependencies' license texts in its license registry. The receiver's Licenses
screen exposes those texts. Dependency versions are recorded in
`mobile/pubspec.lock`.

## Phosphor Icons

The deck key icons in `assets/deck-icons.json` are Phosphor Icons in the fill
weight (<https://github.com/phosphor-icons/core>), licensed under the MIT
License. The `displayoff` drawing is Phosphor’s monitor with a slash composed
on the same grid, because the set has no monitor-off icon.

## Noto Sans TC (editor typography)

Copyright 2014–2021 Adobe. Licensed under the SIL Open Font License 1.1.
The bundled Regular (400) and Bold (700) static instances are generated from
Noto Sans TC's variable font using fontTools. Reserved Font Name: Source.
The full license is distributed in `Assets/Fonts/OFL-NotoSansTC.txt`.
Source: https://github.com/google/fonts/tree/main/ofl/notosanstc

