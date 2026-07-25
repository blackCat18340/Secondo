#include <windows.h>
#include <swdevice.h>
#include <setupapi.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <vector>

#include "../../shared/ScreenBridgeDisplayControl.h"

namespace
{
    struct CreateContext
    {
        HANDLE Event;
        HRESULT Result;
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
}

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeCreateAdapter(HSWDEVICE* displayHandle)
{
    if (displayHandle == nullptr)
    {
        return E_POINTER;
    }
    *displayHandle = nullptr;

    HANDLE createdEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (createdEvent == nullptr)
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    CreateContext context{ createdEvent, E_PENDING };
    SW_DEVICE_CREATE_INFO createInfo{};
    createInfo.cbSize = sizeof(createInfo);
    createInfo.pszInstanceId = L"ScreenBridgeIdd";
    createInfo.pszzHardwareIds = L"ScreenBridgeIdd\0\0";
    createInfo.pszzCompatibleIds = L"ScreenBridgeIdd\0\0";
    createInfo.pszDeviceDescription = L"ScreenBridge USB Display";
    createInfo.CapabilityFlags =
        SWDeviceCapabilitiesRemovable
        | SWDeviceCapabilitiesSilentInstall
        | SWDeviceCapabilitiesDriverRequired;

    HSWDEVICE softwareDevice = nullptr;
    HRESULT result = SwDeviceCreate(
        L"ScreenBridgeIdd",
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
    DWORD waitError = waitResult == WAIT_FAILED ? GetLastError() : ERROR_SUCCESS;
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

    // Keep one adapter enumerated and let the app hot-plug monitors through
    // the control IOCTLs. This mirrors the lifecycle of a physical USB display
    // adapter and avoids rebuilding the PnP stack for each button click.
    result = SwDeviceSetLifetime(
        softwareDevice,
        SWDeviceLifetimeParentPresent);
    if (FAILED(result))
    {
        SwDeviceClose(softwareDevice);
        return result;
    }

    *displayHandle = softwareDevice;
    return S_OK;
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
HRESULT WINAPI ScreenBridgeOpenDisplayControl(HANDLE* controlHandle)
{
    if (controlHandle == nullptr)
    {
        return E_POINTER;
    }
    *controlHandle = INVALID_HANDLE_VALUE;

    HDEVINFO deviceInfo = SetupDiGetClassDevsW(
        &GUID_DEVINTERFACE_SCREENBRIDGE_DISPLAY,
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
                &GUID_DEVINTERFACE_SCREENBRIDGE_DISPLAY,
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
        if (requiredSize < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W))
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

        *controlHandle = handle;
        result = S_OK;
        break;
    }

    SetupDiDestroyDeviceInfoList(deviceInfo);
    return result;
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
        || nativeWidth < 320
        || nativeHeight < 320
        || nativeWidth > 8192
        || nativeHeight > 8192
        || (nativeWidth & 1) != 0
        || (nativeHeight & 1) != 0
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

extern "C" __declspec(dllexport)
HRESULT WINAPI ScreenBridgeFindDxgiOutputIndex(
    PCWSTR displayDeviceName,
    UINT* outputIndex)
{
    if (displayDeviceName == nullptr || outputIndex == nullptr)
    {
        return E_POINTER;
    }
    *outputIndex = 0;

    Microsoft::WRL::ComPtr<ID3D11Device> d3dDevice;
    HRESULT result = D3D11CreateDevice(
        nullptr,
        D3D_DRIVER_TYPE_HARDWARE,
        nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr,
        0,
        D3D11_SDK_VERSION,
        &d3dDevice,
        nullptr,
        nullptr);
    if (FAILED(result))
    {
        return result;
    }

    Microsoft::WRL::ComPtr<IDXGIDevice> dxgiDevice;
    result = d3dDevice.As(&dxgiDevice);
    if (FAILED(result))
    {
        return result;
    }

    Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
    result = dxgiDevice->GetParent(IID_PPV_ARGS(&adapter));
    if (FAILED(result))
    {
        return result;
    }

    for (UINT index = 0; ; ++index)
    {
        Microsoft::WRL::ComPtr<IDXGIOutput> output;
        result = adapter->EnumOutputs(index, &output);
        if (result == DXGI_ERROR_NOT_FOUND)
        {
            break;
        }
        if (FAILED(result))
        {
            return result;
        }

        DXGI_OUTPUT_DESC description{};
        result = output->GetDesc(&description);
        if (FAILED(result))
        {
            return result;
        }
        if (_wcsicmp(description.DeviceName, displayDeviceName) == 0)
        {
            *outputIndex = index;
            return S_OK;
        }
    }

    return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
}
