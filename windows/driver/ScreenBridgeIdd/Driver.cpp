/*++

Copyright (c) Microsoft Corporation

Abstract:

    ScreenBridge IddCx virtual display driver.

Environment:

    User Mode, UMDF

--*/

#include "Driver.h"

using namespace std;
using namespace Microsoft::IndirectDisp;
using namespace Microsoft::WRL;

#pragma region ScreenBridgeMonitor

// Stable per-connector identities let Windows remember every Android
// monitor's scale, position, and preferred mode across reconnects.
static const GUID SCREENBRIDGE_MONITOR_CONTAINER_ID_BASE =
{
    0x4f347a0a,
    0x37ca,
    0x4cbf,
    { 0xa3, 0xbf, 0xd6, 0xbc, 0x4f, 0xf7, 0xe9, 0x41 }
};

static constexpr std::array<BYTE, 128>
    SCREENBRIDGE_EDID_TEMPLATE =
{
    0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00,
    0x10, 0xAC, 0xE6, 0xD0, 0x55, 0x5A, 0x4A, 0x30,
    0x24, 0x1D, 0x01, 0x04, 0xA5, 0x3C, 0x22, 0x78,
    0xFB, 0x6C, 0xE5, 0xA5, 0x55, 0x50, 0xA0, 0x23,
    0x0B, 0x50, 0x54, 0x00, 0x02, 0x00, 0xD1, 0xC0,
    0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
    0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x58, 0xE3,
    0x00, 0xA0, 0xA0, 0xA0, 0x29, 0x50, 0x30, 0x20,
    0x35, 0x00, 0x55, 0x50, 0x21, 0x00, 0x00, 0x1A,
    0x00, 0x00, 0x00, 0xFF, 0x00, 0x37, 0x4A, 0x51,
    0x58, 0x42, 0x59, 0x32, 0x0A, 0x20, 0x20, 0x20,
    0x20, 0x20, 0x00, 0x00, 0x00, 0xFC, 0x00, 0x53,
    0x32, 0x37, 0x31, 0x39, 0x44, 0x47, 0x46, 0x0A,
    0x20, 0x20, 0x20, 0x20, 0x00, 0x00, 0x00, 0xFD,
    0x00, 0x28, 0x9B, 0xFA, 0xFA, 0x40, 0x01, 0x0A,
    0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x00, 0x2C
};

struct ScreenBridgeMonitorIdentity
{
    std::array<BYTE, 128> Edid{};
    DWORD NativeWidth = 0;
    DWORD NativeHeight = 0;
    DWORD PhysicalWidthMm = 0;
    DWORD PhysicalHeightMm = 0;
    bool Initialized = false;
};

static std::array<
    ScreenBridgeMonitorIdentity,
    SCREENBRIDGE_MAX_MONITORS> g_MonitorIdentities;
static std::mutex g_MonitorIdentityMutex;

static void SetEdidTextDescriptor(
    std::array<BYTE, 128>& edid,
    size_t offset,
    BYTE type,
    const std::array<BYTE, 13>& text)
{
    std::fill(
        edid.begin() + offset,
        edid.begin() + offset + 18,
        static_cast<BYTE>(0));
    edid[offset + 3] = type;
    for (size_t index = 0; index < text.size(); ++index)
    {
        edid[offset + 5 + index] = text[index];
    }
}

static void WriteFourDecimalDigits(BYTE* destination, DWORD value)
{
    destination[0] =
        static_cast<BYTE>('0' + value / 1000 % 10);
    destination[1] =
        static_cast<BYTE>('0' + value / 100 % 10);
    destination[2] =
        static_cast<BYTE>('0' + value / 10 % 10);
    destination[3] =
        static_cast<BYTE>('0' + value % 10);
}

static void SetEdidPhysicalSize(
    std::array<BYTE, 128>& edid,
    DWORD physicalWidthMm,
    DWORD physicalHeightMm)
{
    if (physicalWidthMm == 0 || physicalHeightMm == 0)
    {
        return;
    }

    const DWORD widthCm = min<DWORD>(
        255,
        max<DWORD>(1, (physicalWidthMm + 5) / 10));
    const DWORD heightCm = min<DWORD>(
        255,
        max<DWORD>(1, (physicalHeightMm + 5) / 10));
    edid[21] = static_cast<BYTE>(widthCm);
    edid[22] = static_cast<BYTE>(heightCm);

    constexpr size_t detailedTimingOffset = 54;
    const DWORD widthMm = min<DWORD>(4095, physicalWidthMm);
    const DWORD heightMm = min<DWORD>(4095, physicalHeightMm);
    edid[detailedTimingOffset + 12] =
        static_cast<BYTE>(widthMm & 0xFF);
    edid[detailedTimingOffset + 13] =
        static_cast<BYTE>(heightMm & 0xFF);
    edid[detailedTimingOffset + 14] =
        static_cast<BYTE>(
            (widthMm >> 8 & 0x0F) << 4
            | (heightMm >> 8 & 0x0F));
}

static std::array<BYTE, 128> CreateScreenBridgeEdid(
    ULONG monitorIndex,
    DWORD nativeWidth,
    DWORD nativeHeight,
    DWORD physicalWidthMm,
    DWORD physicalHeightMm)
{
    std::array<BYTE, 128> edid =
        SCREENBRIDGE_EDID_TEMPLATE;

    // Encoded EISA manufacturer ID "SBR".
    edid[8] = 0x4C;
    edid[9] = 0x52;
    // Keep the monitor model identity fixed for every connector. Windows
    // already exposes each IddCx monitor through a distinct connector UID and
    // MonitorContainerId. Giving every connector a different EDID product or
    // serial makes third-party display managers treat each newly plugged
    // connector as a completely unrelated monitor model instead of another
    // output on the same adapter.
    constexpr USHORT productCode = 0x1001;
    edid[10] = static_cast<BYTE>(productCode & 0xFF);
    edid[11] = static_cast<BYTE>(productCode >> 8);
    constexpr ULONG serialNumber = 0x53420001;
    edid[12] = static_cast<BYTE>(serialNumber & 0xFF);
    edid[13] = static_cast<BYTE>(
        serialNumber >> 8 & 0xFF);
    edid[14] = static_cast<BYTE>(
        serialNumber >> 16 & 0xFF);
    edid[15] = static_cast<BYTE>(
        serialNumber >> 24 & 0xFF);

    // The public monitor identity remains the same SBR1001 model on every
    // connector. Keep the private connector index in the EDID manufacture-week
    // byte so ParseMonitorDescription can select this connector's dynamic
    // native mode without changing the PnP monitor model or serial number.
    edid[16] = static_cast<BYTE>(monitorIndex + 1);

    std::array<BYTE, 13> serialText{
        'S', 'B',
        '0', '0', '0', '0', '0',
        '0', '0', '0', '0', '0',
        '\n'
    };
    serialText[11] = static_cast<BYTE>('1');
    SetEdidTextDescriptor(edid, 72, 0xFF, serialText);

    std::array<BYTE, 13> monitorName{
        'S', 'c', 'r', 'e', 'e', 'n',
        'B', 'r', 'i', 'd', 'g', 'e',
        '\n'
    };
    SetEdidTextDescriptor(edid, 90, 0xFC, monitorName);

    std::array<BYTE, 13> nativeModeText{
        'W', '0', '0', '0', '0',
        'H', '0', '0', '0', '0',
        '\n', ' ', ' '
    };
    WriteFourDecimalDigits(
        nativeModeText.data() + 1,
        nativeWidth);
    WriteFourDecimalDigits(
        nativeModeText.data() + 6,
        nativeHeight);
    SetEdidTextDescriptor(
        edid,
        108,
        0xFE,
        nativeModeText);
    SetEdidPhysicalSize(
        edid,
        physicalWidthMm,
        physicalHeightMm);

    edid[127] = 0;
    BYTE checksum = 0;
    for (BYTE value : edid)
    {
        checksum = static_cast<BYTE>(checksum + value);
    }
    edid[127] = static_cast<BYTE>(0U - checksum);
    return edid;
}

static void InitializeMonitorIdentity(
    ULONG monitorIndex,
    DWORD nativeWidth,
    DWORD nativeHeight,
    DWORD physicalWidthMm,
    DWORD physicalHeightMm)
{
    lock_guard<mutex> lock(g_MonitorIdentityMutex);
    ScreenBridgeMonitorIdentity& identity =
        g_MonitorIdentities[monitorIndex];
    identity.Edid = CreateScreenBridgeEdid(
        monitorIndex,
        nativeWidth,
        nativeHeight,
        physicalWidthMm,
        physicalHeightMm);
    identity.NativeWidth = nativeWidth;
    identity.NativeHeight = nativeHeight;
    identity.PhysicalWidthMm = physicalWidthMm;
    identity.PhysicalHeightMm = physicalHeightMm;
    identity.Initialized = true;
}

static ScreenBridgeMonitorIdentity GetMonitorIdentity(
    ULONG monitorIndex)
{
    lock_guard<mutex> lock(g_MonitorIdentityMutex);
    return g_MonitorIdentities[monitorIndex];
}

static void GetMonitorIdentityNativeMode(
    ULONG monitorIndex,
    DWORD& nativeWidth,
    DWORD& nativeHeight)
{
    lock_guard<mutex> lock(g_MonitorIdentityMutex);
    const ScreenBridgeMonitorIdentity& identity =
        g_MonitorIdentities[monitorIndex];
    nativeWidth = identity.NativeWidth;
    nativeHeight = identity.NativeHeight;
}

static bool GetMonitorIndexFromEdid(
    const IDDCX_MONITOR_DESCRIPTION& description,
    ULONG& monitorIndex)
{
    if (description.Type
            != IDDCX_MONITOR_DESCRIPTION_TYPE_EDID
        || description.DataSize !=
            SCREENBRIDGE_EDID_TEMPLATE.size()
        || description.pData == nullptr)
    {
        return false;
    }
    const auto* edid =
        static_cast<const BYTE*>(description.pData);
    if (edid[0] != 0x00
        || edid[1] != 0xFF
        || edid[8] != 0x4C
        || edid[9] != 0x52
        || edid[10] != 0x01
        || edid[11] != 0x10
        || edid[16] < 0x01
        || edid[16] >
            static_cast<BYTE>(SCREENBRIDGE_MAX_MONITORS))
    {
        return false;
    }
    monitorIndex = static_cast<ULONG>(edid[16] - 1);
    return true;
}

struct ScreenBridgeMonitorMode
{
    DWORD Width;
    DWORD Height;
    DWORD VSync;
};

// Keep both lists deliberately compact: four landscape resolutions, their
// portrait variants, and exactly six user-facing refresh rates.
#define SB_MODES(W, H) \
    { W, H, 120 }, \
    { W, H, 50 }, \
    { W, H, 60 }, \
    { W, H, 90 }, \
    { W, H, 144 }, \
    { W, H, 165 }

static constexpr ScreenBridgeMonitorMode
    SCREENBRIDGE_MONITOR_MODES[] =
{
    // Preferred mode and compact detailed landscape presets.
    SB_MODES(2560, 1600),
    SB_MODES(2560, 1440),
    SB_MODES(1920, 1200),
    SB_MODES(1920, 1080),

    // Matching portrait presets for phones and vertical tablet mounts.
    SB_MODES(1600, 2560),
    SB_MODES(1440, 2560),
    SB_MODES(1200, 1920),
    SB_MODES(1080, 1920),
};
static_assert(
    ARRAYSIZE(SCREENBRIDGE_MONITOR_MODES) == 48,
    "Unexpected ScreenBridge monitor mode count");

#undef SB_MODES

static constexpr DWORD SCREENBRIDGE_REFRESH_RATES[] =
{
    120,
    50,
    60,
    90,
    144,
    165,
};

static bool IsBuiltInResolution(DWORD width, DWORD height)
{
    for (const ScreenBridgeMonitorMode& mode : SCREENBRIDGE_MONITOR_MODES)
    {
        if (mode.Width == width && mode.Height == height)
        {
            return true;
        }
    }
    return false;
}

static UINT GetModeCount(DWORD nativeWidth, DWORD nativeHeight)
{
    UINT count = ARRAYSIZE(SCREENBRIDGE_MONITOR_MODES);
    if (nativeWidth != 0
        && nativeHeight != 0
        && !IsBuiltInResolution(nativeWidth, nativeHeight))
    {
        count += ARRAYSIZE(SCREENBRIDGE_REFRESH_RATES);
    }
    return count;
}

#pragma endregion

#pragma region helpers

static inline void FillSignalInfo(DISPLAYCONFIG_VIDEO_SIGNAL_INFO& Mode, DWORD Width, DWORD Height, DWORD VSync, bool bMonitorMode)
{
    Mode.totalSize.cx = Mode.activeSize.cx = Width;
    Mode.totalSize.cy = Mode.activeSize.cy = Height;

    // See https://docs.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_video_signal_info
    Mode.AdditionalSignalInfo.vSyncFreqDivider = bMonitorMode ? 0 : 1;
    Mode.AdditionalSignalInfo.videoStandard = 255;

    Mode.vSyncFreq.Numerator = VSync;
    Mode.vSyncFreq.Denominator = 1;
    Mode.hSyncFreq.Numerator = VSync * Height;
    Mode.hSyncFreq.Denominator = 1;

    Mode.scanLineOrdering = DISPLAYCONFIG_SCANLINE_ORDERING_PROGRESSIVE;

    Mode.pixelRate = ((UINT64) VSync) * ((UINT64) Width) * ((UINT64) Height);
}

static IDDCX_MONITOR_MODE CreateIddCxMonitorMode(DWORD Width, DWORD Height, DWORD VSync, IDDCX_MONITOR_MODE_ORIGIN Origin = IDDCX_MONITOR_MODE_ORIGIN_DRIVER)
{
    IDDCX_MONITOR_MODE Mode = {};

    Mode.Size = sizeof(Mode);
    Mode.Origin = Origin;
    FillSignalInfo(Mode.MonitorVideoSignalInfo, Width, Height, VSync, true);

    return Mode;
}

static IDDCX_TARGET_MODE CreateIddCxTargetMode(DWORD Width, DWORD Height, DWORD VSync)
{
    IDDCX_TARGET_MODE Mode = {};

    Mode.Size = sizeof(Mode);
    FillSignalInfo(Mode.TargetVideoSignalInfo.targetVideoSignalInfo, Width, Height, VSync, false);

    return Mode;
}

#pragma endregion

extern "C" DRIVER_INITIALIZE DriverEntry;

EVT_WDF_DRIVER_DEVICE_ADD ScreenBridgeDeviceAdd;
EVT_WDF_DEVICE_D0_ENTRY ScreenBridgeDeviceD0Entry;
EVT_WDF_FILE_CLEANUP ScreenBridgeFileCleanup;

EVT_IDD_CX_DEVICE_IO_CONTROL ScreenBridgeDeviceIoControl;
EVT_IDD_CX_ADAPTER_INIT_FINISHED ScreenBridgeAdapterInitFinished;
EVT_IDD_CX_ADAPTER_COMMIT_MODES ScreenBridgeAdapterCommitModes;

EVT_IDD_CX_PARSE_MONITOR_DESCRIPTION ScreenBridgeParseMonitorDescription;
EVT_IDD_CX_MONITOR_GET_DEFAULT_DESCRIPTION_MODES ScreenBridgeMonitorGetDefaultModes;
EVT_IDD_CX_MONITOR_QUERY_TARGET_MODES ScreenBridgeMonitorQueryModes;

EVT_IDD_CX_MONITOR_ASSIGN_SWAPCHAIN ScreenBridgeMonitorAssignSwapChain;
EVT_IDD_CX_MONITOR_UNASSIGN_SWAPCHAIN ScreenBridgeMonitorUnassignSwapChain;

struct IndirectDeviceContextWrapper
{
    IndirectDeviceContext* pContext;

    void Cleanup()
    {
        delete pContext;
        pContext = nullptr;
    }
};

struct IndirectMonitorContextWrapper
{
    IndirectMonitorContext* pContext;

    void Cleanup()
    {
        delete pContext;
        pContext = nullptr;
    }
};

// This macro creates the methods for accessing an IndirectDeviceContextWrapper as a context for a WDF object
WDF_DECLARE_CONTEXT_TYPE(IndirectDeviceContextWrapper);

WDF_DECLARE_CONTEXT_TYPE(IndirectMonitorContextWrapper);

extern "C" BOOL WINAPI DllMain(
    _In_ HINSTANCE hInstance,
    _In_ UINT dwReason,
    _In_opt_ LPVOID lpReserved)
{
    UNREFERENCED_PARAMETER(hInstance);
    UNREFERENCED_PARAMETER(lpReserved);
    UNREFERENCED_PARAMETER(dwReason);

    return TRUE;
}

_Use_decl_annotations_
extern "C" NTSTATUS DriverEntry(
    PDRIVER_OBJECT  pDriverObject,
    PUNICODE_STRING pRegistryPath
)
{
    WDF_DRIVER_CONFIG Config;
    NTSTATUS Status;

    WDF_OBJECT_ATTRIBUTES Attributes;
    WDF_OBJECT_ATTRIBUTES_INIT(&Attributes);

    WDF_DRIVER_CONFIG_INIT(&Config,
        ScreenBridgeDeviceAdd
    );

    Status = WdfDriverCreate(pDriverObject, pRegistryPath, &Attributes, &Config, WDF_NO_HANDLE);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    return Status;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeDeviceAdd(WDFDRIVER Driver, PWDFDEVICE_INIT pDeviceInit)
{
    NTSTATUS Status = STATUS_SUCCESS;
    WDF_PNPPOWER_EVENT_CALLBACKS PnpPowerCallbacks;

    UNREFERENCED_PARAMETER(Driver);

    // ScreenBridge only needs the power-on callback.
    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&PnpPowerCallbacks);
    PnpPowerCallbacks.EvtDeviceD0Entry = ScreenBridgeDeviceD0Entry;
    WdfDeviceInitSetPnpPowerEventCallbacks(pDeviceInit, &PnpPowerCallbacks);

    WDF_FILEOBJECT_CONFIG FileConfig;
    WDF_FILEOBJECT_CONFIG_INIT(
        &FileConfig,
        WDF_NO_EVENT_CALLBACK,
        WDF_NO_EVENT_CALLBACK,
        ScreenBridgeFileCleanup);
    WdfDeviceInitSetFileObjectConfig(
        pDeviceInit,
        &FileConfig,
        WDF_NO_OBJECT_ATTRIBUTES);

    IDD_CX_CLIENT_CONFIG IddConfig;
    IDD_CX_CLIENT_CONFIG_INIT(&IddConfig);

    IddConfig.EvtIddCxDeviceIoControl = ScreenBridgeDeviceIoControl;
    IddConfig.EvtIddCxAdapterInitFinished = ScreenBridgeAdapterInitFinished;

    IddConfig.EvtIddCxParseMonitorDescription = ScreenBridgeParseMonitorDescription;
    IddConfig.EvtIddCxMonitorGetDefaultDescriptionModes = ScreenBridgeMonitorGetDefaultModes;
    IddConfig.EvtIddCxMonitorQueryTargetModes = ScreenBridgeMonitorQueryModes;
    IddConfig.EvtIddCxAdapterCommitModes = ScreenBridgeAdapterCommitModes;
    IddConfig.EvtIddCxMonitorAssignSwapChain = ScreenBridgeMonitorAssignSwapChain;
    IddConfig.EvtIddCxMonitorUnassignSwapChain = ScreenBridgeMonitorUnassignSwapChain;

    Status = IddCxDeviceInitConfig(pDeviceInit, &IddConfig);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    WDF_OBJECT_ATTRIBUTES Attr;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&Attr, IndirectDeviceContextWrapper);
    Attr.EvtCleanupCallback = [](WDFOBJECT Object)
    {
        // Automatically cleanup the context when the WDF object is about to be deleted
        auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(Object);
        if (pContext)
        {
            pContext->Cleanup();
        }
    };

    WDFDEVICE Device = nullptr;
    Status = WdfDeviceCreate(&pDeviceInit, &Attr, &Device);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    Status = WdfDeviceCreateDeviceInterface(
        Device,
        &GUID_DEVINTERFACE_SCREENBRIDGE_DISPLAY,
        nullptr);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    Status = IddCxDeviceInitialize(Device);

    // Create a new device context object and attach it to the WDF device object
    auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(Device);
    pContext->pContext = new IndirectDeviceContext(Device);

    return Status;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeDeviceD0Entry(WDFDEVICE Device, WDF_POWER_DEVICE_STATE PreviousState)
{
    UNREFERENCED_PARAMETER(PreviousState);

    // This function is called by WDF to start the device in the fully-on power state.

    auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(Device);
    pContext->pContext->InitAdapter();

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
void ScreenBridgeFileCleanup(WDFFILEOBJECT FileObject)
{
    WDFDEVICE device = WdfFileObjectGetDevice(FileObject);
    auto* wrapper =
        WdfObjectGet_IndirectDeviceContextWrapper(device);
    if (wrapper != nullptr && wrapper->pContext != nullptr)
    {
        wrapper->pContext->CleanupMonitorOwner(FileObject);
    }
}

#pragma region Direct3DDevice

Direct3DDevice::Direct3DDevice(LUID AdapterLuid) : AdapterLuid(AdapterLuid)
{

}

Direct3DDevice::Direct3DDevice()
{
    AdapterLuid = LUID{};
}

HRESULT Direct3DDevice::Init()
{
    // The DXGI factory could be cached, but if a new render adapter appears on the system, a new factory needs to be
    // created. If caching is desired, check DxgiFactory->IsCurrent() each time and recreate the factory if !IsCurrent.
    HRESULT hr = CreateDXGIFactory2(0, IID_PPV_ARGS(&DxgiFactory));
    if (FAILED(hr))
    {
        return hr;
    }

    // Find the specified render adapter
    hr = DxgiFactory->EnumAdapterByLuid(AdapterLuid, IID_PPV_ARGS(&Adapter));
    if (FAILED(hr))
    {
        return hr;
    }

    // Create a D3D device using the render adapter. BGRA support is required by the WHQL test suite.
    hr = D3D11CreateDevice(Adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &Device, nullptr, &DeviceContext);
    if (FAILED(hr))
    {
        // If creating the D3D device failed, it's possible the render GPU was lost (e.g. detachable GPU) or else the
        // system is in a transient state.
        return hr;
    }

    return S_OK;
}

#pragma endregion

#pragma region SwapChainProcessor

SwapChainProcessor::SwapChainProcessor(
    IDDCX_SWAPCHAIN hSwapChain,
    shared_ptr<Direct3DDevice> Device,
    HANDLE NewFrameEvent,
    IDDCX_MONITOR Monitor,
    HANDLE CursorEvent)
    : m_hSwapChain(hSwapChain),
      m_Device(Device),
      m_hAvailableBufferEvent(NewFrameEvent),
      m_hMonitor(Monitor),
      m_hCursorEvent(CursorEvent)
{
    m_hTerminateEvent.Attach(CreateEvent(nullptr, FALSE, FALSE, nullptr));

    // Immediately create and run the swap-chain processing thread, passing 'this' as the thread parameter
    m_hThread.Attach(CreateThread(nullptr, 0, RunThread, this, 0, nullptr));
}

SwapChainProcessor::~SwapChainProcessor()
{
    // Alert the swap-chain processing thread to terminate
    SetEvent(m_hTerminateEvent.Get());

    if (m_hThread.Get())
    {
        // Wait for the thread to terminate
        WaitForSingleObject(m_hThread.Get(), INFINITE);
    }
}

DWORD CALLBACK SwapChainProcessor::RunThread(LPVOID Argument)
{
    reinterpret_cast<SwapChainProcessor*>(Argument)->Run();
    return 0;
}

void SwapChainProcessor::Run()
{
    // For improved performance, make use of the Multimedia Class Scheduler Service, which will intelligently
    // prioritize this thread for improved throughput in high CPU-load scenarios.
    DWORD AvTask = 0;
    HANDLE AvTaskHandle = AvSetMmThreadCharacteristicsW(L"Distribution", &AvTask);

    RunCore();

    // Always delete the swap-chain object when swap-chain processing loop terminates in order to kick the system to
    // provide a new swap-chain if necessary.
    WdfObjectDelete((WDFOBJECT)m_hSwapChain);
    m_hSwapChain = nullptr;

    AvRevertMmThreadCharacteristics(AvTaskHandle);
}

void SwapChainProcessor::RunCore()
{
    constexpr UINT CursorWidth = 256;
    constexpr UINT CursorHeight = 256;
    vector<BYTE> cursorShape(
        CursorWidth * CursorHeight * 4);

    // Get the DXGI device interface
    ComPtr<IDXGIDevice> DxgiDevice;
    HRESULT hr = m_Device->Device.As(&DxgiDevice);
    if (FAILED(hr))
    {
        return;
    }

    IDARG_IN_SWAPCHAINSETDEVICE SetDevice = {};
    SetDevice.pDevice = DxgiDevice.Get();

    hr = IddCxSwapChainSetDevice(m_hSwapChain, &SetDevice);
    if (FAILED(hr))
    {
        return;
    }

    // Acquire and release buffers in a loop
    for (;;)
    {
        ComPtr<IDXGIResource> AcquiredBuffer;

        // Ask for the next buffer from the producer
        IDARG_OUT_RELEASEANDACQUIREBUFFER Buffer = {};
        hr = IddCxSwapChainReleaseAndAcquireBuffer(m_hSwapChain, &Buffer);

        // AcquireBuffer immediately returns STATUS_PENDING if no buffer is yet available
        if (hr == E_PENDING)
        {
            // We must wait for a new buffer
            HANDLE WaitHandles[3] = {};
            DWORD waitHandleCount = 0;
            DWORD frameWaitIndex = waitHandleCount;
            WaitHandles[waitHandleCount++] =
                m_hAvailableBufferEvent;
            DWORD cursorWaitIndex = MAXDWORD;
            if (m_hCursorEvent != nullptr)
            {
                cursorWaitIndex = waitHandleCount;
                WaitHandles[waitHandleCount++] =
                    m_hCursorEvent;
            }
            DWORD terminateWaitIndex = waitHandleCount;
            WaitHandles[waitHandleCount++] =
                m_hTerminateEvent.Get();

            DWORD WaitResult = WaitForMultipleObjects(
                waitHandleCount,
                WaitHandles,
                FALSE,
                INFINITE);
            if (WaitResult == WAIT_OBJECT_0 + frameWaitIndex)
            {
                // We have a new buffer, so try the AcquireBuffer again
                continue;
            }
            else if (cursorWaitIndex != MAXDWORD
                && WaitResult == WAIT_OBJECT_0 + cursorWaitIndex)
            {
                DrainHardwareCursor(cursorShape);
                continue;
            }
            else if (WaitResult
                == WAIT_OBJECT_0 + terminateWaitIndex)
            {
                // We need to terminate
                break;
            }
            else
            {
                // The wait was cancelled or something unexpected happened
                hr = HRESULT_FROM_WIN32(WaitResult);
                break;
            }
        }
        else if (SUCCEEDED(hr))
        {
            // ScreenBridge captures the committed desktop through DDA.
            // The driver only drains IddCx surfaces so the compositor can
            // continue producing frames without an extra GPU copy.
            AcquiredBuffer.Attach(Buffer.MetaData.pSurface);
            AcquiredBuffer.Reset();

            hr = IddCxSwapChainFinishedProcessingFrame(m_hSwapChain);
            if (FAILED(hr))
            {
                break;
            }
        }
        else
        {
            // The swap-chain was likely abandoned (e.g. DXGI_ERROR_ACCESS_LOST), so exit the processing loop
            break;
        }
    }
}

#pragma endregion

#pragma region IndirectDeviceContext

IndirectDeviceContext::IndirectDeviceContext(_In_ WDFDEVICE WdfDevice) :
    m_WdfDevice(WdfDevice)
{
    m_Adapter = {};
    m_Monitors = {};
    m_MonitorOwners = {};
    m_AdapterReady = false;
}

IndirectDeviceContext::~IndirectDeviceContext()
{
}

void IndirectDeviceContext::InitAdapter()
{
    // Endpoint metadata and static capabilities for the ScreenBridge display.

    IDDCX_ADAPTER_CAPS AdapterCaps = {};
    AdapterCaps.Size = sizeof(AdapterCaps);

    // Declare basic feature support for the adapter (required)
    AdapterCaps.MaxMonitorsSupported = SCREENBRIDGE_MAX_MONITORS;
    AdapterCaps.EndPointDiagnostics.Size = sizeof(AdapterCaps.EndPointDiagnostics);
    AdapterCaps.EndPointDiagnostics.GammaSupport = IDDCX_FEATURE_IMPLEMENTATION_NONE;
    AdapterCaps.EndPointDiagnostics.TransmissionType = IDDCX_TRANSMISSION_TYPE_WIRED_OTHER;

    // Declare your device strings for telemetry (required)
    AdapterCaps.EndPointDiagnostics.pEndPointFriendlyName = L"ScreenBridge USB Display";
    AdapterCaps.EndPointDiagnostics.pEndPointManufacturerName = L"ScreenBridge";
    AdapterCaps.EndPointDiagnostics.pEndPointModelName = L"Android USB Display";

    // Declare your hardware and firmware versions (required)
    IDDCX_ENDPOINT_VERSION Version = {};
    Version.Size = sizeof(Version);
    Version.MajorVer = 1;
    AdapterCaps.EndPointDiagnostics.pFirmwareVersion = &Version;
    AdapterCaps.EndPointDiagnostics.pHardwareVersion = &Version;

    // Initialize a WDF context that can store a pointer to the device context object
    WDF_OBJECT_ATTRIBUTES Attr;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&Attr, IndirectDeviceContextWrapper);

    IDARG_IN_ADAPTER_INIT AdapterInit = {};
    AdapterInit.WdfDevice = m_WdfDevice;
    AdapterInit.pCaps = &AdapterCaps;
    AdapterInit.ObjectAttributes = &Attr;

    // Start the initialization of the adapter, which will trigger the AdapterFinishInit callback later
    IDARG_OUT_ADAPTER_INIT AdapterInitOut;
    NTSTATUS Status = IddCxAdapterInitAsync(&AdapterInit, &AdapterInitOut);

    if (NT_SUCCESS(Status))
    {
        // Store a reference to the WDF adapter handle
        m_Adapter = AdapterInitOut.AdapterObject;

        // Store the device context object into the WDF object context
        auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(AdapterInitOut.AdapterObject);
        pContext->pContext = this;
    }
}

void IndirectDeviceContext::FinishInit()
{
    lock_guard<mutex> lock(m_MonitorMutex);
    m_AdapterReady = true;
}

NTSTATUS IndirectDeviceContext::AddMonitor(
    WDFFILEOBJECT MonitorOwner,
    DWORD NativeWidth,
    DWORD NativeHeight,
    DWORD PhysicalWidthMm,
    DWORD PhysicalHeightMm,
    ULONG* MonitorIndex)
{
    lock_guard<mutex> lock(m_MonitorMutex);
    if (MonitorOwner == nullptr || MonitorIndex == nullptr)
    {
        return STATUS_INVALID_PARAMETER;
    }
    if ((PhysicalWidthMm == 0) != (PhysicalHeightMm == 0)
        || PhysicalWidthMm > 2000
        || PhysicalHeightMm > 2000
        || (PhysicalWidthMm != 0
            && (PhysicalWidthMm < 10
                || PhysicalHeightMm < 10)))
    {
        return STATUS_INVALID_PARAMETER;
    }
    if ((NativeWidth == 0) != (NativeHeight == 0)
        || NativeWidth > 8192
        || NativeHeight > 8192
        || (NativeWidth != 0
            && (NativeWidth < 320
                || NativeHeight < 320
                || (NativeWidth & 1) != 0
                || (NativeHeight & 1) != 0)))
    {
        return STATUS_INVALID_PARAMETER;
    }
    if (!m_AdapterReady || m_Adapter == nullptr)
    {
        return STATUS_DEVICE_NOT_READY;
    }
    ULONG availableIndex = SCREENBRIDGE_MAX_MONITORS;
    for (ULONG index = 0; index < SCREENBRIDGE_MAX_MONITORS; ++index)
    {
        if (m_Monitors[index] == nullptr)
        {
            availableIndex = index;
            break;
        }
    }
    if (availableIndex == SCREENBRIDGE_MAX_MONITORS)
    {
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    NTSTATUS status = CreateMonitorAtIndex(
        MonitorOwner,
        availableIndex,
        NativeWidth,
        NativeHeight,
        PhysicalWidthMm,
        PhysicalHeightMm);
    if (NT_SUCCESS(status))
    {
        *MonitorIndex = availableIndex;
    }
    return status;
}

NTSTATUS IndirectDeviceContext::CreateMonitorAtIndex(
    WDFFILEOBJECT MonitorOwner,
    ULONG MonitorIndex,
    DWORD NativeWidth,
    DWORD NativeHeight,
    DWORD PhysicalWidthMm,
    DWORD PhysicalHeightMm)
{
    if (MonitorOwner == nullptr
        || MonitorIndex >= SCREENBRIDGE_MAX_MONITORS
        || m_Monitors[MonitorIndex] != nullptr)
    {
        return STATUS_INVALID_PARAMETER;
    }

    WDF_OBJECT_ATTRIBUTES Attr;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&Attr, IndirectMonitorContextWrapper);
    Attr.EvtCleanupCallback = [](WDFOBJECT Object)
    {
        auto* context =
            WdfObjectGet_IndirectMonitorContextWrapper(Object);
        if (context != nullptr)
        {
            context->Cleanup();
        }
    };

    IDDCX_MONITOR_INFO MonitorInfo = {};
    MonitorInfo.Size = sizeof(MonitorInfo);
    MonitorInfo.MonitorType = DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI;
    MonitorInfo.ConnectorIndex = MonitorIndex;

    MonitorInfo.MonitorDescription.Size = sizeof(MonitorInfo.MonitorDescription);
    MonitorInfo.MonitorDescription.Type = IDDCX_MONITOR_DESCRIPTION_TYPE_EDID;
    InitializeMonitorIdentity(
        MonitorIndex,
        NativeWidth,
        NativeHeight,
        PhysicalWidthMm,
        PhysicalHeightMm);
    MonitorInfo.MonitorDescription.DataSize =
        static_cast<UINT>(
            g_MonitorIdentities[MonitorIndex].Edid.size());
    MonitorInfo.MonitorDescription.pData =
        g_MonitorIdentities[MonitorIndex].Edid.data();

    MonitorInfo.MonitorContainerId =
        SCREENBRIDGE_MONITOR_CONTAINER_ID_BASE;
    MonitorInfo.MonitorContainerId.Data4[7] ^=
        static_cast<UCHAR>(MonitorIndex);

    IDARG_IN_MONITORCREATE MonitorCreate = {};
    MonitorCreate.ObjectAttributes = &Attr;
    MonitorCreate.pMonitorInfo = &MonitorInfo;

    // Create a monitor object with the specified monitor descriptor
    IDARG_OUT_MONITORCREATE MonitorCreateOut;
    NTSTATUS Status = IddCxMonitorCreate(m_Adapter, &MonitorCreate, &MonitorCreateOut);
    if (NT_SUCCESS(Status))
    {
        // Create a new monitor context object and attach it to the Idd monitor object
        auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorCreateOut.MonitorObject);
        pMonitorContextWrapper->pContext = new IndirectMonitorContext(
            MonitorCreateOut.MonitorObject,
            NativeWidth,
            NativeHeight);

        // Tell the OS that the monitor has been plugged in
        IDARG_OUT_MONITORARRIVAL ArrivalOut;
        Status = IddCxMonitorArrival(MonitorCreateOut.MonitorObject, &ArrivalOut);
        if (NT_SUCCESS(Status))
        {
            m_Monitors[MonitorIndex] = MonitorCreateOut.MonitorObject;
            m_MonitorOwners[MonitorIndex] = MonitorOwner;
        }
        else
        {
            // A monitor that never arrived is not owned by IddCx departure
            // handling, so release it (and its context) explicitly.
            WdfObjectDelete(MonitorCreateOut.MonitorObject);
        }
    }
    return Status;
}

NTSTATUS IndirectDeviceContext::RemoveMonitor(
    WDFFILEOBJECT MonitorOwner,
    ULONG MonitorIndex)
{
    lock_guard<mutex> lock(m_MonitorMutex);
    if (MonitorIndex >= SCREENBRIDGE_MAX_MONITORS)
    {
        return STATUS_INVALID_PARAMETER;
    }
    if (m_Monitors[MonitorIndex] == nullptr)
    {
        return STATUS_SUCCESS;
    }
    if (m_MonitorOwners[MonitorIndex] != MonitorOwner)
    {
        return STATUS_ACCESS_DENIED;
    }

    IDDCX_MONITOR monitor = m_Monitors[MonitorIndex];
    NTSTATUS Status = IddCxMonitorDeparture(monitor);
    if (NT_SUCCESS(Status))
    {
        // IddCxMonitorDeparture destroys the monitor object.
        m_Monitors[MonitorIndex] = nullptr;
        m_MonitorOwners[MonitorIndex] = nullptr;
    }
    return Status;
}

NTSTATUS IndirectDeviceContext::ReplaceMonitor(
    WDFFILEOBJECT MonitorOwner,
    const SCREENBRIDGE_MONITOR_REPLACE& Replacement)
{
    lock_guard<mutex> lock(m_MonitorMutex);
    if (Replacement.MonitorIndex >= SCREENBRIDGE_MAX_MONITORS
        || (Replacement.NativeWidth == 0)
            != (Replacement.NativeHeight == 0)
        || Replacement.NativeWidth > 8192
        || Replacement.NativeHeight > 8192
        || (Replacement.NativeWidth != 0
            && (Replacement.NativeWidth < 320
                || Replacement.NativeHeight < 320
                || (Replacement.NativeWidth & 1) != 0
                || (Replacement.NativeHeight & 1) != 0))
        || (Replacement.PhysicalWidthMm == 0)
            != (Replacement.PhysicalHeightMm == 0)
        || Replacement.PhysicalWidthMm > 2000
        || Replacement.PhysicalHeightMm > 2000
        || (Replacement.PhysicalWidthMm != 0
            && (Replacement.PhysicalWidthMm < 10
                || Replacement.PhysicalHeightMm < 10)))
    {
        return STATUS_INVALID_PARAMETER;
    }
    if (!m_AdapterReady || m_Adapter == nullptr)
    {
        return STATUS_DEVICE_NOT_READY;
    }
    if (m_Monitors[Replacement.MonitorIndex] == nullptr)
    {
        return STATUS_NOT_FOUND;
    }
    if (m_MonitorOwners[Replacement.MonitorIndex] != MonitorOwner)
    {
        return STATUS_ACCESS_DENIED;
    }

    const ScreenBridgeMonitorIdentity previousIdentity =
        GetMonitorIdentity(Replacement.MonitorIndex);
    if (!previousIdentity.Initialized)
    {
        return STATUS_DEVICE_NOT_READY;
    }

    IDDCX_MONITOR previousMonitor =
        m_Monitors[Replacement.MonitorIndex];
    NTSTATUS status = IddCxMonitorDeparture(previousMonitor);
    if (!NT_SUCCESS(status))
    {
        return status;
    }
    m_Monitors[Replacement.MonitorIndex] = nullptr;
    m_MonitorOwners[Replacement.MonitorIndex] = nullptr;

    status = CreateMonitorAtIndex(
        MonitorOwner,
        Replacement.MonitorIndex,
        Replacement.NativeWidth,
        Replacement.NativeHeight,
        Replacement.PhysicalWidthMm,
        Replacement.PhysicalHeightMm);
    if (NT_SUCCESS(status))
    {
        return status;
    }

    NTSTATUS rollbackStatus = CreateMonitorAtIndex(
        MonitorOwner,
        Replacement.MonitorIndex,
        previousIdentity.NativeWidth,
        previousIdentity.NativeHeight,
        previousIdentity.PhysicalWidthMm,
        previousIdentity.PhysicalHeightMm);
    if (!NT_SUCCESS(rollbackStatus))
    {
        return rollbackStatus;
    }
    return status;
}

void IndirectDeviceContext::CleanupMonitorOwner(
    WDFFILEOBJECT MonitorOwner)
{
    // Unplug from the highest connector down. Removing lower-numbered
    // connectors first makes Windows rebuild Connectivity entries for the
    // surviving subset and can change how display managers bind wallpapers
    // and saved layouts.
    for (ULONG remaining = SCREENBRIDGE_MAX_MONITORS;
         remaining > 0;
         --remaining)
    {
        (void)RemoveMonitor(MonitorOwner, remaining - 1);
    }
}

void SwapChainProcessor::DrainHardwareCursor(
    vector<BYTE>& ShapeBuffer)
{
    if (m_hMonitor == nullptr || m_hCursorEvent == nullptr)
    {
        return;
    }

    IDARG_IN_QUERY_HWCURSOR input{};
    input.LastShapeId = m_LastCursorShapeId;
    input.ShapeBufferSizeInBytes =
        static_cast<UINT>(ShapeBuffer.size());
    input.pShapeBuffer = ShapeBuffer.data();

    IDARG_OUT_QUERY_HWCURSOR output{};
    NTSTATUS status = IddCxMonitorQueryHardwareCursor(
        m_hMonitor,
        &input,
        &output);
    if (NT_SUCCESS(status)
        && output.IsCursorShapeUpdated)
    {
        m_LastCursorShapeId =
            output.CursorShapeInfo.ShapeId;
    }
}

IndirectMonitorContext::IndirectMonitorContext(
    _In_ IDDCX_MONITOR Monitor,
    DWORD NativeWidth,
    DWORD NativeHeight) :
    m_Monitor(Monitor),
    m_NativeWidth(NativeWidth),
    m_NativeHeight(NativeHeight)
{
}

IndirectMonitorContext::~IndirectMonitorContext()
{
    UnassignSwapChain();
}

void IndirectMonitorContext::GetNativeMode(
    DWORD& Width,
    DWORD& Height)
{
    Width = m_NativeWidth;
    Height = m_NativeHeight;
}

NTSTATUS IndirectMonitorContext::SetupHardwareCursor()
{
    if (m_Monitor == nullptr)
    {
        return STATUS_DEVICE_NOT_READY;
    }

    bool createdEvent = false;
    if (m_hCursorEvent == nullptr)
    {
        m_hCursorEvent =
            CreateEvent(nullptr, FALSE, FALSE, nullptr);
        if (m_hCursorEvent == nullptr)
        {
            return STATUS_INSUFFICIENT_RESOURCES;
        }
        createdEvent = true;
    }

    IDARG_IN_SETUP_HWCURSOR cursorSetup{};
    cursorSetup.CursorInfo.Size =
        sizeof(cursorSetup.CursorInfo);
    cursorSetup.CursorInfo.ColorXorCursorSupport =
        IDDCX_XOR_CURSOR_SUPPORT_FULL;
    cursorSetup.CursorInfo.AlphaCursorSupport = TRUE;
    cursorSetup.CursorInfo.MaxX = 256;
    cursorSetup.CursorInfo.MaxY = 256;
    cursorSetup.hNewCursorDataAvailable = m_hCursorEvent;

    NTSTATUS status =
        IddCxMonitorSetupHardwareCursor(
            m_Monitor,
            &cursorSetup);
    if (!NT_SUCCESS(status)
        && createdEvent
        && m_ProcessingThread == nullptr)
    {
        CloseHandle(m_hCursorEvent);
        m_hCursorEvent = nullptr;
    }
    return status;
}

void IndirectMonitorContext::AssignSwapChain(IDDCX_SWAPCHAIN SwapChain, LUID RenderAdapter, HANDLE NewFrameEvent)
{
    m_ProcessingThread.reset();
    if (m_hCursorEvent != nullptr)
    {
        CloseHandle(m_hCursorEvent);
        m_hCursorEvent = nullptr;
    }

    auto Device = make_shared<Direct3DDevice>(RenderAdapter);
    if (FAILED(Device->Init()))
    {
        // It's important to delete the swap-chain if D3D initialization fails, so that the OS knows to generate a new
        // swap-chain and try again.
        WdfObjectDelete(SwapChain);
    }
    else
    {
        (void)SetupHardwareCursor();

        // Create a new swap-chain processing thread
        m_ProcessingThread.reset(
            new SwapChainProcessor(
                SwapChain,
                Device,
                NewFrameEvent,
                m_Monitor,
                m_hCursorEvent));
    }
}

void IndirectMonitorContext::UnassignSwapChain()
{
    // Stop processing the last swap-chain
    m_ProcessingThread.reset();
    if (m_hCursorEvent != nullptr)
    {
        CloseHandle(m_hCursorEvent);
        m_hCursorEvent = nullptr;
    }
}

#pragma endregion

#pragma region DDI Callbacks

_Use_decl_annotations_
void ScreenBridgeDeviceIoControl(
    WDFDEVICE Device,
    WDFREQUEST Request,
    size_t OutputBufferLength,
    size_t InputBufferLength,
    ULONG IoControlCode)
{
    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    auto* wrapper = WdfObjectGet_IndirectDeviceContextWrapper(Device);
    if (wrapper == nullptr || wrapper->pContext == nullptr)
    {
        WdfRequestComplete(Request, STATUS_DEVICE_NOT_READY);
        return;
    }

    NTSTATUS Status = STATUS_INVALID_DEVICE_REQUEST;
    ULONG_PTR Information = 0;
    WDFFILEOBJECT fileObject = WdfRequestGetFileObject(Request);
    switch (IoControlCode)
    {
    case IOCTL_SCREENBRIDGE_ADD_MONITOR:
    {
        SCREENBRIDGE_MONITOR_CREATE* create = nullptr;
        size_t inputLength = 0;
        Status = WdfRequestRetrieveInputBuffer(
            Request,
            sizeof(*create),
            reinterpret_cast<void**>(&create),
            &inputLength);
        if (!NT_SUCCESS(Status))
        {
            break;
        }
        ULONG* monitorIndex = nullptr;
        size_t bufferLength = 0;
        Status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(*monitorIndex),
            reinterpret_cast<void**>(&monitorIndex),
            &bufferLength);
        if (NT_SUCCESS(Status))
        {
            Status = wrapper->pContext->AddMonitor(
                fileObject,
                create->NativeWidth,
                create->NativeHeight,
                create->PhysicalWidthMm,
                create->PhysicalHeightMm,
                monitorIndex);
            if (NT_SUCCESS(Status)
                && bufferLength >= sizeof(*monitorIndex))
            {
                Information = sizeof(*monitorIndex);
            }
        }
        break;
    }
    case IOCTL_SCREENBRIDGE_REMOVE_MONITOR:
    {
        ULONG* monitorIndex = nullptr;
        size_t bufferLength = 0;
        Status = WdfRequestRetrieveInputBuffer(
            Request,
            sizeof(*monitorIndex),
            reinterpret_cast<void**>(&monitorIndex),
            &bufferLength);
        if (NT_SUCCESS(Status))
        {
            Status = wrapper->pContext->RemoveMonitor(
                fileObject,
                *monitorIndex);
        }
        break;
    }
    case IOCTL_SCREENBRIDGE_REPLACE_MONITOR:
    {
        SCREENBRIDGE_MONITOR_REPLACE* replacement = nullptr;
        size_t bufferLength = 0;
        Status = WdfRequestRetrieveInputBuffer(
            Request,
            sizeof(*replacement),
            reinterpret_cast<void**>(&replacement),
            &bufferLength);
        if (NT_SUCCESS(Status))
        {
            Status = wrapper->pContext->ReplaceMonitor(
                fileObject,
                *replacement);
        }
        break;
    }
    case IOCTL_SCREENBRIDGE_QUERY_VERSION:
    {
        ULONG* version = nullptr;
        size_t bufferLength = 0;
        Status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(*version),
            reinterpret_cast<void**>(&version),
            &bufferLength);
        if (NT_SUCCESS(Status))
        {
            *version = SCREENBRIDGE_DRIVER_VERSION;
            Information = sizeof(*version);
        }
        break;
    }
    default:
        break;
    }

    WdfRequestCompleteWithInformation(Request, Status, Information);
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeAdapterInitFinished(IDDCX_ADAPTER AdapterObject, const IDARG_IN_ADAPTER_INIT_FINISHED* pInArgs)
{
    // This is called when the OS has finished setting up the adapter for use by the IddCx driver. It's now possible
    // to report attached monitors.

    auto* pDeviceContextWrapper = WdfObjectGet_IndirectDeviceContextWrapper(AdapterObject);
    if (NT_SUCCESS(pInArgs->AdapterInitStatus))
    {
        pDeviceContextWrapper->pContext->FinishInit();
    }

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeAdapterCommitModes(IDDCX_ADAPTER AdapterObject, const IDARG_IN_COMMITMODES* pInArgs)
{
    UNREFERENCED_PARAMETER(AdapterObject);

    // A mode commit enables software cursor composition by default. Re-assert
    // hardware-cursor support for every active path so a change from the
    // initial mode to the Android device's native mode does not silently lose
    // cursor acceleration.
    for (UINT index = 0; index < pInArgs->PathCount; ++index)
    {
        const IDDCX_PATH& path = pInArgs->pPaths[index];
        if ((path.Flags & IDDCX_PATH_FLAGS_ACTIVE) == 0
            || path.MonitorObject == nullptr)
        {
            continue;
        }

        auto* wrapper =
            WdfObjectGet_IndirectMonitorContextWrapper(
                path.MonitorObject);
        if (wrapper != nullptr && wrapper->pContext != nullptr)
        {
            (void)wrapper->pContext->SetupHardwareCursor();
        }
    }

    // There is no physical scan-out engine to reconfigure. IddCx owns the
    // swap chain and the host observes the committed desktop through DDA.
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeParseMonitorDescription(const IDARG_IN_PARSEMONITORDESCRIPTION* pInArgs, IDARG_OUT_PARSEMONITORDESCRIPTION* pOutArgs)
{
    ULONG monitorIndex = 0;
    if (!GetMonitorIndexFromEdid(
            pInArgs->MonitorDescription,
            monitorIndex))
    {
        return STATUS_INVALID_PARAMETER;
    }

    DWORD nativeWidth = 0;
    DWORD nativeHeight = 0;
    GetMonitorIdentityNativeMode(
        monitorIndex,
        nativeWidth,
        nativeHeight);
    const UINT modeCount =
        GetModeCount(nativeWidth, nativeHeight);
    pOutArgs->MonitorModeBufferOutputCount = modeCount;
    if (pInArgs->MonitorModeBufferInputCount == 0)
    {
        pOutArgs->PreferredMonitorModeIdx = 0;
        return STATUS_SUCCESS;
    }
    if (pInArgs->MonitorModeBufferInputCount < modeCount)
    {
        return STATUS_BUFFER_TOO_SMALL;
    }

    UINT outputIndex = 0;
    for (const ScreenBridgeMonitorMode& mode :
         SCREENBRIDGE_MONITOR_MODES)
    {
        pInArgs->pMonitorModes[outputIndex++] =
            CreateIddCxMonitorMode(
                mode.Width,
                mode.Height,
                mode.VSync,
                IDDCX_MONITOR_MODE_ORIGIN_MONITORDESCRIPTOR);
    }
    if (outputIndex < modeCount)
    {
        for (DWORD refreshRate :
             SCREENBRIDGE_REFRESH_RATES)
        {
            pInArgs->pMonitorModes[outputIndex++] =
                CreateIddCxMonitorMode(
                    nativeWidth,
                    nativeHeight,
                    refreshRate,
                    IDDCX_MONITOR_MODE_ORIGIN_MONITORDESCRIPTOR);
        }
    }
    pOutArgs->PreferredMonitorModeIdx = 0;
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeMonitorGetDefaultModes(IDDCX_MONITOR MonitorObject, const IDARG_IN_GETDEFAULTDESCRIPTIONMODES* pInArgs, IDARG_OUT_GETDEFAULTDESCRIPTIONMODES* pOutArgs)
{
    DWORD nativeWidth = 0;
    DWORD nativeHeight = 0;
    auto* wrapper =
        WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    if (wrapper != nullptr && wrapper->pContext != nullptr)
    {
        wrapper->pContext->GetNativeMode(
            nativeWidth,
            nativeHeight);
    }
    UINT modeCount = GetModeCount(nativeWidth, nativeHeight);
    pOutArgs->DefaultMonitorModeBufferOutputCount = modeCount;
    if (pInArgs->DefaultMonitorModeBufferInputCount == 0)
    {
        return STATUS_SUCCESS;
    }
    if (pInArgs->DefaultMonitorModeBufferInputCount < modeCount)
    {
        return STATUS_BUFFER_TOO_SMALL;
    }
    UINT outputIndex = 0;
    for (const ScreenBridgeMonitorMode& mode : SCREENBRIDGE_MONITOR_MODES)
    {
        pInArgs->pDefaultMonitorModes[outputIndex++] =
            CreateIddCxMonitorMode(
            mode.Width,
            mode.Height,
            mode.VSync,
            IDDCX_MONITOR_MODE_ORIGIN_DRIVER);
    }
    if (outputIndex < modeCount)
    {
        for (DWORD refreshRate : SCREENBRIDGE_REFRESH_RATES)
        {
            pInArgs->pDefaultMonitorModes[outputIndex++] =
                CreateIddCxMonitorMode(
                    nativeWidth,
                    nativeHeight,
                    refreshRate,
                    IDDCX_MONITOR_MODE_ORIGIN_DRIVER);
        }
    }

    pOutArgs->PreferredMonitorModeIdx = 0;
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeMonitorQueryModes(IDDCX_MONITOR MonitorObject, const IDARG_IN_QUERYTARGETMODES* pInArgs, IDARG_OUT_QUERYTARGETMODES* pOutArgs)
{
    DWORD nativeWidth = 0;
    DWORD nativeHeight = 0;
    auto* wrapper =
        WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    if (wrapper != nullptr && wrapper->pContext != nullptr)
    {
        wrapper->pContext->GetNativeMode(
            nativeWidth,
            nativeHeight);
    }
    UINT modeCount = GetModeCount(nativeWidth, nativeHeight);
    pOutArgs->TargetModeBufferOutputCount = modeCount;
    if (pInArgs->TargetModeBufferInputCount == 0)
    {
        return STATUS_SUCCESS;
    }
    if (pInArgs->TargetModeBufferInputCount < modeCount)
    {
        return STATUS_BUFFER_TOO_SMALL;
    }
    UINT outputIndex = 0;
    for (const ScreenBridgeMonitorMode& mode : SCREENBRIDGE_MONITOR_MODES)
    {
        pInArgs->pTargetModes[outputIndex++] =
            CreateIddCxTargetMode(
                mode.Width,
                mode.Height,
                mode.VSync);
    }
    if (outputIndex < modeCount)
    {
        for (DWORD refreshRate : SCREENBRIDGE_REFRESH_RATES)
        {
            pInArgs->pTargetModes[outputIndex++] =
                CreateIddCxTargetMode(
                    nativeWidth,
                    nativeHeight,
                    refreshRate);
        }
    }

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeMonitorAssignSwapChain(IDDCX_MONITOR MonitorObject, const IDARG_IN_SETSWAPCHAIN* pInArgs)
{
    auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    pMonitorContextWrapper->pContext->AssignSwapChain(pInArgs->hSwapChain, pInArgs->RenderAdapterLuid, pInArgs->hNextSurfaceAvailable);
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS ScreenBridgeMonitorUnassignSwapChain(IDDCX_MONITOR MonitorObject)
{
    auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    pMonitorContextWrapper->pContext->UnassignSwapChain();
    return STATUS_SUCCESS;
}

#pragma endregion
