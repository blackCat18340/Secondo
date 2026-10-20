#include <windows.h>
#include <mmdeviceapi.h>
#include <audioenginebaseapo.h>
#include <ks.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <array>
#include <atomic>
#include <cstring>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>
#include "ProbeContract.h"

using Microsoft::WRL::ComPtr;

namespace
{
// Implements the documented media type interface for isolated contract tests.
// Live capture uses the audio engine's real formats and never this fixture.
class TestMediaType final : public IAudioMediaType
{
public:
    explicit TestMediaType(const UNCOMPRESSEDAUDIOFORMAT& format) : format_(format)
    {
        wave_.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
        wave_.Format.nChannels = static_cast<WORD>(format.dwSamplesPerFrame);
        wave_.Format.nSamplesPerSec = static_cast<DWORD>(format.fFramesPerSecond);
        wave_.Format.nBlockAlign = static_cast<WORD>(format.dwSamplesPerFrame * format.dwBytesPerSampleContainer);
        wave_.Format.wBitsPerSample = static_cast<WORD>(format.dwBytesPerSampleContainer * 8);
        wave_.Format.nAvgBytesPerSec = wave_.Format.nSamplesPerSec * wave_.Format.nBlockAlign;
        wave_.Format.cbSize = 22;
        wave_.Samples.wValidBitsPerSample = static_cast<WORD>(format.dwValidBitsPerSample);
        wave_.dwChannelMask = format.dwChannelMask;
        wave_.SubFormat = format.guidFormatType;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (iid != __uuidof(IUnknown) && iid != __uuidof(IAudioMediaType)) return E_NOINTERFACE;
        *result = static_cast<IAudioMediaType*>(this);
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
    HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* compressed) override
    {
        if (!compressed) return E_POINTER;
        *compressed = FALSE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType* other, DWORD* flags) override
    {
        if (!other || !flags) return E_POINTER;
        const auto* wave = other->GetAudioFormat();
        *flags = wave && wave->wFormatTag == WAVE_FORMAT_EXTENSIBLE
            && std::memcmp(wave, &wave_, sizeof(wave_)) == 0
            ? AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES | AUDIOMEDIATYPE_EQUAL_FORMAT_DATA : 0;
        return *flags ? S_OK : S_FALSE;
    }
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override { return &wave_.Format; }
    HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* format) override
    {
        if (!format) return E_POINTER;
        *format = format_;
        return S_OK;
    }
private:
    std::atomic<ULONG> references_{1};
    UNCOMPRESSEDAUDIOFORMAT format_;
    WAVEFORMATEXTENSIBLE wave_{};
};
}

unsigned TestPassThrough(const wchar_t* dllPath)
{
    HMODULE library = LoadLibraryExW(dllPath, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!library) throw std::runtime_error("Cannot load the local APO DLL: " + std::to_string(GetLastError()));
    struct Unload { HMODULE value; ~Unload() { FreeLibrary(value); } } unload{library};
    auto getClass = reinterpret_cast<LPFNGETCLASSOBJECT>(GetProcAddress(library, "DllGetClassObject"));
    auto canUnload = reinterpret_cast<LPFNCANUNLOADNOW>(GetProcAddress(library, "DllCanUnloadNow"));
    unsigned assertions = 0;
    auto check = [&](bool pass, const char* name)
    {
        if (!pass) throw std::runtime_error(name);
        ++assertions;
        std::cout << "PASS " << name << '\n';
    };
    check(getClass && canUnload, "DLL exports its COM factory and unload contract");
    check(canUnload() == S_OK, "DLL starts without leaked COM objects");
    {
        ComPtr<IClassFactory> factory;
        check(SUCCEEDED(getClass(MicApoClsid, IID_PPV_ARGS(&factory))), "class factory is available without registration");
        check(canUnload() == S_FALSE, "live factory prevents DLL unloading");
        void* rejected = nullptr;
        check(factory->CreateInstance(factory.Get(), __uuidof(IAudioProcessingObject), &rejected)
            == CLASS_E_NOAGGREGATION && rejected == nullptr, "aggregation is rejected without leaking an instance");
        check(factory->LockServer(TRUE) == S_OK && factory->LockServer(FALSE) == S_OK,
            "server lock and unlock are balanced");
        for (UINT32 channels : {1U, 2U, 6U})
        for (FLOAT rate : {44100.0f, 48000.0f, 96000.0f})
        {
            ComPtr<IAudioProcessingObject> apo;
            check(SUCCEEDED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&apo))), "pass-through instance activates");
            APOInitBaseStruct wrong{sizeof(APOInitBaseStruct), GUID_NULL};
            check(apo->Initialize(sizeof(wrong), reinterpret_cast<BYTE*>(&wrong)) == E_INVALIDARG,
                "wrong initialization class is rejected");
            APOInitBaseStruct init{sizeof(APOInitBaseStruct), MicApoClsid};
            check(apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init)) == S_OK,
                "valid initialization succeeds");
            check(apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init)) == APOERR_ALREADY_INITIALIZED,
                "a second initialization is rejected");
            HNSTIME latency = -1;
            check(apo->GetLatency(&latency) == S_OK && latency == 0, "pass-through advertises zero added latency");
            ComPtr<IAudioSystemEffects2> effects;
            check(SUCCEEDED(apo.As(&effects)), "system effects interface is available");
            GUID* ids = reinterpret_cast<GUID*>(1);
            UINT count = 1;
            check(effects->GetEffectsList(&ids, &count, nullptr) == S_OK && ids == nullptr && count == 0,
                "prototype advertises no signal processing effects");
            APO_REG_PROPERTIES* properties = nullptr;
            check(apo->GetRegistrationProperties(&properties) == S_OK && properties
                && properties->clsid == MicApoClsid && (properties->Flags & APO_FLAG_INPLACE),
                "registration describes the intended class and in-place support");
            CoTaskMemFree(properties);
            UNCOMPRESSEDAUDIOFORMAT format{KSDATAFORMAT_SUBTYPE_IEEE_FLOAT, channels, 4, 32, rate, 0};
            ComPtr<IAudioMediaType> media;
            media.Attach(new TestMediaType(format));
            ComPtr<IAudioMediaType> supported;
            check(apo->IsInputFormatSupported(media.Get(), media.Get(), &supported) == S_OK,
                "unchanged input format is supported");
            check(apo->IsInputFormatSupported(media.Get(), media.Get(), nullptr) == S_OK
                && apo->IsOutputFormatSupported(media.Get(), media.Get(), nullptr) == S_OK,
                "format negotiation accepts an omitted optional suggestion pointer");
            constexpr UINT32 frames = 64;
            constexpr UINT32 guard = 8;
            std::vector<UINT32> source(frames * channels + guard, 0x7fc01234U);
            std::vector<UINT32> destination(source.size(), 0xdeadbeefU);
            // Includes signed zero, NaNs and arbitrary bit patterns: no sample arithmetic is allowed.
            for (UINT32 index = 0; index < frames * channels; ++index)
                source[index] = index % 3 == 0 ? 0x80000000U : 0x3f000000U + index;
            source[1] = 0x7fc01234U;
            APO_CONNECTION_DESCRIPTOR input{APO_CONNECTION_BUFFER_TYPE_EXTERNAL,
                reinterpret_cast<UINT_PTR>(source.data()), frames, media.Get(), APO_CONNECTION_DESCRIPTOR_SIGNATURE};
            APO_CONNECTION_DESCRIPTOR output{APO_CONNECTION_BUFFER_TYPE_EXTERNAL,
                reinterpret_cast<UINT_PTR>(destination.data()), frames, media.Get(), APO_CONNECTION_DESCRIPTOR_SIGNATURE};
            auto* inputPtr = &input;
            auto* outputPtr = &output;
            ComPtr<IAudioProcessingObjectConfiguration> configuration;
            ComPtr<IAudioProcessingObjectRT> rt;
            check(SUCCEEDED(apo.As(&configuration)) && SUCCEEDED(apo.As(&rt)), "configuration and realtime interfaces are available");
            check(configuration->LockForProcess(1, &inputPtr, 1, &outputPtr) == S_OK,
                "matching connections can lock for processing");
            UINT32 actualChannels = 0;
            check(apo->GetInputChannelCount(&actualChannels) == S_OK && actualChannels == channels,
                "channel count remains unchanged");
            check(rt->CalcInputFrames(frames) == frames && rt->CalcOutputFrames(frames) == frames,
                "input and output timelines remain one-to-one");
            APO_CONNECTION_PROPERTY incoming{input.pBuffer, frames, BUFFER_VALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            APO_CONNECTION_PROPERTY outgoing{output.pBuffer, 0, BUFFER_INVALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            auto* incomingPtr = &incoming;
            auto* outgoingPtr = &outgoing;
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(outgoing.u32BufferFlags == BUFFER_VALID && outgoing.u32ValidFrameCount == frames
                && std::memcmp(source.data(), destination.data(), frames * channels * 4) == 0,
                "valid audio is copied bit-for-bit including NaNs and signed zero");
            bool guardIntact = true;
            for (size_t index = frames * channels; index < destination.size(); ++index)
                guardIntact &= destination[index] == 0xdeadbeefU;
            check(guardIntact, "copy does not overwrite the output guard");
            incoming.u32BufferFlags = BUFFER_SILENT;
            incoming.pBuffer = 0;
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(outgoing.u32BufferFlags == BUFFER_SILENT && outgoing.u32ValidFrameCount == frames,
                "silent input retains its frame count and is never read");
            incoming.u32BufferFlags = BUFFER_INVALID;
            incoming.u32ValidFrameCount = 0;
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(outgoing.u32BufferFlags == BUFFER_INVALID && outgoing.u32ValidFrameCount == 0,
                "invalid input remains invalid");
            incoming = {input.pBuffer, frames + 1, BUFFER_VALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(outgoing.u32BufferFlags == BUFFER_INVALID && outgoing.u32ValidFrameCount == 0,
                "oversized input cannot overrun the negotiated buffer");
            incoming = {input.pBuffer, frames, BUFFER_VALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            outgoing.pBuffer = incoming.pBuffer;
            const auto original = source;
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(source == original && outgoing.u32BufferFlags == BUFFER_VALID,
                "in-place processing preserves every input bit");
            check(configuration->UnlockForProcess() == S_OK, "processing connections unlock cleanly");
            rt->APOProcess(1, &incomingPtr, 1, &outgoingPtr);
            check(outgoing.u32BufferFlags == BUFFER_INVALID && outgoing.u32ValidFrameCount == 0,
                "processing after unlock cannot touch samples");
        }
    }
    check(canUnload() == S_OK, "all APO and class factory instances are released");
    return assertions;
}
