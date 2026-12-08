<img src="assets/banner.webp" alt="Secondo: one Android device, four ways to use it" width="100%">

[Download](https://github.com/blackCat18340/Secondo-Release/releases/latest) · [Releases](https://github.com/blackCat18340/Secondo-Release/releases) · [繁體中文](README.zh-TW.md)

Secondo is a Windows 11 app with an Android companion app. It lets an Android
phone or tablet work as a Windows display, a virtual deck, a media panel, or a
touchpad. The PC and the device connect directly over USB or your local
network. There is no account, and nothing goes through a cloud service.

## Features

### Display

Adds the Android device as a Windows display, up to four of them. It runs at the
device's native resolution and up to 165 FPS, depending on the device's screen,
with an optional Low latency mode when you prefer faster response over a deeper
smoothing buffer. You can use Windows with touch on the device.

### Virtual Deck

Keys, dials, and sliders in pages you lay out yourself. Pages can switch
automatically with the active Windows app. A key can:

- open apps, type text, send shortcuts, and control OBS
- control Spotify playback and volume
- play sound effects, optionally mixed into your microphone
- turn lights on and off and set brightness, colour temperature, and colour
- show CPU, GPU, and other hardware readings

One key can do different things on a short press, a long press, and a double
press. You can also open the deck on the PC desktop as an always-on-top window.

### Media Panel

A device connected over USB shows images, GIFs, video, and live CPU, GPU,
memory, storage, and network readings, for a PC case or a desk. It comes with
20 preset layouts. A panel can start automatically and reconnects after the
connection drops. USB only; Wi-Fi is not supported.

### Touchpad

Uses the device only as a touchpad, with no display: tap, drag, two-finger
scroll and zoom, and three- and four-finger Windows gestures.

## Install

1. Download `Secondo-<version>-win-x64-setup.exe` from
   [Releases](https://github.com/blackCat18340/Secondo-Release/releases/latest)
   and run it. Setup asks for administrator access to install the drivers.
2. In Secondo, open **Settings › Android app › Get app** and scan the QR code
   with the device to install the app. Over USB, turn on USB debugging and
   Secondo offers to install it for you.
3. Open the Android app. In Secondo, select **+** and choose **Display**,
   **Virtual Deck**, **Media Panel**, or **Touchpad**.
4. Pick the device and start. On the first connection, check that both screens
   show the same six-digit code.

Closing the main window keeps Secondo running in the notification area.

<details>
<summary>Optional: connect Spotify</summary>

With your Spotify Premium account, create a Web API app in the
[Spotify Developer Dashboard](https://developer.spotify.com/dashboard/create),
add `http://127.0.0.1:28187/spotify/` as its Redirect URI, then enter its
Client ID in Secondo's **Connect Spotify** dialog.

</details>

## Requirements

- Windows 11 x64, with administrator access for setup
- Android 11 or later
- A GPU with hardware H.264 encoding; HEVC needs hardware support on both the
  GPU and the Android device
- A USB data cable with USB debugging on, or both devices on the same local
  network (5 GHz or 6 GHz is more stable)

Tested on NVIDIA GeForce RTX 3070 Ti, RTX 5080, and Intel Iris Xe Graphics. The
resolution and frame rate you get depend on the encoder, the Android decoder,
the power mode, and the connection.

> [!IMPORTANT]
> The display and input drivers are test-signed. To let Windows load them,
> setup adds the Secondo driver certificate to this computer's Trusted Root and
> Trusted Publishers certificate stores. Uninstalling Secondo removes it.

## Performance

Measured on **Secondo 1.1.0** with an NVIDIA GeForce RTX 5080 (NVENC, HEVC,
50 Mbps) streaming to a Lenovo TB373FU tablet (Android 16, native
`2944 × 1840 @ 144 Hz`) over Wi-Fi. Panel FPS and drop rates come from OS-level
`SurfaceFlinger --latency` (`PresentFence`) with zero lost UDP fragments; decode
and display times are medians (P50) from frame enqueue to VSync present.

| Resolution | Target | Default FPS (Drops) | Default Decode + Display | Low-latency FPS (Drops) | Low-latency Decode + Display |
|---|---:|---:|---:|---:|---:|
| 1920 × 1080 | 60 FPS | 60.0 (0.27%) | 29.7 ms | 59.5 (0.82%) | 20.8 ms |
| 1920 × 1080 | 120 FPS | 119.2 (0.68%) | 22.8 ms | 116.6 (2.90%) | 15.5 ms |
| 1920 × 1080 | 144 FPS | 143.6 (0.23%) | 22.1 ms | 142.9 (0.68%) | 17.5 ms |
| 2560 × 1440 | 60 FPS | 60.0 (0.00%) | 27.9 ms | 59.6 (0.68%) | 21.7 ms |
| 2560 × 1440 | 120 FPS | 116.6 (2.85%) | 24.5 ms | 117.6 (2.04%) | 15.2 ms |
| 2560 × 1440 | 144 FPS | 143.4 (0.34%) | 22.8 ms | 142.9 (0.68%) | 17.5 ms |
| 2944 × 1840 (native) | 60 FPS | 59.9 (0.27%) | 30.1 ms | 59.1 (1.49%) | 23.1 ms |
| 2944 × 1840 (native) | 120 FPS | 118.0 (1.70%) | 24.2 ms | 118.8 (1.01%) | 21.9 ms |
| 2944 × 1840 (native) | 144 FPS | 143.9 (0.00%) | 24.2 ms | 141.2 (1.87%) | 15.2 ms |
| 3840 × 2160 | 60 FPS | 60.1 (0.00%) | 34.5 ms | 59.7 (0.81%) | 24.1 ms |
| 3840 × 2160 | 120 FPS | 118.2 (1.55%) | 25.4 ms | 118.5 (1.28%) | 20.3 ms |
| 3840 × 2160 | 144 FPS | 143.6 (0.17%) | 24.5 ms | 143.2 (0.51%) | 17.3 ms |

- **Default mode** (3-frame pacing buffer) prioritizes smooth cadence: average
  panel drops are **0.67%** across all 12 combinations, with **0.00%** drops at
  native `2944 × 1840 @ 144 FPS` and `4K @ 60 FPS`, and `0.38–0.66 ms` P99
  frame-time jitter at 144 FPS.
- **Low latency mode** (2-frame buffer, per-display toggle in Display Settings)
  cuts decode-to-display latency to **15.2–17.5 ms** at 144 FPS and
  **20.8–24.1 ms** at 60 FPS (using 120 Hz panel cadence when supported), with
  **1.23%** average panel drops.
- PC-side NVENC encoding takes about **0.7–1.8 ms** (1080p to 4K) and Wi-Fi
  round trip is about **4 ms**. Most of the remaining delay is the Android
  device's hardware decoder (`7–11 ms`) and the wait for the next screen
  refresh, so exact numbers vary by device.

## Troubleshooting

- **The Android app says "Could not start. Please retry.":** Another app holds
  its network ports (TCP 28183, UDP 28182), usually the older ScreenBridge app.
  Force-stop or uninstall it, then open Secondo again.
- **Windows does not find the device over Wi-Fi:** Keep the Android app in the
  foreground and put both devices on the same network. Guest networks usually
  keep devices from seeing each other.
- **A USB device does not appear:** Use a data cable, turn on USB debugging,
  and allow USB debugging on the device.
- **Anything else:** Open **Settings › Diagnostic logs › View logs** to filter
  and export the logs.

## License

All rights reserved. Third-party components and their license terms are listed
in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md), which is also included in the
installation folder.
