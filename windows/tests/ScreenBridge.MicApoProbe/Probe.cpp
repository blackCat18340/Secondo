#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioenginebaseapo.h>
#include <functiondiscoverykeys_devpkey.h>
#include <ks.h>
#include <ksmedia.h>
#include <sddl.h>
#include <tlhelp32.h>
#include <swdevice.h>
#include <cfgmgr32.h>
#include <wrl/client.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <memory>
#include <sstream>
#include <stdexcept>
#include <string>
#include "ProbeContract.h"

using Microsoft::WRL::ComPtr;
unsigned TestPassThrough(const wchar_t* dllPath);

namespace
{
void Require(HRESULT result, const char* operation)
{
    if (FAILED(result))
    {
        std::ostringstream message;
        message << operation << " failed: 0x" << std::hex << static_cast<ULONG>(result);
        throw std::runtime_error(message.str());
    }
}
std::string Utf8(const std::wstring& value)
{
    if (value.empty()) return {};
    int length = WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), nullptr, 0, nullptr, nullptr);
    std::string result(length, '\0');
    WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), result.data(), length, nullptr, nullptr);
    return result;
}
std::string Quote(const std::wstring& value)
{
    std::ostringstream result;
    result << '"';
    for (unsigned char ch : Utf8(value))
    {
        if (ch == '"' || ch == '\\') result << '\\' << ch;
        else if (ch < 32) result << "\\u" << std::hex << std::setw(4) << std::setfill('0') << static_cast<unsigned>(ch);
        else result << ch;
    }
    result << '"';
    return result.str();
}
std::wstring DeviceId(IMMDevice* device)
{
    LPWSTR id = nullptr;
    Require(device->GetId(&id), "GetId");
    std::wstring value(id);
    CoTaskMemFree(id);
    return value;
}
std::wstring Property(IMMDevice* device, REFPROPERTYKEY key)
{
    ComPtr<IPropertyStore> store;
    Require(device->OpenPropertyStore(STGM_READ, &store), "OpenPropertyStore");
    PROPVARIANT value{};
    HRESULT hr = store->GetValue(key, &value);
    std::wstring result = SUCCEEDED(hr) && value.vt == VT_LPWSTR ? value.pwszVal : L"";
    PropVariantClear(&value);
    return result;
}
std::string Defaults(IMMDeviceEnumerator* devices)
{
    std::ostringstream json;
    json << '{';
    const char* names[] = {"console", "multimedia", "communications"};
    for (int role = 0; role < 3; ++role)
    {
        if (role) json << ',';
        ComPtr<IMMDevice> device;
        HRESULT hr = devices->GetDefaultAudioEndpoint(eCapture, static_cast<ERole>(role), &device);
        json << '"' << names[role] << "\":" << (SUCCEEDED(hr) ? Quote(DeviceId(device.Get())) : "null");
    }
    json << '}';
    return json.str();
}
void Write(const std::wstring& path, const std::string& data)
{
    if (path.empty()) { std::cout << data << '\n'; return; }
    std::ofstream file(std::filesystem::path(path), std::ios::binary);
    if (!file) throw std::runtime_error("Cannot open report file");
    file << data << '\n';
    if (!file) throw std::runtime_error("Cannot write report file");
}
std::string Inventory(IMMDeviceEnumerator* devices)
{
    ComPtr<IMMDeviceCollection> endpoints;
    Require(devices->EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, &endpoints), "EnumAudioEndpoints");
    UINT count = 0;
    Require(endpoints->GetCount(&count), "GetCount");
    std::ostringstream json;
    json << "{\"kind\":\"inventory\",\"defaults\":" << Defaults(devices) << ",\"captureDevices\":[";
    for (UINT index = 0; index < count; ++index)
    {
        ComPtr<IMMDevice> device;
        Require(endpoints->Item(index, &device), "Item");
        if (index) json << ',';
        json << "{\"id\":" << Quote(DeviceId(device.Get()))
            << ",\"name\":" << Quote(Property(device.Get(), PKEY_Device_FriendlyName)) << '}';
    }
    json << "],\"audioEngineProcesses\":[";
    HANDLE processes = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    bool first = true;
    if (processes != INVALID_HANDLE_VALUE)
    {
        PROCESSENTRY32W entry{sizeof(PROCESSENTRY32W)};
        for (BOOL found = Process32FirstW(processes, &entry); found; found = Process32NextW(processes, &entry))
        {
            if (_wcsicmp(entry.szExeFile, L"audiodg.exe") != 0) continue;
            if (!first) json << ',';
            first = false;
            json << "{\"processId\":" << entry.th32ProcessID;
            HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, entry.th32ProcessID);
            PROCESS_PROTECTION_LEVEL_INFORMATION protection{};
            if (process && GetProcessInformation(process, ProcessProtectionLevelInfo, &protection, sizeof(protection)))
                json << ",\"protectionLevel\":" << protection.ProtectionLevel
                    << ",\"unprotected\":" << (protection.ProtectionLevel == PROTECTION_LEVEL_NONE ? "true" : "false");
            else json << ",\"protectionQueryError\":" << GetLastError();
            if (process) CloseHandle(process);
            json << '}';
        }
        CloseHandle(processes);
    }
    json << "]}";
    return json.str();
}
class ProbeMapping
{
public:
    void Create()
    {
        PSECURITY_DESCRIPTOR descriptor = nullptr;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;LS)", SDDL_REVISION_1, &descriptor, nullptr))
            throw std::runtime_error("Cannot create probe access descriptor");
        SECURITY_ATTRIBUTES attributes{sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE};
        mapping_ = CreateFileMappingW(INVALID_HANDLE_VALUE, &attributes, PAGE_READWRITE,
            0, sizeof(MicApoProbeCounters), MicApoProbeMapping);
        DWORD error = GetLastError();
        LocalFree(descriptor);
        if (!mapping_) throw std::runtime_error("Cannot create global probe mapping; run probe-load elevated. Error " + std::to_string(error));
        if (error == ERROR_ALREADY_EXISTS) throw std::runtime_error("Another probe is already running; refusing stale load evidence");
        counters_ = static_cast<MicApoProbeCounters*>(MapViewOfFile(mapping_, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(MicApoProbeCounters)));
        if (!counters_) throw std::runtime_error("Cannot map probe counters");
        std::memset(counters_, 0, sizeof(*counters_));
        counters_->magic = MicApoProbeMagic;
        counters_->version = 2;
    }
    ~ProbeMapping()
    {
        if (counters_) UnmapViewOfFile(counters_);
        if (mapping_) CloseHandle(mapping_);
    }
    MicApoProbeCounters* Get() const { return counters_; }
private:
    HANDLE mapping_ = nullptr;
    MicApoProbeCounters* counters_ = nullptr;
};
std::string ProbeStatus()
{
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, MicApoProbeMapping);
    if (!mapping)
    {
        DWORD error = GetLastError();
        if (error != ERROR_FILE_NOT_FOUND) throw std::runtime_error("Cannot inspect probe mapping: " + std::to_string(error));
        return "{\"kind\":\"probe-status\",\"mappingExists\":false,\"activeInstances\":0,\"activeLocks\":0}";
    }
    const auto* counters = static_cast<const MicApoProbeCounters*>(MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, sizeof(MicApoProbeCounters)));
    if (!counters) { CloseHandle(mapping); throw std::runtime_error("Cannot inspect mapped probe counters"); }
    std::ostringstream json;
    json << "{\"kind\":\"probe-status\",\"mappingExists\":true,\"processId\":" << counters->processId
        << ",\"activeInstances\":" << counters->activeInstances << ",\"activeLocks\":" << counters->activeLocks
        << ",\"processCalls\":" << counters->processCalls << '}';
    UnmapViewOfFile(counters);
    CloseHandle(mapping);
    return json.str();
}
void AwaitProbeStart(const std::wstring& readyName, const std::wstring& startName)
{
    if (readyName.empty() && startName.empty()) return;
    if (readyName.empty() || startName.empty()) throw std::runtime_error("Both probe handshake events are required");
    HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, readyName.c_str());
    HANDLE start = OpenEventW(SYNCHRONIZE, FALSE, startName.c_str());
    struct EventOwner { HANDLE value; ~EventOwner() { if (value) CloseHandle(value); } } readyOwner{ready}, startOwner{start};
    if (!ready || !start) throw std::runtime_error("Cannot open probe handshake events");
    if (!SetEvent(ready)) throw std::runtime_error("Cannot signal probe diagnostics readiness");
    if (WaitForSingleObject(start, 20000) != WAIT_OBJECT_0) throw std::runtime_error("Probe start handshake timed out");
}
struct ComponentCreated
{
    volatile LONG references = 2; // Controller and asynchronous callback.
    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HRESULT result = E_PENDING;
    std::wstring instance;
    ~ComponentCreated() { if (ready) CloseHandle(ready); }
    void Release() { if (InterlockedDecrement(&references) == 0) delete this; }
};
void WINAPI ComponentCreatedCallback(HSWDEVICE, HRESULT result, PVOID context, PCWSTR instance)
{
    auto* state = static_cast<ComponentCreated*>(context);
    state->result = result;
    try { if (instance) state->instance = instance; }
    catch (...) { state->result = E_OUTOFMEMORY; }
    SetEvent(state->ready);
    state->Release();
}
void HostMicComponent(const std::wstring& parent, int leaseSeconds, const std::wstring& output,
    const std::wstring& readyName, const std::wstring& stopName)
{
    if (parent.rfind(L"USB\\VID_3142&PID_0688&MI_00\\", 0) != 0 || output.empty()
        || readyName.empty() || stopName.empty() || leaseSeconds < 15 || leaseSeconds > 300)
        throw std::runtime_error("A verified FIFINE parent, output, events and bounded lease are required");
    HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, readyName.c_str());
    HANDLE stop = OpenEventW(SYNCHRONIZE, FALSE, stopName.c_str());
    struct EventOwner { HANDLE value; ~EventOwner() { if (value) CloseHandle(value); } } readyOwner{ready}, stopOwner{stop};
    if (!ready || !stop) throw std::runtime_error("Cannot open component controller events");
    auto* state = new ComponentCreated;
    if (!state->ready) { state->Release(); state->Release(); throw std::runtime_error("Cannot create component callback event"); }
    struct StateOwner { ComponentCreated* value; ~StateOwner() { value->Release(); } } stateOwner{state};
    SW_DEVICE_CREATE_INFO info{};
    info.cbSize = sizeof(info);
    info.pszInstanceId = L"PassThroughProbe.974E8C7F";
    info.pszzHardwareIds = L"SWC\\VEN_SBRG&AUDIO_EFFECTPACK_MICPROBE\0";
    info.CapabilityFlags = SWDeviceCapabilitiesSilentInstall | SWDeviceCapabilitiesDriverRequired;
    info.pszDeviceDescription = L"ScreenBridge microphone pass-through probe";
    HSWDEVICE device = nullptr;
    HRESULT created = SwDeviceCreate(L"ScreenBridgeMicApo", parent.c_str(), &info, 0, nullptr,
        ComponentCreatedCallback, state, &device);
    struct DeviceOwner { HSWDEVICE value; ~DeviceOwner() { if (value) SwDeviceClose(value); } } deviceOwner{device};
    if (FAILED(created)) { state->Release(); Require(created, "Create software APO child"); }
    if (WaitForSingleObject(state->ready, 15000) != WAIT_OBJECT_0)
        throw std::runtime_error("Software APO child callback timed out");
    Require(state->result, "Enumerate software APO child");
    DEVINST node = 0;
    ULONG status = 0, problem = 0;
    CONFIGRET located = CR_NO_SUCH_DEVNODE;
    CONFIGRET statusRead = CR_NO_SUCH_DEVNODE;
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(15);
    do
    {
        located = CM_Locate_DevNodeW(&node, const_cast<wchar_t*>(state->instance.c_str()), CM_LOCATE_DEVNODE_NORMAL);
        statusRead = located == CR_SUCCESS ? CM_Get_DevNode_Status(&status, &problem, node, 0) : located;
        if (located == CR_SUCCESS && statusRead == CR_SUCCESS
            && !(status & DN_HAS_PROBLEM) && (status & DN_STARTED)) break;
        Sleep(100);
    } while (std::chrono::steady_clock::now() < deadline);
    std::ostringstream json;
    json << "{\"kind\":\"software-apo-child\",\"instanceId\":" << Quote(state->instance)
        << ",\"parentId\":" << Quote(parent) << ",\"problemCode\":" << problem
        << ",\"configurationResult\":" << statusRead << ",\"statusFlags\":" << status
        << ",\"deviceEnumerated\":" << (located == CR_SUCCESS && statusRead == CR_SUCCESS && !(status & DN_HAS_PROBLEM) ? "true" : "false")
        << ",\"started\":" << (located == CR_SUCCESS && (status & DN_STARTED) && !(status & DN_HAS_PROBLEM) ? "true" : "false")
        << ",\"realMicrophoneApoLoadVerified\":false}";
    Write(output, json.str());
    if (!SetEvent(ready)) throw std::runtime_error("Cannot signal software child readiness");
    if (WaitForSingleObject(stop, static_cast<DWORD>(leaseSeconds) * 1000) != WAIT_OBJECT_0)
        throw std::runtime_error("Software APO child lease expired; device removed");
}
class LiveCapturePlayback
{
public:
    LiveCapturePlayback(IMMDeviceEnumerator* devices, const WAVEFORMATEX* capture)
    {
        Require(devices->GetDefaultAudioEndpoint(eRender, eMultimedia, &device_), "Get default playback");
        Require(device_->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, &client_), "Activate playback");
        ComPtr<IAudioClient2> propertiesClient;
        Require(client_.As(&propertiesClient), "Playback IAudioClient2");
        AudioClientProperties properties{sizeof(AudioClientProperties), FALSE, AudioCategory_Media, AUDCLNT_STREAMOPTIONS_RAW};
        Require(propertiesClient->SetClientProperties(&properties), "Set raw playback properties");
        WAVEFORMATEX* format = nullptr;
        Require(client_->GetMixFormat(&format), "Get playback format");
        struct Owner { WAVEFORMATEX* value; ~Owner() { CoTaskMemFree(value); } } owner{format};
        bool floating = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT
            || (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE && format->cbSize >= 22
                && reinterpret_cast<WAVEFORMATEXTENSIBLE*>(format)->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
        if (!floating || format->wBitsPerSample != 32 || format->nSamplesPerSec != capture->nSamplesPerSec)
            throw std::runtime_error("Live monitor requires matching float sample rates");
        channels_ = format->nChannels;
        captureChannels_ = capture->nChannels;
        Require(client_->Initialize(AUDCLNT_SHAREMODE_SHARED, 0, 1000000, 0, format, nullptr), "Initialize playback");
        Require(client_->GetBufferSize(&capacity_), "Get playback buffer size");
        Require(client_->GetService(IID_PPV_ARGS(&render_)), "Get render client");
        BYTE* buffer = nullptr;
        Require(render_->GetBuffer(capacity_, &buffer), "Get initial playback buffer");
        Require(render_->ReleaseBuffer(capacity_, AUDCLNT_BUFFERFLAGS_SILENT), "Initialize playback silence");
        Require(client_->Start(), "Start live playback");
        started_ = true;
    }
    ~LiveCapturePlayback() { if (started_) client_->Stop(); }
    void Push(const BYTE* data, UINT32 frames, bool silent)
    {
        UINT32 padding = 0;
        Require(client_->GetCurrentPadding(&padding), "Get playback padding");
        const UINT32 count = (std::min)(frames, capacity_ - (std::min)(padding, capacity_));
        if (!count) return;
        BYTE* buffer = nullptr;
        Require(render_->GetBuffer(count, &buffer), "Get live playback buffer");
        if (!silent && data)
        {
            auto* destination = reinterpret_cast<float*>(buffer);
            const auto* source = reinterpret_cast<const float*>(data);
            for (UINT32 frame = 0; frame < count; ++frame)
                for (UINT32 channel = 0; channel < channels_; ++channel)
                {
                    const UINT32 lane = captureChannels_ == 1 ? 0 : (std::min)(channel, static_cast<UINT32>(captureChannels_ - 1));
                    float value = source[static_cast<size_t>(frame) * captureChannels_ + lane] * 0.4f;
                    if (!std::isfinite(value)) value = 0;
                    destination[static_cast<size_t>(frame) * channels_ + channel] = (std::clamp)(value, -0.4f, 0.4f);
                }
        }
        Require(render_->ReleaseBuffer(count, silent || !data ? AUDCLNT_BUFFERFLAGS_SILENT : 0), "Release live playback buffer");
    }
private:
    ComPtr<IMMDevice> device_;
    ComPtr<IAudioClient> client_;
    ComPtr<IAudioRenderClient> render_;
    UINT32 capacity_ = 0;
    WORD channels_ = 0, captureChannels_ = 0;
    bool started_ = false;
};
std::string Capture(IMMDeviceEnumerator* devices, const std::wstring& endpointId, int seconds, bool probeLoad,
    const std::wstring& readyEvent, const std::wstring& startEvent, bool raw = false, bool monitor = false,
    const std::wstring& monitorStopEvent = L"")
{
    const std::string before = Defaults(devices);
    ComPtr<IMMDevice> device;
    Require(devices->GetDevice(endpointId.c_str(), &device), "GetDevice");
    ComPtr<IMMEndpoint> endpoint;
    Require(device.As(&endpoint), "IMMEndpoint");
    EDataFlow flow;
    Require(endpoint->GetDataFlow(&flow), "GetDataFlow");
    if (flow != eCapture) throw std::runtime_error("Only a capture endpoint is allowed");
    ProbeMapping probe;
    if (probeLoad) probe.Create();
    // Hold diagnostic counters before the controller rebuilds the graph.
    // Another recorder can reopen the microphone before this probe does.
    if (probeLoad) AwaitProbeStart(readyEvent, startEvent);
    ComPtr<IAudioClient> client;
    Require(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, &client), "Activate audio client");
    ComPtr<IAudioClient2> client2;
    Require(client.As(&client2), "IAudioClient2");
    AudioClientProperties properties{sizeof(AudioClientProperties), FALSE, AudioCategory_Communications,
        raw ? AUDCLNT_STREAMOPTIONS_RAW : AUDCLNT_STREAMOPTIONS_NONE};
    Require(client2->SetClientProperties(&properties), "SetClientProperties");
    WAVEFORMATEX* rawFormat = nullptr;
    Require(client->GetMixFormat(&rawFormat), "GetMixFormat");
    struct FormatOwner { WAVEFORMATEX* value; ~FormatOwner() { CoTaskMemFree(value); } } formatOwner{rawFormat};
    bool floating = rawFormat->wFormatTag == WAVE_FORMAT_IEEE_FLOAT
        || (rawFormat->wFormatTag == WAVE_FORMAT_EXTENSIBLE && rawFormat->cbSize >= 22
            && reinterpret_cast<WAVEFORMATEXTENSIBLE*>(rawFormat)->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
    Require(client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
        1000000, 0, rawFormat, nullptr), "Initialize shared capture");
    HANDLE event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!event) throw std::runtime_error("Cannot create capture event");
    struct HandleOwner { HANDLE value; ~HandleOwner() { CloseHandle(value); } } eventOwner{event};
    Require(client->SetEventHandle(event), "SetEventHandle");
    ComPtr<IAudioCaptureClient> capture;
    Require(client->GetService(IID_PPV_ARGS(&capture)), "GetService");
    std::unique_ptr<LiveCapturePlayback> playback;
    if (monitor)
    {
        if (!floating || rawFormat->wBitsPerSample != 32) throw std::runtime_error("Monitor requires float capture");
        playback = std::make_unique<LiveCapturePlayback>(devices, rawFormat);
    }
    Require(client->Start(), "Start capture");
    struct Stop { IAudioClient* value; ~Stop() { value->Stop(); } } stop{client.Get()};
    HANDLE monitorStop = monitor && !monitorStopEvent.empty() ? OpenEventW(SYNCHRONIZE, FALSE, monitorStopEvent.c_str()) : nullptr;
    struct StopEventOwner { HANDLE value; ~StopEventOwner() { if (value) CloseHandle(value); } } stopOwner{monitorStop};
    if (monitor && !monitorStopEvent.empty() && !monitorStop) throw std::runtime_error("Cannot open monitor stop event");
    if (monitor && !readyEvent.empty())
    {
        HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, readyEvent.c_str());
        if (!ready) throw std::runtime_error("Cannot open monitor ready event");
        BOOL signaled = SetEvent(ready);
        CloseHandle(ready);
        if (!signaled) throw std::runtime_error("Cannot signal monitor readiness");
    }
    UINT64 frames = 0, packets = 0, silentFrames = 0, discontinuities = 0;
    double peak = 0, sine = 0, cosine = 0, sine660 = 0, cosine660 = 0, sumSquares = 0;
    UINT64 observedSamples = 0;
    const auto started = std::chrono::steady_clock::now();
    while (std::chrono::steady_clock::now() - started < std::chrono::seconds(seconds))
    {
        if (monitorStop && WaitForSingleObject(monitorStop, 0) == WAIT_OBJECT_0) break;
        DWORD wait = WaitForSingleObject(event, 300);
        if (wait == WAIT_FAILED) throw std::runtime_error("Capture wait failed");
        UINT32 available = 0;
        Require(capture->GetNextPacketSize(&available), "GetNextPacketSize");
        while (available)
        {
            BYTE* data = nullptr;
            UINT32 received = 0;
            DWORD flags = 0;
            Require(capture->GetBuffer(&data, &received, &flags, nullptr, nullptr), "GetBuffer");
            if (playback) playback->Push(data, received, (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0);
            ++packets; frames += received;
            if (flags & AUDCLNT_BUFFERFLAGS_SILENT) silentFrames += received;
            else if (floating && rawFormat->wBitsPerSample == 32 && data)
            {
                const auto* samples = reinterpret_cast<const float*>(data);
                for (size_t index = 0; index < static_cast<size_t>(received) * rawFormat->nChannels; ++index)
                    if (std::isfinite(samples[index])) peak = std::max(peak, std::abs(static_cast<double>(samples[index])));
            }
            if (floating && rawFormat->wBitsPerSample == 32)
            {
                const auto* samples = reinterpret_cast<const float*>(data);
                for (UINT32 frame = 0; frame < received; ++frame)
                {
                    double value = samples && !(flags & AUDCLNT_BUFFERFLAGS_SILENT)
                        ? samples[static_cast<size_t>(frame) * rawFormat->nChannels] : 0;
                    if (!std::isfinite(value)) value = 0;
                    const double phase = static_cast<double>(observedSamples) * 6.283185307179586 * 440 / rawFormat->nSamplesPerSec;
                    sine += value * std::sin(phase);
                    cosine += value * std::cos(phase);
                    const double phase660 = static_cast<double>(observedSamples) * 6.283185307179586 * 660 / rawFormat->nSamplesPerSec;
                    sine660 += value * std::sin(phase660);
                    cosine660 += value * std::cos(phase660);
                    sumSquares += value * value;
                    ++observedSamples;
                }
            }
            if (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) ++discontinuities;
            Require(capture->ReleaseBuffer(received), "ReleaseBuffer");
            Require(capture->GetNextPacketSize(&available), "GetNextPacketSize");
        }
    }
    Require(client->Stop(), "Stop capture");
    const std::string after = Defaults(devices);
    std::ostringstream json;
    json << "{\"kind\":" << (probeLoad ? "\"probe-load\"" : "\"capture-baseline\"")
        << ",\"endpointId\":" << Quote(DeviceId(device.Get()))
        << ",\"endpointName\":" << Quote(Property(device.Get(), PKEY_Device_FriendlyName))
        << ",\"seconds\":" << seconds << ",\"sampleRate\":" << rawFormat->nSamplesPerSec
        << ",\"channels\":" << rawFormat->nChannels << ",\"frames\":" << frames
        << ",\"packets\":" << packets << ",\"silentFrames\":" << silentFrames
        << ",\"discontinuities\":" << discontinuities << ",\"peak\":" << peak
        << ",\"tone440Amplitude\":" << (observedSamples ? 2 * std::sqrt(sine * sine + cosine * cosine) / observedSamples : 0)
        << ",\"tone660Amplitude\":" << (observedSamples ? 2 * std::sqrt(sine660 * sine660 + cosine660 * cosine660) / observedSamples : 0)
        << ",\"rawCapture\":" << (raw ? "true" : "false")
        << ",\"livePlayback\":" << (monitor ? "true" : "false")
        << ",\"rms\":" << (observedSamples ? std::sqrt(sumSquares / observedSamples) : 0)
        << ",\"defaultsBefore\":" << before << ",\"defaultsAfter\":" << after
        << ",\"defaultsUnchanged\":" << (before == after ? "true" : "false")
        << ",\"audioSaved\":false,\"probeProcessId\":" << GetCurrentProcessId();
    if (probeLoad)
    {
        const auto* counters = probe.Get();
        json << ",\"apoProcessId\":" << counters->processId
            << ",\"apoInitializations\":" << counters->initializations
            << ",\"apoLocks\":" << counters->locks
            << ",\"apoProcessCalls\":" << counters->processCalls
            << ",\"apoFrames\":" << counters->frames
            << ",\"apoInputValidFrames\":" << counters->inputValidFrames
            << ",\"apoInputSilentFrames\":" << counters->inputSilentFrames
            << ",\"apoInputPeak\":" << counters->inputPeakMillion / 1000000.0
            << ",\"apoOutputPeak\":" << counters->outputPeakMillion / 1000000.0
            << ",\"apoChannels\":" << counters->lastChannels
            << ",\"apoSampleRate\":" << counters->lastSampleRate
            << ",\"loadedOutsideProbeProcess\":"
            << (counters->processId != 0 && static_cast<DWORD>(counters->processId) != GetCurrentProcessId()
                && counters->locks > 0 && counters->processCalls > 0 ? "true" : "false");
    }
    json << ",\"capturePacketsReceived\":" << (frames > 0 && packets > 0 ? "true" : "false") << '}';
    return json.str();
}
}

int wmain(int argc, wchar_t** argv)
{
    const HRESULT initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    int resultCode = 0;
    try
    {
        Require(initialized, "CoInitializeEx");
        if (argc < 2) throw std::runtime_error("Usage: inventory|capture|probe-load|selftest [--endpoint ID] [--seconds 3] [--dll PATH] [--out PATH]");
        std::wstring endpoint, dll, output, readyEvent, startEvent, parent, stopEvent;
        int seconds = 3;
        int leaseSeconds = 180;
        for (int index = 2; index < argc; index += 2)
        {
            if (index + 1 == argc) throw std::runtime_error("Missing option value");
            const std::wstring option(argv[index]);
            if (option == L"--endpoint") endpoint = argv[index + 1];
            else if (option == L"--dll") dll = argv[index + 1];
            else if (option == L"--out") output = argv[index + 1];
            else if (option == L"--ready-event") readyEvent = argv[index + 1];
            else if (option == L"--start-event") startEvent = argv[index + 1];
            else if (option == L"--parent") parent = argv[index + 1];
            else if (option == L"--stop-event") stopEvent = argv[index + 1];
            else if (option == L"--lease-seconds") leaseSeconds = std::stoi(argv[index + 1]);
            else if (option == L"--seconds") seconds = std::stoi(argv[index + 1]);
            else throw std::runtime_error("Unknown option");
        }
        const std::wstring mode(argv[1]);
        if (seconds < 1 || seconds > (mode == L"monitor" ? 60 : 15)) throw std::runtime_error("Invalid bounded capture duration");
        if (mode == L"selftest")
        {
            if (dll.empty()) throw std::runtime_error("selftest requires --dll with an absolute path");
            unsigned assertions = TestPassThrough(dll.c_str());
            Write(output, "{\"kind\":\"offline-contract-test\",\"passed\":" + std::to_string(assertions)
                + ",\"systemRegistrationChanged\":false,\"realMicrophoneApoLoadVerified\":false}");
        }
        else if (mode == L"probe-status") Write(output, ProbeStatus());
        else if (mode == L"component-host") HostMicComponent(parent, leaseSeconds, output, readyEvent, stopEvent);
        else if (mode == L"register")
        {
            ComPtr<IAudioProcessingObject> apo;
            Require(CoCreateInstance(MicApoClsid, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&apo)), "Activate registered APO class");
            APO_REG_PROPERTIES* registration = nullptr;
            Require(apo->GetRegistrationProperties(&registration), "GetRegistrationProperties");
            const HRESULT registered = RegisterAPO(registration);
            CoTaskMemFree(registration);
            Require(registered, "Windows SDK RegisterAPO");
            Write(output, "{\"kind\":\"sdk-registration\",\"registered\":true,\"processId\":" + std::to_string(GetCurrentProcessId()) + "}");
        }
        else if (mode == L"unregister")
        {
            Require(UnregisterAPO(MicApoClsid), "Windows SDK UnregisterAPO");
            Write(output, "{\"kind\":\"sdk-unregistration\",\"unregistered\":true}");
        }
        else
        {
            ComPtr<IMMDeviceEnumerator> devices;
            Require(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&devices)), "Create endpoint enumerator");
            if (mode == L"inventory") Write(output, Inventory(devices.Get()));
            else if (mode == L"capture" || mode == L"capture-raw" || mode == L"probe-load" || mode == L"monitor")
            {
                if (endpoint.empty()) throw std::runtime_error("An explicit capture endpoint ID is required");
                if (mode != L"probe-load" && mode != L"monitor" && (!readyEvent.empty() || !startEvent.empty()))
                    throw std::runtime_error("Handshake events apply only to probe-load");
                const std::string report = Capture(devices.Get(), endpoint, seconds, mode == L"probe-load", readyEvent, startEvent, mode == L"capture-raw", mode == L"monitor", stopEvent);
                Write(output, report);
                const bool succeeded = report.find("\"capturePacketsReceived\":true") != std::string::npos
                    && (mode != L"probe-load" || report.find("\"loadedOutsideProbeProcess\":true") != std::string::npos);
                if (!succeeded) resultCode = 3;
            }
            else throw std::runtime_error("Unknown operation");
        }
        if (SUCCEEDED(initialized)) CoUninitialize();
        return resultCode;
    }
    catch (const std::exception& error)
    {
        std::cerr << error.what() << '\n';
        if (SUCCEEDED(initialized)) CoUninitialize();
        return 1;
    }
}
