#pragma once

#define NOMINMAX
#include <windows.h>
#include <bugcodes.h>
#include <wudfwdm.h>
#include <wdf.h>
#include <iddcx.h>

#include <dxgi1_5.h>
#include <d3d11_2.h>
#include <avrt.h>
#include <wrl.h>

#include <memory>
#include <mutex>
#include <array>
#include <vector>

#include "../../shared/ScreenBridgeDisplayControl.h"

namespace Microsoft
{
    namespace WRL
    {
        namespace Wrappers
        {
            // Adds a wrapper for thread handles to the existing set of WRL handle wrapper classes
            typedef HandleT<HandleTraits::HANDLENullTraits> Thread;
        }
    }
}

namespace Microsoft
{
    namespace IndirectDisp
    {
        /// <summary>
        /// Manages the creation and lifetime of a Direct3D render device.
        /// </summary>
        struct Direct3DDevice
        {
            Direct3DDevice(LUID AdapterLuid);
            Direct3DDevice();
            HRESULT Init();

            LUID AdapterLuid;
            Microsoft::WRL::ComPtr<IDXGIFactory5> DxgiFactory;
            Microsoft::WRL::ComPtr<IDXGIAdapter1> Adapter;
            Microsoft::WRL::ComPtr<ID3D11Device> Device;
            Microsoft::WRL::ComPtr<ID3D11DeviceContext> DeviceContext;
        };

        /// <summary>
        /// Manages a thread that consumes buffers from an indirect display swap-chain object.
        /// </summary>
        class SwapChainProcessor
        {
        public:
            SwapChainProcessor(
                IDDCX_SWAPCHAIN hSwapChain,
                std::shared_ptr<Direct3DDevice> Device,
                HANDLE NewFrameEvent,
                IDDCX_MONITOR Monitor,
                HANDLE CursorEvent);
            ~SwapChainProcessor();

        private:
            static DWORD CALLBACK RunThread(LPVOID Argument);

            void Run();
            void RunCore();
            void DrainHardwareCursor(
                std::vector<BYTE>& ShapeBuffer);

            IDDCX_SWAPCHAIN m_hSwapChain;
            std::shared_ptr<Direct3DDevice> m_Device;
            HANDLE m_hAvailableBufferEvent;
            IDDCX_MONITOR m_hMonitor;
            HANDLE m_hCursorEvent;
            DWORD m_LastCursorShapeId = 0;
            Microsoft::WRL::Wrappers::Thread m_hThread;
            Microsoft::WRL::Wrappers::Event m_hTerminateEvent;
        };

        /// <summary>
        /// Owns the ScreenBridge adapter and its hot-plug monitors.
        /// </summary>
        class IndirectDeviceContext
        {
        public:
            IndirectDeviceContext(_In_ WDFDEVICE WdfDevice);
            virtual ~IndirectDeviceContext();

            void InitAdapter();
            void FinishInit();
            NTSTATUS AddMonitor(
                WDFFILEOBJECT MonitorOwner,
                DWORD NativeWidth,
                DWORD NativeHeight,
                DWORD PhysicalWidthMm,
                DWORD PhysicalHeightMm,
                ULONG* MonitorIndex);
            NTSTATUS RemoveMonitor(
                WDFFILEOBJECT MonitorOwner,
                ULONG MonitorIndex);
            NTSTATUS ReplaceMonitor(
                WDFFILEOBJECT MonitorOwner,
                const SCREENBRIDGE_MONITOR_REPLACE& Replacement);
            void CleanupMonitorOwner(WDFFILEOBJECT MonitorOwner);

        protected:
            NTSTATUS CreateMonitorAtIndex(
                WDFFILEOBJECT MonitorOwner,
                ULONG MonitorIndex,
                DWORD NativeWidth,
                DWORD NativeHeight,
                DWORD PhysicalWidthMm,
                DWORD PhysicalHeightMm);

            WDFDEVICE m_WdfDevice;
            IDDCX_ADAPTER m_Adapter;
            std::array<
                IDDCX_MONITOR,
                SCREENBRIDGE_MAX_MONITORS> m_Monitors;
            std::array<
                WDFFILEOBJECT,
                SCREENBRIDGE_MAX_MONITORS> m_MonitorOwners;
            bool m_AdapterReady;
            std::mutex m_MonitorMutex;
        };

        class IndirectMonitorContext
        {
        public:
            IndirectMonitorContext(
                _In_ IDDCX_MONITOR Monitor,
                DWORD NativeWidth = 0,
                DWORD NativeHeight = 0);
            virtual ~IndirectMonitorContext();

            void GetNativeMode(DWORD& Width, DWORD& Height);
            NTSTATUS SetupHardwareCursor();
            void AssignSwapChain(IDDCX_SWAPCHAIN SwapChain, LUID RenderAdapter, HANDLE NewFrameEvent);
            void UnassignSwapChain();

        private:
            IDDCX_MONITOR m_Monitor;
            DWORD m_NativeWidth = 0;
            DWORD m_NativeHeight = 0;
            std::unique_ptr<SwapChainProcessor> m_ProcessingThread;
            HANDLE m_hCursorEvent = nullptr;
        } ;
    }
}
