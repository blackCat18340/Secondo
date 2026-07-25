# Architecture

```text
Windows DWM
    |
    v
ScreenBridge IddCx monitor (default 2560x1600 @ 120 Hz)
    |
    v
DXGI Desktop Duplication (desktop and cursor metadata)
    |
    v
D3D11 VideoProcessor: BGRA -> NV12
    |
    v
NVIDIA NVENC H.264
    |
    v
Named pipe -> ScreenBridge Host packet framing
    |
    v
Independent ADB localabstract forwarding over USB
    |
    v
Android MediaCodec low-latency decoder
    |
    v
Fullscreen SurfaceView
```

## Frame policy

- DDA desktop and cursor updates are composed on the GPU.
- The newest desktop texture is reused when DDA has no update so the stream
  keeps the configured frame rate without repeating capture or conversion work.
- NVENC uses P1 ultra-low-latency tuning, no B frames, no look-ahead, one
  reference frame, and a one-frame VBV.
- Android decodes every H.264 reference frame, drains completed outputs, and
  presents the newest decoded output immediately.

## Transport policy

The Windows host starts the Android activity with ADB, creates a forward from a
dedicated loopback TCP port to Android's `localabstract:screenbridge` socket,
and sends the ScreenBridge packet stream through that connection. Up to four
hosts can run concurrently, each bound to a separate virtual display, port,
and Android serial. All forwarded video traffic travels through the selected
device's USB debugging transport rather than the LAN.
ADB data and USB power remain active together. ScreenBridge does not switch
Android USB functions while streaming, so it cannot accidentally trade the
debugging transport for a charge-only connection. The phone, cable, and host
port determine the available charging current.

The protocol carries explicit frame lengths, sequence numbers, timestamps, and
key-frame flags. A reconnect always begins with a new Hello, capability reply,
VideoConfig, and IDR frame.

## Display ownership

The Windows UI opens the ScreenBridge IddCx control interface and owns up to
four hot-plug monitors for the UI session. `ScreenBridge.DisplayAgent.exe`
performs the one-time elevated adapter bootstrap when needed. Each Host captures
only its assigned ScreenBridge output.

Every driver connector has a stable connector index and monitor container ID.
Windows therefore retains per-monitor scale, orientation, primary-display,
color, HDR, and topology data across departure and arrival. The UI also keeps
one durable record per connector under
`%LOCALAPPDATA%\ScreenBridge\display-settings.json` for position, mode,
refresh rate, fixed-output mode, Android assignment, native mode, and encoder
bitrate. Re-adding a monitor never applies a blanket default over a previously
known slot.
