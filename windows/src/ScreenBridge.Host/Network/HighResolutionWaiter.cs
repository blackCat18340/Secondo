using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScreenBridge.Host.Network;

internal sealed class HighResolutionWaiter : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const uint WaitObject0 = 0;
    private const uint Infinite = 0xFFFFFFFF;

    private IntPtr _timer;

    internal HighResolutionWaiter()
    {
        _timer = CreateWaitableTimerEx(
            IntPtr.Zero,
            null,
            CreateWaitableTimerHighResolution,
            TimerAllAccess);
        if (_timer == IntPtr.Zero)
        {
            _timer = CreateWaitableTimerEx(
                IntPtr.Zero,
                null,
                0,
                TimerAllAccess);
        }
    }

    internal bool Wait(long stopwatchTicks)
    {
        if (_timer == IntPtr.Zero || stopwatchTicks <= 0)
        {
            return false;
        }

        long hundredNanoseconds = Math.Max(
            1,
            stopwatchTicks * 10_000_000L / Stopwatch.Frequency);
        long dueTime = -hundredNanoseconds;
        return SetWaitableTimerEx(
                _timer,
                ref dueTime,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                0)
            && WaitForSingleObject(_timer, Infinite) == WaitObject0;
    }

    public void Dispose()
    {
        IntPtr timer = _timer;
        _timer = IntPtr.Zero;
        if (timer != IntPtr.Zero)
        {
            CloseHandle(timer);
        }
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateWaitableTimerExW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateWaitableTimerEx(
        IntPtr timerAttributes,
        string? timerName,
        uint flags,
        uint desiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimerEx(
        IntPtr timer,
        ref long dueTime,
        int period,
        IntPtr completionRoutine,
        IntPtr completionArgument,
        IntPtr wakeContext,
        uint tolerableDelay);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(
        IntPtr handle,
        uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
