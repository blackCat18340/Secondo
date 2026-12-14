#include "VplH264Encoder.h"

#define ONEVPL_EXPERIMENTAL

#pragma warning(push)
#pragma warning(disable : 4201)
#include <vpl/mfxdispatcher.h>
#include <vpl/mfxmemory.h>
#include <vpl/mfxvideo.h>
#pragma warning(pop)

#include <wrl/client.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <limits>
#include <mutex>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
constexpr mfxU32 RequiredApiVersion =
    (static_cast<mfxU32>(2) << 16) | 0;
constexpr mfxU32 SyncWaitMilliseconds = 100;
constexpr size_t MaximumSyncWaitCount = 20;
constexpr size_t MaximumDeviceBusyRetries = 4'000;
constexpr size_t MaximumBitstreamGrowthAttempts = 8;
constexpr size_t LeadingHeaderScanLimitBytes = 4'096;
constexpr uint64_t MinimumBitstreamBytes =
    4ULL * 1024ULL * 1024ULL;

[[noreturn]] void ThrowVpl(
    const char* operation,
    mfxStatus status)
{
    char message[256]{};
    std::snprintf(
        message,
        sizeof(message),
        "%s failed (oneVPL status %d)",
        operation,
        static_cast<int>(status));
    throw std::runtime_error(message);
}

void CheckVpl(const char* operation, mfxStatus status)
{
    if (status < MFX_ERR_NONE)
    {
        ThrowVpl(operation, status);
    }
}

[[noreturn]] void ThrowHr(
    const char* operation,
    HRESULT result)
{
    char message[256]{};
    std::snprintf(
        message,
        sizeof(message),
        "%s failed (HRESULT 0x%08lx)",
        operation,
        static_cast<unsigned long>(result));
    throw std::runtime_error(message);
}

void CheckHr(const char* operation, HRESULT result)
{
    if (FAILED(result))
    {
        ThrowHr(operation, result);
    }
}

bool HasStartCodeAt(
    const std::vector<uint8_t>& data,
    size_t position,
    size_t& length)
{
    if (position + 3 <= data.size()
        && data[position] == 0
        && data[position + 1] == 0
        && data[position + 2] == 1)
    {
        length = 3;
        return true;
    }
    if (position + 4 <= data.size()
        && data[position] == 0
        && data[position + 1] == 0
        && data[position + 2] == 0
        && data[position + 3] == 1)
    {
        length = 4;
        return true;
    }
    return false;
}

struct LeadingNalSummary
{
    bool HasIdr = false;
    bool HasAllParameterSets = false;
    std::vector<uint8_t> ParameterSets;
};

LeadingNalSummary InspectLeadingNals(
    const std::vector<uint8_t>& data,
    bool hevc)
{
    LeadingNalSummary summary;
    const size_t scanLimit = std::min(
        data.size(),
        LeadingHeaderScanLimitBytes);
    bool foundVps = !hevc;
    bool foundSps = false;
    bool foundPps = false;

    for (size_t position = 0; position < scanLimit;)
    {
        size_t startCodeLength = 0;
        if (!HasStartCodeAt(data, position, startCodeLength))
        {
            ++position;
            continue;
        }

        const size_t nalPosition = position + startCodeLength;
        if (nalPosition >= data.size())
        {
            break;
        }

        const uint8_t nalType = hevc
            ? static_cast<uint8_t>(
                (data[nalPosition] >> 1) & 0x3fU)
            : static_cast<uint8_t>(
                data[nalPosition] & 0x1fU);

        const bool isIdr = hevc
            ? (nalType == 19 || nalType == 20 || nalType == 21)
            : (nalType == 5);
        if (isIdr)
        {
            summary.HasIdr = true;
            break;
        }

        const bool isVclSlice = hevc
            ? (nalType <= 31)
            : (nalType >= 1 && nalType <= 5);
        if (isVclSlice)
        {
            break;
        }

        size_t next = nalPosition + 1;
        size_t unusedStartCodeLength = 0;
        while (next < data.size()
            && !HasStartCodeAt(
                data,
                next,
                unusedStartCodeLength))
        {
            ++next;
        }

        const bool parameterSet = hevc
            ? (nalType == 32 || nalType == 33 || nalType == 34)
            : (nalType == 7 || nalType == 8);
        if (parameterSet)
        {
            summary.ParameterSets.insert(
                summary.ParameterSets.end(),
                data.begin()
                    + static_cast<std::ptrdiff_t>(position),
                data.begin()
                    + static_cast<std::ptrdiff_t>(next));
            foundVps = foundVps || nalType == 32;
            foundSps = foundSps || nalType == (hevc ? 33 : 7);
            foundPps = foundPps || nalType == (hevc ? 34 : 8);
        }
        position = next;
    }

    summary.HasAllParameterSets = foundVps && foundSps && foundPps;
    if (!summary.HasAllParameterSets)
    {
        summary.ParameterSets.clear();
    }
    return summary;
}

class HighResBusyWaitTimer
{
public:
    HighResBusyWaitTimer()
    {
        _handle = CreateWaitableTimerExW(
            nullptr,
            nullptr,
            CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            TIMER_ALL_ACCESS);
        if (_handle == nullptr)
        {
            _handle = CreateWaitableTimerExW(
                nullptr,
                nullptr,
                0,
                TIMER_ALL_ACCESS);
        }
    }

    HighResBusyWaitTimer(const HighResBusyWaitTimer&) = delete;
    HighResBusyWaitTimer& operator=(
        const HighResBusyWaitTimer&) = delete;

    ~HighResBusyWaitTimer()
    {
        if (_handle != nullptr)
        {
            CloseHandle(_handle);
        }
    }

    void WaitMicroseconds(int64_t microseconds) const noexcept
    {
        if (_handle == nullptr)
        {
            SwitchToThread();
            return;
        }
        LARGE_INTEGER dueTime{};
        dueTime.QuadPart = -std::max<int64_t>(1, microseconds * 10);
        if (!SetWaitableTimer(
                _handle,
                &dueTime,
                0,
                nullptr,
                nullptr,
                FALSE))
        {
            SwitchToThread();
            return;
        }
        WaitForSingleObject(_handle, INFINITE);
    }

private:
    HANDLE _handle = nullptr;
};

mfxU16 Align16(uint32_t value)
{
    if (value > std::numeric_limits<mfxU16>::max() - 15U)
    {
        throw std::invalid_argument(
            "The requested resolution exceeds the Intel encoder limit.");
    }
    return static_cast<mfxU16>((value + 15U) & ~15U);
}

const char* RateControlName(mfxU16 rateControlMethod) noexcept
{
    switch (rateControlMethod)
    {
    case MFX_RATECONTROL_CBR:
        return "CBR";
    case MFX_RATECONTROL_VBR:
        return "VBR";
    case MFX_RATECONTROL_VCM:
        return "VCM";
    case MFX_RATECONTROL_CQP:
        return "CQP";
    case MFX_RATECONTROL_AVBR:
        return "AVBR";
    case MFX_RATECONTROL_ICQ:
        return "ICQ";
    case MFX_RATECONTROL_QVBR:
        return "QVBR";
    default:
        return "OTHER";
    }
}

class SurfaceRelease
{
public:
    explicit SurfaceRelease(mfxFrameSurface1* surface)
        : _surface(surface)
    {
    }

    SurfaceRelease(const SurfaceRelease&) = delete;
    SurfaceRelease& operator=(const SurfaceRelease&) = delete;

    ~SurfaceRelease()
    {
        if (_surface != nullptr
            && _surface->FrameInterface != nullptr)
        {
            _surface->FrameInterface->Release(_surface);
        }
    }

private:
    mfxFrameSurface1* _surface;
};

struct D3D11MemId
{
    ComPtr<ID3D11Resource> Resource;
    UINT Subresource = 0;
    bool IsStagingBuffer = false;
};

class D3D11VplFrameAllocator
{
public:
    D3D11VplFrameAllocator()
    {
        _allocator.pthis = this;
        _allocator.Alloc = &AllocCallback;
        _allocator.Lock = &LockCallback;
        _allocator.Unlock = &UnlockCallback;
        _allocator.GetHDL = &GetHdlCallback;
        _allocator.Free = &FreeCallback;
    }

    D3D11VplFrameAllocator(const D3D11VplFrameAllocator&) = delete;
    D3D11VplFrameAllocator& operator=(
        const D3D11VplFrameAllocator&) = delete;

    void Initialize(
        ID3D11Device* device,
        ID3D11DeviceContext* context)
    {
        _device = device;
        _context = context;
    }

    mfxFrameAllocator* Interface() noexcept
    {
        return &_allocator;
    }

    void Clear() noexcept
    {
        std::lock_guard lock(_mutex);
        _batches.clear();
    }

private:
    struct Batch
    {
        std::vector<std::unique_ptr<D3D11MemId>> Entries;
        std::vector<mfxMemId> Mids;
    };

    static DXGI_FORMAT MapFourCC(mfxU32 fourCC) noexcept
    {
        switch (fourCC)
        {
        case MFX_FOURCC_NV12:
            return DXGI_FORMAT_NV12;
        case MFX_FOURCC_P010:
            return DXGI_FORMAT_P010;
        case MFX_FOURCC_RGB4:
            return DXGI_FORMAT_B8G8R8A8_UNORM;
        case MFX_FOURCC_YUY2:
            return DXGI_FORMAT_YUY2;
        case MFX_FOURCC_AYUV:
            return DXGI_FORMAT_AYUV;
        default:
            return DXGI_FORMAT_UNKNOWN;
        }
    }

    mfxStatus Alloc(
        mfxFrameAllocRequest* request,
        mfxFrameAllocResponse* response)
    {
        if (request == nullptr || response == nullptr)
        {
            return MFX_ERR_NULL_PTR;
        }
        if (!_device || !_context)
        {
            return MFX_ERR_NOT_INITIALIZED;
        }
        constexpr mfxU16 videoMask =
            MFX_MEMTYPE_VIDEO_MEMORY_DECODER_TARGET
            | MFX_MEMTYPE_VIDEO_MEMORY_PROCESSOR_TARGET;
        if ((request->Type & videoMask) == 0)
        {
            return MFX_ERR_UNSUPPORTED;
        }

        const mfxU16 count = std::max<mfxU16>(
            1,
            request->NumFrameSuggested);
        auto batch = std::make_unique<Batch>();
        batch->Entries.reserve(count);
        batch->Mids.reserve(count);

        if (request->Info.FourCC == MFX_FOURCC_P8)
        {
            D3D11_BUFFER_DESC desc{};
            desc.ByteWidth =
                static_cast<UINT>(request->Info.Width)
                * static_cast<UINT>(request->Info.Height);
            desc.Usage = D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            for (mfxU16 index = 0; index < count; ++index)
            {
                ComPtr<ID3D11Buffer> buffer;
                if (FAILED(_device->CreateBuffer(&desc, nullptr, &buffer)))
                {
                    return MFX_ERR_MEMORY_ALLOC;
                }
                auto entry = std::make_unique<D3D11MemId>();
                entry->Resource = buffer;
                entry->Subresource = 0;
                entry->IsStagingBuffer = true;
                batch->Mids.push_back(entry.get());
                batch->Entries.push_back(std::move(entry));
            }
        }
        else
        {
            const DXGI_FORMAT format = MapFourCC(request->Info.FourCC);
            if (format == DXGI_FORMAT_UNKNOWN)
            {
                return MFX_ERR_UNSUPPORTED;
            }

            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = request->Info.Width;
            desc.Height = request->Info.Height;
            desc.MipLevels = 1;
            desc.ArraySize = 1;
            desc.Format = format;
            desc.SampleDesc.Count = 1;
            desc.Usage = D3D11_USAGE_DEFAULT;
            desc.MiscFlags = 0;
            if ((request->Type
                    & MFX_MEMTYPE_VIDEO_MEMORY_PROCESSOR_TARGET) != 0)
            {
                desc.BindFlags =
                    D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
            }
            else
            {
                desc.BindFlags =
                    D3D11_BIND_DECODER | D3D11_BIND_SHADER_RESOURCE;
            }

            for (mfxU16 index = 0; index < count; ++index)
            {
                ComPtr<ID3D11Texture2D> texture;
                HRESULT hr =
                    _device->CreateTexture2D(&desc, nullptr, &texture);
                if (FAILED(hr))
                {
                    desc.BindFlags = D3D11_BIND_DECODER;
                    hr = _device->CreateTexture2D(&desc, nullptr, &texture);
                }
                if (FAILED(hr))
                {
                    return MFX_ERR_MEMORY_ALLOC;
                }
                auto entry = std::make_unique<D3D11MemId>();
                entry->Resource = texture;
                entry->Subresource = 0;
                batch->Mids.push_back(entry.get());
                batch->Entries.push_back(std::move(entry));
            }
        }

        response->mids = batch->Mids.data();
        response->NumFrameActual = count;
        response->AllocId = request->AllocId;
        {
            std::lock_guard lock(_mutex);
            _batches.push_back(std::move(batch));
        }
        return MFX_ERR_NONE;
    }

    mfxStatus Lock(mfxMemId mid, mfxFrameData* ptr)
    {
        if (mid == nullptr || ptr == nullptr)
        {
            return MFX_ERR_NULL_PTR;
        }
        const auto* entry = static_cast<const D3D11MemId*>(mid);
        if (!entry->IsStagingBuffer || !entry->Resource || !_context)
        {
            return MFX_ERR_UNSUPPORTED;
        }
        D3D11_MAPPED_SUBRESOURCE mapped{};
        if (FAILED(_context->Map(
                entry->Resource.Get(),
                entry->Subresource,
                D3D11_MAP_READ,
                0,
                &mapped)))
        {
            return MFX_ERR_LOCK_MEMORY;
        }
        ptr->Y = static_cast<mfxU8*>(mapped.pData);
        ptr->Pitch = static_cast<mfxU16>(mapped.RowPitch);
        return MFX_ERR_NONE;
    }

    mfxStatus Unlock(mfxMemId mid, mfxFrameData* ptr)
    {
        if (mid == nullptr)
        {
            return MFX_ERR_NULL_PTR;
        }
        const auto* entry = static_cast<const D3D11MemId*>(mid);
        if (entry->IsStagingBuffer && entry->Resource && _context)
        {
            _context->Unmap(entry->Resource.Get(), entry->Subresource);
        }
        if (ptr != nullptr)
        {
            ptr->Y = nullptr;
            ptr->Pitch = 0;
        }
        return MFX_ERR_NONE;
    }

    mfxStatus GetHDL(mfxMemId mid, mfxHDL* handle) const
    {
        if (mid == nullptr || handle == nullptr)
        {
            return MFX_ERR_NULL_PTR;
        }
        const auto* entry = static_cast<const D3D11MemId*>(mid);
        if (!entry->Resource)
        {
            return MFX_ERR_INVALID_HANDLE;
        }
        auto* pair = reinterpret_cast<mfxHDLPair*>(handle);
        pair->first = entry->Resource.Get();
        pair->second = reinterpret_cast<mfxHDL>(
            static_cast<uintptr_t>(entry->Subresource));
        return MFX_ERR_NONE;
    }

    mfxStatus Free(mfxFrameAllocResponse* response)
    {
        if (response == nullptr)
        {
            return MFX_ERR_NULL_PTR;
        }
        if (response->mids == nullptr)
        {
            return MFX_ERR_NONE;
        }
        std::lock_guard lock(_mutex);
        auto it = std::find_if(
            _batches.begin(),
            _batches.end(),
            [&](const std::unique_ptr<Batch>& batch)
            {
                return batch->Mids.data() == response->mids;
            });
        if (it != _batches.end())
        {
            _batches.erase(it);
        }
        response->mids = nullptr;
        response->NumFrameActual = 0;
        return MFX_ERR_NONE;
    }

    static mfxStatus MFX_CDECL AllocCallback(
        mfxHDL pthis,
        mfxFrameAllocRequest* request,
        mfxFrameAllocResponse* response)
    {
        return static_cast<D3D11VplFrameAllocator*>(pthis)
            ->Alloc(request, response);
    }

    static mfxStatus MFX_CDECL LockCallback(
        mfxHDL pthis,
        mfxMemId mid,
        mfxFrameData* ptr)
    {
        return static_cast<D3D11VplFrameAllocator*>(pthis)
            ->Lock(mid, ptr);
    }

    static mfxStatus MFX_CDECL UnlockCallback(
        mfxHDL pthis,
        mfxMemId mid,
        mfxFrameData* ptr)
    {
        return static_cast<D3D11VplFrameAllocator*>(pthis)
            ->Unlock(mid, ptr);
    }

    static mfxStatus MFX_CDECL GetHdlCallback(
        mfxHDL pthis,
        mfxMemId mid,
        mfxHDL* handle)
    {
        return static_cast<const D3D11VplFrameAllocator*>(pthis)
            ->GetHDL(mid, handle);
    }

    static mfxStatus MFX_CDECL FreeCallback(
        mfxHDL pthis,
        mfxFrameAllocResponse* response)
    {
        return static_cast<D3D11VplFrameAllocator*>(pthis)
            ->Free(response);
    }

    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11DeviceContext> _context;
    mfxFrameAllocator _allocator{};
    std::mutex _mutex;
    std::vector<std::unique_ptr<Batch>> _batches;
};

class VplH264Encoder final : public IVideoEncoder
{
public:
    VplH264Encoder(
        ID3D11Device* device,
        ID3D11Texture2D* inputTexture,
        uint32_t width,
        uint32_t height,
        uint32_t fps,
        uint32_t bitrateMbps,
        bool hevc,
        bool fullRange)
        : _device(device),
          _inputTexture(inputTexture),
          _width(width),
          _height(height),
          _fps(fps),
          _bitrateMbps(bitrateMbps),
          _hevc(hevc),
          _fullRange(fullRange)
    {
        if (_device == nullptr || _inputTexture == nullptr)
        {
            throw std::invalid_argument(
                "Intel Quick Sync requires a D3D11 device and NV12 "
                "input texture.");
        }
        if (_width == 0 || _height == 0 || _fps == 0
            || _width > std::numeric_limits<mfxU16>::max()
            || _height > std::numeric_limits<mfxU16>::max())
        {
            throw std::invalid_argument(
                "Intel Quick Sync received invalid stream dimensions.");
        }

        _device->GetImmediateContext(&_context);
        if (_context == nullptr)
        {
            throw std::runtime_error(
                "Intel Quick Sync could not access the D3D11 context.");
        }

        D3D11_TEXTURE2D_DESC inputDescription{};
        _inputTexture->GetDesc(&inputDescription);
        if (inputDescription.Format != DXGI_FORMAT_NV12
            || inputDescription.Width < _width
            || inputDescription.Height < _height)
        {
            throw std::invalid_argument(
                "Intel Quick Sync requires an NV12 texture at least as large "
                "as the stream dimensions.");
        }
        _inputTextureWidth = inputDescription.Width;
        _inputTextureHeight = inputDescription.Height;
        _frameAllocator.Initialize(_device.Get(), _context.Get());

        CreateLoader();
        InitializeEncoder();
        AllocateBitstream();
    }

    VplH264Encoder(const VplH264Encoder&) = delete;
    VplH264Encoder& operator=(const VplH264Encoder&) = delete;

    ~VplH264Encoder() override
    {
        Shutdown();
    }

    EncodedPacket Encode(
        uint64_t frameIndex,
        bool forceKeyFrame) override
    {
        return EncodeTexture(_inputTexture.Get(), frameIndex, forceKeyFrame);
    }
    EncodedPacket EncodeTexture(
        ID3D11Texture2D* inputTexture,
        uint64_t frameIndex,
        bool forceKeyFrame) override
    {
        ID3D11Texture2D* activeTexture =
            inputTexture != nullptr ? inputTexture : _inputTexture.Get();
        mfxFrameSurface1* surface = nullptr;
        bool externalZeroCopy = false;
        if (_useExternalAllocator)
        {
            mfxFrameSurface1* externalSurface =
                GetOrCreateExternalSurface(activeTexture);
            if (externalSurface != nullptr
                && externalSurface->Data.Locked == 0)
            {
                surface = externalSurface;
                externalZeroCopy = true;
            }
        }
        if (surface == nullptr)
        {
            surface = ImportInputTexture(activeTexture);
            if (surface == nullptr)
            {
                CheckVpl(
                    "MFXMemory_GetSurfaceForEncode",
                    MFXMemory_GetSurfaceForEncode(_session, &surface));
            }
            if (surface == nullptr || surface->FrameInterface == nullptr)
            {
                throw std::runtime_error(
                    "Intel Quick Sync returned an invalid input surface.");
            }
        }
        SurfaceRelease surfaceRelease(
            externalZeroCopy ? nullptr : surface);

        if (!externalZeroCopy && !_usingImportedSurface)
        {
            CopyInputTexture(surface, activeTexture);
        }
        surface->Data.FrameOrder =
            static_cast<mfxU32>(frameIndex);
        surface->Data.TimeStamp =
            frameIndex
                    > std::numeric_limits<mfxU64>::max() / 90'000ULL
                ? MFX_TIMESTAMP_UNKNOWN
                : (frameIndex * 90'000ULL) / _fps;

        const bool needKeyFrame = forceKeyFrame || _forceNextKeyFrame;
        mfxEncodeCtrl control{};
        if (needKeyFrame)
        {
            control.FrameType =
                MFX_FRAMETYPE_I
                | MFX_FRAMETYPE_IDR
                | MFX_FRAMETYPE_REF;
        }

        mfxSyncPoint syncPoint = nullptr;
        mfxStatus encodeStatus = MFX_ERR_NONE;
        for (size_t bufferAttempt = 0;
             bufferAttempt < MaximumBitstreamGrowthAttempts;
             ++bufferAttempt)
        {
            _bitstream.DataOffset = 0;
            _bitstream.DataLength = 0;
            syncPoint = nullptr;

            for (size_t busyAttempt = 0;
                 busyAttempt < MaximumDeviceBusyRetries;
                 ++busyAttempt)
            {
                encodeStatus = MFXVideoENCODE_EncodeFrameAsync(
                    _session,
                    needKeyFrame ? &control : nullptr,
                    surface,
                    &_bitstream,
                    &syncPoint);
                if (encodeStatus != MFX_WRN_DEVICE_BUSY)
                {
                    break;
                }
                if (busyAttempt < 4)
                {
                    SwitchToThread();
                }
                else
                {
                    _busyWaitTimer.WaitMicroseconds(500);
                }
            }

            if (encodeStatus == MFX_WRN_DEVICE_BUSY)
            {
                throw std::runtime_error(
                    "Intel Quick Sync remained busy for two seconds.");
            }
            if (encodeStatus != MFX_ERR_NOT_ENOUGH_BUFFER)
            {
                break;
            }

            GrowBitstream();
        }

        if (encodeStatus == MFX_ERR_MORE_DATA)
        {
            return {};
        }
        if (encodeStatus == MFX_ERR_NOT_ENOUGH_BUFFER)
        {
            throw std::runtime_error(
                "Intel Quick Sync could not allocate a sufficient H.264 "
                "output buffer.");
        }
        CheckVpl(
            "MFXVideoENCODE_EncodeFrameAsync",
            encodeStatus);
        if (syncPoint == nullptr)
        {
            return {};
        }

        WaitForEncoding(syncPoint);
        _forceNextKeyFrame = false;
        if (_bitstream.DataLength == 0)
        {
            return {};
        }
        if (_bitstream.DataOffset > _bitstream.MaxLength
            || _bitstream.DataLength
                > _bitstream.MaxLength - _bitstream.DataOffset)
        {
            throw std::runtime_error(
                "Intel Quick Sync returned an invalid H.264 packet.");
        }

        const uint8_t* begin =
            _bitstream.Data + _bitstream.DataOffset;
        EncodedPacket packet;
        packet.Data.assign(
            begin,
            begin + _bitstream.DataLength);
        const bool flaggedKeyFrame =
            (_bitstream.FrameType & MFX_FRAMETYPE_IDR) != 0;
        const bool inspectHeader =
            flaggedKeyFrame
            || needKeyFrame
            || _sequenceHeader.empty();
        if (!inspectHeader)
        {
            packet.KeyFrame = false;
            return packet;
        }

        LeadingNalSummary nalSummary =
            InspectLeadingNals(packet.Data, _hevc);
        packet.KeyFrame = flaggedKeyFrame || nalSummary.HasIdr;
        if (nalSummary.HasAllParameterSets)
        {
            _sequenceHeader = std::move(nalSummary.ParameterSets);
        }
        else if (packet.KeyFrame && !_sequenceHeader.empty())
        {
            std::vector<uint8_t> withHeader;
            withHeader.reserve(
                _sequenceHeader.size() + packet.Data.size());
            withHeader.insert(
                withHeader.end(),
                _sequenceHeader.begin(),
                _sequenceHeader.end());
            withHeader.insert(
                withHeader.end(),
                packet.Data.begin(),
                packet.Data.end());
            packet.Data = std::move(withHeader);
        }
        return packet;
    }

    void SetBitrateMbps(uint32_t bitrateMbps) override
    {
        if (bitrateMbps == 0 || bitrateMbps == _bitrateMbps)
        {
            return;
        }

        const uint32_t previousBitrate = _bitrateMbps;
        _bitrateMbps = bitrateMbps;

        // First try an in-place reset keeping the session's original
        // BRCParamMultiplier and BufferSizeInKB when possible, which avoids
        // MFX_ERR_INCOMPATIBLE_VIDEO_PARAM on Intel VDEnc.
        mfxStatus status = MFX_ERR_INCOMPATIBLE_VIDEO_PARAM;
        if (_session != nullptr && _sessionBrcMultiplier != 0)
        {
            const uint64_t bitrateKbps =
                static_cast<uint64_t>(_bitrateMbps) * 1'000ULL;
            const uint64_t scaled =
                (bitrateKbps + _sessionBrcMultiplier - 1ULL)
                / _sessionBrcMultiplier;
            if (scaled >= 1ULL
                && scaled <= std::numeric_limits<mfxU16>::max())
            {
                mfxVideoParam resetParams = _parameters;
                resetParams.mfx.BRCParamMultiplier = _sessionBrcMultiplier;
                resetParams.mfx.TargetKbps = static_cast<mfxU16>(scaled);
                resetParams.mfx.MaxKbps = resetParams.mfx.TargetKbps;
                resetParams.mfx.BufferSizeInKB = _sessionBufferSizeInKb;
                resetParams.mfx.InitialDelayInKB = _sessionInitialDelayInKb;
                status = MFXVideoENCODE_Reset(_session, &resetParams);
                if (status >= MFX_ERR_NONE)
                {
                    _parameters = resetParams;
                    ResizeBitstream(QueryRequiredBitstreamSize());
                    std::fprintf(
                        stderr,
                        "vpl: bitrate reset=%uMbps mode=inplace status=%d\n",
                        _bitrateMbps,
                        static_cast<int>(status));
                    std::fflush(stderr);
                    return;
                }
            }
        }

        // Second, try a full-parameter Reset (updating VBV and multiplier).
        PopulateParameters(_lowPower, _rateControlMethod);
        if (_session != nullptr)
        {
            status = MFXVideoENCODE_Reset(_session, &_parameters);
            if (status >= MFX_ERR_NONE)
            {
                mfxVideoParam actual{};
                const bool haveActual =
                    MFXVideoENCODE_GetVideoParam(_session, &actual)
                    >= MFX_ERR_NONE;
                const mfxVideoParam& reported =
                    haveActual ? actual : _parameters;
                _sessionBrcMultiplier = reported.mfx.BRCParamMultiplier != 0
                    ? reported.mfx.BRCParamMultiplier
                    : _parameters.mfx.BRCParamMultiplier;
                _sessionBufferSizeInKb = reported.mfx.BufferSizeInKB != 0
                    ? reported.mfx.BufferSizeInKB
                    : _parameters.mfx.BufferSizeInKB;
                _sessionInitialDelayInKb = reported.mfx.InitialDelayInKB != 0
                    ? reported.mfx.InitialDelayInKB
                    : _parameters.mfx.InitialDelayInKB;
                ResizeBitstream(QueryRequiredBitstreamSize());
                std::fprintf(
                    stderr,
                    "vpl: bitrate reset=%uMbps mode=full status=%d\n",
                    _bitrateMbps,
                    static_cast<int>(status));
                std::fflush(stderr);
                return;
            }
        }

        // Fallback: safely rebuild the VPL encode session instead of crashing
        // the capture process.
        std::fprintf(
            stderr,
            "vpl: bitrate reset=%uMbps failed (status=%d), reinitializing "
            "session\n",
            _bitrateMbps,
            static_cast<int>(status));
        std::fflush(stderr);
        try
        {
            InitializeEncoder();
            AllocateBitstream();
            _forceNextKeyFrame = true;
        }
        catch (const std::exception& error)
        {
            std::fprintf(
                stderr,
                "vpl: bitrate reinit=%uMbps failed (%s), restoring %uMbps\n",
                _bitrateMbps,
                error.what(),
                previousBitrate);
            std::fflush(stderr);
            _bitrateMbps = previousBitrate;
            InitializeEncoder();
            AllocateBitstream();
            _forceNextKeyFrame = true;
        }
    }

private:
    mfxFrameSurface1* ImportInputTexture(ID3D11Texture2D* sourceTexture)
    {
        _usingImportedSurface = false;
        if (_memoryInterface == nullptr || sourceTexture == nullptr)
        {
            if (!_loggedCopyFallback)
            {
                _loggedCopyFallback = true;
                std::fprintf(
                    stderr,
                    "vpl: surface=copy-only reason=no-memory-interface "
                    "tex=%ux%u aligned=%ux%u\n",
                    _width,
                    _height,
                    static_cast<unsigned>(_parameters.mfx.FrameInfo.Width),
                    static_cast<unsigned>(_parameters.mfx.FrameInfo.Height));
                std::fflush(stderr);
            }
            return nullptr;
        }

        mfxSurfaceD3D11Tex2D externalSurface{};
        externalSurface.SurfaceInterface.Version.Version =
            MFX_SURFACEINTERFACE_VERSION;
        externalSurface.SurfaceInterface.Header.SurfaceType =
            MFX_SURFACE_TYPE_D3D11_TEX2D;
        externalSurface.SurfaceInterface.Header.SurfaceFlags =
            MFX_SURFACE_FLAG_IMPORT_SHARED;
        externalSurface.SurfaceInterface.Header.StructSize =
            sizeof(externalSurface);
        externalSurface.texture2D = sourceTexture;

        mfxFrameSurface1* importedSurface = nullptr;
        mfxStatus status =
            _memoryInterface->ImportFrameSurface(
                _memoryInterface,
                MFX_SURFACE_COMPONENT_ENCODE,
                &externalSurface.SurfaceInterface.Header,
                &importedSurface);
        if (status < MFX_ERR_NONE
            || importedSurface == nullptr
            || (externalSurface.SurfaceInterface.Header.SurfaceFlags
                & MFX_SURFACE_FLAG_IMPORT_SHARED) == 0)
        {
            if (!_loggedCopyFallback)
            {
                _loggedCopyFallback = true;
                std::fprintf(
                    stderr,
                    "vpl: surface=copy-fallback importStatus=%d flags=0x%x "
                    "tex=%ux%u aligned=%ux%u\n",
                    static_cast<int>(status),
                    static_cast<unsigned>(
                        externalSurface.SurfaceInterface.Header.SurfaceFlags),
                    _width,
                    _height,
                    static_cast<unsigned>(_parameters.mfx.FrameInfo.Width),
                    static_cast<unsigned>(_parameters.mfx.FrameInfo.Height));
                std::fflush(stderr);
            }
            if (importedSurface != nullptr
                && importedSurface->FrameInterface != nullptr)
            {
                importedSurface->FrameInterface->Release(
                    importedSurface);
            }
            _memoryInterface = nullptr;
            return nullptr;
        }
        _usingImportedSurface = true;
        if (!_loggedZeroCopy)
        {
            _loggedZeroCopy = true;
            std::fprintf(
                stderr,
                "vpl: surface=zero-copy tex=%ux%u aligned=%ux%u\n",
                _width,
                _height,
                static_cast<unsigned>(_parameters.mfx.FrameInfo.Width),
                static_cast<unsigned>(_parameters.mfx.FrameInfo.Height));
            std::fflush(stderr);
        }
        return importedSurface;
    }

    void SetU32Property(
        const char* name,
        mfxU32 value)
    {
        mfxConfig configuration = MFXCreateConfig(_loader);
        if (configuration == nullptr)
        {
            throw std::runtime_error(
                "MFXCreateConfig returned no configuration object.");
        }

        mfxVariant variant{};
        variant.Version.Version = MFX_VARIANT_VERSION;
        variant.Type = MFX_VARIANT_TYPE_U32;
        variant.Data.U32 = value;
        CheckVpl(
            "MFXSetConfigFilterProperty",
            MFXSetConfigFilterProperty(
                configuration,
                reinterpret_cast<const mfxU8*>(name),
                variant));
    }

    void CreateLoader()
    {
        _loader = MFXLoad();
        if (_loader == nullptr)
        {
            throw std::runtime_error(
                "Intel oneVPL dispatcher could not be loaded.");
        }

        try
        {
            SetU32Property(
                "mfxImplDescription.Impl",
                MFX_IMPL_TYPE_HARDWARE);
            SetU32Property(
                "mfxImplDescription.VendorID",
                0x8086);
            SetU32Property(
                "mfxImplDescription.ApiVersion.Version",
                RequiredApiVersion);
            SetU32Property(
                "mfxImplDescription.AccelerationMode",
                MFX_ACCEL_MODE_VIA_D3D11);
            SetU32Property(
                "mfxImplDescription.mfxEncoderDescription.encoder."
                "CodecID",
                _hevc ? MFX_CODEC_HEVC : MFX_CODEC_AVC);
        }
        catch (...)
        {
            MFXUnload(_loader);
            _loader = nullptr;
            throw;
        }
    }

    void PopulateParameters(
        bool lowPower,
        mfxU16 rateControlMethod)
    {
        _parameters = {};
        _codingOption = {};
        _codingOption2 = {};
        _codingOption3 = {};
        _videoSignalInfo = {};
        _hevcParam = {};

        _parameters.IOPattern =
            MFX_IOPATTERN_IN_VIDEO_MEMORY;
        _parameters.AsyncDepth = 1;
        _parameters.mfx.CodecId =
            _hevc ? MFX_CODEC_HEVC : MFX_CODEC_AVC;
        _parameters.mfx.CodecProfile =
            static_cast<mfxU16>(
                _hevc
                    ? MFX_PROFILE_HEVC_MAIN
                    : MFX_PROFILE_AVC_HIGH);
        _parameters.mfx.LowPower =
            static_cast<mfxU16>(
                lowPower
                    ? MFX_CODINGOPTION_ON
                    : MFX_CODINGOPTION_OFF);
        _parameters.mfx.TargetUsage =
            MFX_TARGETUSAGE_BEST_SPEED;
        _parameters.mfx.GopPicSize =
            std::numeric_limits<mfxU16>::max();
        _parameters.mfx.GopRefDist = 1;
        _parameters.mfx.IdrInterval = 0;
        _parameters.mfx.RateControlMethod =
            rateControlMethod;
        _parameters.mfx.NumRefFrame = 1;

        const uint32_t bitrateKbps =
            _bitrateMbps
                    > std::numeric_limits<uint32_t>::max()
                        / 1'000U
                ? std::numeric_limits<uint32_t>::max()
                : _bitrateMbps * 1'000U;
        const uint32_t multiplier =
            std::max<uint32_t>(
                1,
                (bitrateKbps
                    + std::numeric_limits<mfxU16>::max() - 1U)
                    / std::numeric_limits<mfxU16>::max());
        _parameters.mfx.BRCParamMultiplier =
            static_cast<mfxU16>(
                std::min<uint32_t>(
                    multiplier,
                    std::numeric_limits<mfxU16>::max()));
        const uint32_t scaledBitrate =
            std::max<uint32_t>(
                1,
                (bitrateKbps + multiplier - 1U) / multiplier);
        _parameters.mfx.TargetKbps =
            static_cast<mfxU16>(
                std::min<uint32_t>(
                    scaledBitrate,
                    std::numeric_limits<mfxU16>::max()));
        _parameters.mfx.MaxKbps =
            _parameters.mfx.TargetKbps;

        const uint64_t twoFrameBufferKb =
            (static_cast<uint64_t>(bitrateKbps) * 2ULL)
            / (8ULL * static_cast<uint64_t>(_fps));
        const uint32_t bufferKb = static_cast<uint32_t>(
            std::clamp<uint64_t>(
                twoFrameBufferKb,
                128ULL,
                static_cast<uint64_t>(
                    std::numeric_limits<uint32_t>::max())));
        const uint32_t scaledBufferKb =
            std::max<uint32_t>(
                1,
                (bufferKb + multiplier - 1U) / multiplier);
        _parameters.mfx.BufferSizeInKB =
            static_cast<mfxU16>(
                std::min<uint32_t>(
                    scaledBufferKb,
                    std::numeric_limits<mfxU16>::max()));
        _parameters.mfx.InitialDelayInKB =
            _parameters.mfx.BufferSizeInKB;

        mfxFrameInfo& frame = _parameters.mfx.FrameInfo;
        frame.FourCC = MFX_FOURCC_NV12;
        frame.ChromaFormat = MFX_CHROMAFORMAT_YUV420;
        frame.PicStruct = MFX_PICSTRUCT_PROGRESSIVE;
        frame.FrameRateExtN = _fps;
        frame.FrameRateExtD = 1;
        frame.Width = Align16(_width);
        frame.Height = Align16(_height);
        frame.CropW = static_cast<mfxU16>(_width);
        frame.CropH = static_cast<mfxU16>(_height);

        _codingOption.Header.BufferId =
            MFX_EXTBUFF_CODING_OPTION;
        _codingOption.Header.BufferSz =
            sizeof(_codingOption);
        _codingOption.RecoveryPointSEI =
            MFX_CODINGOPTION_OFF;
        _codingOption.NalHrdConformance =
            MFX_CODINGOPTION_OFF;
        _codingOption.AUDelimiter =
            MFX_CODINGOPTION_OFF;
        _codingOption.PicTimingSEI =
            MFX_CODINGOPTION_OFF;
        _codingOption.VuiNalHrdParameters =
            MFX_CODINGOPTION_OFF;
        _codingOption.MaxDecFrameBuffering = 1;

        _codingOption2.Header.BufferId =
            MFX_EXTBUFF_CODING_OPTION2;
        _codingOption2.Header.BufferSz =
            sizeof(_codingOption2);
        _codingOption2.LookAheadDepth = 0;
        _codingOption2.MBBRC = MFX_CODINGOPTION_OFF;
        _codingOption2.BRefType = MFX_B_REF_OFF;
        _codingOption2.AdaptiveI = MFX_CODINGOPTION_OFF;
        _codingOption2.AdaptiveB = MFX_CODINGOPTION_OFF;
        if (!_hevc)
        {
            _codingOption2.RepeatPPS = MFX_CODINGOPTION_ON;
        }

        _codingOption3.Header.BufferId =
            MFX_EXTBUFF_CODING_OPTION3;
        _codingOption3.Header.BufferSz =
            sizeof(_codingOption3);
        _codingOption3.ScenarioInfo =
            MFX_SCENARIO_REMOTE_GAMING;
        _codingOption3.ContentInfo =
            MFX_CONTENT_NON_VIDEO_SCREEN;
        _codingOption3.PRefType = MFX_P_REF_SIMPLE;
        _codingOption3.LowDelayBRC =
            MFX_CODINGOPTION_ON;
        _codingOption3.NumRefActiveP[0] = 1;

        _videoSignalInfo.Header.BufferId =
            MFX_EXTBUFF_VIDEO_SIGNAL_INFO;
        _videoSignalInfo.Header.BufferSz =
            sizeof(_videoSignalInfo);
        _videoSignalInfo.VideoFormat = 5;
        _videoSignalInfo.VideoFullRange = _fullRange ? 1 : 0;
        _videoSignalInfo.ColourDescriptionPresent = 1;
        _videoSignalInfo.ColourPrimaries = 1;
        _videoSignalInfo.TransferCharacteristics = 1;
        _videoSignalInfo.MatrixCoefficients = 1;

        _parameterBuffers.clear();
        _parameterBuffers.push_back(&_codingOption.Header);
        _parameterBuffers.push_back(&_codingOption2.Header);
        _parameterBuffers.push_back(&_codingOption3.Header);
        _parameterBuffers.push_back(&_videoSignalInfo.Header);
        if (_hevc)
        {
            _hevcParam.Header.BufferId = MFX_EXTBUFF_HEVC_PARAM;
            _hevcParam.Header.BufferSz = sizeof(_hevcParam);
            _hevcParam.SampleAdaptiveOffset = MFX_SAO_DISABLE;
            _parameterBuffers.push_back(&_hevcParam.Header);
        }
        _parameters.NumExtParam =
            static_cast<mfxU16>(_parameterBuffers.size());
        _parameters.ExtParam = _parameterBuffers.data();
    }

    mfxStatus TryInitialize(
        bool lowPower,
        mfxU16 rateControlMethod,
        bool useExternalAllocator,
        const char*& failedStage)
    {
        failedStage = "none";
        if (_session != nullptr)
        {
            MFXVideoENCODE_Close(_session);
            MFXClose(_session);
            _session = nullptr;
            _memoryInterface = nullptr;
        }
        _frameAllocator.Clear();
        _useExternalAllocator = false;
        _externalFrameInfo = {};
        _externalInputSlots.clear();
        _loggedZeroCopy = false;
        _loggedCopyFallback = false;

        mfxStatus status =
            MFXCreateSession(_loader, 0, &_session);
        if (status < MFX_ERR_NONE)
        {
            failedStage = "CreateSession";
            _session = nullptr;
            return status;
        }

        status = MFXVideoCORE_SetHandle(
            _session,
            MFX_HANDLE_D3D11_DEVICE,
            _device.Get());
        if (status < MFX_ERR_NONE)
        {
            failedStage = "SetHandle";
            MFXClose(_session);
            _session = nullptr;
            return status;
        }

        if (useExternalAllocator)
        {
            status = MFXVideoCORE_SetFrameAllocator(
                _session,
                _frameAllocator.Interface());
            if (status < MFX_ERR_NONE)
            {
                failedStage = "SetFrameAllocator";
                MFXClose(_session);
                _session = nullptr;
                return status;
            }
        }

        PopulateParameters(lowPower, rateControlMethod);
        status = MFXVideoENCODE_Query(
            _session,
            &_parameters,
            &_parameters);
        if (status < MFX_ERR_NONE)
        {
            failedStage = "Query";
            MFXClose(_session);
            _session = nullptr;
            return status;
        }

        status = MFXVideoENCODE_Init(
            _session,
            &_parameters);
        if (status < MFX_ERR_NONE)
        {
            failedStage = "Init";
            MFXClose(_session);
            _session = nullptr;
            _memoryInterface = nullptr;
            _frameAllocator.Clear();
            return status;
        }

        if (useExternalAllocator)
        {
            mfxVideoParam actual{};
            const bool haveActual =
                MFXVideoENCODE_GetVideoParam(_session, &actual)
                >= MFX_ERR_NONE;
            _externalFrameInfo = haveActual
                ? actual.mfx.FrameInfo
                : _parameters.mfx.FrameInfo;
            _useExternalAllocator = true;
            (void) GetOrCreateExternalSurface(_inputTexture.Get());
        }
        else
        {
            mfxMemoryInterface* memoryInterface = nullptr;
            if (MFXGetMemoryInterface(
                    _session,
                    &memoryInterface) >= MFX_ERR_NONE)
            {
                _memoryInterface = memoryInterface;
            }
        }
        _lowPower = lowPower;
        _rateControlMethod = rateControlMethod;
        return status;
    }

    void InitializeEncoder()
    {
        struct Attempt
        {
            bool LowPower;
            mfxU16 RateControl;
        };
        constexpr std::array<Attempt, 6> attempts{{
            {true, MFX_RATECONTROL_CBR},
            {true, MFX_RATECONTROL_VBR},
            {true, MFX_RATECONTROL_VCM},
            {false, MFX_RATECONTROL_CBR},
            {false, MFX_RATECONTROL_VBR},
            {false, MFX_RATECONTROL_VCM}}};

        const bool canUseExternalAllocator =
            _inputTextureWidth >= Align16(_width)
            && _inputTextureHeight >= Align16(_height);

        mfxStatus lastStatus = MFX_ERR_UNSUPPORTED;
        for (const Attempt& attempt : attempts)
        {
            const char* failedStage = "none";
            if (canUseExternalAllocator)
            {
                lastStatus = TryInitialize(
                    attempt.LowPower,
                    attempt.RateControl,
                    true,
                    failedStage);
                if (lastStatus < MFX_ERR_NONE)
                {
                    std::fprintf(
                        stderr,
                        "vpl: ext-alloc attempt codec=%s lowPower=%d rc=%s "
                        "rejected stage=%s status=%d\n",
                        _hevc ? "HEVC" : "AVC",
                        attempt.LowPower ? 1 : 0,
                        RateControlName(attempt.RateControl),
                        failedStage,
                        static_cast<int>(lastStatus));
                    std::fflush(stderr);
                }
            }
            if (!canUseExternalAllocator || lastStatus < MFX_ERR_NONE)
            {
                lastStatus = TryInitialize(
                    attempt.LowPower,
                    attempt.RateControl,
                    false,
                    failedStage);
            }
            if (lastStatus >= MFX_ERR_NONE)
            {
                mfxVideoParam actualParameters{};
                const bool haveActual =
                    MFXVideoENCODE_GetVideoParam(
                        _session,
                        &actualParameters) >= MFX_ERR_NONE;
                const mfxVideoParam& reported =
                    haveActual ? actualParameters : _parameters;
                _sessionBrcMultiplier = reported.mfx.BRCParamMultiplier != 0
                    ? reported.mfx.BRCParamMultiplier
                    : _parameters.mfx.BRCParamMultiplier;
                _sessionBufferSizeInKb = reported.mfx.BufferSizeInKB != 0
                    ? reported.mfx.BufferSizeInKB
                    : _parameters.mfx.BufferSizeInKB;
                _sessionInitialDelayInKb = reported.mfx.InitialDelayInKB != 0
                    ? reported.mfx.InitialDelayInKB
                    : _parameters.mfx.InitialDelayInKB;
                const int actualLowPower =
                    reported.mfx.LowPower == MFX_CODINGOPTION_ON
                        ? 1
                        : (reported.mfx.LowPower == MFX_CODINGOPTION_OFF
                            ? 0
                            : (_lowPower ? 1 : 0));
                const mfxU16 actualRateControl =
                    reported.mfx.RateControlMethod != 0
                        ? reported.mfx.RateControlMethod
                        : _rateControlMethod;
                const char* surfaceMode = _useExternalAllocator
                    ? "ext-zero-copy"
                    : (_memoryInterface != nullptr
                        ? "import-ready"
                        : "copy-only");
                std::fprintf(
                    stderr,
                    "vpl: codec=%s lowPower=%d rc=%s surface=%s aligned=%ux%u "
                    "tex=%ux%u vui=BT709-%s sao=%u "
                    "initStatus=%d gop=%u tu=%u\n",
                    _hevc ? "HEVC" : "AVC",
                    actualLowPower,
                    RateControlName(actualRateControl),
                    surfaceMode,
                    static_cast<unsigned>(reported.mfx.FrameInfo.Width),
                    static_cast<unsigned>(reported.mfx.FrameInfo.Height),
                    _inputTextureWidth,
                    _inputTextureHeight,
                    _fullRange ? "full" : "limited",
                    static_cast<unsigned>(_hevcParam.SampleAdaptiveOffset),
                    static_cast<int>(lastStatus),
                    static_cast<unsigned>(reported.mfx.GopPicSize),
                    static_cast<unsigned>(reported.mfx.TargetUsage));
                std::fflush(stderr);
                return;
            }
            std::fprintf(
                stderr,
                "vpl: attempt codec=%s lowPower=%d rc=%s rejected "
                "stage=%s status=%d\n",
                _hevc ? "HEVC" : "AVC",
                attempt.LowPower ? 1 : 0,
                RateControlName(attempt.RateControl),
                failedStage,
                static_cast<int>(lastStatus));
            std::fflush(stderr);
        }
        ThrowVpl(
            "MFXVideoENCODE_Init(Intel Quick Sync)",
            lastStatus);
    }

    void AllocateBitstream()
    {
        _bitstream = {};
        ResizeBitstream(QueryRequiredBitstreamSize());
    }

    uint64_t QueryRequiredBitstreamSize()
    {
        mfxVideoParam actualParameters{};
        CheckVpl(
            "MFXVideoENCODE_GetVideoParam",
            MFXVideoENCODE_GetVideoParam(
                _session,
                &actualParameters));

        const uint64_t multiplier =
            actualParameters.mfx.BRCParamMultiplier == 0
                ? 1ULL
                : actualParameters.mfx.BRCParamMultiplier;
        const uint64_t reportedSize =
            static_cast<uint64_t>(
                actualParameters.mfx.BufferSizeInKB)
            * multiplier
            * 1'000ULL;
        const uint64_t oneSecondBytes =
            static_cast<uint64_t>(_bitrateMbps)
            * 1'000'000ULL / 8ULL;
        return std::max(
            {reportedSize,
             oneSecondBytes,
             MinimumBitstreamBytes});
    }

    void ResizeBitstream(uint64_t requestedSize)
    {
        if (requestedSize <= _bitstreamStorage.size())
        {
            return;
        }
        if (requestedSize
            > std::numeric_limits<mfxU32>::max())
        {
            throw std::runtime_error(
                "Intel Quick Sync requested an unsupported H.264 "
                "output buffer size.");
        }

        _bitstreamStorage.resize(
            static_cast<size_t>(requestedSize));
        _bitstream.Data = _bitstreamStorage.data();
        _bitstream.MaxLength =
            static_cast<mfxU32>(_bitstreamStorage.size());
        _bitstream.DataOffset = 0;
        _bitstream.DataLength = 0;
    }

    void GrowBitstream()
    {
        const uint64_t currentSize =
            static_cast<uint64_t>(_bitstreamStorage.size());
        const uint64_t doubledSize =
            currentSize
                    > std::numeric_limits<mfxU32>::max() / 2ULL
                ? std::numeric_limits<mfxU32>::max()
                : currentSize * 2ULL;
        const uint64_t requestedSize =
            std::max(
                QueryRequiredBitstreamSize(),
                doubledSize);
        if (requestedSize <= currentSize)
        {
            throw std::runtime_error(
                "Intel Quick Sync cannot grow the H.264 output "
                "buffer any further.");
        }
        ResizeBitstream(requestedSize);
    }

    mfxFrameSurface1* GetOrCreateExternalSurface(ID3D11Texture2D* texture)
    {
        if (texture == nullptr)
        {
            return nullptr;
        }
        for (const auto& slot : _externalInputSlots)
        {
            if (slot->Texture == texture)
            {
                return &slot->Surface;
            }
        }
        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        if (desc.Format != DXGI_FORMAT_NV12
            || desc.Width < _externalFrameInfo.Width
            || desc.Height < _externalFrameInfo.Height)
        {
            return nullptr;
        }
        if (_externalInputSlots.size() >= 16)
        {
            _externalInputSlots.clear();
        }
        auto slot = std::make_unique<ExternalInputSlot>();
        slot->Texture = texture;
        slot->MemId.Resource = texture;
        slot->MemId.Subresource = 0;
        slot->MemId.IsStagingBuffer = false;
        slot->Surface = {};
        slot->Surface.Info = _externalFrameInfo;
        slot->Surface.Data.MemId = &slot->MemId;
        mfxFrameSurface1* raw = &slot->Surface;
        _externalInputSlots.push_back(std::move(slot));
        return raw;
    }

    void CopyInputTexture(
        mfxFrameSurface1* surface,
        ID3D11Texture2D* sourceTexture)
    {
        mfxHDL resource = nullptr;
        mfxResourceType resourceType =
            static_cast<mfxResourceType>(0);
        CheckVpl(
            "mfxFrameSurfaceInterface::GetNativeHandle",
            surface->FrameInterface->GetNativeHandle(
                surface,
                &resource,
                &resourceType));
        if (resource == nullptr
            || resourceType != MFX_RESOURCE_DX11_TEXTURE)
        {
            throw std::runtime_error(
                "Intel Quick Sync did not expose a D3D11 encode "
                "surface.");
        }

        auto* destination =
            static_cast<ID3D11Texture2D*>(resource);
        D3D11_TEXTURE2D_DESC destinationDescription{};
        destination->GetDesc(&destinationDescription);
        if (destinationDescription.Format != DXGI_FORMAT_NV12
            || destinationDescription.Width < _width
            || destinationDescription.Height < _height)
        {
            throw std::runtime_error(
                "Intel Quick Sync returned an incompatible D3D11 "
                "surface.");
        }

        D3D11_BOX sourceBox{
            0,
            0,
            0,
            _width,
            _height,
            1};
        _context->CopySubresourceRegion(
            destination,
            0,
            0,
            0,
            0,
            sourceTexture,
            0,
            &sourceBox);
    }

    void WaitForEncoding(mfxSyncPoint syncPoint)
    {
        for (size_t attempt = 0;
             attempt < MaximumSyncWaitCount;
             ++attempt)
        {
            mfxStatus status = MFXVideoCORE_SyncOperation(
                _session,
                syncPoint,
                SyncWaitMilliseconds);
            if (status == MFX_ERR_NONE)
            {
                return;
            }
            if (status != MFX_WRN_IN_EXECUTION)
            {
                ThrowVpl(
                    "MFXVideoCORE_SyncOperation",
                    status);
            }
        }
        throw std::runtime_error(
            "Intel Quick Sync encoding timed out.");
    }

    void Shutdown() noexcept
    {
        if (_session != nullptr)
        {
            MFXVideoENCODE_Close(_session);
            MFXClose(_session);
            _session = nullptr;
            _memoryInterface = nullptr;
        }
        _useExternalAllocator = false;
        _externalFrameInfo = {};
        _externalInputSlots.clear();
        _frameAllocator.Clear();
        if (_loader != nullptr)
        {
            MFXUnload(_loader);
            _loader = nullptr;
        }
    }

    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11DeviceContext> _context;
    ComPtr<ID3D11Texture2D> _inputTexture;
    uint32_t _inputTextureWidth = 0;
    uint32_t _inputTextureHeight = 0;
    uint32_t _width;
    uint32_t _height;
    uint32_t _fps;
    uint32_t _bitrateMbps;
    bool _hevc;
    bool _fullRange = true;
    bool _lowPower = false;
    mfxU16 _rateControlMethod = MFX_RATECONTROL_CBR;
    mfxU16 _sessionBrcMultiplier = 1;
    mfxU16 _sessionBufferSizeInKb = 0;
    mfxU16 _sessionInitialDelayInKb = 0;
    bool _forceNextKeyFrame = false;

    struct ExternalInputSlot
    {
        ID3D11Texture2D* Texture = nullptr;
        D3D11MemId MemId{};
        mfxFrameSurface1 Surface{};
    };

    D3D11VplFrameAllocator _frameAllocator;
    HighResBusyWaitTimer _busyWaitTimer;    mfxFrameInfo _externalFrameInfo{};
    std::vector<std::unique_ptr<ExternalInputSlot>> _externalInputSlots;
    bool _useExternalAllocator = false;
    mfxLoader _loader = nullptr;
    mfxSession _session = nullptr;
    mfxMemoryInterface* _memoryInterface = nullptr;
    bool _usingImportedSurface = false;
    bool _loggedZeroCopy = false;
    bool _loggedCopyFallback = false;
    mfxVideoParam _parameters{};
    mfxExtCodingOption _codingOption{};
    mfxExtCodingOption2 _codingOption2{};
    mfxExtCodingOption3 _codingOption3{};
    mfxExtVideoSignalInfo _videoSignalInfo{};
    mfxExtHEVCParam _hevcParam{};
    std::vector<mfxExtBuffer*> _parameterBuffers;
    std::vector<uint8_t> _bitstreamStorage;
    mfxBitstream _bitstream{};
    std::vector<uint8_t> _sequenceHeader;
};
}

std::unique_ptr<IVideoEncoder> CreateVplVideoEncoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps,
    bool hevc,
    bool fullRange)
{
    return std::make_unique<VplH264Encoder>(
        device,
        inputTexture,
        width,
        height,
        fps,
        bitrateMbps,
        hevc,
        fullRange);
}
