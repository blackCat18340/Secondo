#include <windows.h>
#include <swdevice.h>
#include <setupapi.h>
#include <hidsdi.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <vector>

#include "../../shared/ScreenBridgeDisplayControl.h"

namespace
{
    using Microsoft::WRL::ComPtr;

    struct CreateContext
    {
        HANDLE Event;
        HRESULT Result;
    };

    struct MonitorSearch
    {
        PCWSTR DeviceName;
        HMONITOR Monitor;
    };

    void WINAPI OnDeviceCreated(
        HSWDEVICE softwareDevice,
        HRESULT createResult,
        void* rawContext,
        PCWSTR deviceInstanceId)
    {
        UNREFERENCED_PARAMETER(softwareDevice);
        UNREFERENCED_PARAMETER(deviceInstanceId);

        auto* context = static_cast<CreateContext*>(rawContext);
        context->Result = createResult;
        SetEvent(context->Event);
    }

    HRESULT CreatePersistentSoftwareDevice(
        PCWSTR enumeratorName,
        PCWSTR instanceId,
        PCWSTR hardwareIds,
        PCWSTR description,
        HSWDEVICE* deviceHandle)
    {
        if (deviceHandle == nullptr)
        {
            return E_POINTER;
        }
        *deviceHandle = nullptr;

        HANDLE createdEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (createdEvent == nullptr)
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }

        CreateContext context{ createdEvent, E_PENDING };
        SW_DEVICE_CREATE_INFO createInfo{};
        createInfo.cbSize = sizeof(createInfo);
        createInfo.pszInstanceId = instanceId;
        createInfo.pszzHardwareIds = hardwareIds;
        createInfo.pszzCompatibleIds = hardwareIds;
        createInfo.pszDeviceDescription = description;
        createInfo.CapabilityFlags =
            SWDeviceCapabilitiesRemovable
            | SWDeviceCapabilitiesSilentInstall
            | SWDeviceCapabilitiesDriverRequired;

        HSWDEVICE softwareDevice = nullptr;
        HRESULT result = SwDeviceCreate(
            enumeratorName,
            L"HTREE\\ROOT\\0",
            &createInfo,
            0,
            nullptr,
            OnDeviceCreated,
            &context,
            &softwareDevice);
        if (FAILED(result))
        {
            CloseHandle(createdEvent);
            return result;
        }

        DWORD waitResult = WaitForSingleObject(createdEvent, 20'000);
        DWORD waitError =
            waitResult == WAIT_FAILED ? GetLastError() : ERROR_SUCCESS;
        CloseHandle(createdEvent);
        if (waitResult != WAIT_OBJECT_0)
        {
            SwDeviceClose(softwareDevice);
            return waitResult == WAIT_TIMEOUT
                ? HRESULT_FROM_WIN32(ERROR_TIMEOUT)
                : HRESULT_FROM_WIN32(waitError);
        }
        if (FAILED(context.Result))
        {
            SwDeviceClose(softwareDevice);
            return context.Result;
        }

        result = SwDeviceSetLifetime(
            softwareDevice,
            SWDeviceLifetimeParentPresent);
        if (FAILED(result))
        {
            SwDeviceClose(softwareDevice);
            return result;
        }

        *deviceHandle = softwareDevice;
        return S_OK;
    }

    HRESULT OpenDeviceInterface(
        const GUID& interfaceGuid,
        ACCESS_MASK access,
        HANDLE* controlHandle)
    {
        if (controlHandle == nullptr)
        {
            return E_POINTER;
        }
        *controlHandle = INVALID_HANDLE_VALUE;

        HDEVINFO deviceInfo = SetupDiGetClassDevsW(
            &interfaceGuid,
            nullptr,
            nullptr,
            DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfo == INVALID_HANDLE_VALUE)
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }

        HRESULT result = HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        bool enumeratedInterface = false;
        for (DWORD index = 0; ; ++index)
        {
            SP_DEVICE_INTERFACE_DATA interfaceData{};
            interfaceData.cbSize = sizeof(interfaceData);
            if (!SetupDiEnumDeviceInterfaces(
                    deviceInfo,
                    nullptr,
                    &interfaceGuid,
                    index,
                    &interfaceData))
            {
                DWORD error = GetLastError();
                if (error != ERROR_NO_MORE_ITEMS)
                {
                    result = HRESULT_FROM_WIN32(error);
                }
                else if (!enumeratedInterface)
                {
                    result = HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
                }
                break;
            }
            enumeratedInterface = true;

            DWORD requiredSize = 0;
            SetupDiGetDeviceInterfaceDetailW(
                deviceInfo,
                &interfaceData,
                nullptr,
                0,
                &requiredSize,
                nullptr);
            if (requiredSize
                < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W))
            {
                continue;
            }

            std::vector<BYTE> detailStorage(requiredSize);
            auto* detail =
                reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(
                    detailStorage.data());
            detail->cbSize = sizeof(*detail);
            if (!SetupDiGetDeviceInterfaceDetailW(
                    deviceInfo,
                    &interfaceData,
                    detail,
                    requiredSize,
                    nullptr,
                    nullptr))
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                continue;
            }

            HANDLE handle = CreateFileW(
                detail->DevicePath,
                access,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr,
                OPEN_EXISTING,
                FILE_ATTRIBUTE_NORMAL,
                nullptr);
            if (handle == INVALID_HANDLE_VALUE)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                continue;
            }

            *controlHandle = handle;
            result = S_OK;
            break;
        }

        SetupDiDestroyDeviceInfoList(deviceInfo);
        return result;
    }

    HRESULT OpenInputControl(HANDLE* controlHandle)
    {
        if (controlHandle == nullptr)
        {
            return E_POINTER;
        }
        *controlHandle = INVALID_HANDLE_VALUE;

        GUID hidGuid{};
        HidD_GetHidGuid(&hidGuid);
        HDEVINFO deviceInfo = SetupDiGetClassDevsW(
            &hidGuid,
            nullptr,
            nullptr,
            DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfo == INVALID_HANDLE_VALUE)
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }

        HRESULT result = HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        for (DWORD index = 0; ; ++index)
        {
            SP_DEVICE_INTERFACE_DATA interfaceData{};
            interfaceData.cbSize = sizeof(interfaceData);
            if (!SetupDiEnumDeviceInterfaces(
                    deviceInfo,
                    nullptr,
                    &hidGuid,
                    index,
                    &interfaceData))
            {
                DWORD error = GetLastError();
                if (error != ERROR_NO_MORE_ITEMS)
                {
                    result = HRESULT_FROM_WIN32(error);
                }
                break;
            }

            DWORD requiredSize = 0;
            SetupDiGetDeviceInterfaceDetailW(
                deviceInfo,
                &interfaceData,
                nullptr,
                0,
                &requiredSize,
                nullptr);
            if (requiredSize
                < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W))
            {
                continue;
            }

            std::vector<BYTE> detailStorage(requiredSize);
            auto* detail =
                reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(
                    detailStorage.data());
            detail->cbSize = sizeof(*detail);
            if (!SetupDiGetDeviceInterfaceDetailW(
                    deviceInfo,
                    &interfaceData,
                    detail,
                    requiredSize,
                    nullptr,
                    nullptr))
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                continue;
            }

            HANDLE handle = CreateFileW(
                detail->DevicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr,
                OPEN_EXISTING,
                FILE_ATTRIBUTE_NORMAL,
                nullptr);
            if (handle == INVALID_HANDLE_VALUE)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                continue;
            }

            HIDD_ATTRIBUTES hidAttributes{};
            hidAttributes.Size = sizeof(hidAttributes);
            PHIDP_PREPARSED_DATA preparsedData = nullptr;
            HIDP_CAPS capabilities{};
            bool matches =
                HidD_GetAttributes(handle, &hidAttributes)
                && hidAttributes.VendorID == 0x5342
                && hidAttributes.ProductID == 0x0001
                && HidD_GetPreparsedData(
                    handle,
                    &preparsedData)
                && HidP_GetCaps(
                    preparsedData,
                    &capabilities) == HIDP_STATUS_SUCCESS
                && capabilities.UsagePage == 0xFF00
                && capabilities.Usage == 0x0001
                && capabilities.OutputReportByteLength == 8;
            if (preparsedData != nullptr)
            {
                HidD_FreePreparsedData(preparsedData);
            }
            if (!matches)
            {
                CloseHandle(handle);
                continue;
            }

            *controlHandle = handle;
            result = S_OK;
            break;
        }

        SetupDiDestroyDeviceInfoList(deviceInfo);
        return result;
    }

    HRESULT ResolveDisplayDeviceName(
        PCWSTR monitorDevicePath,
        PWSTR deviceName,
        size_t deviceNameLength)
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
                        == 0
                    || _wcsicmp(
                           monitor.DeviceID,
                           monitorDevicePath)
                        != 0)
                {
                    continue;
                }

                errno_t copyResult = wcscpy_s(
                    deviceName,
                    deviceNameLength,
                    adapter.DeviceName);
                return copyResult == 0
                    ? S_OK
                    : E_INVALIDARG;
            }
        }
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    }

    BOOL CALLBACK FindMonitorCallback(
        HMONITOR monitor,
        HDC,
        LPRECT,
        LPARAM context)
    {
        auto* search = reinterpret_cast<MonitorSearch*>(context);
        MONITORINFOEXW info{};
        info.cbSize = sizeof(info);
        if (GetMonitorInfoW(monitor, &info)
            && _wcsicmp(info.szDevice, search->DeviceName) == 0)
        {
            search->Monitor = monitor;
            return FALSE;
        }
        return TRUE;
    }

    HRESULT ResolveMonitor(
        PCWSTR monitorDevicePath,
        HMONITOR* monitor)
    {
        WCHAR deviceName[CCHDEVICENAME]{};
        HRESULT result = ResolveDisplayDeviceName(
            monitorDevicePath,
            deviceName,
            ARRAYSIZE(deviceName));
        if (FAILED(result))
        {
            return result;
        }

        MonitorSearch search{ deviceName, nullptr };
        BOOL enumerationResult = EnumDisplayMonitors(
            nullptr,
            nullptr,
            FindMonitorCallback,
            reinterpret_cast<LPARAM>(&search));
        if (search.Monitor == nullptr)
        {
            if (!enumerationResult)
            {
                DWORD error = GetLastError();
                if (error != ERROR_SUCCESS)
                {
                    return HRESULT_FROM_WIN32(error);
                }
            }
            return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        }
        *monitor = search.Monitor;
        return S_OK;
    }
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeGetDisplayGpuName(
    PCWSTR monitorDevicePath,
    PWSTR gpuName,
    ULONG gpuNameLength)
{
    if (monitorDevicePath == nullptr
        || monitorDevicePath[0] == L'\0'
        || gpuName == nullptr
        || gpuNameLength == 0)
    {
        return E_INVALIDARG;
    }
    gpuName[0] = L'\0';

    HMONITOR monitor = nullptr;
    HRESULT result = ResolveMonitor(monitorDevicePath, &monitor);
    if (FAILED(result))
    {
        return result;
    }

    ComPtr<IDXGIFactory1> factory;
    result = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    if (FAILED(result))
    {
        return result;
    }

    for (UINT adapterIndex = 0; ; ++adapterIndex)
    {
        ComPtr<IDXGIAdapter1> adapter;
        result = factory->EnumAdapters1(
            adapterIndex,
            adapter.GetAddressOf());
        if (result == DXGI_ERROR_NOT_FOUND)
        {
            break;
        }
        if (FAILED(result))
        {
            return result;
        }

        for (UINT outputIndex = 0; ; ++outputIndex)
        {
            ComPtr<IDXGIOutput> output;
            result = adapter->EnumOutputs(
                outputIndex,
                output.GetAddressOf());
            if (result == DXGI_ERROR_NOT_FOUND)
            {
                break;
            }
            if (FAILED(result))
            {
                return result;
            }

            DXGI_OUTPUT_DESC outputDescription{};
            result = output->GetDesc(&outputDescription);
            if (FAILED(result))
            {
                return result;
            }
            if (outputDescription.Monitor != monitor)
            {
                continue;
            }

            DXGI_ADAPTER_DESC1 adapterDescription{};
            result = adapter->GetDesc1(&adapterDescription);
            if (FAILED(result))
            {
                return result;
            }
            size_t requiredLength =
                wcslen(adapterDescription.Description) + 1;
            if (requiredLength > static_cast<size_t>(gpuNameLength))
            {
                return HRESULT_FROM_WIN32(
                    ERROR_INSUFFICIENT_BUFFER);
            }
            return wcscpy_s(
                       gpuName,
                       gpuNameLength,
                       adapterDescription.Description)
                    == 0
                ? S_OK
                : E_INVALIDARG;
        }
    }
    return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeCreateAdapter(HSWDEVICE* displayHandle)
{
    return CreatePersistentSoftwareDevice(
        L"ScreenBridgeIdd",
        L"ScreenBridgeIdd",
        L"ScreenBridgeIdd\0\0",
        L"ScreenBridge USB Display",
        displayHandle);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeCreateInputDevice(HSWDEVICE* inputHandle)
{
    return CreatePersistentSoftwareDevice(
        L"ScreenBridgeInput",
        L"ScreenBridgeInput",
        L"ScreenBridgeInput\0\0",
        L"ScreenBridge Virtual Input",
        inputHandle);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeCreateAudioDevice(HSWDEVICE* audioHandle)
{
    return CreatePersistentSoftwareDevice(
        L"ScreenBridgeAudio",
        L"ScreenBridgeAudio",
        L"Root\\ScreenBridgeAudio\0\0",
        L"ScreenBridge Virtual Audio",
        audioHandle);
}

extern "C" __declspec(dllexport)
void WINAPI ScreenBridgeCloseAudioDevice(HSWDEVICE audioHandle)
{
    if (audioHandle != nullptr)
    {
        SwDeviceClose(audioHandle);
    }
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgePrepareAudioDeviceRemoval(
    HSWDEVICE audioHandle)
{
    if (audioHandle == nullptr)
    {
        return E_HANDLE;
    }
    return SwDeviceSetLifetime(
        audioHandle,
        SWDeviceLifetimeHandle);
}

extern "C" __declspec(dllexport)
void WINAPI ScreenBridgeCloseInputDevice(HSWDEVICE inputHandle)
{
    if (inputHandle != nullptr)
    {
        SwDeviceClose(inputHandle);
    }
}

extern "C" __declspec(dllexport)
void WINAPI ScreenBridgeCloseAdapter(HSWDEVICE displayHandle)
{
    if (displayHandle != nullptr)
    {
        SwDeviceClose(displayHandle);
    }
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgePrepareAdapterRemoval(
    HSWDEVICE displayHandle)
{
    if (displayHandle == nullptr)
    {
        return E_HANDLE;
    }
    return SwDeviceSetLifetime(
        displayHandle,
        SWDeviceLifetimeHandle);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeOpenDisplayControl(HANDLE* controlHandle)
{
    return OpenDeviceInterface(
        GUID_DEVINTERFACE_SCREENBRIDGE_DISPLAY,
        GENERIC_READ | GENERIC_WRITE,
        controlHandle);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeOpenInputControl(HANDLE* controlHandle)
{
    return OpenInputControl(controlHandle);
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeAddMonitor(
    HANDLE controlHandle,
    ULONG nativeWidth,
    ULONG nativeHeight,
    ULONG physicalWidthMm,
    ULONG physicalHeightMm,
    ULONG* monitorIndex)
{
    if (controlHandle == nullptr
        || controlHandle == INVALID_HANDLE_VALUE
        || monitorIndex == nullptr)
    {
        return E_INVALIDARG;
    }

    if ((nativeWidth == 0) != (nativeHeight == 0)
        || nativeWidth > 8192
        || nativeHeight > 8192
        || (nativeWidth != 0
            && (nativeWidth < 320
                || nativeHeight < 320
                || (nativeWidth & 1) != 0
                || (nativeHeight & 1) != 0)))
    {
        return E_INVALIDARG;
    }
    if ((physicalWidthMm == 0) != (physicalHeightMm == 0)
        || physicalWidthMm > 2000
        || physicalHeightMm > 2000
        || (physicalWidthMm != 0
            && (physicalWidthMm < 10
                || physicalHeightMm < 10)))
    {
        return E_INVALIDARG;
    }

    SCREENBRIDGE_MONITOR_CREATE create{};
    create.NativeWidth = nativeWidth;
    create.NativeHeight = nativeHeight;
    create.PhysicalWidthMm = physicalWidthMm;
    create.PhysicalHeightMm = physicalHeightMm;
    DWORD bytesReturned = 0;
    ULONG index = 0;
    if (!DeviceIoControl(
            controlHandle,
            IOCTL_SCREENBRIDGE_ADD_MONITOR,
            &create,
            sizeof(create),
            &index,
            sizeof(index),
            &bytesReturned,
            nullptr))
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }
    if (bytesReturned != sizeof(index))
    {
        return HRESULT_FROM_WIN32(ERROR_INVALID_DATA);
    }

    *monitorIndex = index;
    return S_OK;
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeRemoveMonitor(
    HANDLE controlHandle,
    ULONG monitorIndex)
{
    if (controlHandle == nullptr || controlHandle == INVALID_HANDLE_VALUE)
    {
        return E_INVALIDARG;
    }

    DWORD bytesReturned = 0;
    if (!DeviceIoControl(
            controlHandle,
            IOCTL_SCREENBRIDGE_REMOVE_MONITOR,
            &monitorIndex,
            sizeof(monitorIndex),
            nullptr,
            0,
            &bytesReturned,
            nullptr))
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }
    return S_OK;
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeReplaceMonitor(
    HANDLE controlHandle,
    ULONG monitorIndex,
    ULONG nativeWidth,
    ULONG nativeHeight,
    ULONG physicalWidthMm,
    ULONG physicalHeightMm)
{
    if (controlHandle == nullptr
        || controlHandle == INVALID_HANDLE_VALUE
        || (nativeWidth == 0) != (nativeHeight == 0)
        || nativeWidth > 8192
        || nativeHeight > 8192
        || (nativeWidth != 0
            && (nativeWidth < 320
                || nativeHeight < 320
                || (nativeWidth & 1) != 0
                || (nativeHeight & 1) != 0))
        || (physicalWidthMm == 0) != (physicalHeightMm == 0)
        || physicalWidthMm > 2000
        || physicalHeightMm > 2000
        || (physicalWidthMm != 0
            && (physicalWidthMm < 10
                || physicalHeightMm < 10)))
    {
        return E_INVALIDARG;
    }

    SCREENBRIDGE_MONITOR_REPLACE replacement{};
    replacement.MonitorIndex = monitorIndex;
    replacement.NativeWidth = nativeWidth;
    replacement.NativeHeight = nativeHeight;
    replacement.PhysicalWidthMm = physicalWidthMm;
    replacement.PhysicalHeightMm = physicalHeightMm;
    DWORD bytesReturned = 0;
    if (!DeviceIoControl(
            controlHandle,
            IOCTL_SCREENBRIDGE_REPLACE_MONITOR,
            &replacement,
            sizeof(replacement),
            nullptr,
            0,
            &bytesReturned,
            nullptr))
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }
    return S_OK;
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeQueryDisplayDriverVersion(
    HANDLE controlHandle,
    ULONG* version)
{
    if (controlHandle == nullptr
        || controlHandle == INVALID_HANDLE_VALUE
        || version == nullptr)
    {
        return E_INVALIDARG;
    }

    DWORD bytesReturned = 0;
    ULONG driverVersion = 0;
    if (!DeviceIoControl(
            controlHandle,
            IOCTL_SCREENBRIDGE_QUERY_VERSION,
            nullptr,
            0,
            &driverVersion,
            sizeof(driverVersion),
            &bytesReturned,
            nullptr))
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }
    if (bytesReturned != sizeof(driverVersion))
    {
        return HRESULT_FROM_WIN32(ERROR_INVALID_DATA);
    }

    *version = driverVersion;
    return S_OK;
}

extern "C" __declspec(dllexport)
void WINAPI ScreenBridgeCloseDisplayControl(HANDLE controlHandle)
{
    if (controlHandle != nullptr && controlHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(controlHandle);
    }
}
