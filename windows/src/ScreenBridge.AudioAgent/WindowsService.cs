using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ScreenBridge.AudioAgent;

internal static class WindowsService
{
    internal const string Name = "ScreenBridgeAudio";
    private static readonly CancellationTokenSource Stop = new();
    private static readonly ServiceMain MainCallback = ServiceMainEntry;
    private static readonly Handler HandlerCallback = Control;
    private static Func<CancellationToken, Task>? _run;
    private static nint _status;
    private static uint _error;

    internal static int Run(Func<CancellationToken, Task> run)
    {
        _run = run;
        var table = new[] { new TableEntry { Name = Name, Callback = MainCallback }, new TableEntry() };
        if (!StartServiceCtrlDispatcher(table)) throw new Win32Exception();
        return (int)_error;
    }

    private static void ServiceMainEntry(uint count, nint arguments)
    {
        _status = RegisterServiceCtrlHandlerEx(Name, HandlerCallback, 0);
        if (_status == 0) return;
        Report(2, 0);
        try
        {
            Task task = _run!(Stop.Token);
            Report(4, 1 | 4); // running; accept stop and shutdown
            task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = 1; Program.Log("ServiceFailed", error.ToString()); }
        finally { Report(1, 0); }
    }

    private static uint Control(uint control, uint eventType, nint data, nint context)
    {
        if (control is 1 or 5) { Report(3, 0); Stop.Cancel(); }
        else if (control == 4) Report(4, 1 | 4);
        return 0;
    }

    private static void Report(uint state, uint accepted)
    {
        var status = new Status { Type = 0x10, State = state, Accepted = accepted, ExitCode = _error,
            WaitHint = state is 2 or 3 ? 15000u : 0, Checkpoint = state is 2 or 3 ? 1u : 0 };
        SetServiceStatus(_status, ref status);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ServiceMain(uint count, nint arguments);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint Handler(uint control, uint type, nint data, nint context);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct TableEntry { [MarshalAs(UnmanagedType.LPWStr)] public string? Name; public ServiceMain? Callback; }
    [StructLayout(LayoutKind.Sequential)] private struct Status { public uint Type, State, Accepted, ExitCode, SpecificExitCode, Checkpoint, WaitHint; }
    [DllImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcher([In] TableEntry[] table);
    [DllImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint RegisterServiceCtrlHandlerEx(string name, Handler handler, nint context);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetServiceStatus(nint handle, ref Status status);
}
