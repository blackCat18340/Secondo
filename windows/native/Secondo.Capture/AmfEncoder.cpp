#include "AmfEncoder.h"

#include <core/Factory.h>
#include <components/VideoEncoderVCE.h>
#include <components/VideoEncoderHEVC.h>

#include <wrl/client.h>

#include <stdexcept>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
/// The runtime ships with the AMD display driver, so a machine without one
/// simply fails to load it and the caller falls back to the next encoder.
class AmfRuntime
{
public:
    AmfRuntime()
    {
        _module = LoadLibraryW(AMF_DLL_NAME);
        if (_module == nullptr)
        {
            throw std::runtime_error(
                "The AMD AMF runtime is not installed.");
        }
        auto init = reinterpret_cast<AMFInit_Fn>(
            GetProcAddress(_module, AMF_INIT_FUNCTION_NAME));
        if (init == nullptr)
        {
            FreeLibrary(_module);
            _module = nullptr;
            throw std::runtime_error(
                "The AMD AMF runtime is missing its entry point.");
        }
        AMF_RESULT result = init(AMF_FULL_VERSION, &_factory);
        if (result != AMF_OK || _factory == nullptr)
        {
            FreeLibrary(_module);
            _module = nullptr;
            throw std::runtime_error(
                "The AMD AMF runtime refused to initialize: "
                + std::to_string(static_cast<int>(result)));
        }
    }

    ~AmfRuntime()
    {
        // The factory belongs to the module; dropping the module last is the
        // only ordering the runtime accepts.
        _factory = nullptr;
        if (_module != nullptr)
        {
            FreeLibrary(_module);
        }
    }

    AmfRuntime(const AmfRuntime&) = delete;
    AmfRuntime& operator=(const AmfRuntime&) = delete;

    amf::AMFFactory* Factory() const noexcept
    {
        return _factory;
    }

private:
    HMODULE _module = nullptr;
    amf::AMFFactory* _factory = nullptr;
};

void Check(const char* what, AMF_RESULT result)
{
    if (result != AMF_OK)
    {
        throw std::runtime_error(
            std::string(what)
            + " failed: "
            + std::to_string(static_cast<int>(result)));
    }
}

class AmfEncoder final : public IVideoEncoder
{
public:
    AmfEncoder(
        ID3D11Device* device,
        ID3D11Texture2D* inputTexture,
        uint32_t width,
        uint32_t height,
        uint32_t fps,
        uint32_t bitrateMbps,
        bool hevc)
        : _input(inputTexture)
        , _width(width)
        , _height(height)
        , _fps(fps == 0 ? 60 : fps)
        , _hevc(hevc)
    {
        if (device == nullptr || inputTexture == nullptr)
        {
            throw std::runtime_error(
                "The AMF encoder needs a device and an input texture.");
        }
        Check(
            "AMFFactory::CreateContext",
            _runtime.Factory()->CreateContext(&_context));
        Check(
            "AMFContext::InitDX11",
            _context->InitDX11(device, amf::AMF_DX11_1));
        Check(
            "AMFFactory::CreateComponent",
            _runtime.Factory()->CreateComponent(
                _context,
                _hevc ? AMFVideoEncoder_HEVC : AMFVideoEncoderVCE_AVC,
                &_encoder));
        Configure(bitrateMbps);
        Check(
            "AMFComponent::Init",
            _encoder->Init(
                amf::AMF_SURFACE_NV12,
                static_cast<amf_int32>(_width),
                static_cast<amf_int32>(_height)));
    }

    ~AmfEncoder() override
    {
        if (_encoder != nullptr)
        {
            _encoder->Terminate();
        }
        if (_context != nullptr)
        {
            _context->Terminate();
        }
    }

    EncodedPacket Encode(uint64_t frameIndex, bool forceKeyFrame) override
    {
        amf::AMFSurfacePtr surface;
        Check(
            "AMFContext::CreateSurfaceFromDX11Native",
            _context->CreateSurfaceFromDX11Native(
                _input,
                &surface,
                nullptr));
        surface->SetPts(
            static_cast<amf_pts>(frameIndex)
            * AMF_SECOND
            / static_cast<amf_pts>(_fps));
        if (forceKeyFrame)
        {
            surface->SetProperty(
                _hevc
                    ? AMF_VIDEO_ENCODER_HEVC_FORCE_PICTURE_TYPE
                    : AMF_VIDEO_ENCODER_FORCE_PICTURE_TYPE,
                static_cast<amf_int64>(
                    _hevc
                        ? AMF_VIDEO_ENCODER_HEVC_PICTURE_TYPE_IDR
                        : AMF_VIDEO_ENCODER_PICTURE_TYPE_IDR));
        }

        // The surface wraps the texture the capture loop just wrote, so it
        // must be submitted and drained before that texture is reused. The
        // encoder is configured for one frame in flight, which makes the
        // wait short and bounded rather than a queue of frames deep.
        for (;;)
        {
            AMF_RESULT submitted = _encoder->SubmitInput(surface);
            if (submitted == AMF_OK)
            {
                break;
            }
            if (submitted != AMF_INPUT_FULL)
            {
                Check("AMFComponent::SubmitInput", submitted);
            }
            Drain(false);
        }
        return Drain(true);
    }

    void SetBitrateMbps(uint32_t bitrateMbps) override
    {
        const amf_int64 bits =
            static_cast<amf_int64>(bitrateMbps) * 1'000'000;
        if (bits <= 0 || bits == _bitrate)
        {
            return;
        }
        _bitrate = bits;
        _encoder->SetProperty(
            _hevc
                ? AMF_VIDEO_ENCODER_HEVC_TARGET_BITRATE
                : AMF_VIDEO_ENCODER_TARGET_BITRATE,
            bits);
        _encoder->SetProperty(
            _hevc
                ? AMF_VIDEO_ENCODER_HEVC_PEAK_BITRATE
                : AMF_VIDEO_ENCODER_PEAK_BITRATE,
            bits);
        _encoder->SetProperty(
            _hevc
                ? AMF_VIDEO_ENCODER_HEVC_VBV_BUFFER_SIZE
                : AMF_VIDEO_ENCODER_VBV_BUFFER_SIZE,
            VbvBits(bits));
    }

private:
    void Configure(uint32_t bitrateMbps)
    {
        _bitrate = static_cast<amf_int64>(
            bitrateMbps == 0 ? 1 : bitrateMbps) * 1'000'000;

        // Usage first: it rewrites every other rate-control property, so a
        // value set before it is silently replaced.
        if (_hevc)
        {
            Set(AMF_VIDEO_ENCODER_HEVC_USAGE,
                AMF_VIDEO_ENCODER_HEVC_USAGE_ULTRA_LOW_LATENCY);
            Set(AMF_VIDEO_ENCODER_HEVC_QUALITY_PRESET,
                AMF_VIDEO_ENCODER_HEVC_QUALITY_PRESET_SPEED);
            Set(AMF_VIDEO_ENCODER_HEVC_RATE_CONTROL_METHOD,
                AMF_VIDEO_ENCODER_HEVC_RATE_CONTROL_METHOD_CBR);
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_FRAMESIZE,
                AMFConstructSize(
                    static_cast<amf_int32>(_width),
                    static_cast<amf_int32>(_height)));
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_FRAMERATE,
                AMFConstructRate(_fps, 1));
            Set(AMF_VIDEO_ENCODER_HEVC_TARGET_BITRATE, _bitrate);
            Set(AMF_VIDEO_ENCODER_HEVC_PEAK_BITRATE, _bitrate);
            Set(AMF_VIDEO_ENCODER_HEVC_VBV_BUFFER_SIZE, VbvBits(_bitrate));
            Set(AMF_VIDEO_ENCODER_HEVC_INITIAL_VBV_BUFFER_FULLNESS, 64);
            // One GOP per IDR, and the capture loop decides when a GOP
            // starts, so the only key frames are the ones it asks for.
            Set(AMF_VIDEO_ENCODER_HEVC_GOP_SIZE,
                static_cast<amf_int64>(_fps) * 2);
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_LOWLATENCY_MODE,
                true);
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_FILLER_DATA_ENABLE,
                false);
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_ENABLE_VBAQ,
                false);
            _encoder->SetProperty(
                AMF_VIDEO_ENCODER_HEVC_PREENCODE_ENABLE,
                false);
            return;
        }

        Set(AMF_VIDEO_ENCODER_USAGE,
            AMF_VIDEO_ENCODER_USAGE_ULTRA_LOW_LATENCY);
        Set(AMF_VIDEO_ENCODER_QUALITY_PRESET,
            AMF_VIDEO_ENCODER_QUALITY_PRESET_SPEED);
        Set(AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD,
            AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD_CBR);
        Set(AMF_VIDEO_ENCODER_PROFILE, AMF_VIDEO_ENCODER_PROFILE_HIGH);
        _encoder->SetProperty(
            AMF_VIDEO_ENCODER_FRAMESIZE,
            AMFConstructSize(
                static_cast<amf_int32>(_width),
                static_cast<amf_int32>(_height)));
        _encoder->SetProperty(
            AMF_VIDEO_ENCODER_FRAMERATE,
            AMFConstructRate(_fps, 1));
        Set(AMF_VIDEO_ENCODER_TARGET_BITRATE, _bitrate);
        Set(AMF_VIDEO_ENCODER_PEAK_BITRATE, _bitrate);
        Set(AMF_VIDEO_ENCODER_VBV_BUFFER_SIZE, VbvBits(_bitrate));
        Set(AMF_VIDEO_ENCODER_INITIAL_VBV_BUFFER_FULLNESS, 64);
        Set(AMF_VIDEO_ENCODER_IDR_PERIOD, static_cast<amf_int64>(_fps) * 2);
        // No B-frames: every frame referencing only the one before it is
        // what lets the receiver show a frame the moment it decodes.
        Set(AMF_VIDEO_ENCODER_B_PIC_PATTERN, 0);
        _encoder->SetProperty(AMF_VIDEO_ENCODER_LOWLATENCY_MODE, true);
        _encoder->SetProperty(AMF_VIDEO_ENCODER_FILLER_DATA_ENABLE, false);
        _encoder->SetProperty(AMF_VIDEO_ENCODER_ENABLE_VBAQ, false);
        Set(AMF_VIDEO_ENCODER_PREENCODE_ENABLE,
            AMF_VIDEO_ENCODER_PREENCODE_DISABLED);
    }

    /// One frame of buffer. A deeper buffer lets the rate control smooth
    /// bursts across frames, which is exactly the delay this stream cannot
    /// afford.
    amf_int64 VbvBits(amf_int64 bitsPerSecond) const noexcept
    {
        return bitsPerSecond / static_cast<amf_int64>(_fps);
    }

    void Set(const wchar_t* name, amf_int64 value)
    {
        // A property the installed runtime does not know is not fatal: it
        // keeps its default, which is what an older driver would have used.
        _encoder->SetProperty(name, value);
    }

    EncodedPacket Drain(bool required)
    {
        EncodedPacket packet;
        for (;;)
        {
            amf::AMFDataPtr data;
            AMF_RESULT result = _encoder->QueryOutput(&data);
            if (result == AMF_OK && data != nullptr)
            {
                amf::AMFBufferPtr buffer(data);
                if (buffer != nullptr)
                {
                    const auto* bytes =
                        static_cast<const uint8_t*>(buffer->GetNative());
                    const size_t size = buffer->GetSize();
                    packet.Data.assign(bytes, bytes + size);
                    packet.KeyFrame = IsKeyFrame(data);
                }
                return packet;
            }
            if (result == AMF_REPEAT || result == AMF_EOF)
            {
                if (!required)
                {
                    return packet;
                }
                // Ultra-low-latency keeps one frame in flight, so the output
                // follows the input within a frame; this spins rather than
                // sleeps because the wait is measured in microseconds.
                Sleep(0);
                continue;
            }
            Check("AMFComponent::QueryOutput", result);
        }
    }

    bool IsKeyFrame(const amf::AMFDataPtr& data) const
    {
        amf_int64 type = 0;
        if (_hevc)
        {
            if (data->GetProperty(
                    AMF_VIDEO_ENCODER_HEVC_OUTPUT_DATA_TYPE,
                    &type) != AMF_OK)
            {
                return false;
            }
            return type == AMF_VIDEO_ENCODER_HEVC_OUTPUT_DATA_TYPE_IDR
                || type == AMF_VIDEO_ENCODER_HEVC_OUTPUT_DATA_TYPE_I;
        }
        if (data->GetProperty(
                AMF_VIDEO_ENCODER_OUTPUT_DATA_TYPE,
                &type) != AMF_OK)
        {
            return false;
        }
        return type == AMF_VIDEO_ENCODER_OUTPUT_DATA_TYPE_IDR
            || type == AMF_VIDEO_ENCODER_OUTPUT_DATA_TYPE_I;
    }

    AmfRuntime _runtime;
    amf::AMFContextPtr _context;
    amf::AMFComponentPtr _encoder;
    ID3D11Texture2D* _input;
    uint32_t _width;
    uint32_t _height;
    uint32_t _fps;
    bool _hevc;
    amf_int64 _bitrate = 0;
};
}

std::unique_ptr<IVideoEncoder> CreateAmfVideoEncoder(
    ID3D11Device* device,
    ID3D11Texture2D* inputTexture,
    uint32_t width,
    uint32_t height,
    uint32_t fps,
    uint32_t bitrateMbps,
    bool hevc)
{
    return std::make_unique<AmfEncoder>(
        device,
        inputTexture,
        width,
        height,
        fps,
        bitrateMbps,
        hevc);
}
