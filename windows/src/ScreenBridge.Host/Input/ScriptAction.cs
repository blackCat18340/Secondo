using ScreenBridge.Protocol;
using System.Diagnostics;

namespace ScreenBridge.Host.Input;

/// <summary>
/// Runs a command line. "Open application" can only start a file that already
/// exists, so anything with arguments or a pipeline had to be wrapped in a
/// .bat first; this removes that step.
/// </summary>
internal static class ScriptAction
{
    internal static void Run(VirtualDeckAction action)
    {
        string command = action.GetSetting("command", action.Value);
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new InvalidOperationException(
                "Type the command this key should run.");
        }
        string shell = action.GetSetting("shell", "powershell")
            .Trim()
            .ToLowerInvariant();
        bool visible = bool.TryParse(
            action.GetSetting("visible", "false"),
            out bool show) && show;
        string directory = action.GetSetting("workingDirectory");

        ProcessStartInfo start = shell switch
        {
            "cmd" => new ProcessStartInfo
            {
                FileName = "cmd.exe",
                // /c so the window closes when the command finishes.
                Arguments = "/d /c " + command,
            },
            _ => new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments =
                    "-NoLogo -NonInteractive -ExecutionPolicy Bypass "
                    + "-Command " + Quote(command),
            },
        };
        start.UseShellExecute = false;
        start.CreateNoWindow = !visible;
        start.WindowStyle = visible
            ? ProcessWindowStyle.Normal
            : ProcessWindowStyle.Hidden;
        if (directory.Length > 0 && Directory.Exists(directory))
        {
            start.WorkingDirectory = directory;
        }
        using Process? process = Process.Start(start);
        _ = process;
    }

    /// <summary>
    /// A command goes to the shell as one argument, so its own quotes have to
    /// survive the trip rather than ending the argument early.
    /// </summary>
    private static string Quote(string command)
    {
        return "\"" + command.Replace("\"", "\\\"") + "\"";
    }

}
