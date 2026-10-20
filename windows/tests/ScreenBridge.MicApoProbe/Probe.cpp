#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioenginebaseapo.h>
#include <functiondiscoverykeys_devpkey.h>
#include <ks.h>
#include <ksmedia.h>
#include <sddl.h>
#include <tlhelp32.h>
#include <wrl/client.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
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
        counters_->version = 1;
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
std::string Capture(IMMDeviceEnumerator* devices, const std::wstring& endpointId, int seconds, bool probeLoad)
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
    ComPtr<IAudioClient> client;
    Require(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, &client), "Activate audio client");
    ComPtr<IAudioClient2> client2;
    Require(client.As(&client2), "IAudioClient2");
    AudioClientProperties properties{sizeof(AudioClientProperties), FALSE, AudioCategory_Communications, AUDCLNT_STREAMOPTIONS_NONE};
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
    Require(client->Start(), "Start capture");
    struct Stop { IAudioClient* value; ~Stop() { value->Stop(); } } stop{client.Get()};
    UINT64 frames = 0, packets = 0, silentFrames = 0, discontinuities = 0;
    double peak = 0;
    const auto started = std::chrono::steady_clock::now();
    while (std::chrono::steady_clock::now() - started < std::chrono::seconds(seconds))
    {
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
            ++packets; frames += received;
            if (flags & AUDCLNT_BUFFERFLAGS_SILENT) silentFrames += received;
            else if (floating && rawFormat->wBitsPerSample == 32 && data)
            {
                const auto* samples = reinterpret_cast<const float*>(data);
                for (size_t index = 0; index < static_cast<size_t>(received) * rawFormat->nChannels; ++index)
                    if (std::isfinite(samples[index])) peak = std::max(peak, std::abs(static_cast<double>(samples[index])));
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
        std::wstring endpoint, dll, output;
        int seconds = 3;
        for (int index = 2; index < argc; index += 2)
        {
            if (index + 1 == argc) throw std::runtime_error("Missing option value");
            const std::wstring option(argv[index]);
            if (option == L"--endpoint") endpoint = argv[index + 1];
            else if (option == L"--dll") dll = argv[index + 1];
            else if (option == L"--out") output = argv[index + 1];
            else if (option == L"--seconds") seconds = std::stoi(argv[index + 1]);
            else throw std::runtime_error("Unknown option");
        }
        if (seconds < 1 || seconds > 15) throw std::runtime_error("Capture duration must be 1 to 15 seconds");
        const std::wstring mode(argv[1]);
        if (mode == L"selftest")
        {
            if (dll.empty()) throw std::runtime_error("selftest requires --dll with an absolute path");
            unsigned assertions = TestPassThrough(dll.c_str());
            Write(output, "{\"kind\":\"offline-contract-test\",\"passed\":" + std::to_string(assertions)
                + ",\"systemRegistrationChanged\":false,\"realMicrophoneApoLoadVerified\":false}");
        }
        else if (mode == L"probe-status") Write(output, ProbeStatus());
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
            else if (mode == L"capture" || mode == L"probe-load")
            {
                if (endpoint.empty()) throw std::runtime_error("An explicit capture endpoint ID is required");
                const std::string report = Capture(devices.Get(), endpoint, seconds, mode == L"probe-load");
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
