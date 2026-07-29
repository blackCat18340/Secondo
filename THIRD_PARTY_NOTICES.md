# Third-party notices

ScreenBridge includes or is built with the following third-party components.
This file does not change the license of ScreenBridge's original code.

## Microsoft Windows Driver Samples

Portions of the ScreenBridge Windows display and virtual input drivers are
derived from Microsoft's Windows Driver Samples. Those portions retain their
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

## Android Debug Bridge

The packaged ADB runtime comes from Android SDK Platform-Tools. Its accompanying
`NOTICE.txt` is distributed beside `adb.exe` under `app/tools/adb`.

## QRCoder

The Windows application uses QRCoder to render local Android APK download
links as QR codes. QRCoder is distributed under the MIT License. Its complete
license is included under `licenses/qrcoder` in application packages.

Source: <https://github.com/Shane32/QRCoder>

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
