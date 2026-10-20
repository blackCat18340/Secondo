#pragma once
#include <windows.h>

// This prototype deliberately exposes no device, gain, mixer or playback API.
inline constexpr GUID MicApoClsid =
    {0xe892f20b, 0xa0fe, 0x4292, {0xb5, 0xd6, 0x7e, 0x4c, 0x32, 0x29, 0x76, 0xa1}};
inline constexpr wchar_t MicApoClsidText[] = L"{E892F20B-A0FE-4292-B5D6-7E4C322976A1}";
inline constexpr wchar_t MicApoProbeMapping[] =
    L"Global\\ScreenBridge.MicApo.PassThroughProbe.E892F20B.v1";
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
};
