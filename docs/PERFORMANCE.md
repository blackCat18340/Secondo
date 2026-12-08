# Performance

## Requirement

Display streaming runs at the Android device's native resolution. Latency
work has to keep it: lowering the stream resolution is not an option the
owner considers, so it does not belong in proposals.

## Current figures

The public README's Performance section (`docs/release-readme/README.md`) holds
the latest **Secondo 1.1.0** end-to-end measurements (RTX 5080 NVENC HEVC
50 Mbps to a Lenovo TB373FU over Wi-Fi, December 2026, measured with OS-level
`SurfaceFlinger --latency` across
`1080p / 1440p / 2944×1840 native / 4K × 60 / 120 / 144 FPS` in both Default
Cap 3 and Low latency Cap 2 modes).

In 1.1.0, the Android receiver uses a pre-armed `URGENT_DISPLAY` physical VSync
scheduler with adaptive jitter headroom (`FramePacingScheduler`), ±1000 ppm
host–device crystal rate matching, dynamic sysfs/cpuset non-Prime big-core
affinity (`CpuTopologyScheduler`), hardware-accelerated JCA AES-256-GCM control
encryption (`ControlChannelCrypto`), and 120 Hz 2× integer panel cadence for
60 FPS streams when supported. Default mode uses a 3-frame output queue (Cap 3);
enabling the per-display Low latency toggle uses a 2-frame queue (Cap 2).

## Earlier measurements and experiments

These record what was measured under which conditions. They explain past
choices; they do not rule anything out if the decoder, transport, buffering or
hardware changes.

**2026-09-13, Lenovo TB373FU over Wi-Fi, 2560×1600 HEVC, about 103–118 of
144 fps, 161 samples**, from the `decode`/`present` telemetry:

| Stage | p50 | p95 |
|---|---|---|
| Ready (transport and FEC reassembly) | 4.1 ms | 8.1 ms |
| Decode (MediaTek hardware) | 10.6 ms | 14.6 ms |
| Queue and vsync | 4.3 ms | 9.0 ms |
| Present (decode, queue) | 15.5 ms | 21.2 ms |

Decode was about 68% of everything after the encoder. Shrinking the decoder
output queue (`MAX_QUEUED_OUTPUT_FRAMES = 2` in `VideoDecoder.java`) was
weighed at that time: at 144 Hz the wait for the next refresh alone averages
half an interval, 3.5 ms, of the 4.3 ms measured, so the queue itself was
worth about 0.8 ms, against less tolerance for jitter. It was left at 2. The
send pacing window (`deliveryWindowPercent` in `NetworkVideoSender.cs`) sits
inside the 4.1 ms ready figure.

**2026-11-12 log aggregate, about 13,000 stream metrics, 2560×1600 HEVC,
decoder `c2.mtk.hevc.decoder.lowlatency`**: decode p50 11.6 ms, the receiver's
own queue 0.6 ms. Decode was slower at light load (11.5 ms below 60 fps,
9.9 ms at 100 fps and above; 74% of samples were desktop use below 60 fps).
An unconfirmed explanation is that the decoder and CPU clocks drop between
sparse frames, so a heartbeat of repeated frames might save about 1.5 ms.

Workloads differ between sessions; compare figures only with the workload
fixed.
