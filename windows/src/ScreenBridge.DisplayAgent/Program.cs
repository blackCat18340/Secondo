using System.Runtime.InteropServices;
using ScreenBridge.Windows.Display;

namespace ScreenBridge.DisplayAgent;

internal static class Program
{
    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 1)
        {
            return 2;
        }
        if (!args[0].Equals(
                "--ensure-adapter",
                StringComparison.Ordinal))
        {
            return 2;
        }

        try
        {
            try
            {
                using VirtualDisplayController controller =
                    await VirtualDisplayController.OpenAsync(
                        TimeSpan.FromMilliseconds(500),
                        CancellationToken.None).ConfigureAwait(false);
                return controller.DriverVersion.Major >= 10 ? 0 : 1;
            }
            catch (COMException error)
                when (VirtualDisplayController.IsInterfaceUnavailable(
                    error.HResult))
            {
            }

            using PersistentDisplayAdapter adapter =
                await PersistentDisplayAdapter
                    .CreateAsync()
                    .ConfigureAwait(false);
            return 0;
        }
        catch
        {
            return 1;
        }
    }
}
