using System.Runtime.InteropServices;
using ScreenBridge.Windows.Display;
using ScreenBridge.Windows.Input;

namespace ScreenBridge.DisplayAgent;

internal static class Program
{
    private const int FailureExitCode = 1;
    private const int UsageExitCode = 2;
    private const int DriverTooOldExitCode = 3;

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : string.Empty;
        if (args.Length is not (1 or 3)
            || mode is not (
                "--probe-adapter"
                or "--ensure-adapter"
                or "--remove-adapter"
                or "--probe-input"
                or "--ensure-input")
            || args.Length == 3
                && !args[1].Equals(
                    "--status-file",
                    StringComparison.Ordinal))
        {
            return UsageExitCode;
        }
        string? statusPath = args.Length == 3 ? args[2] : null;

        try
        {
            if (mode is "--probe-input" or "--ensure-input")
            {
                using var input = new VirtualHidMouse(
                    createIfMissing: mode == "--ensure-input");
                WriteStatus(
                    statusPath,
                    "ScreenBridge virtual input is active.");
                return 0;
            }

            if (mode == "--remove-adapter")
            {
                using PersistentDisplayAdapter adapter =
                    await PersistentDisplayAdapter
                        .CreateAsync()
                        .ConfigureAwait(false);
                adapter.RemoveOnClose();
                WriteStatus(
                    statusPath,
                    "ScreenBridge display adapter removed.");
                return 0;
            }

            Version version;
            try
            {
                using VirtualDisplayController controller =
                    await VirtualDisplayController.OpenAsync(
                        TimeSpan.FromMilliseconds(500),
                        CancellationToken.None).ConfigureAwait(false);
                version = controller.DriverVersion;
            }
            catch (COMException error)
                when (mode == "--ensure-adapter"
                    && VirtualDisplayController.IsInterfaceUnavailable(
                        error.HResult))
            {
                using PersistentDisplayAdapter adapter =
                    await PersistentDisplayAdapter
                        .CreateAsync()
                        .ConfigureAwait(false);
                using VirtualDisplayController controller =
                    await VirtualDisplayController.OpenAsync(
                        TimeSpan.FromSeconds(30),
                        CancellationToken.None).ConfigureAwait(false);
                version = controller.DriverVersion;
            }

            if (version.Major
                < VirtualDisplayController.MinimumSupportedDriverMajorVersion)
            {
                WriteStatus(
                    statusPath,
                    $"ScreenBridge driver {version} is active, but "
                        + $"{VirtualDisplayController.MinimumSupportedDriverMajorVersion}.0 "
                        + "or later is required.");
                return DriverTooOldExitCode;
            }
            WriteStatus(
                statusPath,
                $"ScreenBridge driver {version} is active.");
            return 0;
        }
        catch (Exception error)
        {
            WriteStatus(
                statusPath,
                $"{error.GetType().Name}: {error.Message} "
                    + $"(HRESULT 0x{error.HResult:X8})");
            return FailureExitCode;
        }
    }

    private static void WriteStatus(
        string? statusPath,
        string message)
    {
        if (string.IsNullOrWhiteSpace(statusPath))
        {
            return;
        }
        try
        {
            File.WriteAllText(statusPath, message);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
