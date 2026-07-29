using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ScreenBridge.Windows.Input;

public sealed class VirtualHidMouse : IDisposable
{
    private const byte ControlReportId = 4;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint RightDown = 0x0008;
    private const uint RightUp = 0x0010;
    private const uint MiddleDown = 0x0020;
    private const uint MiddleUp = 0x0040;

    private readonly byte[] _report = new byte[8];
    private SafeFileHandle? _controlHandle;
    private IntPtr _deviceHandle;
    private byte _buttons;

    public VirtualHidMouse(bool createIfMissing = true)
    {
        int result = ScreenBridgeOpenInputControl(
            out SafeFileHandle controlHandle);
        if (result < 0 && createIfMissing)
        {
            result = ScreenBridgeCreateInputDevice(
                out _deviceHandle);
            if (result < 0)
            {
                throw new COMException(
                    "Windows could not create the ScreenBridge virtual "
                        + $"input device (0x{result:X8}).",
                    result);
            }

            DateTime deadline = DateTime.UtcNow
                + TimeSpan.FromSeconds(15);
            do
            {
                Thread.Sleep(100);
                result = ScreenBridgeOpenInputControl(
                    out controlHandle);
                if (result >= 0)
                {
                    break;
                }
            }
            while (DateTime.UtcNow < deadline);
        }

        if (result < 0 || controlHandle.IsInvalid)
        {
            controlHandle.Dispose();
            Dispose();
            throw new COMException(
                "The ScreenBridge virtual input driver is unavailable "
                    + $"(0x{result:X8}).",
                result);
        }
        _controlHandle = controlHandle;
    }

    public void Send(int x, int y, uint flags)
    {
        ObjectDisposedException.ThrowIf(
            _controlHandle is null,
            this);

        if ((flags & LeftDown) != 0)
        {
            _buttons |= 0x01;
        }
        if ((flags & LeftUp) != 0)
        {
            _buttons &= 0xFE;
        }
        if ((flags & RightDown) != 0)
        {
            _buttons |= 0x02;
        }
        if ((flags & RightUp) != 0)
        {
            _buttons &= 0xFD;
        }
        if ((flags & MiddleDown) != 0)
        {
            _buttons |= 0x04;
        }
        if ((flags & MiddleUp) != 0)
        {
            _buttons &= 0xFB;
        }

        short relativeX = checked((short)Math.Clamp(
            x,
            short.MinValue,
            short.MaxValue));
        short relativeY = checked((short)Math.Clamp(
            y,
            short.MinValue,
            short.MaxValue));

        _report[0] = ControlReportId;
        _report[1] = _buttons;
        _report[2] = (byte)relativeX;
        _report[3] = (byte)(relativeX >> 8);
        _report[4] = (byte)relativeY;
        _report[5] = (byte)(relativeY >> 8);
        _report[6] = 0;
        _report[7] = 0;

        if (!WriteFile(
                _controlHandle!,
                _report,
                _report.Length,
                out int written,
                IntPtr.Zero)
            || written != _report.Length)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Windows rejected a ScreenBridge virtual input report.");
        }
    }

    public void Dispose()
    {
        _controlHandle?.Dispose();
        _controlHandle = null;
        if (_deviceHandle != IntPtr.Zero)
        {
            ScreenBridgeCloseInputDevice(_deviceHandle);
            _deviceHandle = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }

    [DllImport(
        "ScreenBridge.Native.dll",
        ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeCreateInputDevice(
        out IntPtr inputHandle);

    [DllImport(
        "ScreenBridge.Native.dll",
        ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern void ScreenBridgeCloseInputDevice(
        IntPtr inputHandle);

    [DllImport(
        "ScreenBridge.Native.dll",
        ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeOpenInputControl(
        out SafeFileHandle controlHandle);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle file,
        byte[] buffer,
        int bytesToWrite,
        out int bytesWritten,
        IntPtr overlapped);
}
