# Third-party notices

This inventory applies to **Secondo 1.1.0**.
Secondo includes or is built with the following third-party components.
This file does not change the license of Secondo's original code.

## Microsoft Windows Driver Samples

Portions of the Secondo Windows display and virtual input drivers are
derived from Microsoft's Windows Driver Samples.

Those portions retain their
Microsoft copyright notice and are distributed under the Microsoft Public
License (MS-PL). A complete copy is included at `windows/driver/LICENSE` in
source distributions and as `driver/LICENSE-MS-PL.txt` in application
packages.

Source: <https://github.com/microsoft/Windows-driver-samples>

## NVIDIA Video Codec SDK header

`windows/native/Secondo.Capture/third_party/ffnvcodec/nvEncodeAPI.h`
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
`windows/native/Secondo.Capture/third_party/amf`, distributed under the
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
SDK for plugin settings pages. The plugin manager entry is currently hidden;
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
application packages and `windows/src/Secondo.Monitoring/third_party`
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

The smart home setup screen lists the makers Secondo can talk to and shows
each one's logo so the list can be read at a glance. Those logos are the
trademarks of their respective owners and are used only to identify the maker
whose devices Secondo works with. No endorsement, sponsorship or
affiliation is claimed or implied, and none of these companies is involved with
this project.

The artwork is taken from the Home Assistant brands collection, which gathers it
for the same purpose. The files live under
`windows/src/Secondo.App/Assets/Brands`. Any owner who would rather their
mark were not used here can have it removed: the setup screen falls back to a
plain tile for any maker with no artwork, so removing a file is the whole change.

Source: <https://github.com/home-assistant/brands>

## librespot

The Spotify client-protocol helper in `windows/native/secondo-spotify` is built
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

## Media panel fonts

Secondo installs these fonts for media panel widgets under `app/fonts`.
Each is distributed under the license named here; the full text of each
license is in `licenses/fonts/<id>.txt`. A font is sent to an Android
receiver only when a panel uses it.

| Font | License | Source |
| --- | --- | --- |
| Orbitron | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/orbitron |
| Rajdhani | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/rajdhani |
| Michroma | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/michroma |
| Chakra Petch | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/chakrapetch |
| Audiowide | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/audiowide |
| Exo 2 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/exo2 |
| Oxanium | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/oxanium |
| Russo One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/russoone |
| Saira | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/saira |
| Teko | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/teko |
| Aldrich | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/aldrich |
| Quantico | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/quantico |
| Electrolize | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/electrolize |
| Tomorrow | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/tomorrow |
| Zen Dots | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/zendots |
| Syncopate | Apache-2.0 | https://github.com/google/fonts/tree/main/apache/syncopate |
| Goldman | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/goldman |
| Bai Jamjuree | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/baijamjuree |
| Bebas Neue | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/bebasneue |
| Oswald | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/oswald |
| Anton | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/anton |
| Barlow Condensed | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/barlowcondensed |
| League Gothic | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/leaguegothic |
| Big Shoulders Display | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/bigshouldersdisplay |
| Fjalla One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/fjallaone |
| Archivo Black | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/archivoblack |
| Saira Condensed | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/sairacondensed |
| Pathway Gothic One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/pathwaygothicone |
| Inter | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/inter |
| Manrope | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/manrope |
| Montserrat | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/montserrat |
| Poppins | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/poppins |
| Space Grotesk | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/spacegrotesk |
| Sora | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/sora |
| Outfit | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/outfit |
| Figtree | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/figtree |
| Work Sans | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/worksans |
| Lexend | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/lexend |
| Urbanist | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/urbanist |
| Plus Jakarta Sans | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/plusjakartasans |
| JetBrains Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/jetbrainsmono |
| Space Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/spacemono |
| Share Tech Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/sharetechmono |
| IBM Plex Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/ibmplexmono |
| Fira Code | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/firacode |
| Roboto Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/robotomono |
| Azeret Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/azeretmono |
| Martian Mono | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/martianmono |
| VT323 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/vt323 |
| Press Start 2P | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/pressstart2p |
| Silkscreen | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/silkscreen |
| Doto | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/doto |
| Pixelify Sans | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/pixelifysans |
| Tiny5 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/tiny5 |
| Jersey 10 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/jersey10 |
| Micro 5 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/micro5 |
| Playfair Display | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/playfairdisplay |
| DM Serif Display | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/dmserifdisplay |
| Cormorant Garamond | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/cormorantgaramond |
| Abril Fatface | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/abrilfatface |
| Cinzel | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/cinzel |
| Libre Bodoni | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/librebodoni |
| Libre Baskerville | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/librebaskerville |
| Instrument Serif | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/instrumentserif |
| Bungee | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/bungee |
| Monoton | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/monoton |
| Righteous | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/righteous |
| Black Ops One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/blackopsone |
| Creepster | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/creepster |
| Fredoka | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/fredoka |
| Nunito | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/nunito |
| Baloo 2 | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/baloo2 |
| Pacifico | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/pacifico |
| Lobster | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/lobster |
| Permanent Marker | Apache-2.0 | https://github.com/google/fonts/tree/main/apache/permanentmarker |
| Rubik Glitch | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/rubikglitch |
| Rubik Mono One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/rubikmonoone |
| Bungee Shade | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/bungeeshade |
| Unica One | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/unicaone |
| Megrim | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/megrim |
| Major Mono Display | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/majormonodisplay |
| Nosifer | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/nosifer |
| Noto Sans TC (思源黑體) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/notosanstc |
| Noto Serif TC (思源宋體) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/notoseriftc |
| LXGW WenKai TC (霞鶩文楷 TC) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/lxgwwenkaitc |
| LXGW WenKai Mono TC (霞鶩文楷等寬 TC) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/lxgwwenkaimonotc |
| Huninn (粉圓) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/huninn |
| Iansui (芫荽) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/iansui |
| Chiron Hei HK (昭源黑體) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/chironheihk |
| Chiron Sung HK (昭源宋體) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/chironsunghk |
| Cactus Classical Serif (仙人掌明體) | OFL-1.1 | https://github.com/google/fonts/tree/main/ofl/cactusclassicalserif |
| Cubic 11 (俐方體11號) | OFL-1.1 | https://github.com/ACh-K/Cubic-11 |
| GenSenRounded2 TW (源泉圓體) | OFL-1.1 | https://github.com/ButTaiwan/gensen-font |
| GenYoGothic2 TW (源樣黑體) | OFL-1.1 | https://github.com/ButTaiwan/genyog-font |
| GenKiGothic2 TW (源起黑體) | OFL-1.1 | https://github.com/ButTaiwan/genyog-font |
