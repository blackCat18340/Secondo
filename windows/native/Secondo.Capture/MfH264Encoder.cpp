#include "MfH264Encoder.h"

#include <codecapi.h>
#include <icodecapi.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mftransform.h>
#include <wrl/client.h>

#include <algorithm>
#include <cstdio>
#include <deque>
#include <exception>
#include <limits>
#include <optional>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
[[noreturn]] void ThrowMf(const char* operation, HRESULT result)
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

void CheckMf(const char* operation, HRESULT result)
{
    if (FAILED(result))
    {
        ThrowMf(operation, result);
    }
}

class MfRuntime
{
public:
    MfRuntime()
    {
        HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        if (SUCCEEDED(result))
        {
            _comInitialized = true;
        }
        else if (result != RPC_E_CHANGED_MODE)
        {
            ThrowMf("CoInitializeEx", result);
        }

        result = MFStartup(MF_VERSION, MFSTARTUP_FULL);
        if (FAILED(result))
        {
            if (_comInitialized)
            {
                CoUninitialize();
                _comInitialized = false;
            }
            ThrowMf("MFStartup", result);
        }
        _mediaFoundationStarted = true;
    }

    MfRuntime(const MfRuntime&) = delete;
    MfRuntime& operator=(const MfRuntime&) = delete;

    ~MfRuntime()
    {
        if (_mediaFoundationStarted)
        {
            MFShutdown();
        }
        if (_comInitialized)
        {
            CoUninitialize();
        }
    }

private:
    bool _comInitialized = false;
    bool _mediaFoundationStarted = false;
};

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

bool StartsWithAnnexB(const std::vector<uint8_t>& data)
{
    size_t startCodeLength = 0;
    return HasStartCodeAt(data, 0, startCodeLength);
}

std::vector<uint8_t> NormalizeAnnexB(std::vector<uint8_t> data)
{
    if (data.empty() || StartsWithAnnexB(data))
    {
        return data;
    }

    std::vector<uint8_t> annexB;
    annexB.reserve(data.size() + 16);
    size_t position = 0;
    bool convertedAny = false;
    while (position + 4 <= data.size())
    {
        uint32_t length =
            (static_cast<uint32_t>(data[position]) << 24)
            | (static_cast<uint32_t>(data[position + 1]) << 16)
            | (static_cast<uint32_t>(data[position + 2]) << 8)
            | static_cast<uint32_t>(data[position + 3]);
        position += 4;
        if (length == 0
            || static_cast<size_t>(length) > data.size() - position)
        {
            break;
        }

        annexB.insert(annexB.end(), {0, 0, 0, 1});
        annexB.insert(
            annexB.end(),
            data.begin() + static_cast<std::ptrdiff_t>(position),
            data.begin()
                + static_cast<std::ptrdiff_t>(position + length));
        position += length;
        convertedAny = true;
    }

    if (!convertedAny || position != data.size())
    {
        throw std::runtime_error(
            "The display GPU hardware encoder returned an unsupported "
            "video byte-stream format.");
    }
    return annexB;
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

void SetCodecUInt32(
    ICodecAPI* codec,
    const GUID& property,
    uint32_t value) noexcept
{
    if (codec == nullptr)
    {
        return;
    }
    VARIANT variant{};
    VariantInit(&variant);
    variant.vt = VT_UI4;
    variant.ulVal = value;
    codec->SetValue(&property, &variant);
}

void SetCodecBoolean(
    ICodecAPI* codec,
    const GUID& property,
    bool value) noexcept
{
    if (codec == nullptr)
    {
        return;
    }
    VARIANT variant{};
    VariantInit(&variant);
    variant.vt = VT_BOOL;
    variant.boolVal = value ? VARIANT_TRUE : VARIANT_FALSE;
    codec->SetValue(&property, &variant);
}

class MfH264Encoder final : public IVideoEncoder
{
public:
    MfH264Encoder(
        ID3D11Device* device,
        ID3D11Texture2D* inputTexture,
        const LUID& adapterLuid,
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
          _hevc(hevc),
          _bitrate(
              bitrateMbps > std::numeric_limits<uint32_t>::max()
                      / 1'000'000U
                  ? std::numeric_limits<uint32_t>::max()
                  : bitrateMbps * 1'000'000U)
    {
        if (_device == nullptr || _inputTexture == nullptr)
        {
            throw std::invalid_argument(
                "Media Foundation encoder requires a D3D11 device and "
                "NV12 input texture.");
        }

        InitializeForAdapter(adapterLuid);
    }

    MfH264Encoder(const MfH264Encoder&) = delete;
    MfH264Encoder& operator=(const MfH264Encoder&) = delete;

    ~MfH264Encoder() override
    {
        ShutdownTransform();
    }

    EncodedPacket Encode(
        uint64_t frameIndex,
        bool forceKeyFrame) override
    {
        while (!_needInput)
        {
            PumpEvent();
        }

        if (forceKeyFrame)
        {
            SetCodecBoolean(
                _codecApi.Get(),
                CODECAPI_AVEncVideoForceKeyFrame,
                true);
        }

        ComPtr<IMFMediaBuffer> buffer;
        CheckMf(
            "MFCreateDXGISurfaceBuffer",
            MFCreateDXGISurfaceBuffer(
                __uuidof(ID3D11Texture2D),
                _inputTexture.Get(),
                0,
                FALSE,
                &buffer));

        ComPtr<IMFSample> sample;
        CheckMf("MFCreateSample", MFCreateSample(&sample));
        CheckMf(
            "IMFSample::AddBuffer",
            sample->AddBuffer(buffer.Get()));

        const uint64_t timeBase = 10'000'000ULL;
        const uint64_t sampleTime =
            frameIndex > std::numeric_limits<uint64_t>::max() / timeBase
                ? std::numeric_limits<uint64_t>::max()
                : (frameIndex * timeBase) / _fps;
        const uint64_t nextSampleTime =
            frameIndex == std::numeric_limits<uint64_t>::max()
                ? sampleTime
                : ((frameIndex + 1) * timeBase) / _fps;
        CheckMf(
            "IMFSample::SetSampleTime",
            sample->SetSampleTime(
                static_cast<LONGLONG>(sampleTime)));
        CheckMf(
            "IMFSample::SetSampleDuration",
            sample->SetSampleDuration(
                static_cast<LONGLONG>(
                    std::max<uint64_t>(
                        1,
                        nextSampleTime - sampleTime))));

        _needInput = false;
        CheckMf(
            "IMFTransform::ProcessInput",
            _transform->ProcessInput(
                _inputStreamId,
                sample.Get(),
                0));

        while (_packets.empty())
        {
            PumpEvent();
        }

        EncodedPacket packet = std::move(_packets.front());
        _packets.pop_front();
        return packet;
    }

    void SetBitrateMbps(uint32_t bitrateMbps) override
    {
        const uint32_t bitrate =
            bitrateMbps > std::numeric_limits<uint32_t>::max()
                    / 1'000'000U
                ? std::numeric_limits<uint32_t>::max()
                : bitrateMbps * 1'000'000U;
        if (bitrate == 0 || bitrate == _bitrate)
        {
            return;
        }

        _bitrate = bitrate;
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonMeanBitRate,
            _bitrate);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonBufferSize,
            std::max<uint32_t>(
                1,
                _bitrate / _fps / 8));
        if (_outputType)
        {
            _outputType->SetUINT32(
                MF_MT_AVG_BITRATE,
                _bitrate);
        }
    }

private:
    void InitializeForAdapter(const LUID& adapterLuid)
    {
        ComPtr<IMFAttributes> enumerationAttributes;
        CheckMf(
            "MFCreateAttributes",
            MFCreateAttributes(&enumerationAttributes, 1));
        CheckMf(
            "IMFAttributes::SetBlob(MFT_ENUM_ADAPTER_LUID)",
            enumerationAttributes->SetBlob(
                MFT_ENUM_ADAPTER_LUID,
                reinterpret_cast<const UINT8*>(&adapterLuid),
                sizeof(adapterLuid)));

        const MFT_REGISTER_TYPE_INFO inputType{
            MFMediaType_Video,
            MFVideoFormat_NV12};
        const MFT_REGISTER_TYPE_INFO outputType{
            MFMediaType_Video,
            _hevc ? MFVideoFormat_HEVC : MFVideoFormat_H264};
        IMFActivate** rawActivations = nullptr;
        UINT32 activationCount = 0;
        CheckMf(
            "MFTEnum2(display adapter video encoder)",
            MFTEnum2(
                MFT_CATEGORY_VIDEO_ENCODER,
                MFT_ENUM_FLAG_HARDWARE
                    | MFT_ENUM_FLAG_SORTANDFILTER,
                &inputType,
                &outputType,
                enumerationAttributes.Get(),
                &rawActivations,
                &activationCount));

        std::vector<ComPtr<IMFActivate>> activations;
        try
        {
            activations.reserve(activationCount);
            for (UINT32 index = 0; index < activationCount; ++index)
            {
                ComPtr<IMFActivate> activation;
                activation.Attach(rawActivations[index]);
                rawActivations[index] = nullptr;
                activations.push_back(std::move(activation));
            }
        }
        catch (...)
        {
            for (UINT32 index = 0; index < activationCount; ++index)
            {
                if (rawActivations[index] != nullptr)
                {
                    rawActivations[index]->Release();
                }
            }
            CoTaskMemFree(rawActivations);
            throw;
        }
        CoTaskMemFree(rawActivations);

        if (activations.empty())
        {
            throw std::runtime_error(
                "The GPU that owns this display does not expose a hardware "
                + std::string(_hevc ? "HEVC" : "H.264")
                + " encoder.");
        }

        std::string lastError;
        for (const auto& activation : activations)
        {
            try
            {
                InitializeActivation(activation.Get());
                _activation = activation;
                return;
            }
            catch (const std::exception& error)
            {
                lastError = error.what();
                ShutdownTransform();
                activation->ShutdownObject();
            }
        }

        throw std::runtime_error(
            "No hardware "
            + std::string(_hevc ? "HEVC" : "H.264")
            + " encoder associated with the display GPU "
            "could start"
            + (lastError.empty() ? std::string(".")
                                 : std::string(": ") + lastError));
    }

    void InitializeActivation(IMFActivate* activation)
    {
        CheckMf(
            "IMFActivate::ActivateObject",
            activation->ActivateObject(
                IID_PPV_ARGS(&_transform)));

        ComPtr<IMFAttributes> attributes;
        CheckMf(
            "IMFTransform::GetAttributes",
            _transform->GetAttributes(&attributes));

        UINT32 asynchronous = FALSE;
        CheckMf(
            "IMFAttributes::GetUINT32(MF_TRANSFORM_ASYNC)",
            attributes->GetUINT32(
                MF_TRANSFORM_ASYNC,
                &asynchronous));
        if (asynchronous == FALSE)
        {
            throw std::runtime_error(
                "The display GPU encoder is not an asynchronous hardware "
                "Media Foundation transform.");
        }
        CheckMf(
            "IMFAttributes::SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK)",
            attributes->SetUINT32(
                MF_TRANSFORM_ASYNC_UNLOCK,
                TRUE));
        CheckMf(
            "IMFAttributes::SetUINT32(MF_LOW_LATENCY)",
            attributes->SetUINT32(MF_LOW_LATENCY, TRUE));

        CheckMf(
            "IMFTransform::QueryInterface(IMFMediaEventGenerator)",
            _transform.As(&_eventGenerator));

        DWORD inputCount = 0;
        DWORD outputCount = 0;
        CheckMf(
            "IMFTransform::GetStreamCount",
            _transform->GetStreamCount(
                &inputCount,
                &outputCount));
        if (inputCount != 1 || outputCount != 1)
        {
            throw std::runtime_error(
                "The display GPU video encoder has an unsupported stream "
                "layout.");
        }

        HRESULT streamIdResult = _transform->GetStreamIDs(
            1,
            &_inputStreamId,
            1,
            &_outputStreamId);
        if (streamIdResult == E_NOTIMPL)
        {
            _inputStreamId = 0;
            _outputStreamId = 0;
        }
        else
        {
            CheckMf(
                "IMFTransform::GetStreamIDs",
                streamIdResult);
        }

        CheckMf(
            "MFCreateDXGIDeviceManager",
            MFCreateDXGIDeviceManager(
                &_deviceManagerToken,
                &_deviceManager));
        CheckMf(
            "IMFDXGIDeviceManager::ResetDevice",
            _deviceManager->ResetDevice(
                _device.Get(),
                _deviceManagerToken));
        CheckMf(
            "IMFTransform::ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER)",
            _transform->ProcessMessage(
                MFT_MESSAGE_SET_D3D_MANAGER,
                reinterpret_cast<ULONG_PTR>(
                    _deviceManager.Get())));

        _transform.As(&_codecApi);
        ConfigureCodec();
        ConfigureMediaTypes();

        CheckMf(
            "IMFTransform::ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH)",
            _transform->ProcessMessage(
                MFT_MESSAGE_COMMAND_FLUSH,
                0));
        CheckMf(
            "IMFTransform::ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING)",
            _transform->ProcessMessage(
                MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,
                0));
        CheckMf(
            "IMFTransform::ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM)",
            _transform->ProcessMessage(
                MFT_MESSAGE_NOTIFY_START_OF_STREAM,
                0));
        _started = true;
        _needInput = false;
        RefreshSequenceHeader();
    }

    void ConfigureCodec() noexcept
    {
        SetCodecBoolean(
            _codecApi.Get(),
            CODECAPI_AVEncCommonRealTime,
            true);
        SetCodecBoolean(
            _codecApi.Get(),
            CODECAPI_AVEncCommonLowLatency,
            true);
        SetCodecBoolean(
            _codecApi.Get(),
            CODECAPI_AVLowLatencyMode,
            true);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVScenarioInfo,
            eAVScenarioInfo_DisplayRemoting);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonRateControlMode,
            eAVEncCommonRateControlMode_CBR);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonMeanBitRate,
            _bitrate);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonBufferSize,
            std::max<uint32_t>(
                1,
                _bitrate / _fps / 8));
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncCommonQualityVsSpeed,
            0);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncMPVDefaultBPictureCount,
            0);
        SetCodecUInt32(
            _codecApi.Get(),
            CODECAPI_AVEncMPVGOPSize,
            std::max<uint32_t>(1, _fps * 2));
        if (!_hevc)
        {
            SetCodecBoolean(
                _codecApi.Get(),
                CODECAPI_AVEncH264CABACEnable,
                true);
        }
    }

    void ConfigureMediaTypes()
    {
        CheckMf(
            "MFCreateMediaType(video output)",
            MFCreateMediaType(&_outputType));
        CheckMf(
            "IMFMediaType::SetGUID(output major type)",
            _outputType->SetGUID(
                MF_MT_MAJOR_TYPE,
                MFMediaType_Video));
        CheckMf(
            "IMFMediaType::SetGUID(output subtype)",
            _outputType->SetGUID(
                MF_MT_SUBTYPE,
                _hevc
                    ? MFVideoFormat_HEVC
                    : MFVideoFormat_H264));
        CheckMf(
            "IMFMediaType::SetUINT32(output bitrate)",
            _outputType->SetUINT32(
                MF_MT_AVG_BITRATE,
                _bitrate));
        CheckMf(
            "MFSetAttributeSize(output frame size)",
            MFSetAttributeSize(
                _outputType.Get(),
                MF_MT_FRAME_SIZE,
                _width,
                _height));
        CheckMf(
            "MFSetAttributeRatio(output frame rate)",
            MFSetAttributeRatio(
                _outputType.Get(),
                MF_MT_FRAME_RATE,
                _fps,
                1));
        CheckMf(
            "IMFMediaType::SetUINT32(output interlace)",
            _outputType->SetUINT32(
                MF_MT_INTERLACE_MODE,
                MFVideoInterlace_Progressive));
        CheckMf(
            "IMFMediaType::SetUINT32(output profile)",
            _outputType->SetUINT32(
                MF_MT_MPEG2_PROFILE,
                _hevc
                    ? eAVEncH265VProfile_Main_420_8
                    : eAVEncH264VProfile_High));
        CheckMf(
            "MFSetAttributeRatio(output pixel aspect ratio)",
            MFSetAttributeRatio(
                _outputType.Get(),
                MF_MT_PIXEL_ASPECT_RATIO,
                1,
                1));
        CheckMf(
            "IMFTransform::SetOutputType",
            _transform->SetOutputType(
                _outputStreamId,
                _outputType.Get(),
                0));

        CheckMf(
            "MFCreateMediaType(NV12 input)",
            MFCreateMediaType(&_inputType));
        CheckMf(
            "IMFMediaType::SetGUID(input major type)",
            _inputType->SetGUID(
                MF_MT_MAJOR_TYPE,
                MFMediaType_Video));
        CheckMf(
            "IMFMediaType::SetGUID(input subtype)",
            _inputType->SetGUID(
                MF_MT_SUBTYPE,
                MFVideoFormat_NV12));
        CheckMf(
            "MFSetAttributeSize(input frame size)",
            MFSetAttributeSize(
                _inputType.Get(),
                MF_MT_FRAME_SIZE,
                _width,
                _height));
        CheckMf(
            "MFSetAttributeRatio(input frame rate)",
            MFSetAttributeRatio(
                _inputType.Get(),
                MF_MT_FRAME_RATE,
                _fps,
                1));
        CheckMf(
            "IMFMediaType::SetUINT32(input interlace)",
            _inputType->SetUINT32(
                MF_MT_INTERLACE_MODE,
                MFVideoInterlace_Progressive));
        CheckMf(
            "MFSetAttributeRatio(input pixel aspect ratio)",
            MFSetAttributeRatio(
                _inputType.Get(),
                MF_MT_PIXEL_ASPECT_RATIO,
                1,
                1));
        CheckMf(
            "IMFTransform::SetInputType",
            _transform->SetInputType(
                _inputStreamId,
                _inputType.Get(),
                0));
    }

    void PumpEvent()
    {
        ComPtr<IMFMediaEvent> event;
        CheckMf(
            "IMFMediaEventGenerator::GetEvent",
            _eventGenerator->GetEvent(0, &event));

        HRESULT eventStatus = S_OK;
        CheckMf(
            "IMFMediaEvent::GetStatus",
            event->GetStatus(&eventStatus));
        CheckMf("Media Foundation encoder event", eventStatus);

        MediaEventType eventType = MEUnknown;
        CheckMf(
            "IMFMediaEvent::GetType",
            event->GetType(&eventType));
        switch (eventType)
        {
            case METransformNeedInput:
                _needInput = true;
                break;
            case METransformHaveOutput:
            {
                std::optional<EncodedPacket> packet =
                    ReadOutputPacket();
                if (packet)
                {
                    _packets.push_back(std::move(*packet));
                }
                break;
            }
            default:
                break;
        }
    }

    std::optional<EncodedPacket> ReadOutputPacket()
    {
        MFT_OUTPUT_STREAM_INFO streamInfo{};
        CheckMf(
            "IMFTransform::GetOutputStreamInfo",
            _transform->GetOutputStreamInfo(
                _outputStreamId,
                &streamInfo));

        ComPtr<IMFSample> suppliedSample;
        const bool transformProvidesSample =
            (streamInfo.dwFlags
                & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES
                    | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))
            != 0;
        if (!transformProvidesSample)
        {
            CheckMf(
                "MFCreateSample(output)",
                MFCreateSample(&suppliedSample));
            ComPtr<IMFMediaBuffer> outputBuffer;
            const DWORD minimumOutputSize = std::max<DWORD>(
                streamInfo.cbSize,
                std::max<DWORD>(
                    1'048'576,
                    _bitrate / _fps));
            CheckMf(
                "MFCreateMemoryBuffer(output)",
                MFCreateMemoryBuffer(
                    minimumOutputSize,
                    &outputBuffer));
            CheckMf(
                "IMFSample::AddBuffer(output)",
                suppliedSample->AddBuffer(
                    outputBuffer.Get()));
        }

        for (int attempt = 0; attempt < 2; ++attempt)
        {
            MFT_OUTPUT_DATA_BUFFER output{};
            output.dwStreamID = _outputStreamId;
            output.pSample = suppliedSample.Get();
            DWORD status = 0;
            HRESULT result = _transform->ProcessOutput(
                0,
                1,
                &output,
                &status);

            ComPtr<IMFCollection> events;
            events.Attach(output.pEvents);
            ComPtr<IMFSample> transformSample;
            if (output.pSample != nullptr
                && output.pSample != suppliedSample.Get())
            {
                transformSample.Attach(output.pSample);
            }
            IMFSample* sample = transformSample
                ? transformSample.Get()
                : suppliedSample.Get();

            if (result == MF_E_TRANSFORM_NEED_MORE_INPUT)
            {
                return std::nullopt;
            }
            if (result == MF_E_TRANSFORM_STREAM_CHANGE
                && attempt == 0)
            {
                CheckMf(
                    "IMFTransform::SetOutputType(stream change)",
                    _transform->SetOutputType(
                        _outputStreamId,
                        _outputType.Get(),
                        0));
                continue;
            }
            CheckMf("IMFTransform::ProcessOutput", result);
            if (sample == nullptr)
            {
                throw std::runtime_error(
                    "The display GPU H.264 encoder returned no output "
                    "sample.");
            }

            RefreshSequenceHeader();
            return CopyOutputSample(sample);
        }

        throw std::runtime_error(
            "The display GPU H.264 encoder repeatedly changed its output "
            "format.");
    }

    EncodedPacket CopyOutputSample(IMFSample* sample)
    {
        ComPtr<IMFMediaBuffer> buffer;
        CheckMf(
            "IMFSample::ConvertToContiguousBuffer",
            sample->ConvertToContiguousBuffer(&buffer));

        BYTE* bytes = nullptr;
        DWORD maximumLength = 0;
        DWORD currentLength = 0;
        CheckMf(
            "IMFMediaBuffer::Lock",
            buffer->Lock(
                &bytes,
                &maximumLength,
                &currentLength));

        EncodedPacket packet;
        try
        {
            packet.Data.assign(bytes, bytes + currentLength);
        }
        catch (...)
        {
            buffer->Unlock();
            throw;
        }
        CheckMf("IMFMediaBuffer::Unlock", buffer->Unlock());
        packet.Data = NormalizeAnnexB(std::move(packet.Data));

        UINT32 cleanPoint = FALSE;
        packet.KeyFrame =
            (SUCCEEDED(sample->GetUINT32(
                 MFSampleExtension_CleanPoint,
                 &cleanPoint))
                && cleanPoint != FALSE)
            || (_hevc
                ? ContainsNalType(packet.Data, 19, true)
                    || ContainsNalType(packet.Data, 20, true)
                    || ContainsNalType(packet.Data, 21, true)
                : ContainsNalType(packet.Data, 5, false));

        if (packet.KeyFrame
            && (_hevc
                ? !ContainsNalType(packet.Data, 32, true)
                    || !ContainsNalType(packet.Data, 33, true)
                    || !ContainsNalType(packet.Data, 34, true)
                : !ContainsNalType(packet.Data, 7, false)
                    || !ContainsNalType(packet.Data, 8, false)))
        {
            RefreshSequenceHeader();
            if (!_sequenceHeader.empty())
            {
                std::vector<uint8_t> withHeader;
                withHeader.reserve(
                    _sequenceHeader.size()
                    + packet.Data.size());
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
        }
        return packet;
    }

    void RefreshSequenceHeader()
    {
        if (!_transform)
        {
            return;
        }

        ComPtr<IMFMediaType> currentType;
        if (FAILED(_transform->GetOutputCurrentType(
                _outputStreamId,
                &currentType)))
        {
            return;
        }

        UINT32 size = 0;
        if (FAILED(currentType->GetBlobSize(
                MF_MT_MPEG_SEQUENCE_HEADER,
                &size))
            || size == 0)
        {
            return;
        }

        std::vector<uint8_t> header(size);
        UINT32 copied = 0;
        if (FAILED(currentType->GetBlob(
                MF_MT_MPEG_SEQUENCE_HEADER,
                header.data(),
                size,
                &copied)))
        {
            return;
        }
        header.resize(copied);
        _sequenceHeader = NormalizeAnnexB(std::move(header));
    }

    void ShutdownTransform() noexcept
    {
        if (_transform && _started)
        {
            _transform->ProcessMessage(
                MFT_MESSAGE_NOTIFY_END_OF_STREAM,
                0);
            _transform->ProcessMessage(
                MFT_MESSAGE_NOTIFY_END_STREAMING,
                0);
            _transform->ProcessMessage(
                MFT_MESSAGE_COMMAND_FLUSH,
                0);
        }
        _started = false;
        _needInput = false;
        _packets.clear();
        _sequenceHeader.clear();

        if (_transform)
        {
            ComPtr<IMFShutdown> shutdown;
            if (SUCCEEDED(_transform.As(&shutdown)))
            {
                shutdown->Shutdown();
            }
        }
        _codecApi.Reset();
        _eventGenerator.Reset();
        _inputType.Reset();
        _outputType.Reset();
        _transform.Reset();
        _deviceManager.Reset();

        if (_activation)
        {
            _activation->ShutdownObject();
            _activation.Reset();
        }
    }

    MfRuntime _runtime;
    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11Texture2D> _inputTexture;
    const uint32_t _width;
    const uint32_t _height;
    const uint32_t _fps;
    const bool _hevc;
    uint32_t _bitrate;

    ComPtr<IMFActivate> _activation;
    ComPtr<IMFTransform> _transform;
    ComPtr<IMFMediaEventGenerator> _eventGenerator;
    ComPtr<ICodecAPI> _codecApi;
    ComPtr<IMFDXGIDeviceManager> _deviceManager;
    UINT _deviceManagerToken = 0;
    DWORD _inputStreamId = 0;
    DWORD _outputStreamId = 0;
    ComPtr<IMFMediaType> _inputType;
    ComPtr<IMFMediaType> _outputType;
    bool _started = false;
    bool _needInput = false;
    std::deque<EncodedPacket> _packets;
    std::vector<uint8_t> _sequenceHeader;
};
}

std::unique_ptr<IVideoEncoder> CreateMfVideoEncoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    const LUID& adapterLuid,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps,
    bool hevc)
{
    return std::make_unique<MfH264Encoder>(
        device,
        inputTexture,
        adapterLuid,
        width,
        height,
        fps,
        bitrateMbps,
        hevc);
}
