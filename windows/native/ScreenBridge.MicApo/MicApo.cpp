#include <windows.h>
#include <mmdeviceapi.h>
#include <sddl.h>
#include <baseaudioprocessingobject.h>
#include <TraceLoggingProvider.h>
#include <algorithm>
#include <atomic>
#include <cstring>
#include <cwchar>
#include <cmath>
#include <new>
#include "ProbeContract.h"

TRACELOGGING_DEFINE_PROVIDER(micProbeEvents, "ScreenBridge.MicApo.PassThroughProbe",
    (0x60f95b2e, 0x4335, 0x47f8, 0xa1, 0x4f, 0xd4, 0x77, 0x63, 0x81, 0xc2, 0x8f));

namespace
{
std::atomic<long> objects{0};
std::atomic<long> serverLocks{0};
SRWLOCK injectionGate = SRWLOCK_INIT;
MicApoInjectBuffer* sharedInjection = nullptr;
HANDLE sharedInjectionMapping = nullptr;
ULONG injectionUsers = 0;

// Acquisition and release happen only on setup/destruction threads. All
// streams in an audiodg process share one locked view, avoiding quota
// exhaustion when several applications record the microphone at once.
MicApoInjectBuffer* AcquireInjection()
{
    AcquireSRWLockExclusive(&injectionGate);
    if (!sharedInjection)
    {
        HANDLE mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, MicApoInjectMapping);
        if (!mapping) mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, MicApoInjectMappingLocal);
        bool created = false;
        if (!mapping)
        {
            // A recording graph can start before the service at boot. Create
            // an inactive section on this setup thread, so the service can
            // publish into it later without an audio-thread IPC retry.
            PSECURITY_DESCRIPTOR descriptor = nullptr;
            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
                L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;LS)", SDDL_REVISION_1, &descriptor, nullptr))
            {
                SECURITY_ATTRIBUTES attributes{sizeof(attributes), descriptor, FALSE};
                mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, &attributes, PAGE_READWRITE,
                    0, sizeof(MicApoInjectBuffer), MicApoInjectMapping);
                created = mapping && GetLastError() != ERROR_ALREADY_EXISTS;
                LocalFree(descriptor);
            }
        }
        auto* view = mapping ? static_cast<MicApoInjectBuffer*>(MapViewOfFile(mapping,
            FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(MicApoInjectBuffer))) : nullptr;
        if (view && created)
        {
            view->magic = MicApoInjectMagic;
            view->version = 2;
            view->sampleRate = 48000;
            view->channels = 2;
            view->gain = 10000;
        }
        if (view && view->magic == MicApoInjectMagic && view->version == 2
            && view->sampleRate == 48000 && view->channels == 2 && VirtualLock(view, sizeof(*view)))
        { sharedInjection = view; sharedInjectionMapping = mapping; }
        else
        {
            TraceLoggingWrite(micProbeEvents, "InjectionUnavailable", TraceLoggingUInt32(GetLastError(), "Error"));
            if (view) UnmapViewOfFile(view);
            if (mapping) CloseHandle(mapping);
        }
    }
    auto* result = sharedInjection;
    if (result) ++injectionUsers;
    ReleaseSRWLockExclusive(&injectionGate);
    return result;
}
void ReleaseInjection()
{
    AcquireSRWLockExclusive(&injectionGate);
    if (--injectionUsers == 0)
    {
        VirtualUnlock(sharedInjection, sizeof(*sharedInjection));
        UnmapViewOfFile(sharedInjection);
        CloseHandle(sharedInjectionMapping);
        sharedInjection = nullptr;
        sharedInjectionMapping = nullptr;
    }
    ReleaseSRWLockExclusive(&injectionGate);
}
// Declare the implemented interfaces. The observed activation failure was
// rejection of COM aggregation, not this interface list.
//
// APO_REG_PROPERTIES ends in a one-element interface array that the caller is
// expected to over-allocate, so the extra entries live in a struct that puts
// them immediately after it. Laid out this way the whole thing is one
// contiguous APO_REG_PROPERTIES with four interfaces.
struct MicApoRegistration
{
    APO_REG_PROPERTIES properties;
    IID remaining[3];
};
const MicApoRegistration registrationStorage{
    { MicApoClsid, static_cast<APO_FLAG>(APO_FLAG_DEFAULT | APO_FLAG_INPLACE),
      L"ScreenBridge microphone soundboard", L"ScreenBridge",
      1, 0, 1, 1, 1, 1, ULONG_MAX, 4, { __uuidof(IAudioProcessingObject) } },
    { __uuidof(IAudioProcessingObjectRT), __uuidof(IAudioProcessingObjectConfiguration),
      __uuidof(IAudioSystemEffects2) }
};
const APO_REG_PROPERTIES& registration = registrationStorage.properties;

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
    // Each instance owns whole pages, so unlocking one never unlocks a heap
    // page containing another active instance's realtime state.
    static void* operator new(size_t size, const std::nothrow_t&) noexcept
        { return VirtualAlloc(nullptr, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE); }
    static void operator delete(void* memory) noexcept { if (memory) VirtualFree(memory, 0, MEM_RELEASE); }
    static void operator delete(void* memory, const std::nothrow_t&) noexcept { operator delete(memory); }
    // The audio engine creates its effects aggregated: it passes its own
    // controlling IUnknown and asks for the inner one back. Refusing that
    // is why this class was never instantiated inside audiodg, however it
    // was attached to an endpoint. Unaggregated, the object controls
    // itself, which is the same code with the outer pointing at the inner.
    explicit MicApo(IUnknown* outer) : outer_(outer ? outer : &inner_)
    {
        inner_.self = this;
        ++objects;
        TraceLoggingWrite(micProbeEvents, "InstanceCreated",
            TraceLoggingUInt32(GetCurrentProcessId(), "ProcessId"),
            TraceLoggingBool(outer != nullptr, "Aggregated"));
    }

    /// The non-delegating IUnknown, which is what an aggregator holds.
    IUnknown* Inner() { return &inner_; }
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
        if (inject_)
        {
            ReleaseInjection();
        }
        --objects;
    }

    // Everything handed out carries this vtable, so an aggregated object
    // answers its owner's identity rather than its own, which is the whole
    // point of aggregation.
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        return outer_->QueryInterface(iid, result);
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return outer_->AddRef(); }
    ULONG STDMETHODCALLTYPE Release() override { return outer_->Release(); }
    HRESULT STDMETHODCALLTYPE Initialize(UINT32 size, BYTE* data) override
    {
        TraceLoggingWrite(micProbeEvents, "InitializeEntered", TraceLoggingUInt32(size, "ParameterSize"));
        if (initialized_) return APOERR_ALREADY_INITIALIZED;
        if (size != 0)
        {
            if (!data || size < sizeof(APOInitBaseStruct)) return E_INVALIDARG;
            const auto* init = reinterpret_cast<const APOInitBaseStruct*>(data);
            if (init->cbSize != size || init->clsid != MicApoClsid) return E_INVALIDARG;
            if (size >= sizeof(APOInitSystemEffects))
            {
                const auto* effects = reinterpret_cast<const APOInitSystemEffects*>(data);
                if (effects->pAPOEndpointProperties)
                {
                    PROPVARIANT identity{};
                    const PROPERTYKEY endpointGuidKey{{0x1da5d803,0xd492,0x4edd,{0x8c,0x23,0xe0,0xc0,0xff,0xee,0x7f,0x0e}},4};
                    if (SUCCEEDED(effects->pAPOEndpointProperties->GetValue(endpointGuidKey, &identity)))
                    {
                        GUID guid{};
                        bool found = identity.vt == VT_CLSID && identity.puuid;
                        if (found) guid = *identity.puuid;
                        else if (identity.vt == VT_LPWSTR && identity.pwszVal) found = SUCCEEDED(CLSIDFromString(identity.pwszVal, &guid));
                        if (found)
                        {
                            ULONGLONG hash = 14695981039346656037ULL;
                            for (BYTE value : reinterpret_cast<const BYTE(&)[16]>(guid)) hash = (hash ^ value) * 1099511628211ULL;
                            endpointHash_ = static_cast<LONG64>(hash);
                        }
                    }
                    PropVariantClear(&identity);
                    TraceLoggingWrite(micProbeEvents, "EndpointIdentified", TraceLoggingInt64(endpointHash_, "EndpointHash"));
                }
                // The final collection entry is the real audio endpoint
                // (APOInitSystemEffects2 contract). Its MMDevice ID is the
                // identity selected by the service; the DirectSound GUID
                // above need not be assumed to be the same identifier.
                UINT count = 0;
                IMMDevice* endpoint = nullptr;
                if (effects->pDeviceCollection && SUCCEEDED(effects->pDeviceCollection->GetCount(&count))
                    && count && SUCCEEDED(effects->pDeviceCollection->Item(count - 1, &endpoint)))
                {
                    LPWSTR id = nullptr;
                    if (SUCCEEDED(endpoint->GetId(&id)))
                    {
                        const wchar_t* guidText = wcsrchr(id, L'{');
                        GUID guid{};
                        if (guidText && SUCCEEDED(CLSIDFromString(guidText, &guid)))
                        {
                            ULONGLONG hash = 14695981039346656037ULL;
                            for (BYTE value : reinterpret_cast<const BYTE(&)[16]>(guid)) hash = (hash ^ value) * 1099511628211ULL;
                            endpointHash_ = static_cast<LONG64>(hash);
                        }
                        CoTaskMemFree(id);
                    }
                    endpoint->Release();
                    TraceLoggingWrite(micProbeEvents, "EndpointIdentifiedFromCollection", TraceLoggingInt64(endpointHash_, "EndpointHash"));
                }
            }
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
        // Mixing is only attempted on float samples. Anything else would mean
        // converting on the realtime thread, which is the one place that must
        // not do arithmetic it can avoid; the engine gives this endpoint
        // float, and when it does not the microphone simply passes through.
        mixable_ = inFormat.dwBytesPerSampleContainer == sizeof(float);
        injectionStep_ = 48000.0 / inFormat.fFramesPerSecond;
        OpenInjection(static_cast<LONG>(inFormat.dwSamplesPerFrame),
            static_cast<LONG>(inFormat.fFramesPerSecond));
        locked_ = true;
        TraceLoggingWrite(micProbeEvents, "LockSucceeded", TraceLoggingUInt32(channels_, "Channels"));
        if (counters_)
        {
            InterlockedExchange(&counters_->lastChannels, static_cast<LONG>(channels_));
            InterlockedExchange(&counters_->lastSampleRate, static_cast<LONG>(inFormat.fFramesPerSecond));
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
        // The declared interfaces run past the end of the struct, so the
        // copy is the whole storage, not sizeof(APO_REG_PROPERTIES).
        *properties = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(registrationStorage)));
        if (!*properties) return E_OUTOFMEMORY;
        std::memcpy(*properties, &registrationStorage, sizeof(registrationStorage));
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
        // No allocation, locks, IPC waits, file operations or tracing.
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
        if (counters_)
        {
            if (source->u32BufferFlags == BUFFER_VALID)
                InterlockedAdd64(&counters_->inputValidFrames, source->u32ValidFrameCount);
            else if (source->u32BufferFlags == BUFFER_SILENT)
                InterlockedAdd64(&counters_->inputSilentFrames, source->u32ValidFrameCount);
            RecordPeak(source, &counters_->inputPeakMillion);
        }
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
        // Silent input is not read. The mixer materializes silence only when
        // there are queued samples; otherwise the pass-through flags survive.
        destination->u32ValidFrameCount = source->u32ValidFrameCount;
        destination->u32BufferFlags = source->u32BufferFlags;
        MixInjected(destination);
        if (counters_)
        {
            RecordPeak(destination, &counters_->outputPeakMillion);
            InterlockedIncrement64(&counters_->processCalls);
            InterlockedAdd64(&counters_->frames, source->u32ValidFrameCount);
        }
    }

    // Optional scalar-only diagnostics. Never save or transmit microphone PCM.
    void RecordPeak(const APO_CONNECTION_PROPERTY* buffer, volatile LONG* maximum)
    {
        if (!mixable_ || buffer->u32BufferFlags != BUFFER_VALID || !buffer->pBuffer) return;
        const auto* samples = reinterpret_cast<const float*>(buffer->pBuffer);
        float peak = 0;
        const size_t count = static_cast<size_t>(buffer->u32ValidFrameCount) * channels_;
        for (size_t index = 0; index < count; ++index)
            if (std::isfinite(samples[index])) peak = (std::max)(peak, std::abs(samples[index]));
        const LONG value = static_cast<LONG>((std::min)(peak, 1000.0f) * 1000000.0f);
        LONG previous = *maximum;
        // Bounded even when several recording clients share these counters.
        for (int attempt = 0; attempt < 3 && value > previous; ++attempt)
        {
            const LONG observed = InterlockedCompareExchange(maximum, value, previous);
            if (observed == previous) break;
            previous = observed;
        }
    }

    /// Add whatever the desktop app has queued into the captured frames.
    void MixInjected(APO_CONNECTION_PROPERTY* destination)
    {
        if (!inject_ || !mixable_ || !destination->pBuffer) return;
        if (inject_->formatValid != 1 || GetTickCount64() - static_cast<ULONGLONG>(inject_->heartbeat) > 1000) return;
        if (InterlockedCompareExchange64(&inject_->targetEndpoint, 0, 0) != endpointHash_) return;
        const LONG64 written = InterlockedCompareExchange64(&inject_->written, 0, 0);
        const LONG generation = inject_->generation;
        if (generation != injectionGeneration_)
        {
            injectionGeneration_ = generation;
            injectionCursor_ = static_cast<double>(written);
            return;
        }
        if (written < 0) return;
        if (static_cast<double>(written) - injectionCursor_ > MicApoInjectFrames)
            injectionCursor_ = static_cast<double>((std::max)(0LL, written - 960));
        const double pending = static_cast<double>(written) - injectionCursor_;
        if (pending <= 0) return;
        UINT32 frames = destination->u32ValidFrameCount;
        if (destination->u32BufferFlags == BUFFER_INVALID) frames = 0;
        const UINT32 available = static_cast<UINT32>((std::min)(static_cast<double>(frames), std::ceil(pending / injectionStep_)));
        frames = available;
        if (!frames) return;
        bool silent = destination->u32BufferFlags == BUFFER_SILENT;
        const LONG requestedGain = inject_->gain;
        const LONG gain = (std::max)(0L, (std::min)(10000L, requestedGain));
        const float level = static_cast<float>(gain) / 10000.0f;
        auto* out = reinterpret_cast<float*>(destination->pBuffer);
        const UINT32 lanes = (std::min)(channels_, MicApoInjectChannels);
        for (UINT32 frame = 0; frame < frames; ++frame)
        {
            const LONG64 source = static_cast<LONG64>(injectionCursor_);
            const float fraction = static_cast<float>(injectionCursor_ - static_cast<double>(source));
            const size_t slot = static_cast<size_t>(source % MicApoInjectFrames) * MicApoInjectChannels;
            const size_t next = static_cast<size_t>((source + 1 < written ? source + 1 : source) % MicApoInjectFrames) * MicApoInjectChannels;
            for (UINT32 lane = 0; lane < lanes; ++lane)
            {
                float sample = inject_->samples[slot + lane]
                    + (inject_->samples[next + lane] - inject_->samples[slot + lane]) * fraction;
                if (channels_ == 1)
                {
                    const float right = inject_->samples[slot + 1]
                        + (inject_->samples[next + 1] - inject_->samples[slot + 1]) * fraction;
                    sample = (sample + right) * 0.5f;
                }
                if (!std::isfinite(sample)) sample = 0;
                const float contribution = sample * level;
                // The service publishes silence between clips. Zero must
                // leave microphone samples (including >1 floats) and silent
                // buffer flags completely untouched.
                if (contribution == 0) continue;
                if (silent)
                {
                    std::memset(reinterpret_cast<void*>(destination->pBuffer), 0,
                        static_cast<size_t>(destination->u32ValidFrameCount) * bytesPerFrame_);
                    destination->u32BufferFlags = BUFFER_VALID;
                    silent = false;
                }
                float mixed = out[static_cast<size_t>(frame) * channels_ + lane]
                    + contribution;
                // Clipping here is the last chance before the engine sees it.
                if (mixed > 1.0f) mixed = 1.0f;
                else if (mixed < -1.0f) mixed = -1.0f;
                out[static_cast<size_t>(frame) * channels_ + lane] = mixed;
            }
            injectionCursor_ += injectionStep_;
        }
        InterlockedExchange64(&inject_->read, static_cast<LONG64>(injectionCursor_));
    }
#pragma AVRT_CODE_END

    HRESULT NonDelegatingQueryInterface(REFIID iid, void** result)
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        // Its own identity, never a delegating pointer: two objects that
        // answer the same IUnknown are one object as far as COM is
        // concerned, and the aggregator needs this one.
        if (iid == __uuidof(IUnknown))
        {
            *result = static_cast<IUnknown*>(&inner_);
            ++references_;
            return S_OK;
        }
        if (iid == __uuidof(IAudioProcessingObject))
            *result = static_cast<IAudioProcessingObject*>(this);
        else if (iid == __uuidof(IAudioProcessingObjectRT))
            *result = static_cast<IAudioProcessingObjectRT*>(this);
        else if (iid == __uuidof(IAudioProcessingObjectConfiguration))
            *result = static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if (iid == __uuidof(IAudioSystemEffects) || iid == __uuidof(IAudioSystemEffects2))
            *result = static_cast<IAudioSystemEffects2*>(this);
        else return E_NOINTERFACE;
        // These pointers carry the delegating vtable, so whoever holds one
        // will release it against the owner. Counting it here instead would
        // credit this object and debit the owner, which drove the owner's
        // count below zero and destroyed it underneath us -- audiodg died
        // of exactly that, inside ntdll, the instant the engine let go of
        // the first interface it had taken.
        static_cast<IUnknown*>(static_cast<IAudioProcessingObject*>(this))->AddRef();
        return S_OK;
    }
    struct NonDelegating final : IUnknown
    {
        MicApo* self = nullptr;
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
        {
            return self->NonDelegatingQueryInterface(iid, result);
        }
        ULONG STDMETHODCALLTYPE AddRef() override { return ++self->references_; }
        ULONG STDMETHODCALLTYPE Release() override
        {
            MicApo* owner = self;
            ULONG remaining = --owner->references_;
            if (!remaining) delete owner;
            return remaining;
        }
    };
    NonDelegating inner_{};
    IUnknown* outer_ = nullptr;
    MicApoInjectBuffer* inject_ = nullptr;
    bool mixable_ = false;
    double injectionCursor_ = 0;
    double injectionStep_ = 1;
    LONG injectionGeneration_ = 0;
    LONG64 endpointHash_ = 0;
    std::atomic<ULONG> references_{1};

private:
    /// Attach to the desktop app's queue, and tell it the format to write.
    void OpenInjection(LONG channels, LONG sampleRate)
    {
        if (!inject_)
        {
            inject_ = AcquireInjection();
            if (!inject_) return;
        }
        (void)channels;
        (void)sampleRate;
        injectionCursor_ = static_cast<double>(InterlockedCompareExchange64(&inject_->written, 0, 0));
        injectionGeneration_ = inject_->generation;
    }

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
        if (view && view->magic == MicApoProbeMagic && view->version == 2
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
        // Entered before anything can refuse: the engine was seen taking
        // this factory three times with no instance ever constructed, and
        // without a mark here there is no telling whether it never called,
        // called with an outer object, or asked for an interface this class
        // does not answer to.
        TraceLoggingWrite(micProbeEvents, "CreateInstanceEntered",
            TraceLoggingGuid(iid, "InterfaceId"), TraceLoggingBool(outer != nullptr, "Aggregated"));
        if (!result) return E_POINTER;
        *result = nullptr;
        // COM allows only IUnknown to be asked for while aggregating: any
        // other interface would hand out a pointer whose identity belongs
        // to the owner before the owner exists.
        if (outer && iid != __uuidof(IUnknown))
        {
            TraceLoggingWrite(micProbeEvents, "CreateInstanceRefused",
                TraceLoggingHResult(E_INVALIDARG, "Result"));
            return E_INVALIDARG;
        }
        auto* object = new (std::nothrow) MicApo(outer);
        if (!object) return E_OUTOFMEMORY;
        HRESULT hr = object->Inner()->QueryInterface(iid, result);
        object->Inner()->Release();
        TraceLoggingWrite(micProbeEvents, "CreateInstanceAnswered",
            TraceLoggingGuid(iid, "InterfaceId"), TraceLoggingHResult(hr, "Result"));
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
    // The interface asked for, and what this call answered. The engine was
    // seen asking for the class three times and never creating an instance,
    // which means this function failed -- and the only way it can fail on a
    // matching class is the factory refusing the interface. Without the
    // interface in the record there is no way to tell which one.
    TraceLoggingWrite(micProbeEvents, "ClassFactoryRequested",
        TraceLoggingGuid(clsid, "ClassId"), TraceLoggingGuid(iid, "InterfaceId"));
    if (!result) return E_POINTER;
    *result = nullptr;
    if (clsid != MicApoClsid)
    {
        TraceLoggingWrite(micProbeEvents, "ClassFactoryRefused",
            TraceLoggingGuid(clsid, "ClassId"), TraceLoggingHResult(CLASS_E_CLASSNOTAVAILABLE, "Result"));
        return CLASS_E_CLASSNOTAVAILABLE;
    }
    auto* factory = new (std::nothrow) Factory;
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, result);
    factory->Release();
    TraceLoggingWrite(micProbeEvents, "ClassFactoryAnswered",
        TraceLoggingGuid(iid, "InterfaceId"), TraceLoggingHResult(hr, "Result"));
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
