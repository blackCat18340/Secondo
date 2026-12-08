#pragma once
#include <windows.h>

inline constexpr GUID MicApoClsid =
    {0x974e8c7f, 0x1b61, 0x4352, {0xae, 0x25, 0x0b, 0x29, 0x40, 0xbc, 0x6b, 0xe4}};
inline constexpr wchar_t MicApoClsidText[] = L"{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}";
inline constexpr wchar_t MicApoProbeMapping[] =
    L"Global\\Secondo.MicApo.PassThroughProbe.974E8C7F.v2";
inline constexpr LONG MicApoProbeMagic = 0x53424150;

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

inline constexpr wchar_t MicApoInjectMapping[] =
    L"Global\\Secondo.MicApo.Inject.974E8C7F.v2";
inline constexpr wchar_t MicApoInjectMappingLocal[] =
    L"Local\\Secondo.MicApo.Inject.974E8C7F.v2";
inline constexpr LONG MicApoInjectMagic = 0x534A4E49;

inline constexpr UINT32 MicApoInjectFrames = 12000;
inline constexpr UINT32 MicApoInjectChannels = 2;

struct alignas(8) MicApoInjectBuffer
{
    LONG magic;
    LONG version;
    volatile LONG sampleRate;
    volatile LONG channels;
    volatile LONG gain;
    volatile LONG formatValid;
    volatile LONG64 written;
    volatile LONG64 read;
    volatile LONG generation;
    LONG reserved;
    volatile LONG64 heartbeat;
    volatile LONG64 targetEndpoint;
    float samples[MicApoInjectFrames * MicApoInjectChannels];
};
static_assert(offsetof(MicApoInjectBuffer, samples) == 64, "Keep the service wire layout synchronized");
