#pragma once

#include <ntddk.h>

class CCableBuffer final
{
public:
    void Init();

    void Write(
        _In_reads_bytes_(byteCount) const unsigned char* source,
        _In_ unsigned long byteCount,
        _In_ unsigned long sampleRate,
        _In_ unsigned long channelCount,
        _In_ unsigned long bitsPerSample);

    void Read(
        _Out_writes_bytes_(byteCount) unsigned char* destination,
        _In_ unsigned long byteCount,
        _In_ unsigned long sampleRate,
        _In_ unsigned long channelCount,
        _In_ unsigned long bitsPerSample);

private:
    static constexpr ULONG CanonicalSampleRate = 48000;
    static constexpr ULONG SampleCapacity = 4096;

    void ResetLocked();
    void PushLocked(_In_ SHORT sample);
    bool PopLocked(_Out_ SHORT* sample);

    KSPIN_LOCK m_lock;
    SHORT m_samples[SampleCapacity];
    ULONG m_readIndex;
    ULONG m_writeIndex;
    ULONG m_sampleCount;
    ULONG m_writeSampleRate;
    ULONG m_readSampleRate;
    ULONGLONG m_writePhase;
    ULONGLONG m_readPhase;
    SHORT m_currentReadSample;
    bool m_hasCurrentReadSample;
};

extern CCableBuffer g_CableBuffer;
