#include "cablebuffer.h"

CCableBuffer g_CableBuffer;

void CCableBuffer::Init()
{
    KeInitializeSpinLock(&m_lock);

    KIRQL oldIrql;
    KeAcquireSpinLock(&m_lock, &oldIrql);
    ResetLocked();
    KeReleaseSpinLock(&m_lock, oldIrql);
}

void CCableBuffer::ResetLocked()
{
    m_readIndex = 0;
    m_writeIndex = 0;
    m_sampleCount = 0;
    m_writeSampleRate = 0;
    m_readSampleRate = 0;
    m_writePhase = 0;
    m_readPhase = 0;
    m_currentReadSample = 0;
    m_hasCurrentReadSample = false;
}

void CCableBuffer::PushLocked(_In_ SHORT sample)
{
    if (m_sampleCount == SampleCapacity)
    {
        m_readIndex = (m_readIndex + 1) % SampleCapacity;
        --m_sampleCount;
        m_hasCurrentReadSample = false;
        m_readPhase = 0;
    }

    m_samples[m_writeIndex] = sample;
    m_writeIndex = (m_writeIndex + 1) % SampleCapacity;
    ++m_sampleCount;
}

bool CCableBuffer::PopLocked(_Out_ SHORT* sample)
{
    if (m_sampleCount == 0)
    {
        *sample = 0;
        return false;
    }

    *sample = m_samples[m_readIndex];
    m_readIndex = (m_readIndex + 1) % SampleCapacity;
    --m_sampleCount;
    return true;
}

void CCableBuffer::Write(
    _In_reads_bytes_(byteCount) const unsigned char* source,
    _In_ unsigned long byteCount,
    _In_ unsigned long sampleRate,
    _In_ unsigned long channelCount,
    _In_ unsigned long bitsPerSample)
{
    if (source == nullptr || byteCount == 0 || sampleRate == 0 ||
        channelCount == 0 || bitsPerSample != 16)
    {
        return;
    }

    const ULONG bytesPerFrame = channelCount * sizeof(SHORT);
    if (bytesPerFrame == 0)
    {
        return;
    }

    const ULONG frameCount = byteCount / bytesPerFrame;
    KIRQL oldIrql;
    KeAcquireSpinLock(&m_lock, &oldIrql);

    if (m_writeSampleRate != sampleRate)
    {
        ResetLocked();
        m_writeSampleRate = sampleRate;
    }

    for (ULONG frame = 0; frame < frameCount; ++frame)
    {
        LONG sum = 0;
        const unsigned char* frameAddress = source + frame * bytesPerFrame;
        for (ULONG channel = 0; channel < channelCount; ++channel)
        {
            SHORT channelSample = 0;
            RtlCopyMemory(
                &channelSample,
                frameAddress + channel * sizeof(SHORT),
                sizeof(channelSample));
            sum += channelSample;
        }
        const SHORT monoSample = static_cast<SHORT>(
            sum / static_cast<LONG>(channelCount));

        m_writePhase += CanonicalSampleRate;
        while (m_writePhase >= sampleRate)
        {
            PushLocked(monoSample);
            m_writePhase -= sampleRate;
        }
    }

    KeReleaseSpinLock(&m_lock, oldIrql);
}

void CCableBuffer::Read(
    _Out_writes_bytes_(byteCount) unsigned char* destination,
    _In_ unsigned long byteCount,
    _In_ unsigned long sampleRate,
    _In_ unsigned long channelCount,
    _In_ unsigned long bitsPerSample)
{
    if (destination == nullptr || byteCount == 0)
    {
        return;
    }

    RtlZeroMemory(destination, byteCount);
    if (sampleRate == 0 || channelCount == 0 || bitsPerSample != 16)
    {
        return;
    }

    const ULONG bytesPerFrame = channelCount * sizeof(SHORT);
    if (bytesPerFrame == 0)
    {
        return;
    }

    const ULONG frameCount = byteCount / bytesPerFrame;
    KIRQL oldIrql;
    KeAcquireSpinLock(&m_lock, &oldIrql);

    if (m_readSampleRate != sampleRate)
    {
        m_readSampleRate = sampleRate;
        m_readPhase = 0;
        m_hasCurrentReadSample = false;
    }

    for (ULONG frame = 0; frame < frameCount; ++frame)
    {
        if (!m_hasCurrentReadSample)
        {
            m_hasCurrentReadSample = PopLocked(&m_currentReadSample);
        }

        const SHORT outputSample =
            m_hasCurrentReadSample ? m_currentReadSample : 0;
        unsigned char* frameAddress = destination + frame * bytesPerFrame;
        for (ULONG channel = 0; channel < channelCount; ++channel)
        {
            RtlCopyMemory(
                frameAddress + channel * sizeof(SHORT),
                &outputSample,
                sizeof(outputSample));
        }

        m_readPhase += CanonicalSampleRate;
        while (m_readPhase >= sampleRate)
        {
            m_hasCurrentReadSample = PopLocked(&m_currentReadSample);
            m_readPhase -= sampleRate;
        }
    }

    KeReleaseSpinLock(&m_lock, oldIrql);
}
