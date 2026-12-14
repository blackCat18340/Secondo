#include <windows.h>

#include "AmfEncoder.h"
#include "MfH264Encoder.h"
#include "VideoEncoder.h"
#include "VplH264Encoder.h"

#include <d3d10_1.h>
#include <d3d11_4.h>
#include <d3dcompiler.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include <ffnvcodec/nvEncodeAPI.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <exception>
#include <iostream>
#include <limits>
#include <memory>
#include <mutex>
#include <optional>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>
#include <cmath>
#include <numeric>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
constexpr uint32_t MakeNvencApiVersion(
    uint32_t major,
    uint32_t minor)
{
    return major | (minor << 24);
}

constexpr uint32_t MakeNvencDriverVersion(
    uint32_t major,
    uint32_t minor)
{
    return (major << 4) | minor;
}

constexpr uint32_t NvencStructVersion(
    uint32_t currentVersion,
    uint32_t structureRevision)
{
    constexpr uint32_t apiVersionMask = 0x0F0000FFU;
    constexpr uint32_t structureRevisionMask = 0x00FF0000U;
    constexpr uint32_t compatibilityApiVersion =
        MakeNvencApiVersion(11U, 0U);
    return (currentVersion
            & ~(apiVersionMask | structureRevisionMask))
        | compatibilityApiVersion
        | (structureRevision << 16);
}

constexpr uint32_t NvencCompatibilityApiVersion =
    MakeNvencApiVersion(11U, 0U);
constexpr uint32_t NvencMinimumDriverApiVersion =
    MakeNvencDriverVersion(11U, 0U);

static_assert(
    NVENCAPI_MAJOR_VERSION == 13
        && NVENCAPI_MINOR_VERSION == 0,
    "Review NVENC structure compatibility before updating headers.");

enum class VideoCodec
{
    H264,
    Hevc,
};

struct Options
{
    std::wstring MonitorDevicePath;
    uint32_t Width = 2560;
    uint32_t Height = 1600;
    uint32_t Fps = 120;
    uint32_t BitrateMbps = 120;
    VideoCodec Codec = VideoCodec::H264;
    std::wstring PipePath;
    std::wstring KeyFrameEventName;
};

struct HrError : std::runtime_error
{
    HrError(const char* message, HRESULT result)
        : std::runtime_error(message)
        , Code(result)
    {
    }

    HRESULT Code;
};

[[noreturn]] void ThrowHr(const char* operation, HRESULT result)
{
    char message[256]{};
    std::snprintf(
        message,
        sizeof(message),
        "%s failed (HRESULT 0x%08lx)",
        operation,
        static_cast<unsigned long>(result));
    throw HrError(message, result);
}

void CheckHr(const char* operation, HRESULT result)
{
    if (FAILED(result))
    {
        ThrowHr(operation, result);
    }
}

LONG NormalizeAbsolutePointerCoordinate(
    LONG coordinate,
    LONG origin,
    int span)
{
    if (span <= 1)
    {
        return 0;
    }
    const int64_t relative = std::clamp<int64_t>(
        static_cast<int64_t>(coordinate) - origin,
        0,
        static_cast<int64_t>(span) - 1);
    return static_cast<LONG>(
        (relative * 65535 + (span - 1) / 2)
        / (span - 1));
}

void PublishCurrentCursor()
{
    CURSORINFO cursor{};
    cursor.cbSize = sizeof(cursor);
    if (!GetCursorInfo(&cursor))
    {
        return;
    }

    const LONG virtualLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
    const LONG virtualTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
    const int virtualWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
    const int virtualHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
    if (virtualWidth <= 0 || virtualHeight <= 0)
    {
        return;
    }

    INPUT input{};
    input.type = INPUT_MOUSE;
    input.mi.dx = NormalizeAbsolutePointerCoordinate(
        cursor.ptScreenPos.x,
        virtualLeft,
        virtualWidth);
    input.mi.dy = NormalizeAbsolutePointerCoordinate(
        cursor.ptScreenPos.y,
        virtualTop,
        virtualHeight);
    input.mi.dwFlags =
        MOUSEEVENTF_MOVE
        | MOUSEEVENTF_ABSOLUTE
        | MOUSEEVENTF_VIRTUALDESK;
    SendInput(1, &input, sizeof(input));
}

class HighPrecisionTimer
{
public:
    HighPrecisionTimer()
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

    HighPrecisionTimer(const HighPrecisionTimer&) = delete;
    HighPrecisionTimer& operator=(const HighPrecisionTimer&) = delete;

    ~HighPrecisionTimer()
    {
        if (_handle != nullptr)
        {
            CloseHandle(_handle);
        }
    }

    void SleepUntil(
        std::chrono::steady_clock::time_point target) const
    {
        auto remaining = target - std::chrono::steady_clock::now();
        if (remaining <= std::chrono::steady_clock::duration::zero())
        {
            return;
        }
        if (_handle == nullptr)
        {
            std::this_thread::sleep_until(target);
            return;
        }

        int64_t nanoseconds =
            std::chrono::duration_cast<std::chrono::nanoseconds>(
                remaining)
                .count();
        LARGE_INTEGER dueTime{};
        dueTime.QuadPart = -std::max<int64_t>(
            1,
            (nanoseconds + 99) / 100);
        if (!SetWaitableTimer(
                _handle,
                &dueTime,
                0,
                nullptr,
                nullptr,
                FALSE))
        {
            std::this_thread::sleep_until(target);
            return;
        }
        WaitForSingleObject(_handle, INFINITE);
    }

private:
    HANDLE _handle = nullptr;
};

std::string NvStatusName(NVENCSTATUS status)
{
    switch (status)
    {
        case NV_ENC_SUCCESS:
            return "NV_ENC_SUCCESS";
        case NV_ENC_ERR_NO_ENCODE_DEVICE:
            return "NV_ENC_ERR_NO_ENCODE_DEVICE";
        case NV_ENC_ERR_UNSUPPORTED_DEVICE:
            return "NV_ENC_ERR_UNSUPPORTED_DEVICE";
        case NV_ENC_ERR_INVALID_ENCODERDEVICE:
            return "NV_ENC_ERR_INVALID_ENCODERDEVICE";
        case NV_ENC_ERR_INVALID_DEVICE:
            return "NV_ENC_ERR_INVALID_DEVICE";
        case NV_ENC_ERR_DEVICE_NOT_EXIST:
            return "NV_ENC_ERR_DEVICE_NOT_EXIST";
        case NV_ENC_ERR_INVALID_PTR:
            return "NV_ENC_ERR_INVALID_PTR";
        case NV_ENC_ERR_INVALID_PARAM:
            return "NV_ENC_ERR_INVALID_PARAM";
        case NV_ENC_ERR_INVALID_CALL:
            return "NV_ENC_ERR_INVALID_CALL";
        case NV_ENC_ERR_OUT_OF_MEMORY:
            return "NV_ENC_ERR_OUT_OF_MEMORY";
        case NV_ENC_ERR_ENCODER_NOT_INITIALIZED:
            return "NV_ENC_ERR_ENCODER_NOT_INITIALIZED";
        case NV_ENC_ERR_UNSUPPORTED_PARAM:
            return "NV_ENC_ERR_UNSUPPORTED_PARAM";
        case NV_ENC_ERR_LOCK_BUSY:
            return "NV_ENC_ERR_LOCK_BUSY";
        case NV_ENC_ERR_NOT_ENOUGH_BUFFER:
            return "NV_ENC_ERR_NOT_ENOUGH_BUFFER";
        case NV_ENC_ERR_INVALID_VERSION:
            return "NV_ENC_ERR_INVALID_VERSION";
        case NV_ENC_ERR_MAP_FAILED:
            return "NV_ENC_ERR_MAP_FAILED";
        case NV_ENC_ERR_NEED_MORE_INPUT:
            return "NV_ENC_ERR_NEED_MORE_INPUT";
        case NV_ENC_ERR_GENERIC:
            return "NV_ENC_ERR_GENERIC";
        default:
            return "NVENC error " + std::to_string(status);
    }
}

void CheckNv(const char* operation, NVENCSTATUS status)
{
    if (status != NV_ENC_SUCCESS)
    {
        throw std::runtime_error(
            std::string(operation) + " failed (" + NvStatusName(status) + ")");
    }
}

uint32_t ReadUInt(const wchar_t* value, const wchar_t* option)
{
    wchar_t* end = nullptr;
    unsigned long parsed = std::wcstoul(value, &end, 10);
    if (end == value || *end != L'\0' || parsed == 0 || parsed > UINT32_MAX)
    {
        throw std::invalid_argument(
            "Invalid numeric value for command-line option.");
    }
    (void) option;
    return static_cast<uint32_t>(parsed);
}

Options ParseOptions(int argc, wchar_t** argv)
{
    Options options;
    for (int index = 1; index < argc; ++index)
    {
        std::wstring_view option(argv[index]);
        auto next = [&]() -> const wchar_t*
        {
            if (++index >= argc)
            {
                throw std::invalid_argument("Missing command-line option value.");
            }
            return argv[index];
        };

        if (option == L"--monitor-path")
        {
            options.MonitorDevicePath = next();
        }
        else if (option == L"--width")
        {
            options.Width = ReadUInt(next(), L"--width");
        }
        else if (option == L"--height")
        {
            options.Height = ReadUInt(next(), L"--height");
        }
        else if (option == L"--fps")
        {
            options.Fps = ReadUInt(next(), L"--fps");
        }
        else if (option == L"--bitrate")
        {
            options.BitrateMbps = ReadUInt(next(), L"--bitrate");
        }
        else if (option == L"--codec")
        {
            const std::wstring_view codec(next());
            if (codec == L"h264")
            {
                options.Codec = VideoCodec::H264;
            }
            else if (codec == L"hevc")
            {
                options.Codec = VideoCodec::Hevc;
            }
            else
            {
                throw std::invalid_argument(
                    "--codec must be h264 or hevc.");
            }
        }
        else if (option == L"--pipe")
        {
            options.PipePath = next();
        }
        else if (option == L"--keyframe-event")
        {
            options.KeyFrameEventName = next();
        }
        else
        {
            throw std::invalid_argument("Unknown command-line option.");
        }
    }
    if (options.MonitorDevicePath.empty())
    {
        throw std::invalid_argument("--monitor-path is required.");
    }
    if (options.PipePath.empty())
    {
        throw std::invalid_argument("--pipe is required.");
    }
    return options;
}

std::wstring ResolveDisplayDeviceName(
    const std::wstring& monitorDevicePath)
{
    for (DWORD adapterIndex = 0; ; ++adapterIndex)
    {
        DISPLAY_DEVICEW adapter{};
        adapter.cb = sizeof(adapter);
        if (!EnumDisplayDevicesW(
                nullptr,
                adapterIndex,
                &adapter,
                0))
        {
            break;
        }

        for (DWORD monitorIndex = 0; ; ++monitorIndex)
        {
            DISPLAY_DEVICEW monitor{};
            monitor.cb = sizeof(monitor);
            if (!EnumDisplayDevicesW(
                    adapter.DeviceName,
                    monitorIndex,
                    &monitor,
                    EDD_GET_DEVICE_INTERFACE_NAME))
            {
                break;
            }
            if ((monitor.StateFlags
                    & (DISPLAY_DEVICE_ACTIVE
                       | DISPLAY_DEVICE_ATTACHED))
                    == 0)
            {
                continue;
            }
            if (_wcsicmp(
                    monitor.DeviceID,
                    monitorDevicePath.c_str())
                == 0)
            {
                return adapter.DeviceName;
            }
        }
    }
    throw std::runtime_error(
        "The selected monitor interface is not active.");
}

HMONITOR FindMonitor(const std::wstring& monitorDevicePath)
{
    std::wstring deviceName =
        ResolveDisplayDeviceName(monitorDevicePath);
    struct Search
    {
        const std::wstring* DeviceName;
        HMONITOR Monitor = nullptr;
    } search{&deviceName};

    EnumDisplayMonitors(
        nullptr,
        nullptr,
        [](HMONITOR monitor, HDC, LPRECT, LPARAM context) -> BOOL
        {
            auto* searchState = reinterpret_cast<Search*>(context);
            MONITORINFOEXW info{};
            info.cbSize = sizeof(info);
            if (GetMonitorInfoW(monitor, &info)
                && _wcsicmp(
                       info.szDevice,
                       searchState->DeviceName->c_str())
                    == 0)
            {
                searchState->Monitor = monitor;
                return FALSE;
            }
            return TRUE;
        },
        reinterpret_cast<LPARAM>(&search));

    if (search.Monitor == nullptr)
    {
        throw std::runtime_error("The requested Windows display was not found.");
    }
    return search.Monitor;
}

HANDLE g_outputHandle = INVALID_HANDLE_VALUE;

void WriteAllToHost(const void* data, uint32_t size)
{
    const auto* bytes = static_cast<const uint8_t*>(data);
    while (size > 0)
    {
        DWORD written = 0;
        if (!WriteFile(g_outputHandle, bytes, size, &written, nullptr))
        {
            ThrowHr(
                "WriteFile(capture pipe)",
                HRESULT_FROM_WIN32(GetLastError()));
        }
        if (written == 0)
        {
            throw std::runtime_error(
                "The Secondo Host closed the capture pipe.");
        }
        bytes += written;
        size -= written;
    }
}

void WritePacketToPipe(const EncodedPacket& packet)
{
    struct Header
    {
        uint32_t Size;
        uint8_t Flags;
        uint8_t Reserved[3];
    } header{
        static_cast<uint32_t>(packet.Data.size()),
        packet.KeyFrame ? static_cast<uint8_t>(1) : uint8_t{0},
        {0, 0, 0}};
    WriteAllToHost(&header, sizeof(header));
    WriteAllToHost(
        packet.Data.data(),
        static_cast<uint32_t>(packet.Data.size()));
}

class OutputWriter
{
public:
    OutputWriter()
        : _thread([this] { Run(); })
    {
    }

    OutputWriter(const OutputWriter&) = delete;
    OutputWriter& operator=(const OutputWriter&) = delete;

    ~OutputWriter()
    {
        try
        {
            Finish();
        }
        catch (...)
        {
        }
    }

    void Submit(EncodedPacket packet)
    {
        std::unique_lock lock(_mutex);
        _condition.wait(
            lock,
            [&] { return !_pending.has_value() || _failure; });
        RethrowIfFailed();
        _pending = std::move(packet);
        _condition.notify_all();
    }

    void Finish()
    {
        {
            std::lock_guard lock(_mutex);
            if (!_thread.joinable())
            {
                RethrowIfFailed();
                return;
            }
            _stop = true;
        }
        _condition.notify_all();
        _thread.join();
        std::lock_guard lock(_mutex);
        RethrowIfFailed();
    }

private:
    void Run() noexcept
    {
        try
        {
            for (;;)
            {
                EncodedPacket packet;
                {
                    std::unique_lock lock(_mutex);
                    _condition.wait(
                        lock,
                        [&] { return _pending.has_value() || _stop; });
                    if (!_pending)
                    {
                        break;
                    }
                    packet = std::move(*_pending);
                    _pending.reset();
                    _condition.notify_all();
                }
                WritePacketToPipe(packet);
            }
        }
        catch (...)
        {
            std::lock_guard lock(_mutex);
            _failure = std::current_exception();
            _pending.reset();
            _stop = true;
            _condition.notify_all();
        }
    }

    void RethrowIfFailed() const
    {
        if (_failure)
        {
            std::rethrow_exception(_failure);
        }
    }

    std::mutex _mutex;
    std::condition_variable _condition;
    std::optional<EncodedPacket> _pending;
    std::exception_ptr _failure;
    bool _stop = false;
    std::thread _thread;
};

class NvEncoder final : public IVideoEncoder
{
public:
    NvEncoder(
        ID3D11Device* device,
        ID3D11Texture2D* inputTexture,
        const Options& options)
        : _inputTexture(inputTexture),
          _frameWidth(options.Width),
          _frameHeight(options.Height),
          _fps(options.Fps),
          _codec(options.Codec),
          _codecGuid(
              options.Codec == VideoCodec::Hevc
                  ? NV_ENC_CODEC_HEVC_GUID
                  : NV_ENC_CODEC_H264_GUID)
    {
        _library = LoadLibraryExW(
            L"nvEncodeAPI64.dll",
            nullptr,
            LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (_library == nullptr)
        {
            ThrowHr(
                "LoadLibraryExW(nvEncodeAPI64.dll)",
                HRESULT_FROM_WIN32(GetLastError()));
        }

        auto createInstance =
            reinterpret_cast<decltype(&NvEncodeAPICreateInstance)>(
                GetProcAddress(_library, "NvEncodeAPICreateInstance"));
        if (createInstance == nullptr)
        {
            throw std::runtime_error(
                "NvEncodeAPICreateInstance was not exported by the NVIDIA driver.");
        }

        auto getMaxSupportedVersion =
            reinterpret_cast<
                decltype(&NvEncodeAPIGetMaxSupportedVersion)>(
                GetProcAddress(
                    _library,
                    "NvEncodeAPIGetMaxSupportedVersion"));
        if (getMaxSupportedVersion == nullptr)
        {
            throw std::runtime_error(
                "NVENC version negotiation is unavailable.");
        }
        uint32_t maximumDriverVersion = 0;
        CheckNv(
            "NvEncodeAPIGetMaxSupportedVersion",
            getMaxSupportedVersion(&maximumDriverVersion));
        if (maximumDriverVersion < NvencMinimumDriverApiVersion)
        {
            uint32_t major = maximumDriverVersion >> 4;
            uint32_t minor = maximumDriverVersion & 0xFU;
            throw std::runtime_error(
                "The NVIDIA driver supports NVENC API "
                + std::to_string(major)
                + "."
                + std::to_string(minor)
                + "; Secondo requires 11.0 or newer.");
        }

        _api.version = NvencStructVersion(
            NV_ENCODE_API_FUNCTION_LIST_VER,
            2U);
        CheckNv("NvEncodeAPICreateInstance", createInstance(&_api));

        NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS session{};
        session.version = NvencStructVersion(
            NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER,
            1U);
        session.device = device;
        session.deviceType = NV_ENC_DEVICE_TYPE_DIRECTX;
        session.apiVersion = NvencCompatibilityApiVersion;
        CheckNv(
            "nvEncOpenEncodeSessionEx",
            _api.nvEncOpenEncodeSessionEx(&session, &_encoder));

        uint32_t codecCount = 0;
        CheckNv(
            "nvEncGetEncodeGUIDCount",
            _api.nvEncGetEncodeGUIDCount(
                _encoder,
                &codecCount));
        std::vector<GUID> codecGuids(codecCount);
        uint32_t returnedCodecCount = 0;
        CheckNv(
            "nvEncGetEncodeGUIDs",
            _api.nvEncGetEncodeGUIDs(
                _encoder,
                codecGuids.data(),
                codecCount,
                &returnedCodecCount));
        const bool codecSupported = std::any_of(
            codecGuids.begin(),
            codecGuids.begin() + returnedCodecCount,
            [&](const GUID& codecGuid)
            {
                return IsEqualGUID(codecGuid, _codecGuid);
            });
        if (!codecSupported)
        {
            throw std::runtime_error(
                _codec == VideoCodec::Hevc
                    ? "The selected NVIDIA GPU does not support HEVC "
                      "hardware encoding."
                    : "The selected NVIDIA GPU does not support H.264 "
                      "hardware encoding.");
        }

        _asyncEvent = CreateEventW(
            nullptr,
            FALSE,
            FALSE,
            nullptr);
        if (_asyncEvent != nullptr)
        {
            NV_ENC_CAPS_PARAM capability{};
            capability.version = NvencStructVersion(
                NV_ENC_CAPS_PARAM_VER,
                1U);
            capability.capsToQuery =
                NV_ENC_CAPS_ASYNC_ENCODE_SUPPORT;
            int supported = 0;
            if (_api.nvEncGetEncodeCaps(
                    _encoder,
                    _codecGuid,
                    &capability,
                    &supported) == NV_ENC_SUCCESS
                && supported != 0)
            {
                _asyncEnabled = true;
            }
            else
            {
                CloseHandle(_asyncEvent);
                _asyncEvent = nullptr;
            }
        }

        NV_ENC_PRESET_CONFIG preset{};
        preset.version = NvencStructVersion(
            NV_ENC_PRESET_CONFIG_VER,
            4U);
        preset.presetCfg.version = NvencStructVersion(
            NV_ENC_CONFIG_VER,
            7U);
        CheckNv(
            "nvEncGetEncodePresetConfigEx",
            _api.nvEncGetEncodePresetConfigEx(
                _encoder,
                _codecGuid,
                NV_ENC_PRESET_P1_GUID,
                NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY,
                &preset));

        _config = preset.presetCfg;
        _config.profileGUID =
            _codec == VideoCodec::Hevc
                ? NV_ENC_HEVC_PROFILE_MAIN_GUID
                : NV_ENC_H264_PROFILE_HIGH_GUID;
        _config.gopLength = NVENC_INFINITE_GOPLENGTH;
        _config.frameIntervalP = 1;
        _config.rcParams.rateControlMode = NV_ENC_PARAMS_RC_CBR;
        _config.rcParams.averageBitRate =
            options.BitrateMbps * 1'000'000U;
        _config.rcParams.maxBitRate =
            options.BitrateMbps * 1'000'000U;
        _config.rcParams.vbvBufferSize = std::max<uint32_t>(
            1,
            _config.rcParams.averageBitRate / options.Fps);
        _config.rcParams.vbvInitialDelay =
            _config.rcParams.vbvBufferSize;
        _config.rcParams.zeroReorderDelay = 1;
        _config.rcParams.enableLookahead = 0;
        _config.rcParams.lowDelayKeyFrameScale = 1;
        _config.rcParams.multiPass = NV_ENC_MULTI_PASS_DISABLED;

        ConfigureCodec();

        _initialize.version = NvencStructVersion(
            NV_ENC_INITIALIZE_PARAMS_VER,
            5U);
        _initialize.encodeGUID = _codecGuid;
        _initialize.presetGUID = NV_ENC_PRESET_P1_GUID;
        _initialize.tuningInfo =
            NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY;
        _initialize.encodeWidth = options.Width;
        _initialize.encodeHeight = options.Height;
        _initialize.darWidth = options.Width;
        _initialize.darHeight = options.Height;
        _initialize.frameRateNum = options.Fps;
        _initialize.frameRateDen = 1;
        _initialize.enablePTD = 1;
        if (_codec == VideoCodec::Hevc)
        {
            _initialize.splitEncodeMode = NV_ENC_SPLIT_AUTO_FORCED_MODE;
        }
        _initialize.enableEncodeAsync = _asyncEnabled ? 1 : 0;
        _initialize.encodeConfig = &_config;
        CheckNv(
            "nvEncInitializeEncoder",
            _api.nvEncInitializeEncoder(
                _encoder,
                &_initialize));

        if (_asyncEnabled)
        {
            NV_ENC_EVENT_PARAMS event{};
            event.version = NvencStructVersion(
                NV_ENC_EVENT_PARAMS_VER,
                1U);
            event.completionEvent = _asyncEvent;
            CheckNv(
                "nvEncRegisterAsyncEvent",
                _api.nvEncRegisterAsyncEvent(_encoder, &event));
        }

        NV_ENC_CREATE_BITSTREAM_BUFFER output{};
        output.version = NvencStructVersion(
            NV_ENC_CREATE_BITSTREAM_BUFFER_VER,
            1U);
        CheckNv(
            "nvEncCreateBitstreamBuffer",
            _api.nvEncCreateBitstreamBuffer(_encoder, &output));
        _bitstream = output.bitstreamBuffer;

        NV_ENC_REGISTER_RESOURCE registration{};
        registration.version = NvencStructVersion(
            NV_ENC_REGISTER_RESOURCE_VER,
            3U);
        registration.resourceType = NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX;
        registration.width = options.Width;
        registration.height = options.Height;
        registration.resourceToRegister = _inputTexture.Get();
        registration.bufferFormat = NV_ENC_BUFFER_FORMAT_NV12;
        registration.bufferUsage = NV_ENC_INPUT_IMAGE;
        CheckNv(
            "nvEncRegisterResource",
            _api.nvEncRegisterResource(_encoder, &registration));
        _registered = registration.registeredResource;
    }

    NvEncoder(const NvEncoder&) = delete;
    NvEncoder& operator=(const NvEncoder&) = delete;

    ~NvEncoder() override
    {
        if (_encoder != nullptr && _registered != nullptr)
        {
            _api.nvEncUnregisterResource(_encoder, _registered);
        }
        if (_encoder != nullptr && _bitstream != nullptr)
        {
            _api.nvEncDestroyBitstreamBuffer(_encoder, _bitstream);
        }
        if (_encoder != nullptr && _asyncEnabled)
        {
            NV_ENC_EVENT_PARAMS event{};
            event.version = NvencStructVersion(
                NV_ENC_EVENT_PARAMS_VER,
                1U);
            event.completionEvent = _asyncEvent;
            _api.nvEncUnregisterAsyncEvent(_encoder, &event);
        }
        if (_encoder != nullptr)
        {
            _api.nvEncDestroyEncoder(_encoder);
        }
        if (_asyncEvent != nullptr)
        {
            CloseHandle(_asyncEvent);
        }
        if (_library != nullptr)
        {
            FreeLibrary(_library);
        }
    }

    struct Result
    {
        const uint8_t* Data = nullptr;
        uint32_t Size = 0;
        bool KeyFrame = false;
        NV_ENC_LOCK_BITSTREAM Lock{};
    };

    EncodedPacket Encode(
        uint64_t frameIndex,
        bool forceIdr) override
    {
        Result result = EncodeLocked(frameIndex, forceIdr);
        EncodedPacket packet;
        try
        {
            packet.Data.assign(
                result.Data,
                result.Data + result.Size);
            packet.KeyFrame = result.KeyFrame;
        }
        catch (...)
        {
            Unlock(result);
            throw;
        }
        Unlock(result);
        return packet;
    }

    void SetBitrateMbps(uint32_t bitrateMbps) override
    {
        if (bitrateMbps == 0
            || bitrateMbps
                > std::numeric_limits<uint32_t>::max()
                    / 1'000'000U)
        {
            throw std::invalid_argument(
                "NVENC received an invalid bitrate.");
        }
        const uint32_t bitrate = bitrateMbps * 1'000'000U;
        if (_config.rcParams.averageBitRate == bitrate)
        {
            return;
        }

        _config.rcParams.averageBitRate = bitrate;
        _config.rcParams.maxBitRate = bitrate;
        _config.rcParams.vbvBufferSize = std::max<uint32_t>(
            1,
            bitrate / _fps);
        _config.rcParams.vbvInitialDelay =
            _config.rcParams.vbvBufferSize;
        _initialize.encodeConfig = &_config;

        NV_ENC_RECONFIGURE_PARAMS reconfigure{};
        reconfigure.version = NvencStructVersion(
            NV_ENC_RECONFIGURE_PARAMS_VER,
            1U);
        reconfigure.reInitEncodeParams = _initialize;
        reconfigure.reInitEncodeParams.encodeConfig = &_config;
        CheckNv(
            "nvEncReconfigureEncoder",
            _api.nvEncReconfigureEncoder(
                _encoder,
                &reconfigure));
    }

private:
    void ConfigureCodec()
    {
        if (_codec == VideoCodec::Hevc)
        {
            auto& hevc = _config.encodeCodecConfig.hevcConfig;
            hevc.idrPeriod = _config.gopLength;
            hevc.repeatSPSPPS = 1;
            hevc.outputAUD = 1;
            hevc.chromaFormatIDC = 1;
            hevc.maxNumRefFramesInDPB = 1;
            hevc.numRefL0 = NV_ENC_NUM_REF_FRAMES_1;
            hevc.hevcVUIParameters.videoSignalTypePresentFlag = 1;
            hevc.hevcVUIParameters.videoFullRangeFlag = 1;
            hevc.hevcVUIParameters.colourDescriptionPresentFlag = 1;
            hevc.hevcVUIParameters.colourPrimaries =
                NV_ENC_VUI_COLOR_PRIMARIES_BT709;
            hevc.hevcVUIParameters.transferCharacteristics =
                NV_ENC_VUI_TRANSFER_CHARACTERISTIC_BT709;
            hevc.hevcVUIParameters.colourMatrix =
                NV_ENC_VUI_MATRIX_COEFFS_BT709;
            hevc.hevcVUIParameters.bitstreamRestrictionFlag = 1;
            return;
        }

        auto& h264 = _config.encodeCodecConfig.h264Config;
        h264.idrPeriod = _config.gopLength;
        h264.repeatSPSPPS = 1;
        h264.outputAUD = 1;
        h264.maxNumRefFrames = 1;
        h264.numRefL0 = NV_ENC_NUM_REF_FRAMES_1;
        h264.h264VUIParameters.videoSignalTypePresentFlag = 1;
        h264.h264VUIParameters.videoFullRangeFlag = 1;
        h264.h264VUIParameters.colourDescriptionPresentFlag = 1;
        h264.h264VUIParameters.colourPrimaries =
            NV_ENC_VUI_COLOR_PRIMARIES_BT709;
        h264.h264VUIParameters.transferCharacteristics =
            NV_ENC_VUI_TRANSFER_CHARACTERISTIC_BT709;
        h264.h264VUIParameters.colourMatrix =
            NV_ENC_VUI_MATRIX_COEFFS_BT709;
        h264.h264VUIParameters.bitstreamRestrictionFlag = 1;
    }

    Result EncodeLocked(uint64_t frameIndex, bool forceIdr)
    {
        NV_ENC_MAP_INPUT_RESOURCE mapped{};
        mapped.version = NvencStructVersion(
            NV_ENC_MAP_INPUT_RESOURCE_VER,
            4U);
        mapped.registeredResource = _registered;
        CheckNv(
            "nvEncMapInputResource",
            _api.nvEncMapInputResource(_encoder, &mapped));
        NV_ENC_PIC_PARAMS picture{};
        picture.version = NvencStructVersion(
            NV_ENC_PIC_PARAMS_VER,
            4U);
        picture.inputWidth = _width();
        picture.inputHeight = _height();
        picture.inputPitch = 0;
        picture.inputBuffer = mapped.mappedResource;
        picture.bufferFmt = mapped.mappedBufferFmt;
        picture.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
        picture.outputBitstream = _bitstream;
        picture.inputTimeStamp = frameIndex;
        picture.completionEvent =
            _asyncEnabled ? _asyncEvent : nullptr;
        if (forceIdr)
        {
            picture.encodePicFlags =
                NV_ENC_PIC_FLAG_FORCEIDR
                | NV_ENC_PIC_FLAG_OUTPUT_SPSPPS;
        }

        NVENCSTATUS encodeStatus =
            _api.nvEncEncodePicture(_encoder, &picture);
        if (encodeStatus != NV_ENC_SUCCESS)
        {
            _api.nvEncUnmapInputResource(
                _encoder,
                mapped.mappedResource);
            CheckNv("nvEncEncodePicture", encodeStatus);
        }

        if (_asyncEnabled)
        {
            DWORD waitResult = WaitForSingleObject(
                _asyncEvent,
                100);
            if (waitResult != WAIT_OBJECT_0)
            {
                _api.nvEncUnmapInputResource(
                    _encoder,
                    mapped.mappedResource);
                if (waitResult == WAIT_TIMEOUT)
                {
                    throw std::runtime_error(
                        "NVENC async completion timed out.");
                }
                ThrowHr(
                    "WaitForSingleObject(NVENC)",
                    HRESULT_FROM_WIN32(GetLastError()));
            }
        }

        NV_ENC_LOCK_BITSTREAM lock{};
        lock.version = NvencStructVersion(
            NV_ENC_LOCK_BITSTREAM_VER,
            1U);
        lock.outputBitstream = _bitstream;
        lock.doNotWait = _asyncEnabled ? 1 : 0;
        NVENCSTATUS lockStatus =
            _api.nvEncLockBitstream(_encoder, &lock);
        _api.nvEncUnmapInputResource(_encoder, mapped.mappedResource);
        CheckNv("nvEncLockBitstream", lockStatus);

        Result result;
        result.Data =
            static_cast<const uint8_t*>(lock.bitstreamBufferPtr);
        result.Size = lock.bitstreamSizeInBytes;
        result.KeyFrame = lock.pictureType == NV_ENC_PIC_TYPE_IDR;
        result.Lock = lock;
        return result;
    }

    void Unlock(const Result& result)
    {
        CheckNv(
            "nvEncUnlockBitstream",
            _api.nvEncUnlockBitstream(
                _encoder,
                result.Lock.outputBitstream));
    }

    uint32_t _width() const noexcept
    {
        return _frameWidth;
    }

    uint32_t _height() const noexcept
    {
        return _frameHeight;
    }

    HMODULE _library = nullptr;
    NV_ENCODE_API_FUNCTION_LIST _api{};
    void* _encoder = nullptr;
    NV_ENC_REGISTERED_PTR _registered = nullptr;
    NV_ENC_OUTPUT_PTR _bitstream = nullptr;
    HANDLE _asyncEvent = nullptr;
    bool _asyncEnabled = false;
    ComPtr<ID3D11Texture2D> _inputTexture;
    uint32_t _frameWidth = 0;
    uint32_t _frameHeight = 0;
    uint32_t _fps = 0;
    VideoCodec _codec = VideoCodec::H264;
    GUID _codecGuid{};
    NV_ENC_CONFIG _config{};
    NV_ENC_INITIALIZE_PARAMS _initialize{};
};

ComPtr<ID3DBlob> CompileCursorShader(
    const char* source,
    const char* entryPoint,
    const char* target)
{
    ComPtr<ID3DBlob> shader;
    ComPtr<ID3DBlob> errors;
    HRESULT result = D3DCompile(
        source,
        std::strlen(source),
        "Secondo.DdaCursor",
        nullptr,
        nullptr,
        entryPoint,
        target,
        D3DCOMPILE_ENABLE_STRICTNESS
            | D3DCOMPILE_OPTIMIZATION_LEVEL3,
        0,
        &shader,
        &errors);
    if (FAILED(result))
    {
        std::string details;
        if (errors)
        {
            details.assign(
                static_cast<const char*>(errors->GetBufferPointer()),
                errors->GetBufferSize());
        }
        if (!details.empty())
        {
            throw std::runtime_error(
                std::string("D3DCompile(cursor) failed: ") + details);
        }
        ThrowHr("D3DCompile(cursor)", result);
    }
    return shader;
}

class DdaCursorCompositor
{
public:
    DdaCursorCompositor(
        ID3D11Device* device,
        ID3D11DeviceContext* context,
        uint32_t width,
        uint32_t height,
        DXGI_MODE_ROTATION rotation,
        const RECT& desktopCoordinates)
        : _device(device),
          _context(context),
          _width(width),
          _height(height),
          _rotation(rotation),
          _desktopCoordinates(desktopCoordinates)
    {
        CreateFrameTextures();
        CreatePipeline();
    }

    DdaCursorCompositor(const DdaCursorCompositor&) = delete;
    DdaCursorCompositor& operator=(const DdaCursorCompositor&) = delete;

    bool ProcessFrame(
        IDXGIOutputDuplication* duplication,
        const DXGI_OUTDUPL_FRAME_INFO& frameInfo,
        IDXGIResource* resource,
        ID3D11Texture2D* outputTexture,
        ID3D11RenderTargetView* outputView)
    {
        if (outputTexture == nullptr || outputView == nullptr)
        {
            throw std::invalid_argument(
                "DDA cursor compositor requires a pooled output texture.");
        }

        const bool cursorUpdated =
            frameInfo.LastMouseUpdateTime.QuadPart != 0
            || frameInfo.PointerShapeBufferSize != 0;
        const bool desktopUpdated =
            frameInfo.LastPresentTime.QuadPart != 0
            || frameInfo.AccumulatedFrames != 0;
        if (frameInfo.PointerShapeBufferSize != 0)
        {
            ReadCursorShape(
                duplication,
                frameInfo.PointerShapeBufferSize);
        }
        if (frameInfo.LastMouseUpdateTime.QuadPart != 0)
        {
            if (frameInfo.PointerPosition.Visible != FALSE)
            {
                _cursorLeft =
                    frameInfo.PointerPosition.Position.x;
                _cursorTop =
                    frameInfo.PointerPosition.Position.y;
                _cursorVisible = true;
            }
            else
            {
                POINT cursorPosition{};
                _cursorVisible =
                    GetCursorPos(&cursorPosition)
                    && cursorPosition.x
                        >= _desktopCoordinates.left
                    && cursorPosition.x
                        < _desktopCoordinates.right
                    && cursorPosition.y
                        >= _desktopCoordinates.top
                    && cursorPosition.y
                        < _desktopCoordinates.bottom;
                if (_cursorVisible)
                {
                    _cursorLeft =
                        cursorPosition.x
                        - _desktopCoordinates.left;
                    _cursorTop =
                        cursorPosition.y
                        - _desktopCoordinates.top;
                }
            }
        }

        if (!desktopUpdated && !cursorUpdated && _haveDesktop)
        {
            return false;
        }

        ComPtr<ID3D11Texture2D> source;
        auto getSource = [&]() -> ID3D11Texture2D*
        {
            if (source)
            {
                return source.Get();
            }
            if (resource == nullptr)
            {
                throw std::runtime_error(
                    "Desktop Duplication returned no desktop texture.");
            }
            CheckHr(
                "IDXGIResource::QueryInterface(ID3D11Texture2D)",
                resource->QueryInterface(IID_PPV_ARGS(&source)));
            ValidateDesktopTexture(source.Get());
            return source.Get();
        };

        const bool compositeCursor =
            _cursorVisible
            && (_cursorAlphaView || _cursorXorView);
        if (desktopUpdated)
        {
            ID3D11Texture2D* desktop = getSource();
            if (!compositeCursor)
            {
                _context->CopyResource(outputTexture, desktop);
                _haveDesktop = false;
                return true;
            }
            _context->CopyResource(
                _desktopTexture.Get(),
                desktop);
            _haveDesktop = true;
        }
        else if (!_haveDesktop)
        {
            ID3D11Texture2D* desktop = getSource();
            if (!compositeCursor)
            {
                _context->CopyResource(outputTexture, desktop);
                return true;
            }
            _context->CopyResource(
                _desktopTexture.Get(),
                desktop);
            _haveDesktop = true;
        }

        _context->CopyResource(
            outputTexture,
            _desktopTexture.Get());
        if (compositeCursor)
        {
            CompositeCursor(outputView);
        }
        return true;
    }

    bool AcquireDesktopForDirectConvert(
        IDXGIOutputDuplication* duplication,
        const DXGI_OUTDUPL_FRAME_INFO& frameInfo,
        IDXGIResource* resource,
        ID3D11Texture2D* stageTexture,
        ID3D11RenderTargetView* stageView,
        ComPtr<ID3D11Texture2D>& directDesktopOut)
    {
        directDesktopOut.Reset();
        if (stageTexture == nullptr || stageView == nullptr)
        {
            throw std::invalid_argument(
                "DDA cursor compositor requires a staging output texture.");
        }

        const bool cursorUpdated =
            frameInfo.LastMouseUpdateTime.QuadPart != 0
            || frameInfo.PointerShapeBufferSize != 0;
        const bool desktopUpdated =
            frameInfo.LastPresentTime.QuadPart != 0
            || frameInfo.AccumulatedFrames != 0;
        if (frameInfo.PointerShapeBufferSize != 0)
        {
            ReadCursorShape(
                duplication,
                frameInfo.PointerShapeBufferSize);
        }
        if (frameInfo.LastMouseUpdateTime.QuadPart != 0)
        {
            if (frameInfo.PointerPosition.Visible != FALSE)
            {
                _cursorLeft =
                    frameInfo.PointerPosition.Position.x;
                _cursorTop =
                    frameInfo.PointerPosition.Position.y;
                _cursorVisible = true;
            }
            else
            {
                POINT cursorPosition{};
                _cursorVisible =
                    GetCursorPos(&cursorPosition)
                    && cursorPosition.x
                        >= _desktopCoordinates.left
                    && cursorPosition.x
                        < _desktopCoordinates.right
                    && cursorPosition.y
                        >= _desktopCoordinates.top
                    && cursorPosition.y
                        < _desktopCoordinates.bottom;
                if (_cursorVisible)
                {
                    _cursorLeft =
                        cursorPosition.x
                        - _desktopCoordinates.left;
                    _cursorTop =
                        cursorPosition.y
                        - _desktopCoordinates.top;
                }
            }
        }

        if (!desktopUpdated && !cursorUpdated && _haveDesktop)
        {
            return false;
        }

        ComPtr<ID3D11Texture2D> source;
        auto getSource = [&]() -> ID3D11Texture2D*
        {
            if (source)
            {
                return source.Get();
            }
            if (resource == nullptr)
            {
                throw std::runtime_error(
                    "Desktop Duplication returned no desktop texture.");
            }
            CheckHr(
                "IDXGIResource::QueryInterface(ID3D11Texture2D)",
                resource->QueryInterface(IID_PPV_ARGS(&source)));
            ValidateDesktopTexture(source.Get());
            return source.Get();
        };

        const bool compositeCursor =
            _cursorVisible
            && (_cursorAlphaView || _cursorXorView);
        if (desktopUpdated)
        {
            ID3D11Texture2D* desktop = getSource();
            if (!compositeCursor)
            {
                directDesktopOut = desktop;
                _haveDesktop = false;
                return true;
            }
            _context->CopyResource(
                _desktopTexture.Get(),
                desktop);
            _haveDesktop = true;
        }
        else if (!_haveDesktop)
        {
            ID3D11Texture2D* desktop = getSource();
            if (!compositeCursor)
            {
                directDesktopOut = desktop;
                return true;
            }
            _context->CopyResource(
                _desktopTexture.Get(),
                desktop);
            _haveDesktop = true;
        }

        if (!compositeCursor)
        {
            directDesktopOut = _desktopTexture;
            return true;
        }

        _context->CopyResource(
            stageTexture,
            _desktopTexture.Get());
        CompositeCursor(stageView);
        return true;
    }

private:
    struct UvTransform
    {
        float OffsetX;
        float OffsetY;
        float ScaleX;
        float ScaleY;
    };

    static constexpr const char* CursorVertexShader = R"(
cbuffer CursorTransform : register(b0)
{
    float4 uvTransform;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

VertexOutput main(uint vertexId : SV_VertexID)
{
    float2 corner = float2(
        (vertexId << 1) & 2,
        vertexId & 2);
    VertexOutput output;
    output.Position = float4(
        corner.x * 2.0f - 1.0f,
        1.0f - corner.y * 2.0f,
        0.0f,
        1.0f);
    output.TexCoord =
        uvTransform.xy + corner * uvTransform.zw;
    return output;
}
)";

    static constexpr const char* CursorPixelShader = R"(
Texture2D cursorTexture : register(t0);
SamplerState cursorSampler : register(s0);

float4 main(float4 position : SV_Position, float2 texCoord : TEXCOORD0)
    : SV_Target
{
    return cursorTexture.Sample(cursorSampler, texCoord);
}
)";

    void CreateFrameTextures()
    {
        D3D11_TEXTURE2D_DESC description{};
        description.Width = _width;
        description.Height = _height;
        description.MipLevels = 1;
        description.ArraySize = 1;
        description.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        description.SampleDesc.Count = 1;
        description.Usage = D3D11_USAGE_DEFAULT;
        description.BindFlags = 0;

        CheckHr(
            "ID3D11Device::CreateTexture2D(DDA desktop)",
            _device->CreateTexture2D(
                &description,
                nullptr,
                &_desktopTexture));
    }

    void CreatePipeline()
    {
        ComPtr<ID3DBlob> vertexShader = CompileCursorShader(
            CursorVertexShader,
            "main",
            "vs_5_0");
        CheckHr(
            "ID3D11Device::CreateVertexShader(DDA cursor)",
            _device->CreateVertexShader(
                vertexShader->GetBufferPointer(),
                vertexShader->GetBufferSize(),
                nullptr,
                &_vertexShader));

        ComPtr<ID3DBlob> pixelShader = CompileCursorShader(
            CursorPixelShader,
            "main",
            "ps_5_0");
        CheckHr(
            "ID3D11Device::CreatePixelShader(DDA cursor)",
            _device->CreatePixelShader(
                pixelShader->GetBufferPointer(),
                pixelShader->GetBufferSize(),
                nullptr,
                &_pixelShader));

        D3D11_BUFFER_DESC transform{};
        transform.ByteWidth = sizeof(UvTransform);
        transform.Usage = D3D11_USAGE_DEFAULT;
        transform.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        CheckHr(
            "ID3D11Device::CreateBuffer(DDA cursor transform)",
            _device->CreateBuffer(
                &transform,
                nullptr,
                &_transformBuffer));

        D3D11_SAMPLER_DESC sampler{};
        sampler.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        sampler.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampler.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampler.ComparisonFunc = D3D11_COMPARISON_NEVER;
        sampler.MinLOD = 0.0f;
        sampler.MaxLOD = D3D11_FLOAT32_MAX;
        CheckHr(
            "ID3D11Device::CreateSamplerState(DDA cursor)",
            _device->CreateSamplerState(
                &sampler,
                &_sampler));

        D3D11_BLEND_DESC alphaBlend{};
        auto& alphaTarget = alphaBlend.RenderTarget[0];
        alphaTarget.BlendEnable = TRUE;
        alphaTarget.SrcBlend = D3D11_BLEND_SRC_ALPHA;
        alphaTarget.DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
        alphaTarget.BlendOp = D3D11_BLEND_OP_ADD;
        alphaTarget.SrcBlendAlpha = D3D11_BLEND_ONE;
        alphaTarget.DestBlendAlpha = D3D11_BLEND_ZERO;
        alphaTarget.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        alphaTarget.RenderTargetWriteMask =
            static_cast<UINT8>(
                D3D11_COLOR_WRITE_ENABLE_RED
                | D3D11_COLOR_WRITE_ENABLE_GREEN
                | D3D11_COLOR_WRITE_ENABLE_BLUE);
        CheckHr(
            "ID3D11Device::CreateBlendState(DDA cursor alpha)",
            _device->CreateBlendState(
                &alphaBlend,
                &_alphaBlend));

        D3D11_BLEND_DESC xorBlend{};
        auto& xorTarget = xorBlend.RenderTarget[0];
        xorTarget.BlendEnable = TRUE;
        xorTarget.SrcBlend = D3D11_BLEND_INV_DEST_COLOR;
        xorTarget.DestBlend = D3D11_BLEND_INV_SRC_COLOR;
        xorTarget.BlendOp = D3D11_BLEND_OP_ADD;
        xorTarget.SrcBlendAlpha = D3D11_BLEND_ONE;
        xorTarget.DestBlendAlpha = D3D11_BLEND_ZERO;
        xorTarget.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        xorTarget.RenderTargetWriteMask =
            static_cast<UINT8>(
                D3D11_COLOR_WRITE_ENABLE_RED
                | D3D11_COLOR_WRITE_ENABLE_GREEN
                | D3D11_COLOR_WRITE_ENABLE_BLUE);
        CheckHr(
            "ID3D11Device::CreateBlendState(DDA cursor XOR)",
            _device->CreateBlendState(
                &xorBlend,
                &_xorBlend));
    }

    void ReadCursorShape(
        IDXGIOutputDuplication* duplication,
        UINT initialSize)
    {
        std::vector<uint8_t> bytes(initialSize);
        DXGI_OUTDUPL_POINTER_SHAPE_INFO shape{};
        UINT requiredSize = 0;
        HRESULT result = duplication->GetFramePointerShape(
            initialSize,
            bytes.data(),
            &requiredSize,
            &shape);
        if (result == DXGI_ERROR_MORE_DATA
            && requiredSize > initialSize)
        {
            bytes.resize(requiredSize);
            result = duplication->GetFramePointerShape(
                requiredSize,
                bytes.data(),
                &requiredSize,
                &shape);
        }
        CheckHr(
            "IDXGIOutputDuplication::GetFramePointerShape",
            result);
        bytes.resize(requiredSize);
        UpdateCursorTextures(bytes, shape);
    }

    void UpdateCursorTextures(
        const std::vector<uint8_t>& bytes,
        const DXGI_OUTDUPL_POINTER_SHAPE_INFO& shape)
    {
        if (shape.Width == 0 || shape.Height == 0)
        {
            _cursorAlphaView.Reset();
            _cursorXorView.Reset();
            return;
        }

        const bool monochrome =
            shape.Type
            == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME;
        if (monochrome && (shape.Height & 1U) != 0)
        {
            throw std::runtime_error(
                "DDA returned an invalid monochrome cursor height.");
        }
        const UINT sourceHeight =
            monochrome ? shape.Height / 2U : shape.Height;
        if (sourceHeight == 0)
        {
            throw std::runtime_error(
                "DDA returned an empty cursor shape.");
        }

        const uint64_t byteCount =
            static_cast<uint64_t>(shape.Pitch)
            * static_cast<uint64_t>(shape.Height);
        if (byteCount > bytes.size())
        {
            throw std::runtime_error(
                "DDA cursor shape buffer is smaller than its metadata.");
        }
        if (!monochrome
            && shape.Pitch
                < static_cast<uint64_t>(shape.Width) * 4ULL)
        {
            throw std::runtime_error(
                "DDA color cursor pitch is too small.");
        }
        if (monochrome
            && shape.Pitch < (shape.Width + 7U) / 8U)
        {
            throw std::runtime_error(
                "DDA monochrome cursor pitch is too small.");
        }
        if (sourceHeight
            > std::numeric_limits<size_t>::max() / shape.Width)
        {
            throw std::runtime_error(
                "DDA cursor dimensions are too large.");
        }

        const size_t pixelCount =
            static_cast<size_t>(shape.Width)
            * static_cast<size_t>(sourceHeight);
        std::vector<uint32_t> alphaPixels(pixelCount, 0);
        std::vector<uint32_t> xorPixels(pixelCount, 0);

        switch (shape.Type)
        {
            case DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR:
                ReadColorCursor(
                    bytes,
                    shape,
                    sourceHeight,
                    false,
                    alphaPixels,
                    xorPixels);
                break;
            case DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR:
                ReadColorCursor(
                    bytes,
                    shape,
                    sourceHeight,
                    true,
                    alphaPixels,
                    xorPixels);
                break;
            case DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME:
                ReadMonochromeCursor(
                    bytes,
                    shape,
                    sourceHeight,
                    alphaPixels,
                    xorPixels);
                break;
            default:
                throw std::runtime_error(
                    "DDA returned an unsupported cursor shape type.");
        }

        UINT textureWidth = shape.Width;
        UINT textureHeight = sourceHeight;
        alphaPixels = RotatePixels(
            alphaPixels,
            shape.Width,
            sourceHeight,
            textureWidth,
            textureHeight);
        UINT xorWidth = shape.Width;
        UINT xorHeight = sourceHeight;
        xorPixels = RotatePixels(
            xorPixels,
            shape.Width,
            sourceHeight,
            xorWidth,
            xorHeight);
        if (textureWidth != xorWidth
            || textureHeight != xorHeight)
        {
            throw std::runtime_error(
                "DDA cursor rotation produced mismatched textures.");
        }

        _cursorSourceWidth = shape.Width;
        _cursorSourceHeight = sourceHeight;
        _cursorTextureWidth = textureWidth;
        _cursorTextureHeight = textureHeight;
        CreateCursorView(
            alphaPixels,
            textureWidth,
            textureHeight,
            false,
            _cursorAlphaView);
        CreateCursorView(
            xorPixels,
            textureWidth,
            textureHeight,
            true,
            _cursorXorView);

    }

    static void ReadColorCursor(
        const std::vector<uint8_t>& bytes,
        const DXGI_OUTDUPL_POINTER_SHAPE_INFO& shape,
        UINT height,
        bool masked,
        std::vector<uint32_t>& alphaPixels,
        std::vector<uint32_t>& xorPixels)
    {
        for (UINT y = 0; y < height; ++y)
        {
            for (UINT x = 0; x < shape.Width; ++x)
            {
                uint32_t pixel = 0;
                const size_t sourceOffset =
                    static_cast<size_t>(y) * shape.Pitch
                    + static_cast<size_t>(x) * 4U;
                std::memcpy(
                    &pixel,
                    bytes.data() + sourceOffset,
                    sizeof(pixel));
                const size_t outputOffset =
                    static_cast<size_t>(y) * shape.Width + x;
                if (!masked)
                {
                    alphaPixels[outputOffset] = pixel;
                    continue;
                }

                const uint8_t alpha =
                    static_cast<uint8_t>(pixel >> 24);
                if (alpha == 0)
                {
                    alphaPixels[outputOffset] =
                        pixel | 0xFF000000U;
                }
                else if (alpha == 0xFF)
                {
                    xorPixels[outputOffset] = pixel;
                }
                else
                {
                    alphaPixels[outputOffset] = pixel;
                }
            }
        }
    }

    static void ReadMonochromeCursor(
        const std::vector<uint8_t>& bytes,
        const DXGI_OUTDUPL_POINTER_SHAPE_INFO& shape,
        UINT height,
        std::vector<uint32_t>& alphaPixels,
        std::vector<uint32_t>& xorPixels)
    {
        for (UINT y = 0; y < height; ++y)
        {
            const size_t andRow =
                static_cast<size_t>(y) * shape.Pitch;
            const size_t xorRow =
                static_cast<size_t>(y + height) * shape.Pitch;
            for (UINT x = 0; x < shape.Width; ++x)
            {
                const uint8_t bit =
                    static_cast<uint8_t>(0x80U >> (x & 7U));
                const bool andSet =
                    (bytes[andRow + x / 8U] & bit) != 0;
                const bool xorSet =
                    (bytes[xorRow + x / 8U] & bit) != 0;
                const size_t outputOffset =
                    static_cast<size_t>(y) * shape.Width + x;

                if (!andSet && !xorSet)
                {
                    alphaPixels[outputOffset] = 0xFF000000U;
                }
                else if (!andSet && xorSet)
                {
                    alphaPixels[outputOffset] = 0xFFFFFFFFU;
                }
                else if (andSet && xorSet)
                {
                    xorPixels[outputOffset] = 0xFFFFFFFFU;
                }
            }
        }
    }

    std::vector<uint32_t> RotatePixels(
        const std::vector<uint32_t>& source,
        UINT width,
        UINT height,
        UINT& outputWidth,
        UINT& outputHeight) const
    {
        if (_rotation == DXGI_MODE_ROTATION_UNSPECIFIED
            || _rotation == DXGI_MODE_ROTATION_IDENTITY)
        {
            outputWidth = width;
            outputHeight = height;
            return source;
        }

        outputWidth =
            _rotation == DXGI_MODE_ROTATION_ROTATE180
                ? width
                : height;
        outputHeight =
            _rotation == DXGI_MODE_ROTATION_ROTATE180
                ? height
                : width;
        std::vector<uint32_t> rotated(source.size());
        for (UINT y = 0; y < height; ++y)
        {
            for (UINT x = 0; x < width; ++x)
            {
                UINT destinationX = 0;
                UINT destinationY = 0;
                switch (_rotation)
                {
                    case DXGI_MODE_ROTATION_ROTATE90:
                        destinationX = y;
                        destinationY = width - 1U - x;
                        break;
                    case DXGI_MODE_ROTATION_ROTATE180:
                        destinationX = width - 1U - x;
                        destinationY = height - 1U - y;
                        break;
                    case DXGI_MODE_ROTATION_ROTATE270:
                        destinationX = height - 1U - y;
                        destinationY = x;
                        break;
                    default:
                        throw std::runtime_error(
                            "DDA returned an unsupported display rotation.");
                }
                rotated[
                    static_cast<size_t>(destinationY) * outputWidth
                    + destinationX] =
                    source[static_cast<size_t>(y) * width + x];
            }
        }
        return rotated;
    }

    void CreateCursorView(
        const std::vector<uint32_t>& pixels,
        UINT width,
        UINT height,
        bool xorTexture,
        ComPtr<ID3D11ShaderResourceView>& view)
    {
        const bool contributes = std::any_of(
            pixels.begin(),
            pixels.end(),
            [xorTexture](uint32_t pixel)
            {
                return xorTexture
                    ? (pixel & 0x00FFFFFFU) != 0
                    : (pixel & 0xFF000000U) != 0;
            });
        if (!contributes)
        {
            view.Reset();
            return;
        }

        D3D11_TEXTURE2D_DESC description{};
        description.Width = width;
        description.Height = height;
        description.MipLevels = 1;
        description.ArraySize = 1;
        description.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        description.SampleDesc.Count = 1;
        description.Usage = D3D11_USAGE_IMMUTABLE;
        description.BindFlags = D3D11_BIND_SHADER_RESOURCE;

        D3D11_SUBRESOURCE_DATA initial{};
        initial.pSysMem = pixels.data();
        initial.SysMemPitch = width * sizeof(uint32_t);

        ComPtr<ID3D11Texture2D> texture;
        CheckHr(
            "ID3D11Device::CreateTexture2D(DDA cursor shape)",
            _device->CreateTexture2D(
                &description,
                &initial,
                &texture));
        CheckHr(
            "ID3D11Device::CreateShaderResourceView(DDA cursor shape)",
            _device->CreateShaderResourceView(
                texture.Get(),
                nullptr,
                &view));
    }

    void CompositeCursor(ID3D11RenderTargetView* outputView)
    {
        if (!SetCursorViewport())
        {
            return;
        }

        ID3D11RenderTargetView* target = outputView;
        _context->OMSetRenderTargets(1, &target, nullptr);
        _context->IASetInputLayout(nullptr);
        _context->IASetPrimitiveTopology(
            D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        _context->VSSetShader(
            _vertexShader.Get(),
            nullptr,
            0);
        ID3D11Buffer* transform = _transformBuffer.Get();
        _context->VSSetConstantBuffers(0, 1, &transform);
        _context->PSSetShader(
            _pixelShader.Get(),
            nullptr,
            0);
        ID3D11SamplerState* sampler = _sampler.Get();
        _context->PSSetSamplers(0, 1, &sampler);

        DrawCursorTexture(
            _cursorAlphaView.Get(),
            _alphaBlend.Get());
        DrawCursorTexture(
            _cursorXorView.Get(),
            _xorBlend.Get());

        ID3D11ShaderResourceView* emptyResource = nullptr;
        _context->PSSetShaderResources(
            0,
            1,
            &emptyResource);
        ID3D11RenderTargetView* emptyTarget = nullptr;
        _context->OMSetRenderTargets(
            1,
            &emptyTarget,
            nullptr);
        _context->OMSetBlendState(
            nullptr,
            nullptr,
            0xFFFFFFFFU);
    }

    bool SetCursorViewport()
    {
        int64_t left = _cursorLeft;
        int64_t top = _cursorTop;
        switch (_rotation)
        {
            case DXGI_MODE_ROTATION_UNSPECIFIED:
            case DXGI_MODE_ROTATION_IDENTITY:
                break;
            case DXGI_MODE_ROTATION_ROTATE90:
                left = _cursorTop;
                top =
                    static_cast<int64_t>(_width)
                    - _cursorSourceWidth
                    - _cursorLeft;
                break;
            case DXGI_MODE_ROTATION_ROTATE180:
                left =
                    static_cast<int64_t>(_width)
                    - _cursorSourceWidth
                    - _cursorLeft;
                top =
                    static_cast<int64_t>(_height)
                    - _cursorSourceHeight
                    - _cursorTop;
                break;
            case DXGI_MODE_ROTATION_ROTATE270:
                left =
                    static_cast<int64_t>(_height)
                    - _cursorSourceHeight
                    - _cursorTop;
                top = _cursorLeft;
                break;
            default:
                return false;
        }

        const int64_t right =
            left + _cursorTextureWidth;
        const int64_t bottom =
            top + _cursorTextureHeight;
        const int64_t clippedLeft = std::max<int64_t>(0, left);
        const int64_t clippedTop = std::max<int64_t>(0, top);
        const int64_t clippedRight = std::min<int64_t>(
            _width,
            right);
        const int64_t clippedBottom = std::min<int64_t>(
            _height,
            bottom);
        if (clippedRight <= clippedLeft
            || clippedBottom <= clippedTop)
        {
            return false;
        }

        D3D11_VIEWPORT viewport{};
        viewport.TopLeftX = static_cast<float>(clippedLeft);
        viewport.TopLeftY = static_cast<float>(clippedTop);
        viewport.Width =
            static_cast<float>(clippedRight - clippedLeft);
        viewport.Height =
            static_cast<float>(clippedBottom - clippedTop);
        viewport.MinDepth = 0.0f;
        viewport.MaxDepth = 1.0f;
        _context->RSSetViewports(1, &viewport);

        UvTransform transform{};
        transform.OffsetX =
            static_cast<float>(clippedLeft - left)
            / _cursorTextureWidth;
        transform.OffsetY =
            static_cast<float>(clippedTop - top)
            / _cursorTextureHeight;
        transform.ScaleX =
            static_cast<float>(clippedRight - clippedLeft)
            / _cursorTextureWidth;
        transform.ScaleY =
            static_cast<float>(clippedBottom - clippedTop)
            / _cursorTextureHeight;
        _context->UpdateSubresource(
            _transformBuffer.Get(),
            0,
            nullptr,
            &transform,
            0,
            0);
        return true;
    }

    void DrawCursorTexture(
        ID3D11ShaderResourceView* view,
        ID3D11BlendState* blend)
    {
        if (view == nullptr)
        {
            return;
        }
        _context->OMSetBlendState(
            blend,
            nullptr,
            0xFFFFFFFFU);
        _context->PSSetShaderResources(0, 1, &view);
        _context->Draw(3, 0);
    }

    void ValidateDesktopTexture(ID3D11Texture2D* texture) const
    {
        D3D11_TEXTURE2D_DESC description{};
        texture->GetDesc(&description);
        if (description.Width != _width
            || description.Height != _height
            || description.Format
                != DXGI_FORMAT_B8G8R8A8_UNORM)
        {
            throw std::runtime_error(
                "Desktop Duplication returned an unexpected texture.");
        }
    }

    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11DeviceContext> _context;
    uint32_t _width;
    uint32_t _height;
    DXGI_MODE_ROTATION _rotation;
    RECT _desktopCoordinates;

    ComPtr<ID3D11Texture2D> _desktopTexture;
    ComPtr<ID3D11VertexShader> _vertexShader;
    ComPtr<ID3D11PixelShader> _pixelShader;
    ComPtr<ID3D11Buffer> _transformBuffer;
    ComPtr<ID3D11SamplerState> _sampler;
    ComPtr<ID3D11BlendState> _alphaBlend;
    ComPtr<ID3D11BlendState> _xorBlend;
    ComPtr<ID3D11ShaderResourceView> _cursorAlphaView;
    ComPtr<ID3D11ShaderResourceView> _cursorXorView;

    bool _haveDesktop = false;
    bool _cursorVisible = false;
    LONG _cursorLeft = 0;
    LONG _cursorTop = 0;
    UINT _cursorSourceWidth = 0;
    UINT _cursorSourceHeight = 0;
    UINT _cursorTextureWidth = 0;
    UINT _cursorTextureHeight = 0;
};

struct CaptureControlState
{
    std::atomic<uint32_t> RequestedBitrate;
    std::atomic<int32_t> RequestedRatePpm;

    explicit CaptureControlState(uint32_t initialBitrate)
        : RequestedBitrate(initialBitrate),
          RequestedRatePpm(0)
    {
    }
};

class CapturePipeline
{
public:
    CapturePipeline(
        const Options& options,
        std::shared_ptr<CaptureControlState> control)
        : _options(options),
          _control(std::move(control)),
          _monitor(FindMonitor(options.MonitorDevicePath))
    {
        if (!_options.KeyFrameEventName.empty())
        {
            _keyFrameEvent = OpenEventW(
                SYNCHRONIZE,
                FALSE,
                _options.KeyFrameEventName.c_str());
            if (_keyFrameEvent == nullptr)
            {
                ThrowHr(
                    "OpenEventW(key-frame request)",
                    HRESULT_FROM_WIN32(GetLastError()));
            }
        }
        CreateCaptureDevice();
        CreateDesktopDuplication();
        CreateVideoProcessor();
        CreateEncoder();
    }

    ~CapturePipeline()
    {
        StopCaptureWorker();
        ReleaseDesktopDuplicationFrame();
        if (_keyFrameEvent != nullptr)
        {
            CloseHandle(_keyFrameEvent);
        }
    }

    int Run()
    {
        SetThreadPriority(
            GetCurrentThread(),
            THREAD_PRIORITY_ABOVE_NORMAL);

        uint64_t totalFrames = 0;
        OutputWriter outputWriter;
        StartCaptureWorker();

        try
        {
            for (;;)
            {
                if (RecoverCaptureWorkerIfNeeded())
                {
                    continue;
                }

                const int64_t waitStarted = Ticks();
                std::optional<size_t> surfaceIndex =
                    WaitForLatestCaptureSurface();
                const int64_t waitTicks = Ticks() - waitStarted;
                if (!surfaceIndex)
                {
                    if (RecoverCaptureWorkerIfNeeded())
                    {
                        continue;
                    }
                    continue;
                }

                int64_t convertTicks = 0;
                ID3D11Texture2D* directNv12Texture = nullptr;
                bool surfaceReleased = false;
                auto releaseSurface = [&]() noexcept
                {
                    if (!surfaceReleased)
                    {
                        ReleaseCaptureSurface(*surfaceIndex);
                        surfaceReleased = true;
                    }
                };
                if (_directNv12CaptureMode)
                {
                    const CaptureSurface& surface =
                        _captureSurfaces[*surfaceIndex];
                    convertTicks = surface.ConvertTicks;
                    if (_activeEncoder == EncoderKind::Vpl)
                    {
                        directNv12Texture = surface.DirectNv12Texture.Get();
                    }
                    else
                    {
                        const int64_t copyStarted = Ticks();
                        _encodeContext->CopyResource(
                            _nv12Texture.Get(),
                            surface.DirectNv12Texture.Get());
                        convertTicks += Ticks() - copyStarted;
                        releaseSurface();
                    }
                }
                else
                {
                    const int64_t convertStarted = Ticks();
                    try
                    {
                        Convert(_captureSurfaces[*surfaceIndex]);
                    }
                    catch (...)
                    {
                        releaseSurface();
                        throw;
                    }
                    convertTicks = Ticks() - convertStarted;
                    releaseSurface();
                }

                if (_directNv12CaptureMode)
                {
                    std::lock_guard gpuLock(_intelDirectGpuMutex);
                    ApplyRequestedBitrate();
                }
                else
                {
                    ApplyRequestedBitrate();
                }
                EncodedPacket packet;
                const bool keyFrame =
                    _encoderNeedsKeyFrame
                    || ConsumeKeyFrameRequest()
                    || totalFrames == 0
                    || (_activeEncoder != EncoderKind::Vpl
                        && totalFrames % (_options.Fps * 2ULL) == 0);
                const int64_t encodeStarted = Ticks();
                try
                {
                    if (directNv12Texture != nullptr)
                    {
                        std::lock_guard gpuLock(_intelDirectGpuMutex);
                        packet = _encoder->EncodeTexture(
                            directNv12Texture,
                            totalFrames,
                            keyFrame);
                    }
                    else
                    {
                        packet = _encoder->Encode(totalFrames, keyFrame);
                    }
                }
                catch (const std::exception& error)
                {
                    releaseSurface();
                    std::fprintf(
                        stderr,
                        "encoder %s failed, falling back: %s\n",
                        EncoderName(_activeEncoder),
                        error.what());
                    _failedEncoders.insert(_activeEncoder);
                    CreateEncoder();
                    continue;
                }
                catch (...)
                {
                    releaseSurface();
                    throw;
                }
                releaseSurface();
                _encoderNeedsKeyFrame = false;
                ReportEncode(
                    waitTicks,
                    convertTicks,
                    Ticks() - encodeStarted,
                    keyFrame,
                    packet.Data.size());
                if (!packet.Data.empty())
                {
                    outputWriter.Submit(std::move(packet));
                }

                ++totalFrames;
            }
        }
        catch (...)
        {
            StopCaptureWorker();
            throw;
        }
    }

private:
    static constexpr size_t CaptureSurfaceCount = 3;

    static int64_t Ticks()
    {
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        return now.QuadPart;
    }

    static double TickFrequency()
    {
        static const double frequency = [] {
            LARGE_INTEGER value{};
            QueryPerformanceFrequency(&value);
            return static_cast<double>(value.QuadPart);
        }();
        return frequency;
    }

    void ReportEncode(
        int64_t waitTicks,
        int64_t convertTicks,
        int64_t encodeTicks,
        bool keyFrame,
        size_t bytes)
    {
        const double tickFrequency = TickFrequency();
        const double waitMilliseconds =
            waitTicks * 1000.0 / tickFrequency;
        const double convertMilliseconds =
            convertTicks * 1000.0 / tickFrequency;
        const double encodeMilliseconds =
            encodeTicks * 1000.0 / tickFrequency;
        _waitSamples.push_back(waitMilliseconds);
        _convertSamples.push_back(convertMilliseconds);
        _encodeSamples.push_back(encodeMilliseconds);
        _encodeBytes += bytes;
        if (keyFrame)
        {
            ++_encodeKeyFrames;
            _encodeKeyFrameMs =
                std::max(_encodeKeyFrameMs, encodeMilliseconds);
        }
        const int64_t now = Ticks();
        if (_encodeReported == 0)
        {
            _encodeReported = now;
            return;
        }
        if (now - _encodeReported < static_cast<int64_t>(tickFrequency))
        {
            return;
        }
        _encodeReported = now;
        std::vector<double> sorted = _encodeSamples;
        std::sort(sorted.begin(), sorted.end());
        const double total = std::accumulate(
            sorted.begin(),
            sorted.end(),
            0.0);
        const size_t index = sorted.empty()
            ? 0
            : static_cast<size_t>(
                std::ceil((sorted.size() - 1) * 0.95));

        std::vector<double> sortedConvert = _convertSamples;
        std::sort(sortedConvert.begin(), sortedConvert.end());
        const double totalConvert = std::accumulate(
            sortedConvert.begin(),
            sortedConvert.end(),
            0.0);
        const size_t convertIndex = sortedConvert.empty()
            ? 0
            : static_cast<size_t>(
                std::ceil((sortedConvert.size() - 1) * 0.95));

        const double totalWait = std::accumulate(
            _waitSamples.begin(),
            _waitSamples.end(),
            0.0);
        const uint64_t noFrames = _captureNoFrames.exchange(
            0,
            std::memory_order_relaxed);
        const uint64_t recycled = _captureRecycled.exchange(
            0,
            std::memory_order_relaxed);

        std::fprintf(
            stderr,
            "stats encode frames=%zu avg=%.2f p95=%.2f max=%.2f "
            "convAvg=%.2f convP95=%.2f convMax=%.2f "
            "waitAvg=%.2f noFrame=%llu drop=%llu "
            "idr=%zu idrMax=%.2f kbytes=%zu ratePpm=%d\n",
            sorted.size(),
            sorted.empty() ? 0.0 : total / sorted.size(),
            sorted.empty() ? 0.0 : sorted[index],
            sorted.empty() ? 0.0 : sorted.back(),
            sortedConvert.empty()
                ? 0.0
                : totalConvert / sortedConvert.size(),
            sortedConvert.empty() ? 0.0 : sortedConvert[convertIndex],
            sortedConvert.empty() ? 0.0 : sortedConvert.back(),
            _waitSamples.empty() ? 0.0 : totalWait / _waitSamples.size(),
            static_cast<unsigned long long>(noFrames),
            static_cast<unsigned long long>(recycled),
            _encodeKeyFrames,
            _encodeKeyFrameMs,
            _encodeBytes / 1024,
            _control->RequestedRatePpm.load(std::memory_order_relaxed));
        std::fflush(stderr);
        _waitSamples.clear();
        _encodeSamples.clear();
        _convertSamples.clear();
        _encodeKeyFrames = 0;
        _encodeKeyFrameMs = 0.0;
        _encodeBytes = 0;
    }

    std::vector<double> _waitSamples;
    std::vector<double> _encodeSamples;
    std::vector<double> _convertSamples;
    std::atomic<uint64_t> _captureNoFrames{0};
    std::atomic<uint64_t> _captureRecycled{0};
    size_t _encodeKeyFrames = 0;
    size_t _encodeBytes = 0;
    double _encodeKeyFrameMs = 0.0;
    int64_t _encodeReported = 0;

    void ApplyRequestedBitrate()
    {
        const uint32_t requested =
            _control->RequestedBitrate.load(std::memory_order_relaxed);
        if (requested == 0 || requested == _options.BitrateMbps)
        {
            return;
        }
        try
        {
            _encoder->SetBitrateMbps(requested);
            _options.BitrateMbps = requested;
        }
        catch (const std::exception& error)
        {
            std::fprintf(
                stderr,
                "encoder %s bitrate change to %u Mbps failed: %s\n",
                EncoderName(_activeEncoder),
                requested,
                error.what());
            std::fflush(stderr);
            _control->RequestedBitrate.store(
                _options.BitrateMbps,
                std::memory_order_relaxed);
        }
    }

    bool ConsumeKeyFrameRequest() const noexcept
    {
        return _keyFrameEvent != nullptr
            && WaitForSingleObject(_keyFrameEvent, 0)
                == WAIT_OBJECT_0;
    }

    struct CaptureSurface
    {
        ComPtr<ID3D11Texture2D> CaptureTexture;
        ComPtr<ID3D11RenderTargetView> CaptureRenderTargetView;
        ComPtr<IDXGIKeyedMutex> CaptureMutex;
        ComPtr<ID3D11Texture2D> EncodeTexture;
        ComPtr<ID3D11VideoProcessorInputView> VideoInputView;
        ComPtr<IDXGIKeyedMutex> EncodeMutex;
        ComPtr<ID3D11Texture2D> DirectNv12Texture;
        ComPtr<ID3D11VideoProcessorOutputView> DirectNv12OutputView;
        int64_t ConvertTicks = 0;
    };

    enum class EncoderKind
    {
        Nvenc,
        Vpl,
        Amf,
        MediaFoundation,
    };

    enum class CaptureAcquireResult
    {
        Timeout,
        NoFrame,
        Frame,
        Reinitialize,
    };

    static bool IsRecoverableCaptureError(HRESULT result) noexcept
    {
        switch (result)
        {
        case DXGI_ERROR_ACCESS_LOST:
        case DXGI_ERROR_ACCESS_DENIED:
        case DXGI_ERROR_INVALID_CALL:
        case DXGI_ERROR_DEVICE_REMOVED:
        case DXGI_ERROR_DEVICE_RESET:
        case DXGI_ERROR_DEVICE_HUNG:
        case DXGI_ERROR_NOT_CURRENTLY_AVAILABLE:
        case DXGI_ERROR_SESSION_DISCONNECTED:
        case E_OUTOFMEMORY:
        case static_cast<HRESULT>(WAIT_ABANDONED):
            return true;
        default:
            return false;
        }
    }

    void StartCaptureWorker()
    {
        if (_captureThread.joinable())
        {
            throw std::logic_error(
                "The capture worker is already running.");
        }
        {
            std::lock_guard lock(_captureQueueMutex);
            _captureStop = false;
            _captureReinitialize = false;
            _captureFailure = nullptr;
        }
        _captureThread = std::thread([this]
        {
            CaptureWorker();
        });
    }

    void StopCaptureWorker() noexcept
    {
        {
            std::lock_guard lock(_captureQueueMutex);
            _captureStop = true;
        }
        _captureQueueCondition.notify_all();
        if (_captureThread.joinable())
        {
            _captureThread.join();
        }
    }

    bool CaptureStopRequested()
    {
        std::lock_guard lock(_captureQueueMutex);
        return _captureStop;
    }

    std::optional<size_t> AcquireFreeCaptureSurface()
    {
        std::unique_lock lock(_captureQueueMutex);
        _captureQueueCondition.wait(
            lock,
            [&]
            {
                return _captureStop
                    || !_freeCaptureSurfaces.empty();
            });
        if (_captureStop)
        {
            return std::nullopt;
        }
        size_t index = _freeCaptureSurfaces.back();
        _freeCaptureSurfaces.pop_back();
        return index;
    }

    void ReleaseCaptureSurface(size_t index) noexcept
    {
        {
            std::lock_guard lock(_captureQueueMutex);
            _freeCaptureSurfaces.push_back(index);
        }
        _captureQueueCondition.notify_all();
    }

    void RecyclePublishedCaptureSurface(size_t index)
    {
        CaptureSurface& surface = _captureSurfaces[index];
        if (surface.CaptureMutex)
        {
            CheckHr(
                "IDXGIKeyedMutex::AcquireSync(recycle)",
                surface.CaptureMutex->AcquireSync(1, INFINITE));
            CheckHr(
                "IDXGIKeyedMutex::ReleaseSync(recycle)",
                surface.CaptureMutex->ReleaseSync(0));
        }
        ReleaseCaptureSurface(index);
    }

    void PublishCaptureSurface(size_t index)
    {
        std::optional<size_t> recycle;
        {
            std::lock_guard lock(_captureQueueMutex);
            if (_captureStop)
            {
                recycle = index;
            }
            else
            {
                if (_latestCaptureSurface)
                {
                    recycle = *_latestCaptureSurface;
                    _captureRecycled.fetch_add(1, std::memory_order_relaxed);
                }
                _latestCaptureSurface = index;
            }
        }
        if (recycle)
        {
            RecyclePublishedCaptureSurface(*recycle);
        }
        _captureQueueCondition.notify_all();
    }

    std::optional<size_t> WaitForLatestCaptureSurface()
    {
        std::unique_lock lock(_captureQueueMutex);
        _captureQueueCondition.wait(
            lock,
            [&]
            {
                return _latestCaptureSurface.has_value()
                    || _captureReinitialize
                    || _captureFailure
                    || _captureStop;
            });
        if (_captureReinitialize
            || _captureFailure
            || _captureStop)
        {
            return std::nullopt;
        }
        if (!_latestCaptureSurface)
        {
            return std::nullopt;
        }
        std::optional<size_t> result = _latestCaptureSurface;
        _latestCaptureSurface.reset();
        return result;
    }

    void SignalCaptureReinitialize() noexcept
    {
        {
            std::lock_guard lock(_captureQueueMutex);
            _captureReinitialize = true;
        }
        _captureQueueCondition.notify_all();
    }

    void SignalCaptureFailure(std::exception_ptr failure) noexcept
    {
        {
            std::lock_guard lock(_captureQueueMutex);
            _captureFailure = failure;
        }
        _captureQueueCondition.notify_all();
    }

    void CaptureWorker() noexcept
    {
        SetThreadPriority(
            GetCurrentThread(),
            THREAD_PRIORITY_HIGHEST);

        try
        {
            HighPrecisionTimer frameTimer;
            const double nominalPeriodNs =
                1'000'000'000.0 / static_cast<double>(_options.Fps);
            // Wake slightly before the nominal frame deadline so AcquireNextFrame
            // can arm on the next DWM VSync when display Hz == capture FPS,
            // preventing phase-beat frame slips while still gating publish time.
            const auto acquireLead = std::chrono::nanoseconds(
                std::min<int64_t>(
                    1'000'000,
                    static_cast<int64_t>(nominalPeriodNs * 0.15)));
            auto nextCaptureTime =
                std::chrono::steady_clock::now();
            bool pacingStarted = false;

            for (;;)
            {
                if (CaptureStopRequested())
                {
                    return;
                }
                if (pacingStarted)
                {
                    frameTimer.SleepUntil(nextCaptureTime - acquireLead);
                    if (CaptureStopRequested())
                    {
                        return;
                    }
                }

                std::optional<size_t> surfaceIndex =
                    AcquireFreeCaptureSurface();
                if (!surfaceIndex)
                {
                    return;
                }

                CaptureAcquireResult result =
                    TryAcquireDesktopDuplicationFrame(
                        200U,
                        _captureSurfaces[*surfaceIndex]);
                if (result == CaptureAcquireResult::Reinitialize)
                {
                    ReleaseCaptureSurface(*surfaceIndex);
                    SignalCaptureReinitialize();
                    return;
                }
                if (result == CaptureAcquireResult::Frame)
                {
                    auto now = std::chrono::steady_clock::now();
                    if (pacingStarted && now < nextCaptureTime)
                    {
                        frameTimer.SleepUntil(nextCaptureTime);
                        if (CaptureStopRequested())
                        {
                            ReleaseCaptureSurface(*surfaceIndex);
                            return;
                        }
                        now = std::chrono::steady_clock::now();
                    }
                    PublishCaptureSurface(*surfaceIndex);
                    const int32_t ppm = std::clamp<int32_t>(
                        _control->RequestedRatePpm.load(
                            std::memory_order_relaxed),
                        -1'000,
                        1'000);
                    const auto effectiveInterval = std::chrono::nanoseconds(
                        static_cast<int64_t>(std::llround(
                            nominalPeriodNs
                            / (1.0 + static_cast<double>(ppm) * 1e-6))));
                    if (!pacingStarted)
                    {
                        pacingStarted = true;
                        nextCaptureTime = now + effectiveInterval;
                    }
                    else
                    {
                        nextCaptureTime += effectiveInterval;
                        if (nextCaptureTime + effectiveInterval <= now)
                        {
                            nextCaptureTime = now + effectiveInterval;
                        }
                    }
                }
                else if (result == CaptureAcquireResult::Timeout)
                {
                    ReleaseCaptureSurface(*surfaceIndex);
                }
                else
                {
                    _captureNoFrames.fetch_add(1, std::memory_order_relaxed);
                    ReleaseCaptureSurface(*surfaceIndex);
                    frameTimer.SleepUntil(
                        std::chrono::steady_clock::now()
                        + std::chrono::milliseconds(1));
                }
            }
        }
        catch (const HrError& error)
        {
            ReleaseDesktopDuplicationFrame();
            if (IsRecoverableCaptureError(error.Code))
            {
                std::fprintf(
                    stderr,
                    "capture recovering: %s\n",
                    error.what());
                SignalCaptureReinitialize();
                return;
            }
            SignalCaptureFailure(std::current_exception());
        }
        catch (...)
        {
            ReleaseDesktopDuplicationFrame();
            SignalCaptureFailure(std::current_exception());
        }
    }

    bool RecoverCaptureWorkerIfNeeded()
    {
        bool reinitialize = false;
        std::exception_ptr failure;
        {
            std::lock_guard lock(_captureQueueMutex);
            reinitialize = _captureReinitialize;
            failure = _captureFailure;
        }
        if (!reinitialize && !failure)
        {
            return false;
        }

        StopCaptureWorker();
        if (failure)
        {
            std::rethrow_exception(failure);
        }

        RecreateCaptureAfterDuplicationFailure();
        StartCaptureWorker();
        return true;
    }

    std::vector<EncoderKind> EncoderPreference() const
    {
        if (_captureAdapterVendorId == 0x10de)
        {
            return {
                EncoderKind::Nvenc,
                EncoderKind::Vpl,
                EncoderKind::MediaFoundation,
            };
        }
        if (_captureAdapterVendorId == 0x8086)
        {
            return {
                EncoderKind::Vpl,
                EncoderKind::Nvenc,
                EncoderKind::MediaFoundation,
            };
        }
        if (_captureAdapterVendorId == 0x1002
            || _captureAdapterVendorId == 0x1022)
        {
            return {
                EncoderKind::Amf,
                EncoderKind::MediaFoundation,
                EncoderKind::Nvenc,
                EncoderKind::Vpl,
            };
        }
        return {
            EncoderKind::MediaFoundation,
            EncoderKind::Nvenc,
            EncoderKind::Vpl,
        };
    }

    std::unique_ptr<IVideoEncoder> MakeEncoder(EncoderKind kind)
    {
        switch (kind)
        {
        case EncoderKind::Nvenc:
            return std::make_unique<NvEncoder>(
                _encodeDevice.Get(),
                _nv12Texture.Get(),
                _options);
        case EncoderKind::Amf:
            return CreateAmfVideoEncoder(
                _encodeDevice.Get(),
                _nv12Texture.Get(),
                _options.Width,
                _options.Height,
                _options.Fps,
                _options.BitrateMbps,
                _options.Codec == VideoCodec::Hevc);
        case EncoderKind::Vpl:
            return CreateVplVideoEncoder(
                _encodeDevice.Get(),
                _nv12Texture.Get(),
                _options.Width,
                _options.Height,
                _options.Fps,
                _options.BitrateMbps,
                _options.Codec == VideoCodec::Hevc,
                _nv12FullRange);
        default:
            return CreateMfVideoEncoder(
                _encodeDevice.Get(),
                _nv12Texture.Get(),
                _captureAdapterLuid,
                _options.Width,
                _options.Height,
                _options.Fps,
                _options.BitrateMbps,
                _options.Codec == VideoCodec::Hevc);
        }
    }

    void CreateEncoder()
    {
        _encoder.reset();
        std::string failures;
        for (EncoderKind kind : EncoderPreference())
        {
            if (_failedEncoders.count(kind) != 0)
            {
                continue;
            }
            try
            {
                _encoder = MakeEncoder(kind);
                _activeEncoder = kind;
                _encoderNeedsKeyFrame = true;
                std::fprintf(
                    stderr,
                    "encoder: using %s\n",
                    EncoderName(kind));
                std::fflush(stderr);
                return;
            }
            catch (const std::exception& error)
            {
                _failedEncoders.insert(kind);
                failures += EncoderName(kind);
                failures += ": ";
                failures += error.what();
                failures += "; ";
            }
        }
        throw std::runtime_error(
            "No video encoder could be created. " + failures);
    }

    static const char* EncoderName(EncoderKind kind) noexcept
    {
        switch (kind)
        {
        case EncoderKind::Nvenc:
            return "NVENC";
        case EncoderKind::Amf:
            return "AMF";
        case EncoderKind::Vpl:
            return "oneVPL";
        default:
            return "Media Foundation";
        }
    }

    static HRESULT CreateD3D11Device(
        IDXGIAdapter1* adapter,
        ComPtr<ID3D11Device>& device,
        ComPtr<ID3D11DeviceContext>& context)
    {
        UINT flags =
            D3D11_CREATE_DEVICE_BGRA_SUPPORT
            | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
        D3D_FEATURE_LEVEL featureLevel{};
        return D3D11CreateDevice(
            adapter,
            D3D_DRIVER_TYPE_UNKNOWN,
            nullptr,
            flags,
            nullptr,
            0,
            D3D11_SDK_VERSION,
            device.ReleaseAndGetAddressOf(),
            &featureLevel,
            context.ReleaseAndGetAddressOf());
    }

    static void ConfigureD3D11Device(
        ID3D11Device* device)
    {
        ComPtr<ID3D10Multithread> multithread;
        if (SUCCEEDED(device->QueryInterface(
                IID_PPV_ARGS(&multithread))))
        {
            multithread->SetMultithreadProtected(TRUE);
        }

        ComPtr<IDXGIDevice1> dxgiDevice;
        if (SUCCEEDED(device->QueryInterface(
                IID_PPV_ARGS(&dxgiDevice))))
        {
            dxgiDevice->SetMaximumFrameLatency(1);
        }
    }

    static HRESULT ProbeDesktopDuplication(
        IDXGIOutput* output,
        ID3D11Device* device)
    {
        ComPtr<IDXGIOutput1> output1;
        HRESULT result = output->QueryInterface(
            IID_PPV_ARGS(&output1));
        if (FAILED(result))
        {
            return result;
        }

        ComPtr<IDXGIOutputDuplication> duplication;
        result = output1->DuplicateOutput(
            device,
            &duplication);
        if (FAILED(result))
        {
            return result;
        }

        DXGI_OUTDUPL_FRAME_INFO frameInfo{};
        ComPtr<IDXGIResource> resource;
        result = duplication->AcquireNextFrame(
            0,
            &frameInfo,
            &resource);
        if (result == S_OK)
        {
            HRESULT releaseResult = duplication->ReleaseFrame();
            return FAILED(releaseResult)
                ? releaseResult
                : S_OK;
        }
        return result == DXGI_ERROR_WAIT_TIMEOUT
            ? S_OK
            : result;
    }

    void CreateCaptureDevice()
    {
        _output.Reset();
        _encodeContext.Reset();
        _encodeDevice.Reset();
        _captureContext.Reset();
        _captureDevice.Reset();
        _factory.Reset();
        ComPtr<IDXGIFactory1> factory;
        CheckHr(
            "CreateDXGIFactory1",
            CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        _factory = factory;

        HRESULT lastResult = DXGI_ERROR_NOT_FOUND;
        for (UINT adapterIndex = 0; ; ++adapterIndex)
        {
            ComPtr<IDXGIAdapter1> adapter;
            HRESULT adapterResult =
                factory->EnumAdapters1(adapterIndex, &adapter);
            if (adapterResult == DXGI_ERROR_NOT_FOUND)
            {
                break;
            }
            CheckHr("IDXGIFactory1::EnumAdapters1", adapterResult);
            DXGI_ADAPTER_DESC1 adapterDescription{};
            CheckHr(
                "IDXGIAdapter1::GetDesc1",
                adapter->GetDesc1(&adapterDescription));

            for (UINT outputIndex = 0; ; ++outputIndex)
            {
                ComPtr<IDXGIOutput> output;
                HRESULT outputResult =
                    adapter->EnumOutputs(outputIndex, &output);
                if (outputResult == DXGI_ERROR_NOT_FOUND)
                {
                    break;
                }
                CheckHr("IDXGIAdapter1::EnumOutputs", outputResult);

                DXGI_OUTPUT_DESC description{};
                CheckHr(
                    "IDXGIOutput::GetDesc",
                    output->GetDesc(&description));
                if (description.Monitor != _monitor
                    || !description.AttachedToDesktop)
                {
                    continue;
                }

                ComPtr<ID3D11Device> candidateDevice;
                ComPtr<ID3D11DeviceContext> candidateContext;
                HRESULT deviceResult = CreateD3D11Device(
                    adapter.Get(),
                    candidateDevice,
                    candidateContext);
                if (FAILED(deviceResult))
                {
                    lastResult = deviceResult;
                    continue;
                }

                HRESULT duplicationResult =
                    ProbeDesktopDuplication(
                        output.Get(),
                        candidateDevice.Get());
                if (FAILED(duplicationResult))
                {
                    lastResult = duplicationResult;
                    continue;
                }

                const bool singleDevice =
                    adapterDescription.VendorId == 0x8086;
                ComPtr<ID3D11Device> candidateEncodeDevice;
                ComPtr<ID3D11DeviceContext> candidateEncodeContext;
                if (singleDevice)
                {
                    candidateEncodeDevice = candidateDevice;
                    candidateEncodeContext = candidateContext;
                }
                else
                {
                    HRESULT encodeDeviceResult = CreateD3D11Device(
                        adapter.Get(),
                        candidateEncodeDevice,
                        candidateEncodeContext);
                    if (FAILED(encodeDeviceResult))
                    {
                        lastResult = encodeDeviceResult;
                        continue;
                    }
                }

                ConfigureD3D11Device(candidateDevice.Get());
                if (!singleDevice)
                {
                    ConfigureD3D11Device(candidateEncodeDevice.Get());
                }
                _captureDevice = std::move(candidateDevice);
                _captureContext = std::move(candidateContext);
                _encodeDevice = std::move(candidateEncodeDevice);
                _encodeContext = std::move(candidateEncodeContext);
                _singleDeviceMode = singleDevice;
                _output = output;
                _captureAdapterVendorId =
                    adapterDescription.VendorId;
                _captureAdapterLuid =
                    adapterDescription.AdapterLuid;
                std::fprintf(
                    stderr,
                    "capture-device: vendor=0x%04x mode=%s\n",
                    _captureAdapterVendorId,
                    _singleDeviceMode ? "single-device" : "dual-device");
                std::fflush(stderr);
                return;
            }
        }

        char message[192]{};
        std::snprintf(
            message,
            sizeof(message),
            "No capture-capable D3D11 adapter exposes the requested "
            "display (last HRESULT 0x%08lx).",
            static_cast<unsigned long>(lastResult));
        throw std::runtime_error(message);
    }

    void CreateDesktopDuplication()
    {
        _ddaCursorCompositor.reset();
        ComPtr<IDXGIOutput1> output;
        CheckHr(
            "IDXGIOutput::QueryInterface(IDXGIOutput1)",
            _output.As(&output));
        CheckHr(
            "IDXGIOutput1::DuplicateOutput",
            output->DuplicateOutput(
                _captureDevice.Get(),
                &_duplication));

        DXGI_OUTDUPL_DESC description{};
        _duplication->GetDesc(&description);
        if (description.ModeDesc.Width != _options.Width
            || description.ModeDesc.Height != _options.Height)
        {
            _duplication.Reset();
            throw std::runtime_error(
                "Desktop Duplication returned an unexpected frame size.");
        }
        DXGI_OUTPUT_DESC outputDescription{};
        CheckHr(
            "IDXGIOutput::GetDesc(DDA cursor)",
            _output->GetDesc(&outputDescription));
        _ddaCursorCompositor =
            std::make_unique<DdaCursorCompositor>(
                _captureDevice.Get(),
                _captureContext.Get(),
                _options.Width,
                _options.Height,
                description.Rotation,
                outputDescription.DesktopCoordinates);
        PublishCurrentCursor();
    }

    void ResetCapturePath() noexcept
    {
        StopCaptureWorker();
        if (_desktopDuplicationFrameHeld && _duplication)
        {
            _duplication->ReleaseFrame();
        }
        _desktopDuplicationFrameHeld = false;
        _duplication.Reset();
        _ddaCursorCompositor.reset();
        _encoder.reset();
        _outputView.Reset();
        _nv12Texture.Reset();
        _ddaStageInputView.Reset();
        _ddaStageRtv.Reset();
        _ddaStageTexture.Reset();
        {
            std::lock_guard lock(_captureQueueMutex);
            _latestCaptureSurface.reset();
            _freeCaptureSurfaces.clear();
            _captureSurfaces.clear();
        }
        _videoProcessor.Reset();
        _videoEnumerator.Reset();
        _videoContext.Reset();
        _videoDevice.Reset();
        _output.Reset();
        _encodeContext.Reset();
        _encodeDevice.Reset();
        _captureContext.Reset();
        _captureDevice.Reset();
        _singleDeviceMode = false;
        _directNv12CaptureMode = false;
        _ddaDirectVpivSupported = true;
        _loggedDdaDirectVpiv = false;
        _captureAdapterVendorId = 0;
        _captureAdapterLuid = {};
        _encoderNeedsKeyFrame = true;
    }

    void RecreateCaptureAfterDuplicationFailure()
    {
        ResetCapturePath();

        std::exception_ptr lastError;
        const auto deadline =
            std::chrono::steady_clock::now()
            + std::chrono::seconds(8);
        do
        {
            try
            {
                _monitor = FindMonitor(
                    _options.MonitorDevicePath);
                CreateCaptureDevice();
                CreateDesktopDuplication();
                CreateVideoProcessor();
                CreateEncoder();
                return;
            }
            catch (...)
            {
                lastError = std::current_exception();
                ResetCapturePath();
            }
            std::this_thread::sleep_for(
                std::chrono::milliseconds(100));
        }
        while (std::chrono::steady_clock::now() < deadline);

        if (lastError)
        {
            std::rethrow_exception(lastError);
        }
        throw std::runtime_error(
            "Desktop Duplication could not recover on the display-owning "
            "GPU.");
    }

    CaptureAcquireResult TryAcquireDesktopDuplicationFrame(
        UINT timeoutMilliseconds,
        CaptureSurface& surface)
    {
        ReleaseDesktopDuplicationFrame();

        if (_factory && !_factory->IsCurrent())
        {
            return CaptureAcquireResult::Reinitialize;
        }

        DXGI_OUTDUPL_FRAME_INFO frameInfo{};
        ComPtr<IDXGIResource> resource;
        HRESULT result = _duplication->AcquireNextFrame(
            timeoutMilliseconds,
            &frameInfo,
            &resource);
        if (result == DXGI_ERROR_WAIT_TIMEOUT)
        {
            return CaptureAcquireResult::Timeout;
        }
        if (IsRecoverableCaptureError(result))
        {
            return CaptureAcquireResult::Reinitialize;
        }
        CheckHr(
            "IDXGIOutputDuplication::AcquireNextFrame",
            result);
        _desktopDuplicationFrameHeld = true;

        if (!_ddaCursorCompositor)
        {
            throw std::runtime_error(
                "DDA cursor compositor is not initialized.");
        }

        bool frameAvailable = false;
        bool surfaceLocked = false;
        try
        {
            if (_directNv12CaptureMode)
            {
                std::lock_guard gpuLock(_intelDirectGpuMutex);
                ComPtr<ID3D11Texture2D> directDesktop;
                frameAvailable =
                    _ddaCursorCompositor->AcquireDesktopForDirectConvert(
                        _duplication.Get(),
                        frameInfo,
                        resource.Get(),
                        _ddaStageTexture.Get(),
                        _ddaStageRtv.Get(),
                        directDesktop);
                if (frameAvailable)
                {
                    const int64_t convertStarted = Ticks();
                    ComPtr<ID3D11VideoProcessorInputView> directInputView;
                    ID3D11VideoProcessorInputView* activeInputView =
                        _ddaStageInputView.Get();
                    if (directDesktop)
                    {
                        if (_ddaDirectVpivSupported)
                        {
                            D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC input{};
                            input.FourCC = 0;
                            input.ViewDimension =
                                D3D11_VPIV_DIMENSION_TEXTURE2D;
                            input.Texture2D.MipSlice = 0;
                            input.Texture2D.ArraySlice = 0;
                            HRESULT vpivHr =
                                _videoDevice->CreateVideoProcessorInputView(
                                    directDesktop.Get(),
                                    _videoEnumerator.Get(),
                                    &input,
                                    &directInputView);
                            if (SUCCEEDED(vpivHr))
                            {
                                activeInputView = directInputView.Get();
                                if (!_loggedDdaDirectVpiv)
                                {
                                    _loggedDdaDirectVpiv = true;
                                    std::fprintf(
                                        stderr,
                                        "video-proc: dda-direct-vpiv=1\n");
                                    std::fflush(stderr);
                                }
                            }
                            else
                            {
                                _ddaDirectVpivSupported = false;
                                if (!_loggedDdaDirectVpiv)
                                {
                                    _loggedDdaDirectVpiv = true;
                                    std::fprintf(
                                        stderr,
                                        "video-proc: dda-direct-vpiv=0 "
                                        "hr=0x%08lx\n",
                                        static_cast<unsigned long>(vpivHr));
                                    std::fflush(stderr);
                                }
                                _captureContext->CopyResource(
                                    _ddaStageTexture.Get(),
                                    directDesktop.Get());
                            }
                        }
                        else
                        {
                            _captureContext->CopyResource(
                                _ddaStageTexture.Get(),
                                directDesktop.Get());
                        }
                    }

                    D3D11_VIDEO_PROCESSOR_STREAM stream{};
                    stream.Enable = TRUE;
                    stream.OutputIndex = 0;
                    stream.InputFrameOrField = 0;
                    stream.PastFrames = 0;
                    stream.FutureFrames = 0;
                    stream.pInputSurface = activeInputView;
                    CheckHr(
                        "ID3D11VideoContext::VideoProcessorBlt(direct)",
                        _videoContext->VideoProcessorBlt(
                            _videoProcessor.Get(),
                            surface.DirectNv12OutputView.Get(),
                            0,
                            1,
                            &stream));
                    // Release views referencing DDA texture before ReleaseFrame,
                    // and flush immediately so VEBOX begins running in parallel
                    // with VDBOX encoding of any prior frame.
                    directInputView.Reset();
                    _encodeContext->Flush();
                    surface.ConvertTicks = Ticks() - convertStarted;
                }
                directDesktop.Reset();
                ReleaseDesktopDuplicationFrame();
            }
            else
            {
                if (surface.CaptureMutex)
                {
                    CheckHr(
                        "IDXGIKeyedMutex::AcquireSync(capture)",
                        surface.CaptureMutex->AcquireSync(0, INFINITE));
                    surfaceLocked = true;
                }
                frameAvailable = _ddaCursorCompositor->ProcessFrame(
                    _duplication.Get(),
                    frameInfo,
                    resource.Get(),
                    surface.CaptureTexture.Get(),
                    surface.CaptureRenderTargetView.Get());
                if (surfaceLocked)
                {
                    CheckHr(
                        "IDXGIKeyedMutex::ReleaseSync(capture)",
                        surface.CaptureMutex->ReleaseSync(
                            frameAvailable ? 1 : 0));
                    surfaceLocked = false;
                }
                ReleaseDesktopDuplicationFrame();
            }
        }
        catch (...)
        {
            if (surfaceLocked)
            {
                surface.CaptureMutex->ReleaseSync(0);
            }
            ReleaseDesktopDuplicationFrame();
            throw;
        }

        return frameAvailable
            ? CaptureAcquireResult::Frame
            : CaptureAcquireResult::NoFrame;
    }

    void ReleaseDesktopDuplicationFrame() noexcept
    {
        if (!_desktopDuplicationFrameHeld || !_duplication)
        {
            return;
        }
        _duplication->ReleaseFrame();
        _desktopDuplicationFrameHeld = false;
    }

    void CreateVideoProcessor()
    {
        CheckHr(
            "ID3D11Device::QueryInterface(ID3D11VideoDevice)",
            _encodeDevice.As(&_videoDevice));
        CheckHr(
            "ID3D11DeviceContext::QueryInterface(ID3D11VideoContext)",
            _encodeContext.As(&_videoContext));

        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
        content.InputFrameFormat =
            D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputFrameRate.Numerator = _options.Fps;
        content.InputFrameRate.Denominator = 1;
        content.InputWidth = _options.Width;
        content.InputHeight = _options.Height;
        content.OutputFrameRate.Numerator = _options.Fps;
        content.OutputFrameRate.Denominator = 1;
        content.OutputWidth = _options.Width;
        content.OutputHeight = _options.Height;
        content.Usage = D3D11_VIDEO_USAGE_OPTIMAL_SPEED;

        CheckHr(
            "ID3D11VideoDevice::CreateVideoProcessorEnumerator",
            _videoDevice->CreateVideoProcessorEnumerator(
                &content,
                &_videoEnumerator));
        CheckHr(
            "ID3D11VideoDevice::CreateVideoProcessor",
            _videoDevice->CreateVideoProcessor(
                _videoEnumerator.Get(),
                0,
                &_videoProcessor));

        D3D11_TEXTURE2D_DESC texture{};
        texture.Width = _captureAdapterVendorId == 0x8086
            ? ((_options.Width + 15U) & ~15U)
            : _options.Width;
        texture.Height = _captureAdapterVendorId == 0x8086
            ? ((_options.Height + 15U) & ~15U)
            : _options.Height;
        texture.MipLevels = 1;
        texture.ArraySize = 1;
        texture.Format = DXGI_FORMAT_NV12;
        texture.SampleDesc.Count = 1;
        texture.Usage = D3D11_USAGE_DEFAULT;
        texture.BindFlags =
            D3D11_BIND_RENDER_TARGET
            | D3D11_BIND_SHADER_RESOURCE;
        if (_captureAdapterVendorId == 0x8086)
        {
            texture.BindFlags |= D3D11_BIND_VIDEO_ENCODER;
            texture.MiscFlags = 0;
        }
        CheckHr(
            "ID3D11Device::CreateTexture2D(NV12)",
            _encodeDevice->CreateTexture2D(
                &texture,
                nullptr,
                &_nv12Texture));

        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC output{};
        output.ViewDimension =
            D3D11_VPOV_DIMENSION_TEXTURE2D;
        output.Texture2D.MipSlice = 0;
        CheckHr(
            "ID3D11VideoDevice::CreateVideoProcessorOutputView",
            _videoDevice->CreateVideoProcessorOutputView(
                _nv12Texture.Get(),
                _videoEnumerator.Get(),
                &output,
                &_outputView));

        RECT rectangle{
            0,
            0,
            static_cast<LONG>(_options.Width),
            static_cast<LONG>(_options.Height)};
        _videoContext->VideoProcessorSetStreamSourceRect(
            _videoProcessor.Get(),
            0,
            TRUE,
            &rectangle);
        _videoContext->VideoProcessorSetStreamDestRect(
            _videoProcessor.Get(),
            0,
            TRUE,
            &rectangle);
        _videoContext->VideoProcessorSetOutputTargetRect(
            _videoProcessor.Get(),
            TRUE,
            &rectangle);
        _videoContext->VideoProcessorSetStreamAutoProcessingMode(
            _videoProcessor.Get(),
            0,
            FALSE);

        ConfigureVideoProcessorColorSpace();

        CreateCaptureSurfacePool();
    }

    void ConfigureVideoProcessorColorSpace()
    {
        // On Intel iGPU (Iris Xe / Gen12), DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709
        // stays on the fixed-function VEBOX fast path (~0.85 ms faster per frame than
        // YCBCR_FULL_G22_LEFT_P709) and pairs cleanly with VPL VUI VideoFullRange=0.
        // Non-Intel GPUs (NVIDIA NVENC / AMD AMF) prefer full range to match NVENC VUI.
        const bool preferStudioRange = (_captureAdapterVendorId == 0x8086);
        _nv12FullRange = !preferStudioRange;

        ComPtr<ID3D11VideoContext1> videoContext1;
        ComPtr<ID3D11VideoProcessorEnumerator1> videoEnumerator1;
        if (SUCCEEDED(_videoContext.As(&videoContext1))
            && SUCCEEDED(_videoEnumerator.As(&videoEnumerator1)))
        {
            auto trySetRange = [&](bool fullRange) -> bool
            {
                const DXGI_COLOR_SPACE_TYPE outputSpace = fullRange
                    ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P709
                    : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709;
                BOOL supported = FALSE;
                if (FAILED(
                        videoEnumerator1->CheckVideoProcessorFormatConversion(
                            DXGI_FORMAT_B8G8R8A8_UNORM,
                            DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709,
                            DXGI_FORMAT_NV12,
                            outputSpace,
                            &supported))
                    || !supported)
                {
                    return false;
                }
                videoContext1->VideoProcessorSetStreamColorSpace1(
                    _videoProcessor.Get(),
                    0,
                    DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
                videoContext1->VideoProcessorSetOutputColorSpace1(
                    _videoProcessor.Get(),
                    outputSpace);
                _nv12FullRange = fullRange;
                std::fprintf(
                    stderr,
                    "video-proc: autoProc=0 colorspace=BT709 range=%s "
                    "api=dxgi1\n",
                    fullRange ? "full" : "limited");
                std::fflush(stderr);
                return true;
            };

            if (trySetRange(!preferStudioRange)
                || trySetRange(preferStudioRange))
            {
                return;
            }
        }

        D3D11_VIDEO_PROCESSOR_COLOR_SPACE streamColor{};
        streamColor.Usage = 0;
        streamColor.RGB_Range = 0;
        streamColor.YCbCr_Matrix = 1;
        streamColor.YCbCr_xvYCC = 0;
        streamColor.Nominal_Range =
            D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        _videoContext->VideoProcessorSetStreamColorSpace(
            _videoProcessor.Get(),
            0,
            &streamColor);

        D3D11_VIDEO_PROCESSOR_COLOR_SPACE outputColor{};
        outputColor.Usage = 0;
        outputColor.RGB_Range = 0;
        outputColor.YCbCr_Matrix = 1;
        outputColor.YCbCr_xvYCC = 0;
        outputColor.Nominal_Range = preferStudioRange
            ? D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235
            : D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        _videoContext->VideoProcessorSetOutputColorSpace(
            _videoProcessor.Get(),
            &outputColor);
        _nv12FullRange = !preferStudioRange;
        std::fprintf(
            stderr,
            "video-proc: autoProc=0 colorspace=BT709 range=%s api=legacy\n",
            _nv12FullRange ? "full" : "limited");
        std::fflush(stderr);
    }

    void CreateCaptureSurfacePool()
    {
        _directNv12CaptureMode =
            _singleDeviceMode && _captureAdapterVendorId == 0x8086;
        _ddaDirectVpivSupported = true;
        _loggedDdaDirectVpiv = false;
        _ddaStageInputView.Reset();
        _ddaStageRtv.Reset();
        _ddaStageTexture.Reset();

        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC input{};
        input.FourCC = 0;
        input.ViewDimension =
            D3D11_VPIV_DIMENSION_TEXTURE2D;
        input.Texture2D.MipSlice = 0;
        input.Texture2D.ArraySlice = 0;

        std::vector<CaptureSurface> surfaces;
        surfaces.reserve(CaptureSurfaceCount);

        if (_directNv12CaptureMode)
        {
            D3D11_TEXTURE2D_DESC stageDesc{};
            stageDesc.Width = _options.Width;
            stageDesc.Height = _options.Height;
            stageDesc.MipLevels = 1;
            stageDesc.ArraySize = 1;
            stageDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            stageDesc.SampleDesc.Count = 1;
            stageDesc.Usage = D3D11_USAGE_DEFAULT;
            stageDesc.BindFlags =
                D3D11_BIND_RENDER_TARGET
                | D3D11_BIND_SHADER_RESOURCE;
            stageDesc.MiscFlags = 0;
            CheckHr(
                "ID3D11Device::CreateTexture2D(DDA cursor stage)",
                _captureDevice->CreateTexture2D(
                    &stageDesc,
                    nullptr,
                    &_ddaStageTexture));
            CheckHr(
                "ID3D11Device::CreateRenderTargetView(DDA cursor stage)",
                _captureDevice->CreateRenderTargetView(
                    _ddaStageTexture.Get(),
                    nullptr,
                    &_ddaStageRtv));
            CheckHr(
                "ID3D11VideoDevice::CreateVideoProcessorInputView"
                "(DDA cursor stage)",
                _videoDevice->CreateVideoProcessorInputView(
                    _ddaStageTexture.Get(),
                    _videoEnumerator.Get(),
                    &input,
                    &_ddaStageInputView));

            D3D11_TEXTURE2D_DESC nv12Desc{};
            nv12Desc.Width = (_options.Width + 15U) & ~15U;
            nv12Desc.Height = (_options.Height + 15U) & ~15U;
            nv12Desc.MipLevels = 1;
            nv12Desc.ArraySize = 1;
            nv12Desc.Format = DXGI_FORMAT_NV12;
            nv12Desc.SampleDesc.Count = 1;
            nv12Desc.Usage = D3D11_USAGE_DEFAULT;
            nv12Desc.BindFlags =
                D3D11_BIND_RENDER_TARGET
                | D3D11_BIND_SHADER_RESOURCE
                | D3D11_BIND_VIDEO_ENCODER;
            nv12Desc.MiscFlags = 0;

            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC output{};
            output.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
            output.Texture2D.MipSlice = 0;

            for (size_t index = 0;
                 index < CaptureSurfaceCount;
                 ++index)
            {
                CaptureSurface surface;
                CheckHr(
                    "ID3D11Device::CreateTexture2D(direct NV12 pool)",
                    _encodeDevice->CreateTexture2D(
                        &nv12Desc,
                        nullptr,
                        &surface.DirectNv12Texture));
                CheckHr(
                    "ID3D11VideoDevice::CreateVideoProcessorOutputView"
                    "(direct NV12 pool)",
                    _videoDevice->CreateVideoProcessorOutputView(
                        surface.DirectNv12Texture.Get(),
                        _videoEnumerator.Get(),
                        &output,
                        &surface.DirectNv12OutputView));
                surfaces.push_back(std::move(surface));
            }
            std::fprintf(
                stderr,
                "video-proc: pool=direct-nv12 count=%zu aligned=%ux%u\n",
                CaptureSurfaceCount,
                nv12Desc.Width,
                nv12Desc.Height);
            std::fflush(stderr);
        }
        else
        {
            D3D11_TEXTURE2D_DESC texture{};
            texture.Width = _options.Width;
            texture.Height = _options.Height;
            texture.MipLevels = 1;
            texture.ArraySize = 1;
            texture.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            texture.SampleDesc.Count = 1;
            texture.Usage = D3D11_USAGE_DEFAULT;
            texture.BindFlags =
                D3D11_BIND_RENDER_TARGET
                | D3D11_BIND_SHADER_RESOURCE;
            texture.MiscFlags = _singleDeviceMode
                ? 0
                : (D3D11_RESOURCE_MISC_SHARED_NTHANDLE
                   | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX);

            ComPtr<ID3D11Device1> encodeDevice;
            if (!_singleDeviceMode)
            {
                CheckHr(
                    "ID3D11Device::QueryInterface(ID3D11Device1)",
                    _encodeDevice.As(&encodeDevice));
            }

            for (size_t index = 0;
                 index < CaptureSurfaceCount;
                 ++index)
            {
                CaptureSurface surface;
                CheckHr(
                    "ID3D11Device::CreateTexture2D(capture pool)",
                    _captureDevice->CreateTexture2D(
                        &texture,
                        nullptr,
                        &surface.CaptureTexture));
                CheckHr(
                    "ID3D11Device::CreateRenderTargetView(capture pool)",
                    _captureDevice->CreateRenderTargetView(
                        surface.CaptureTexture.Get(),
                        nullptr,
                        &surface.CaptureRenderTargetView));
                if (_singleDeviceMode)
                {
                    surface.EncodeTexture = surface.CaptureTexture;
                }
                else
                {
                    CheckHr(
                        "ID3D11Texture2D::QueryInterface"
                        "(capture keyed mutex)",
                        surface.CaptureTexture.As(
                            &surface.CaptureMutex));

                    ComPtr<IDXGIResource1> sharedResource;
                    CheckHr(
                        "ID3D11Texture2D::QueryInterface"
                        "(shared resource)",
                        surface.CaptureTexture.As(&sharedResource));
                    HANDLE sharedHandle = nullptr;
                    CheckHr(
                        "IDXGIResource1::CreateSharedHandle",
                        sharedResource->CreateSharedHandle(
                            nullptr,
                            DXGI_SHARED_RESOURCE_READ,
                            nullptr,
                            &sharedHandle));
                    HRESULT openResult = encodeDevice->OpenSharedResource1(
                        sharedHandle,
                        IID_PPV_ARGS(&surface.EncodeTexture));
                    CloseHandle(sharedHandle);
                    CheckHr(
                        "ID3D11Device1::OpenSharedResource1",
                        openResult);
                    CheckHr(
                        "ID3D11Texture2D::QueryInterface"
                        "(encode keyed mutex)",
                        surface.EncodeTexture.As(
                            &surface.EncodeMutex));
                }
                CheckHr(
                    "ID3D11VideoDevice::CreateVideoProcessorInputView"
                    "(capture pool)",
                    _videoDevice->CreateVideoProcessorInputView(
                        surface.EncodeTexture.Get(),
                        _videoEnumerator.Get(),
                        &input,
                        &surface.VideoInputView));
                surfaces.push_back(std::move(surface));
            }
        }

        std::lock_guard lock(_captureQueueMutex);
        _captureSurfaces = std::move(surfaces);
        _freeCaptureSurfaces.clear();
        _freeCaptureSurfaces.reserve(CaptureSurfaceCount);
        for (size_t index = 0;
             index < CaptureSurfaceCount;
             ++index)
        {
            _freeCaptureSurfaces.push_back(index);
        }
        _latestCaptureSurface.reset();
    }

    void Convert(const CaptureSurface& surface)
    {
        if (!surface.EncodeTexture
            || !surface.VideoInputView
            || (!_singleDeviceMode && !surface.EncodeMutex))
        {
            throw std::runtime_error(
                "The capture surface pool is not initialized.");
        }

        bool surfaceLocked = false;
        if (surface.EncodeMutex)
        {
            CheckHr(
                "IDXGIKeyedMutex::AcquireSync(encode)",
                surface.EncodeMutex->AcquireSync(1, INFINITE));
            surfaceLocked = true;
        }
        try
        {
            D3D11_VIDEO_PROCESSOR_STREAM stream{};
            stream.Enable = TRUE;
            stream.OutputIndex = 0;
            stream.InputFrameOrField = 0;
            stream.PastFrames = 0;
            stream.FutureFrames = 0;
            stream.pInputSurface = surface.VideoInputView.Get();

            CheckHr(
                "ID3D11VideoContext::VideoProcessorBlt",
                _videoContext->VideoProcessorBlt(
                    _videoProcessor.Get(),
                    _outputView.Get(),
                    0,
                    1,
                    &stream));
            if (surfaceLocked)
            {
                CheckHr(
                    "IDXGIKeyedMutex::ReleaseSync(encode)",
                    surface.EncodeMutex->ReleaseSync(0));
                surfaceLocked = false;
            }
        }
        catch (...)
        {
            if (surfaceLocked)
            {
                surface.EncodeMutex->ReleaseSync(0);
            }
            throw;
        }
    }

    Options _options;
    std::shared_ptr<CaptureControlState> _control;
    HANDLE _keyFrameEvent = nullptr;
    HMONITOR _monitor = nullptr;
    ComPtr<IDXGIFactory1> _factory;
    ComPtr<IDXGIOutput> _output;
    ComPtr<IDXGIOutputDuplication> _duplication;
    bool _desktopDuplicationFrameHeld = false;
    std::unique_ptr<DdaCursorCompositor>
        _ddaCursorCompositor;
    ComPtr<ID3D11Device> _captureDevice;
    ComPtr<ID3D11DeviceContext> _captureContext;
    ComPtr<ID3D11Device> _encodeDevice;
    ComPtr<ID3D11DeviceContext> _encodeContext;
    bool _singleDeviceMode = false;
    UINT _captureAdapterVendorId = 0;
    LUID _captureAdapterLuid{};
    ComPtr<ID3D11VideoDevice> _videoDevice;
    ComPtr<ID3D11VideoContext> _videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> _videoEnumerator;
    ComPtr<ID3D11VideoProcessor> _videoProcessor;
    ComPtr<ID3D11Texture2D> _nv12Texture;
    ComPtr<ID3D11VideoProcessorOutputView> _outputView;
    ComPtr<ID3D11Texture2D> _ddaStageTexture;
    ComPtr<ID3D11RenderTargetView> _ddaStageRtv;
    ComPtr<ID3D11VideoProcessorInputView> _ddaStageInputView;
    bool _directNv12CaptureMode = false;
    bool _ddaDirectVpivSupported = true;
    bool _loggedDdaDirectVpiv = false;
    bool _nv12FullRange = true;
    std::unique_ptr<IVideoEncoder> _encoder;
    EncoderKind _activeEncoder = EncoderKind::MediaFoundation;
    std::set<EncoderKind> _failedEncoders;
    bool _encoderNeedsKeyFrame = true;

    std::vector<CaptureSurface> _captureSurfaces;
    std::vector<size_t> _freeCaptureSurfaces;
    std::optional<size_t> _latestCaptureSurface;
    std::mutex _captureQueueMutex;
    std::mutex _intelDirectGpuMutex;
    std::condition_variable _captureQueueCondition;
    std::exception_ptr _captureFailure;
    bool _captureStop = true;
    bool _captureReinitialize = false;
    std::thread _captureThread;
};

std::shared_ptr<CaptureControlState> StartControlChannel(
    uint32_t initialBitrate)
{
    auto control = std::make_shared<CaptureControlState>(initialBitrate);
    std::thread(
        [control]()
        {
            std::string line;
            while (std::getline(std::cin, line))
            {
                std::istringstream input(line);
                std::string command;
                if (!(input >> command))
                {
                    continue;
                }
                if (command == "bitrate")
                {
                    uint32_t bitrate = 0;
                    std::string trailing;
                    if (!(input >> bitrate)
                        || bitrate == 0
                        || bitrate > 1'000
                        || input >> trailing)
                    {
                        continue;
                    }
                    control->RequestedBitrate.store(
                        bitrate,
                        std::memory_order_relaxed);
                }
                else if (command == "rate_ppm")
                {
                    int32_t ppm = 0;
                    std::string trailing;
                    if (!(input >> ppm) || input >> trailing)
                    {
                        continue;
                    }
                    control->RequestedRatePpm.store(
                        std::clamp<int32_t>(ppm, -1'000, 1'000),
                        std::memory_order_relaxed);
                }
            }
        })
        .detach();
    return control;
}
}

int wmain(int argc, wchar_t** argv)
{
    try
    {
        Options options = ParseOptions(argc, argv);
        if (!WaitNamedPipeW(options.PipePath.c_str(), 5'000)
            && GetLastError() != ERROR_SEM_TIMEOUT)
        {
            ThrowHr(
                "WaitNamedPipeW",
                HRESULT_FROM_WIN32(GetLastError()));
        }
        g_outputHandle = CreateFileW(
            options.PipePath.c_str(),
            GENERIC_WRITE,
            0,
            nullptr,
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            nullptr);
        if (g_outputHandle == INVALID_HANDLE_VALUE)
        {
            ThrowHr(
                "CreateFileW(capture pipe)",
                HRESULT_FROM_WIN32(GetLastError()));
        }
        CapturePipeline pipeline(
            options,
            StartControlChannel(options.BitrateMbps));
        int result = pipeline.Run();
        if (g_outputHandle != INVALID_HANDLE_VALUE)
        {
            FlushFileBuffers(g_outputHandle);
            CloseHandle(g_outputHandle);
            g_outputHandle = INVALID_HANDLE_VALUE;
        }
        return result;
    }
    catch (const std::exception& error)
    {
        std::fprintf(stderr, "Capture error: %s\n", error.what());
        return 1;
    }
}
