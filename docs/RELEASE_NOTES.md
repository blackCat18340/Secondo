# Secondo 1.1.0

**English** | [繁體中文](RELEASE_NOTES.zh-TW.md)

2026-12-08 · Changes since **1.0.0** · Windows and Android **1.1.0** (Android build 86)

Update the bundled Android receiver to 1.1.0 (build 86). Paired Android devices
on Wi-Fi are offered the update automatically on connect.

## Secondary Display Streaming Overhaul

Reworked Android frame pacing, CPU thread scheduling, and control-channel
encryption to cut dropped frames, cadence jitter, and latency across 1080p–4K
at 60, 120, and 144 Hz.

- **New Low latency toggle**: Available per virtual display in Display
  Settings. Default mode (Cap 3) prioritizes zero-drop smoothness; enabling Low
  latency (Cap 2) uses a shallower buffer for faster interactive response.
- **Physical VSync grid pacing & crystal rate sync**: Replaced post-release
  scheduling with a pre-armed `URGENT_DISPLAY` scheduler, adaptive jitter
  headroom, and host–device crystal rate matching (±1000 ppm) that locks
  capture cadence to the panel's true refresh rate (e.g., 143.885 Hz on a
  144 Hz panel).
- **Device-aware big-core CPU scheduling**: Dynamically inspects sysfs topology
  and `cpuset` at runtime to pin decoder, MediaCodec, and VSync threads to
  non-Prime big cores without hardcoded device tables, and restores every
  thread's affinity on session stop.
- **Hardware-accelerated AES-256-GCM control channel**: Replaced pure-Dart
  `PointyCastle` encryption on Android with platform JCA (`AndroidOpenSSL` /
  ARMv8 Crypto), cutting 3.5 KB feedback encryption from 3.2 ms to 0.21 ms
  (15×) and eliminating 1 Hz CPU spikes.
- **120 Hz integer cadence for 60 FPS streams**: Prefer a 2× refresh multiple
  (120 Hz) for 60 FPS streams when supported by the panel, fixing severe frame
  drops seen on 60 Hz panels at 2K–4K.

### Measured Performance (Same Queue Depth, Apples-to-Apples)

> Measured on Lenovo TB373FU (Android 16, native `2944×1840 @ 144 Hz`), RTX
> 5080 live NVENC HEVC 50 Mbps over Wi-Fi across 48 runs
> (`1K / 2K / 3K / 4K × 60 / 120 / 144 Hz`). Panel FPS, drops, and jitter come
> from OS-level `SurfaceFlinger --latency` (HWC `PresentFence`) with 0 lost UDP
> fragments.

#### Default Mode (Cap 3: Legacy widened to Cap 3 vs 1.1.0 Default)

| Scenario | Panel FPS (`Old → New`) | Panel Drops (`Old → New`) | Jitter P99 (`Old → New`) | Present Latency P50 (`Old → New`) |
|---|---:|---:|---:|---:|
| **60 Hz** (1K–4K avg) | 47.42 → **59.99** | 20.99% → **0.13%** | 12.76 → **2.44 ms** | 41.65 → **30.55 ms** (-11.1 ms) |
| **120 Hz** (1K–4K avg) | 99.00 → **118.01** | 17.53% → **1.69%** | 8.39 → **6.39 ms** | 27.58 → **24.25 ms** (-3.3 ms) |
| **144 Hz** (1K–4K avg) | 139.07 → **143.62** | 2.25% → **0.18%** | 6.96 → **0.49 ms** | 22.83 → 23.40 ms (P95 27.3 → **24.5**) |
| **Native 3K @ 144 Hz** | 141.75 → **143.88** | 1.48% → **0.00%** | 6.96 → **0.41 ms** | 22.84 → 24.24 ms |
| **12-point overall avg** | — | **13.59% → 0.67%** (**-95.1%**) | **9.37 → 3.11 ms** (**-66.8%**) | **30.69 → 26.06 ms** (**-4.6 ms**) |

#### Low Latency Mode (Cap 2: 1.0.0 Original vs 1.1.0 Low Latency)

| Scenario | Panel FPS (`Old → New`) | Panel Drops (`Old → New`) | Jitter P99 (`Old → New`) | Present Latency P50 (`Old → New`) |
|---|---:|---:|---:|---:|
| **60 Hz** (1K–4K avg) | 47.03 → **59.48** | 21.63% → **0.95%** | 12.84 → **6.59 ms** | 29.97 → **22.42 ms** (-7.6 ms) |
| **120 Hz** (1K–4K avg) | 93.57 → **117.88** | 22.05% → **1.81%** | 10.70 → **7.04 ms** | 21.80 → **18.22 ms** (-3.6 ms) |
| **144 Hz** (1K–4K avg) | 139.64 → **142.53** | 2.95% → **0.94%** | 6.97 → **2.05 ms** | 17.44 → **16.86 ms** (P95 21.2 → **18.1**) |
| **4K @ 144 Hz** | 140.87 → **143.15** | 2.10% → **0.51%** | 6.96 → **0.28 ms** | 18.31 → **17.34 ms** |
| **12-point overall avg** | — | **15.54% → 1.23%** (**-92.1%**) | **10.17 → 5.23 ms** (**-48.6%**) | **23.07 → 19.17 ms** (**-3.9 ms**) |

## Media Panel

- **Consistent aspect-ratio layout**: The mobile receiver now fits layers and
  widgets inside the layout's saved `designAspect`, keeping panels aligned
  across screens with different aspect ratios.
- **Matching glow rendering**: Widget glow on Android/iOS now matches the
  Windows editor preview.
- **No stalls on metric updates**: Fixed stalls when hardware monitoring
  readings changed.

## Security, Drivers & Reliability

- **Pairing tokens in Windows Credential Manager**: Device pairing tokens are
  no longer stored in plaintext in `pairing.json`; existing entries migrate
  automatically on startup.
- **Spotify helper token handling**: Access tokens are passed over stdin
  instead of command-line arguments.
- **Corrupt settings protection**: Unreadable or version-mismatched settings
  files are quarantined rather than silently overwritten on launch.
- **Wallpaper Engine monitor guard**: When adding a virtual display while
  Wallpaper Engine is running with a stale monitor map, Secondo gracefully
  restarts Wallpaper Engine in `-silent` mode so secondary-display wallpapers
  stay active.
- **Driver signing & upgrade fixes**: Switched from the 1.0.0 WDK per-account
  test certificate to Secondo's own signing certificate, automatically removing
  the legacy certificate on upgrade or uninstall; fixed an edge case where a
  driver waiting for reboot could come back disabled.

## Fixes

- Pointed the built-in update checker to `blackCat18340/Secondo-Release`
  (instead of the old `ScreenBridge-Releases` repo) and skipped prereleases.
