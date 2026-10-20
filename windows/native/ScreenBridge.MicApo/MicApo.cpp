#include <windows.h>
#include <mmdeviceapi.h>
#include <baseaudioprocessingobject.h>
#include <TraceLoggingProvider.h>
#include <algorithm>
#include <atomic>
#include <cstring>
#include <new>
#include "ProbeContract.h"

TRACELOGGING_DEFINE_PROVIDER(micProbeEvents, "ScreenBridge.MicApo.PassThroughProbe",
    (0x60f95b2e, 0x4335, 0x47f8, 0xa1, 0x4f, 0xd4, 0x77, 0x63, 0x81, 0xc2, 0x8f));

namespace
{
std::atomic<long> objects{0};
std::atomic<long> serverLocks{0};
const APO_REG_PROPERTIES registration{
    MicApoClsid, static_cast<APO_FLAG>(APO_FLAG_DEFAULT | APO_FLAG_INPLACE),
    L"ScreenBridge microphone pass-through probe", L"ScreenBridge",
    1, 0, 1, 1, 1, 1, ULONG_MAX, 1, { __uuidof(IAudioProcessingObject) }
};

bool Describe(IAudioMediaType* media, UNCOMPRESSEDAUDIOFORMAT& format)
{
    return media && SUCCEEDED(media->GetUncompressedAudioFormat(&format))
        && format.guidFormatType == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
        && format.dwBytesPerSampleContainer == 4 && format.dwValidBitsPerSample == 32
        && format.dwSamplesPerFrame >= AUDIO_MIN_CHANNELS && format.dwSamplesPerFrame <= AUDIO_MAX_CHANNELS
        && format.fFramesPerSecond >= AUDIO_MIN_FRAMERATE && format.fFramesPerSecond <= AUDIO_MAX_FRAMERATE;
}
bool SameFormat(const UNCOMPRESSEDAUDIOFORMAT& first, const UNCOMPRESSEDAUDIOFORMAT& second)
{
    return first.guidFormatType == second.guidFormatType && first.dwSamplesPerFrame == second.dwSamplesPerFrame
        && first.dwBytesPerSampleContainer == second.dwBytesPerSampleContainer
        && first.dwValidBitsPerSample == second.dwValidBitsPerSample
        && first.fFramesPerSecond == second.fFramesPerSecond && first.dwChannelMask == second.dwChannelMask;
}
HRESULT FormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested, IAudioMediaType** supported)
{
    if (supported) *supported = nullptr;
    if (!requested) return E_POINTER;
    UNCOMPRESSEDAUDIOFORMAT requestedFormat{}, oppositeFormat{};
    const bool validRequested = Describe(requested, requestedFormat);
    const bool validOpposite = Describe(opposite, oppositeFormat);
    if (validRequested && (!opposite || (validOpposite && SameFormat(requestedFormat, oppositeFormat))))
    {
        if (supported) { requested->AddRef(); *supported = requested; }
        return S_OK;
    }
    if (validOpposite)
    {
        if (supported) { opposite->AddRef(); *supported = opposite; }
        return S_FALSE;
    }
    return APOERR_FORMAT_NOT_SUPPORTED;
}

class MicApo final : public IAudioProcessingObject, public IAudioProcessingObjectRT,
    public IAudioProcessingObjectConfiguration, public IAudioSystemEffects2
{
public:
    MicApo()
    {
        ++objects;
        TraceLoggingWrite(micProbeEvents, "InstanceCreated", TraceLoggingUInt32(GetCurrentProcessId(), "ProcessId"));
    }
    ~MicApo()
    {
        if (locked_) VirtualUnlock(this, sizeof(*this));
        if (counters_)
        {
            if (locked_) InterlockedDecrement64(&counters_->activeLocks);
            InterlockedDecrement64(&counters_->activeInstances);
            VirtualUnlock(counters_, sizeof(*counters_));
            UnmapViewOfFile(counters_);
        }
        if (mapping_) CloseHandle(mapping_);
        --objects;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(IAudioProcessingObject))
            *result = static_cast<IAudioProcessingObject*>(this);
        else if (iid == __uuidof(IAudioProcessingObjectRT))
            *result = static_cast<IAudioProcessingObjectRT*>(this);
        else if (iid == __uuidof(IAudioProcessingObjectConfiguration))
            *result = static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if (iid == __uuidof(IAudioSystemEffects) || iid == __uuidof(IAudioSystemEffects2))
            *result = static_cast<IAudioSystemEffects2*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++references_; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG remaining = --references_;
        if (!remaining) delete this;
        return remaining;
    }
    HRESULT STDMETHODCALLTYPE Initialize(UINT32 size, BYTE* data) override
    {
        TraceLoggingWrite(micProbeEvents, "InitializeEntered", TraceLoggingUInt32(size, "ParameterSize"));
        if (initialized_) return APOERR_ALREADY_INITIALIZED;
        if (size != 0)
        {
            if (!data || size < sizeof(APOInitBaseStruct)) return E_INVALIDARG;
            const auto* init = reinterpret_cast<const APOInitBaseStruct*>(data);
            if (init->cbSize != size || init->clsid != MicApoClsid) return E_INVALIDARG;
        }
        else if (data) return E_INVALIDARG;
        // A pass-through has no settings and does not alter existing endpoint properties.
        OpenProbeCounters();
        initialized_ = true;
        TraceLoggingWrite(micProbeEvents, "Initialized");
        if (counters_)
        {
            InterlockedIncrement64(&counters_->initializations);
            InterlockedIncrement64(&counters_->activeInstances);
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetEffectsList(GUID** ids, UINT* count, HANDLE) override
    {
        if (!ids || !count) return E_POINTER;
        *ids = nullptr;
        *count = 0; // No signal processing effect is applied by this prototype.
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE LockForProcess(UINT32 inputs, APO_CONNECTION_DESCRIPTOR** input,
        UINT32 outputs, APO_CONNECTION_DESCRIPTOR** output) override
    {
        TraceLoggingWrite(micProbeEvents, "LockEntered");
        if (!initialized_) return APOERR_NOT_INITIALIZED;
        if (locked_) return APOERR_APO_LOCKED;
        if (inputs != 1 || outputs != 1 || !input || !output || !input[0] || !output[0])
            return APOERR_NUM_CONNECTIONS_INVALID;
        if (input[0]->u32Signature != APO_CONNECTION_DESCRIPTOR_SIGNATURE
            || output[0]->u32Signature != APO_CONNECTION_DESCRIPTOR_SIGNATURE) return E_INVALIDARG;
        UNCOMPRESSEDAUDIOFORMAT inFormat{}, outFormat{};
        if (!Describe(input[0]->pFormat, inFormat) || !Describe(output[0]->pFormat, outFormat)
            || !SameFormat(inFormat, outFormat)) return APOERR_INVALID_CONNECTION_FORMAT;
        const UINT32 maxFrames = (std::min)(input[0]->u32MaxFrameCount, output[0]->u32MaxFrameCount);
        if (!maxFrames) return APOERR_INVALID_OUTPUT_MAXFRAMECOUNT;
        if (!VirtualLock(this, sizeof(*this))) return HRESULT_FROM_WIN32(GetLastError());
        channels_ = inFormat.dwSamplesPerFrame;
        bytesPerFrame_ = channels_ * inFormat.dwBytesPerSampleContainer;
        maxFrames_ = maxFrames;
        locked_ = true;
        TraceLoggingWrite(micProbeEvents, "LockSucceeded", TraceLoggingUInt32(channels_, "Channels"));
        if (counters_)
        {
            InterlockedIncrement64(&counters_->locks);
            InterlockedIncrement64(&counters_->activeLocks);
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE UnlockForProcess() override
    {
        if (!locked_) return APOERR_ALREADY_UNLOCKED;
        locked_ = false;
        VirtualUnlock(this, sizeof(*this));
        if (counters_)
        {
            InterlockedIncrement64(&counters_->unlocks);
            InterlockedDecrement64(&counters_->activeLocks);
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Reset() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* time) override
    {
        if (!time) return E_POINTER;
        *time = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** properties) override
    {
        if (!properties) return E_POINTER;
        *properties = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(registration)));
        if (!*properties) return E_OUTOFMEMORY;
        std::memcpy(*properties, &registration, sizeof(registration));
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* count) override
    {
        if (!count) return E_POINTER;
        if (!locked_) return E_UNEXPECTED;
        *count = channels_;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
        IAudioMediaType** supported) override { return FormatSupported(opposite, requested, supported); }
    HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
        IAudioMediaType** supported) override { return FormatSupported(opposite, requested, supported); }

#pragma AVRT_CODE_BEGIN
    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 frames) override { return frames; }
    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 frames) override { return frames; }
    void STDMETHODCALLTYPE APOProcess(UINT32 inputs, APO_CONNECTION_PROPERTY** input,
        UINT32 outputs, APO_CONNECTION_PROPERTY** output) override
    {
        // No allocation, locks, IPC waits, file operations or sample arithmetic.
        if (outputs != 1 || !output || !output[0]) return;
        auto* destination = output[0];
        if (!locked_ || inputs != 1 || !input || !input[0]
            || input[0]->u32ValidFrameCount > maxFrames_)
        {
            destination->u32BufferFlags = BUFFER_INVALID;
            destination->u32ValidFrameCount = 0;
            return;
        }
        const auto* source = input[0];
        if (source->u32BufferFlags == BUFFER_VALID && source->u32ValidFrameCount != 0)
        {
            if (!source->pBuffer || !destination->pBuffer)
            {
                destination->u32BufferFlags = BUFFER_INVALID;
                destination->u32ValidFrameCount = 0;
                return;
            }
            if (source->pBuffer != destination->pBuffer)
                std::memmove(reinterpret_cast<void*>(destination->pBuffer),
                    reinterpret_cast<const void*>(source->pBuffer),
                    static_cast<size_t>(source->u32ValidFrameCount) * bytesPerFrame_);
        }
        // Silent/invalid input is not read; its flags retain their original meaning.
        destination->u32ValidFrameCount = source->u32ValidFrameCount;
        destination->u32BufferFlags = source->u32BufferFlags;
        if (counters_)
        {
            InterlockedIncrement64(&counters_->processCalls);
            InterlockedAdd64(&counters_->frames, source->u32ValidFrameCount);
        }
    }
#pragma AVRT_CODE_END

private:
    void OpenProbeCounters()
    {
        mapping_ = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, MicApoProbeMapping);
        if (!mapping_)
        {
            TraceLoggingWrite(micProbeEvents, "ProbeMappingUnavailable", TraceLoggingUInt32(GetLastError(), "Error"));
            return; // Optional diagnostics must never prevent microphone use.
        }
        auto* view = static_cast<MicApoProbeCounters*>(MapViewOfFile(mapping_,
            FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(MicApoProbeCounters)));
        if (view && view->magic == MicApoProbeMagic && view->version == 1
            && VirtualLock(view, sizeof(*view)))
        {
            counters_ = view;
            TraceLoggingWrite(micProbeEvents, "ProbeMappingConnected");
            InterlockedExchange(&counters_->processId, static_cast<LONG>(GetCurrentProcessId()));
        }
        else if (view)
        {
            TraceLoggingWrite(micProbeEvents, "ProbeMappingNotLocked", TraceLoggingUInt32(GetLastError(), "Error"));
            UnmapViewOfFile(view);
        }
    }
    std::atomic<ULONG> references_{1};
    bool initialized_ = false;
    bool locked_ = false;
    UINT32 channels_ = 0;
    UINT32 bytesPerFrame_ = 0;
    UINT32 maxFrames_ = 0;
    HANDLE mapping_ = nullptr;
    MicApoProbeCounters* counters_ = nullptr;
};

class Factory final : public IClassFactory
{
public:
    Factory() { ++objects; }
    ~Factory() { --objects; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (iid != __uuidof(IUnknown) && iid != __uuidof(IClassFactory)) return E_NOINTERFACE;
        *result = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++references_; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG remaining = --references_;
        if (!remaining) delete this;
        return remaining;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto* object = new (std::nothrow) MicApo;
        if (!object) return E_OUTOFMEMORY;
        HRESULT hr = object->QueryInterface(iid, result);
        object->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
    {
        if (lock) ++serverLocks;
        else --serverLocks;
        return S_OK;
    }
private:
    std::atomic<ULONG> references_{1};
};
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** result)
{
    TraceLoggingWrite(micProbeEvents, "ClassFactoryRequested", TraceLoggingGuid(clsid, "ClassId"));
    if (!result) return E_POINTER;
    *result = nullptr;
    if (clsid != MicApoClsid) return CLASS_E_CLASSNOTAVAILABLE;
    auto* factory = new (std::nothrow) Factory;
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, result);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return objects == 0 && serverLocks == 0 ? S_OK : S_FALSE;
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        TraceLoggingRegister(micProbeEvents);
    }
    else if (reason == DLL_PROCESS_DETACH) TraceLoggingUnregister(micProbeEvents);
    return TRUE;
}
