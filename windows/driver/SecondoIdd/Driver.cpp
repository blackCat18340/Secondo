/*++

Copyright (c) Microsoft Corporation

Abstract:

    Secondo IddCx virtual display driver.

Environment:

    User Mode, UMDF

--*/

#include "Driver.h"

using namespace std;
using namespace Microsoft::IndirectDisp;
using namespace Microsoft::WRL;

#pragma region SecondoMonitor

static const GUID SECONDO_MONITOR_CONTAINER_ID_BASE =
{
    0x4f347a0a,
    0x37ca,
    0x4cbf,
    { 0xa3, 0xbf, 0xd6, 0xbc, 0x4f, 0xf7, 0xe9, 0x41 }
};

static constexpr std::array<BYTE, 128>
    SECONDO_EDID_TEMPLATE =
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

struct SecondoMonitorIdentity
{
    std::array<BYTE, 128> Edid{};
    DWORD NativeWidth = 0;
    DWORD NativeHeight = 0;
    DWORD PhysicalWidthMm = 0;
    DWORD PhysicalHeightMm = 0;
    bool Initialized = false;
};

static std::array<
    SecondoMonitorIdentity,
    SECONDO_MAX_MONITORS> g_MonitorIdentities;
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

static std::array<BYTE, 128> CreateSecondoEdid(
    ULONG monitorIndex,
    DWORD nativeWidth,
    DWORD nativeHeight,
    DWORD physicalWidthMm,
    DWORD physicalHeightMm)
{
    std::array<BYTE, 128> edid =
        SECONDO_EDID_TEMPLATE;

    edid[8] = 0x4C;
    edid[9] = 0x52;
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
        'S', 'e', 'c', 'o', 'n', 'd', 'o',
        '\n', ' ', ' ', ' ', ' ', ' '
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
    SecondoMonitorIdentity& identity =
        g_MonitorIdentities[monitorIndex];
    identity.Edid = CreateSecondoEdid(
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

static SecondoMonitorIdentity GetMonitorIdentity(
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
    const SecondoMonitorIdentity& identity =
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
            SECONDO_EDID_TEMPLATE.size()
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
            static_cast<BYTE>(SECONDO_MAX_MONITORS))
    {
        return false;
    }
    monitorIndex = static_cast<ULONG>(edid[16] - 1);
    return true;
}

struct SecondoMonitorMode
{
    DWORD Width;
    DWORD Height;
    DWORD VSync;
};

#define SB_MODES(W, H) \
    { W, H, 120 }, \
    { W, H, 50 }, \
    { W, H, 60 }, \
    { W, H, 90 }, \
    { W, H, 144 }, \
    { W, H, 165 }

static constexpr SecondoMonitorMode
    SECONDO_MONITOR_MODES[] =
{
    SB_MODES(2560, 1600),
    SB_MODES(2560, 1440),
    SB_MODES(1920, 1200),
    SB_MODES(1920, 1080),

    SB_MODES(1600, 2560),
    SB_MODES(1440, 2560),
    SB_MODES(1200, 1920),
    SB_MODES(1080, 1920),
};
static_assert(
    ARRAYSIZE(SECONDO_MONITOR_MODES) == 48,
    "Unexpected Secondo monitor mode count");

#undef SB_MODES

static constexpr DWORD SECONDO_REFRESH_RATES[] =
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
    for (const SecondoMonitorMode& mode : SECONDO_MONITOR_MODES)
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
    UINT count = ARRAYSIZE(SECONDO_MONITOR_MODES);
    if (nativeWidth != 0
        && nativeHeight != 0
        && !IsBuiltInResolution(nativeWidth, nativeHeight))
    {
        count += ARRAYSIZE(SECONDO_REFRESH_RATES);
    }
    return count;
}

static UINT GetPreferredMonitorModeIndex(DWORD nativeWidth, DWORD nativeHeight)
{
    if (nativeWidth == 0 || nativeHeight == 0)
    {
        return 0;
    }
    for (UINT index = 0; index < ARRAYSIZE(SECONDO_MONITOR_MODES); ++index)
    {
        if (SECONDO_MONITOR_MODES[index].Width == nativeWidth
            && SECONDO_MONITOR_MODES[index].Height == nativeHeight)
        {
            return index;
        }
    }
    return ARRAYSIZE(SECONDO_MONITOR_MODES);
}

#pragma endregion

#pragma region helpers

static inline void FillSignalInfo(DISPLAYCONFIG_VIDEO_SIGNAL_INFO& Mode, DWORD Width, DWORD Height, DWORD VSync, bool bMonitorMode)
{
    Mode.totalSize.cx = Mode.activeSize.cx = Width;
    Mode.totalSize.cy = Mode.activeSize.cy = Height;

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

EVT_WDF_DRIVER_DEVICE_ADD SecondoDeviceAdd;
EVT_WDF_DEVICE_D0_ENTRY SecondoDeviceD0Entry;
EVT_WDF_FILE_CLEANUP SecondoFileCleanup;

EVT_IDD_CX_DEVICE_IO_CONTROL SecondoDeviceIoControl;
EVT_IDD_CX_ADAPTER_INIT_FINISHED SecondoAdapterInitFinished;
EVT_IDD_CX_ADAPTER_COMMIT_MODES SecondoAdapterCommitModes;

EVT_IDD_CX_PARSE_MONITOR_DESCRIPTION SecondoParseMonitorDescription;
EVT_IDD_CX_MONITOR_GET_DEFAULT_DESCRIPTION_MODES SecondoMonitorGetDefaultModes;
EVT_IDD_CX_MONITOR_QUERY_TARGET_MODES SecondoMonitorQueryModes;

EVT_IDD_CX_MONITOR_ASSIGN_SWAPCHAIN SecondoMonitorAssignSwapChain;
EVT_IDD_CX_MONITOR_UNASSIGN_SWAPCHAIN SecondoMonitorUnassignSwapChain;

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
        SecondoDeviceAdd
    );

    Status = WdfDriverCreate(pDriverObject, pRegistryPath, &Attributes, &Config, WDF_NO_HANDLE);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    return Status;
}

_Use_decl_annotations_
NTSTATUS SecondoDeviceAdd(WDFDRIVER Driver, PWDFDEVICE_INIT pDeviceInit)
{
    NTSTATUS Status = STATUS_SUCCESS;
    WDF_PNPPOWER_EVENT_CALLBACKS PnpPowerCallbacks;

    UNREFERENCED_PARAMETER(Driver);

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&PnpPowerCallbacks);
    PnpPowerCallbacks.EvtDeviceD0Entry = SecondoDeviceD0Entry;
    WdfDeviceInitSetPnpPowerEventCallbacks(pDeviceInit, &PnpPowerCallbacks);

    WDF_FILEOBJECT_CONFIG FileConfig;
    WDF_FILEOBJECT_CONFIG_INIT(
        &FileConfig,
        WDF_NO_EVENT_CALLBACK,
        WDF_NO_EVENT_CALLBACK,
        SecondoFileCleanup);
    WdfDeviceInitSetFileObjectConfig(
        pDeviceInit,
        &FileConfig,
        WDF_NO_OBJECT_ATTRIBUTES);

    IDD_CX_CLIENT_CONFIG IddConfig;
    IDD_CX_CLIENT_CONFIG_INIT(&IddConfig);

    IddConfig.EvtIddCxDeviceIoControl = SecondoDeviceIoControl;
    IddConfig.EvtIddCxAdapterInitFinished = SecondoAdapterInitFinished;

    IddConfig.EvtIddCxParseMonitorDescription = SecondoParseMonitorDescription;
    IddConfig.EvtIddCxMonitorGetDefaultDescriptionModes = SecondoMonitorGetDefaultModes;
    IddConfig.EvtIddCxMonitorQueryTargetModes = SecondoMonitorQueryModes;
    IddConfig.EvtIddCxAdapterCommitModes = SecondoAdapterCommitModes;
    IddConfig.EvtIddCxMonitorAssignSwapChain = SecondoMonitorAssignSwapChain;
    IddConfig.EvtIddCxMonitorUnassignSwapChain = SecondoMonitorUnassignSwapChain;

    Status = IddCxDeviceInitConfig(pDeviceInit, &IddConfig);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    WDF_OBJECT_ATTRIBUTES Attr;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&Attr, IndirectDeviceContextWrapper);
    Attr.EvtCleanupCallback = [](WDFOBJECT Object)
    {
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
        &GUID_DEVINTERFACE_SECONDO_DISPLAY,
        nullptr);
    if (!NT_SUCCESS(Status))
    {
        return Status;
    }

    Status = IddCxDeviceInitialize(Device);

    auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(Device);
    pContext->pContext = new IndirectDeviceContext(Device);

    return Status;
}

_Use_decl_annotations_
NTSTATUS SecondoDeviceD0Entry(WDFDEVICE Device, WDF_POWER_DEVICE_STATE PreviousState)
{
    UNREFERENCED_PARAMETER(PreviousState);

    auto* pContext = WdfObjectGet_IndirectDeviceContextWrapper(Device);
    pContext->pContext->InitAdapter();

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
void SecondoFileCleanup(WDFFILEOBJECT FileObject)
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
    HRESULT hr = CreateDXGIFactory2(0, IID_PPV_ARGS(&DxgiFactory));
    if (FAILED(hr))
    {
        return hr;
    }

    hr = DxgiFactory->EnumAdapterByLuid(AdapterLuid, IID_PPV_ARGS(&Adapter));
    if (FAILED(hr))
    {
        return hr;
    }

    hr = D3D11CreateDevice(Adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &Device, nullptr, &DeviceContext);
    if (FAILED(hr))
    {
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

    m_hThread.Attach(CreateThread(nullptr, 0, RunThread, this, 0, nullptr));
}

SwapChainProcessor::~SwapChainProcessor()
{
    SetEvent(m_hTerminateEvent.Get());

    if (m_hThread.Get())
    {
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
    DWORD AvTask = 0;
    HANDLE AvTaskHandle = AvSetMmThreadCharacteristicsW(L"Distribution", &AvTask);

    RunCore();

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

    for (;;)
    {
        ComPtr<IDXGIResource> AcquiredBuffer;

        IDARG_OUT_RELEASEANDACQUIREBUFFER Buffer = {};
        hr = IddCxSwapChainReleaseAndAcquireBuffer(m_hSwapChain, &Buffer);

        if (hr == E_PENDING)
        {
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
                break;
            }
            else
            {
                hr = HRESULT_FROM_WIN32(WaitResult);
                break;
            }
        }
        else if (SUCCEEDED(hr))
        {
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
    IDDCX_ADAPTER_CAPS AdapterCaps = {};
    AdapterCaps.Size = sizeof(AdapterCaps);

    AdapterCaps.MaxMonitorsSupported = SECONDO_MAX_MONITORS;
    AdapterCaps.EndPointDiagnostics.Size = sizeof(AdapterCaps.EndPointDiagnostics);
    AdapterCaps.EndPointDiagnostics.GammaSupport = IDDCX_FEATURE_IMPLEMENTATION_NONE;
    AdapterCaps.EndPointDiagnostics.TransmissionType = IDDCX_TRANSMISSION_TYPE_WIRED_OTHER;

    AdapterCaps.EndPointDiagnostics.pEndPointFriendlyName = L"Secondo USB Display";
    AdapterCaps.EndPointDiagnostics.pEndPointManufacturerName = L"Secondo";
    AdapterCaps.EndPointDiagnostics.pEndPointModelName = L"Android USB Display";

    IDDCX_ENDPOINT_VERSION Version = {};
    Version.Size = sizeof(Version);
    Version.MajorVer = 1;
    AdapterCaps.EndPointDiagnostics.pFirmwareVersion = &Version;
    AdapterCaps.EndPointDiagnostics.pHardwareVersion = &Version;

    WDF_OBJECT_ATTRIBUTES Attr;
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&Attr, IndirectDeviceContextWrapper);

    IDARG_IN_ADAPTER_INIT AdapterInit = {};
    AdapterInit.WdfDevice = m_WdfDevice;
    AdapterInit.pCaps = &AdapterCaps;
    AdapterInit.ObjectAttributes = &Attr;

    IDARG_OUT_ADAPTER_INIT AdapterInitOut;
    NTSTATUS Status = IddCxAdapterInitAsync(&AdapterInit, &AdapterInitOut);

    if (NT_SUCCESS(Status))
    {
        m_Adapter = AdapterInitOut.AdapterObject;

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
    ULONG availableIndex = SECONDO_MAX_MONITORS;
    for (ULONG index = 0; index < SECONDO_MAX_MONITORS; ++index)
    {
        if (m_Monitors[index] == nullptr)
        {
            availableIndex = index;
            break;
        }
    }
    if (availableIndex == SECONDO_MAX_MONITORS)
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
        || MonitorIndex >= SECONDO_MAX_MONITORS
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
        SECONDO_MONITOR_CONTAINER_ID_BASE;
    MonitorInfo.MonitorContainerId.Data4[7] ^=
        static_cast<UCHAR>(MonitorIndex);

    IDARG_IN_MONITORCREATE MonitorCreate = {};
    MonitorCreate.ObjectAttributes = &Attr;
    MonitorCreate.pMonitorInfo = &MonitorInfo;

    IDARG_OUT_MONITORCREATE MonitorCreateOut;
    NTSTATUS Status = IddCxMonitorCreate(m_Adapter, &MonitorCreate, &MonitorCreateOut);
    if (NT_SUCCESS(Status))
    {
        auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorCreateOut.MonitorObject);
        pMonitorContextWrapper->pContext = new IndirectMonitorContext(
            MonitorCreateOut.MonitorObject,
            NativeWidth,
            NativeHeight);

        IDARG_OUT_MONITORARRIVAL ArrivalOut;
        Status = IddCxMonitorArrival(MonitorCreateOut.MonitorObject, &ArrivalOut);
        if (NT_SUCCESS(Status))
        {
            m_Monitors[MonitorIndex] = MonitorCreateOut.MonitorObject;
            m_MonitorOwners[MonitorIndex] = MonitorOwner;
        }
        else
        {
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
    if (MonitorIndex >= SECONDO_MAX_MONITORS)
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
        m_Monitors[MonitorIndex] = nullptr;
        m_MonitorOwners[MonitorIndex] = nullptr;
    }
    return Status;
}

NTSTATUS IndirectDeviceContext::ReplaceMonitor(
    WDFFILEOBJECT MonitorOwner,
    const SECONDO_MONITOR_REPLACE& Replacement)
{
    lock_guard<mutex> lock(m_MonitorMutex);
    if (Replacement.MonitorIndex >= SECONDO_MAX_MONITORS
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

    const SecondoMonitorIdentity previousIdentity =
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
    for (ULONG remaining = SECONDO_MAX_MONITORS;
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
        WdfObjectDelete(SwapChain);
    }
    else
    {
        (void)SetupHardwareCursor();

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
void SecondoDeviceIoControl(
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
    case IOCTL_SECONDO_ADD_MONITOR:
    {
        SECONDO_MONITOR_CREATE* create = nullptr;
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
    case IOCTL_SECONDO_REMOVE_MONITOR:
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
    case IOCTL_SECONDO_REPLACE_MONITOR:
    {
        SECONDO_MONITOR_REPLACE* replacement = nullptr;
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
    case IOCTL_SECONDO_QUERY_VERSION:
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
            *version = SECONDO_DRIVER_VERSION;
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
NTSTATUS SecondoAdapterInitFinished(IDDCX_ADAPTER AdapterObject, const IDARG_IN_ADAPTER_INIT_FINISHED* pInArgs)
{
    auto* pDeviceContextWrapper = WdfObjectGet_IndirectDeviceContextWrapper(AdapterObject);
    if (NT_SUCCESS(pInArgs->AdapterInitStatus))
    {
        pDeviceContextWrapper->pContext->FinishInit();
    }

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS SecondoAdapterCommitModes(IDDCX_ADAPTER AdapterObject, const IDARG_IN_COMMITMODES* pInArgs)
{
    UNREFERENCED_PARAMETER(AdapterObject);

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

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS SecondoParseMonitorDescription(const IDARG_IN_PARSEMONITORDESCRIPTION* pInArgs, IDARG_OUT_PARSEMONITORDESCRIPTION* pOutArgs)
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
    const UINT preferredIndex =
        GetPreferredMonitorModeIndex(nativeWidth, nativeHeight);
    if (pInArgs->MonitorModeBufferInputCount == 0)
    {
        pOutArgs->PreferredMonitorModeIdx = preferredIndex;
        return STATUS_SUCCESS;
    }
    if (pInArgs->MonitorModeBufferInputCount < modeCount)
    {
        return STATUS_BUFFER_TOO_SMALL;
    }

    UINT outputIndex = 0;
    for (const SecondoMonitorMode& mode :
         SECONDO_MONITOR_MODES)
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
             SECONDO_REFRESH_RATES)
        {
            pInArgs->pMonitorModes[outputIndex++] =
                CreateIddCxMonitorMode(
                    nativeWidth,
                    nativeHeight,
                    refreshRate,
                    IDDCX_MONITOR_MODE_ORIGIN_MONITORDESCRIPTOR);
        }
    }
    pOutArgs->PreferredMonitorModeIdx = preferredIndex;
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS SecondoMonitorGetDefaultModes(IDDCX_MONITOR MonitorObject, const IDARG_IN_GETDEFAULTDESCRIPTIONMODES* pInArgs, IDARG_OUT_GETDEFAULTDESCRIPTIONMODES* pOutArgs)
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
    const UINT preferredIndex =
        GetPreferredMonitorModeIndex(nativeWidth, nativeHeight);
    pOutArgs->DefaultMonitorModeBufferOutputCount = modeCount;
    if (pInArgs->DefaultMonitorModeBufferInputCount == 0)
    {
        pOutArgs->PreferredMonitorModeIdx = preferredIndex;
        return STATUS_SUCCESS;
    }
    if (pInArgs->DefaultMonitorModeBufferInputCount < modeCount)
    {
        return STATUS_BUFFER_TOO_SMALL;
    }
    UINT outputIndex = 0;
    for (const SecondoMonitorMode& mode : SECONDO_MONITOR_MODES)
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
        for (DWORD refreshRate : SECONDO_REFRESH_RATES)
        {
            pInArgs->pDefaultMonitorModes[outputIndex++] =
                CreateIddCxMonitorMode(
                    nativeWidth,
                    nativeHeight,
                    refreshRate,
                    IDDCX_MONITOR_MODE_ORIGIN_DRIVER);
        }
    }

    pOutArgs->PreferredMonitorModeIdx = preferredIndex;
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS SecondoMonitorQueryModes(IDDCX_MONITOR MonitorObject, const IDARG_IN_QUERYTARGETMODES* pInArgs, IDARG_OUT_QUERYTARGETMODES* pOutArgs)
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
    for (const SecondoMonitorMode& mode : SECONDO_MONITOR_MODES)
    {
        pInArgs->pTargetModes[outputIndex++] =
            CreateIddCxTargetMode(
                mode.Width,
                mode.Height,
                mode.VSync);
    }
    if (outputIndex < modeCount)
    {
        for (DWORD refreshRate : SECONDO_REFRESH_RATES)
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
NTSTATUS SecondoMonitorAssignSwapChain(IDDCX_MONITOR MonitorObject, const IDARG_IN_SETSWAPCHAIN* pInArgs)
{
    auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    pMonitorContextWrapper->pContext->AssignSwapChain(pInArgs->hSwapChain, pInArgs->RenderAdapterLuid, pInArgs->hNextSurfaceAvailable);
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS SecondoMonitorUnassignSwapChain(IDDCX_MONITOR MonitorObject)
{
    auto* pMonitorContextWrapper = WdfObjectGet_IndirectMonitorContextWrapper(MonitorObject);
    pMonitorContextWrapper->pContext->UnassignSwapChain();
    return STATUS_SUCCESS;
}

#pragma endregion
