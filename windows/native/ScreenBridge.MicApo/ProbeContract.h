#pragma once
#include <windows.h>

// Original-microphone APO and its optional diagnostics / soundboard transport.
inline constexpr GUID MicApoClsid =
    {0x974e8c7f, 0x1b61, 0x4352, {0xae, 0x25, 0x0b, 0x29, 0x40, 0xbc, 0x6b, 0xe4}};
// A device-relative registration must use a new CLSID, distinct from the
// old globally registered prototype (Microsoft APO installation guidance).
inline constexpr wchar_t MicApoClsidText[] = L"{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}";
inline constexpr wchar_t MicApoProbeMapping[] =
    L"Global\\ScreenBridge.MicApo.PassThroughProbe.974E8C7F.v2";
inline constexpr LONG MicApoProbeMagic = 0x53424150;

// Only counters; no microphone samples, speech, endpoint names or tokens.
// The controller creates this optional mapping before opening the microphone.
struct alignas(8) MicApoProbeCounters
{
    LONG magic;
    LONG version;
    volatile LONG processId;
    LONG reserved;
    volatile LONG64 initializations;
    volatile LONG64 locks;
    volatile LONG64 processCalls;
    volatile LONG64 frames;
    volatile LONG64 unlocks;
    volatile LONG64 activeInstances;
    volatile LONG64 activeLocks;
    volatile LONG64 inputValidFrames;
    volatile LONG64 inputSilentFrames;
    volatile LONG inputPeakMillion;
    volatile LONG outputPeakMillion;
    volatile LONG lastChannels;
    volatile LONG lastSampleRate;
};

// -- Soundboard injection --------------------------------------------------
//
// Effect PCM is added to the original microphone's Windows processing
// graph. Voice applications keep using that original input endpoint.
//
// The service publishes a clocked 48 kHz stereo timeline. Each APO instance
// owns its own cursor: two recording applications must hear the same sound,
// rather than consume each other's samples. No audio thread waits for IPC.
inline constexpr wchar_t MicApoInjectMapping[] =
    L"Global\\ScreenBridge.MicApo.Inject.974E8C7F.v2";
/// Same buffer, session-local. The engine and the desktop app never share a
/// session, so production is always the global name; this one exists so the
/// offline contract tests can exercise the mixer in one process without
/// asking for the privilege a global section needs.
inline constexpr wchar_t MicApoInjectMappingLocal[] =
    L"Local\\ScreenBridge.MicApo.Inject.974E8C7F.v2";
inline constexpr LONG MicApoInjectMagic = 0x534A4E49;

/// A quarter second at 48 kHz stereo. Long enough to absorb a scheduling
/// hiccup in the producer, short enough that a stall is heard as a gap
/// rather than as a delay that keeps growing -- and small enough that the
/// realtime thread can keep it resident, which a two second buffer was not:
/// VirtualLock refused 768 KB against the default working set quota, and an
/// audio thread must never touch a page that can be out.
inline constexpr UINT32 MicApoInjectFrames = 12000;
inline constexpr UINT32 MicApoInjectChannels = 2;

struct alignas(8) MicApoInjectBuffer
{
    LONG magic;
    LONG version;
    /// Fixed producer format (48000 Hz / stereo). Consumers never overwrite it.
    volatile LONG sampleRate;
    volatile LONG channels;
    /// 0 to 10000, so a volume slider needs no floating point in shared memory.
    volatile LONG gain;
    volatile LONG formatValid;
    /// Frames written and consumed since the buffer was created. Never
    /// wrapped: the difference is what matters and it is read once.
    volatile LONG64 written;
    volatile LONG64 read;
    /// A restarted producer changes its epoch before publishing new samples.
    volatile LONG generation;
    LONG reserved;
    volatile LONG64 heartbeat;
    volatile LONG64 targetEndpoint;
    float samples[MicApoInjectFrames * MicApoInjectChannels];
};
static_assert(offsetof(MicApoInjectBuffer, samples) == 64, "Keep the service wire layout synchronized");
