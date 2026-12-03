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
constexpr size_t MaximumDeviceBusyRetries = 2'000;
constexpr size_t MaximumBitstreamGrowthAttempts = 8;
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

bool ContainsNalType(
    const std::vector<uint8_t>& data,
    uint8_t expectedType,
    bool hevc)
{
    for (size_t position = 0; position < data.size(); ++position)
    {
        size_t startCodeLength = 0;
        if (!HasStartCodeAt(data, position, startCodeLength))
        {
            continue;
        }

        const size_t nalPosition = position + startCodeLength;
        if (nalPosition >= data.size())
        {
            continue;
        }
        const uint8_t nalType = hevc
            ? static_cast<uint8_t>(
                (data[nalPosition] >> 1) & 0x3fU)
            : static_cast<uint8_t>(
                data[nalPosition] & 0x1fU);
        if (nalType == expectedType)
        {
            return true;
        }
        position = nalPosition;
    }
    return false;
}

std::vector<uint8_t> ExtractParameterSets(
    const std::vector<uint8_t>& data,
    bool hevc)
{
    std::vector<uint8_t> parameterSets;
    bool foundVps = !hevc;
    bool foundSps = false;
    bool foundPps = false;
    for (size_t position = 0; position < data.size();)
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

        const uint8_t nalType = hevc
            ? static_cast<uint8_t>(
                (data[nalPosition] >> 1) & 0x3fU)
            : static_cast<uint8_t>(
                data[nalPosition] & 0x1fU);
        const bool parameterSet = hevc
            ? nalType == 32 || nalType == 33 || nalType == 34
            : nalType == 7 || nalType == 8;
        if (parameterSet)
        {
            parameterSets.insert(
                parameterSets.end(),
                data.begin()
                    + static_cast<std::ptrdiff_t>(position),
                data.begin()
                    + static_cast<std::ptrdiff_t>(next));
            foundVps = foundVps || nalType == 32;
            foundSps = foundSps
                || nalType == (hevc ? 33 : 7);
            foundPps = foundPps
                || nalType == (hevc ? 34 : 8);
        }
        position = next;
    }

    if (!foundVps || !foundSps || !foundPps)
    {
        parameterSets.clear();
    }
    return parameterSets;
}

mfxU16 Align16(uint32_t value)
{
    if (value > std::numeric_limits<mfxU16>::max() - 15U)
    {
        throw std::invalid_argument(
            "The requested resolution exceeds the Intel encoder limit.");
    }
    return static_cast<mfxU16>((value + 15U) & ~15U);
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
        bool hevc)
        : _device(device),
          _inputTexture(inputTexture),
          _width(width),
          _height(height),
          _fps(fps),
          _bitrateMbps(bitrateMbps),
          _hevc(hevc)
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
            || inputDescription.Width != _width
            || inputDescription.Height != _height)
        {
            throw std::invalid_argument(
                "Intel Quick Sync requires an NV12 texture matching the "
                "stream dimensions.");
        }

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
        mfxFrameSurface1* surface = ImportInputTexture();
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
        SurfaceRelease surfaceRelease(surface);

        if (!_usingImportedSurface)
        {
            CopyInputTexture(surface);
        }
        surface->Data.FrameOrder =
            static_cast<mfxU32>(frameIndex);
        surface->Data.TimeStamp =
            frameIndex
                    > std::numeric_limits<mfxU64>::max() / 90'000ULL
                ? MFX_TIMESTAMP_UNKNOWN
                : (frameIndex * 90'000ULL) / _fps;

        mfxEncodeCtrl control{};
        if (forceKeyFrame)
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
                    forceKeyFrame ? &control : nullptr,
                    surface,
                    &_bitstream,
                    &syncPoint);
                if (encodeStatus != MFX_WRN_DEVICE_BUSY)
                {
                    break;
                }
                std::this_thread::sleep_for(
                    std::chrono::milliseconds(1));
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
        packet.KeyFrame = _hevc
            ? ContainsNalType(packet.Data, 19, true)
                || ContainsNalType(packet.Data, 20, true)
                || ContainsNalType(packet.Data, 21, true)
            : ContainsNalType(packet.Data, 5, false);
        const bool hasVps = !_hevc
            || ContainsNalType(packet.Data, 32, true);
        const bool hasSps = ContainsNalType(
            packet.Data,
            _hevc ? 33 : 7,
            _hevc);
        const bool hasPps = ContainsNalType(
            packet.Data,
            _hevc ? 34 : 8,
            _hevc);
        if (hasVps && hasSps && hasPps)
        {
            _sequenceHeader =
                ExtractParameterSets(packet.Data, _hevc);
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
        PopulateParameters(_lowPower, _rateControlMethod);
        mfxStatus status = MFXVideoENCODE_Reset(
            _session,
            &_parameters);
        if (status < MFX_ERR_NONE)
        {
            _bitrateMbps = previousBitrate;
            PopulateParameters(_lowPower, _rateControlMethod);
            ThrowVpl("MFXVideoENCODE_Reset", status);
        }
        ResizeBitstream(QueryRequiredBitstreamSize());
    }

private:
    mfxFrameSurface1* ImportInputTexture()
    {
        _usingImportedSurface = false;
        if (_memoryInterface == nullptr)
        {
            return nullptr;
        }

        mfxSurfaceD3D11Tex2D externalSurface{};
        externalSurface.SurfaceInterface.Header.SurfaceType =
            MFX_SURFACE_TYPE_D3D11_TEX2D;
        externalSurface.SurfaceInterface.Header.SurfaceFlags =
            MFX_SURFACE_FLAG_IMPORT_SHARED;
        externalSurface.SurfaceInterface.Header.StructSize =
            sizeof(externalSurface);
        externalSurface.texture2D = _inputTexture.Get();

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
        _parameters.mfx.GopPicSize = static_cast<mfxU16>(
            std::min<uint32_t>(
                _fps * 2U,
                std::numeric_limits<mfxU16>::max()));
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
        _codingOption2.MBBRC = MFX_CODINGOPTION_OFF;
        _codingOption2.BRefType = MFX_B_REF_OFF;
        _codingOption2.AdaptiveI = MFX_CODINGOPTION_OFF;
        _codingOption2.AdaptiveB = MFX_CODINGOPTION_OFF;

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

        _parameterBuffers = {
            &_codingOption.Header,
            &_codingOption2.Header,
            &_codingOption3.Header};
        _parameters.NumExtParam =
            static_cast<mfxU16>(_parameterBuffers.size());
        _parameters.ExtParam = _parameterBuffers.data();
    }

    mfxStatus TryInitialize(
        bool lowPower,
        mfxU16 rateControlMethod)
    {
        if (_session != nullptr)
        {
            MFXClose(_session);
            _session = nullptr;
            _memoryInterface = nullptr;
        }

        mfxStatus status =
            MFXCreateSession(_loader, 0, &_session);
        if (status < MFX_ERR_NONE)
        {
            _session = nullptr;
            return status;
        }

        status = MFXVideoCORE_SetHandle(
            _session,
            MFX_HANDLE_D3D11_DEVICE,
            _device.Get());
        if (status < MFX_ERR_NONE)
        {
            MFXClose(_session);
            _session = nullptr;
            return status;
        }

        PopulateParameters(lowPower, rateControlMethod);
        status = MFXVideoENCODE_Query(
            _session,
            &_parameters,
            &_parameters);
        if (status < MFX_ERR_NONE)
        {
            MFXClose(_session);
            _session = nullptr;
            return status;
        }

        status = MFXVideoENCODE_Init(
            _session,
            &_parameters);
        if (status < MFX_ERR_NONE)
        {
            MFXClose(_session);
            _session = nullptr;
            _memoryInterface = nullptr;
            return status;
        }
        mfxMemoryInterface* memoryInterface = nullptr;
        if (MFXGetMemoryInterface(
                _session,
                &memoryInterface) >= MFX_ERR_NONE)
        {
            _memoryInterface = memoryInterface;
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
        constexpr std::array<Attempt, 4> attempts{{
            {true, MFX_RATECONTROL_VCM},
            {false, MFX_RATECONTROL_VCM},
            {true, MFX_RATECONTROL_VBR},
            {false, MFX_RATECONTROL_VBR}}};

        mfxStatus lastStatus = MFX_ERR_UNSUPPORTED;
        for (const Attempt& attempt : attempts)
        {
            lastStatus = TryInitialize(
                attempt.LowPower,
                attempt.RateControl);
            if (lastStatus >= MFX_ERR_NONE)
            {
                return;
            }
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

    void CopyInputTexture(mfxFrameSurface1* surface)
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
            _inputTexture.Get(),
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
        if (_loader != nullptr)
        {
            MFXUnload(_loader);
            _loader = nullptr;
        }
    }

    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11DeviceContext> _context;
    ComPtr<ID3D11Texture2D> _inputTexture;
    uint32_t _width;
    uint32_t _height;
    uint32_t _fps;
    uint32_t _bitrateMbps;
    bool _hevc;
    bool _lowPower = false;
    mfxU16 _rateControlMethod = MFX_RATECONTROL_VBR;

    mfxLoader _loader = nullptr;
    mfxSession _session = nullptr;
    mfxMemoryInterface* _memoryInterface = nullptr;
    bool _usingImportedSurface = false;
    mfxVideoParam _parameters{};
    mfxExtCodingOption _codingOption{};
    mfxExtCodingOption2 _codingOption2{};
    mfxExtCodingOption3 _codingOption3{};
    std::array<mfxExtBuffer*, 3> _parameterBuffers{};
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
    bool hevc)
{
    return std::make_unique<VplH264Encoder>(
        device,
        inputTexture,
        width,
        height,
        fps,
        bitrateMbps,
        hevc);
}
