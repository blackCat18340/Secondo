using System.Text;

namespace ScreenBridge.App;

internal static class StartupTaskService
{
    private const string TaskName = "ScreenBridge Autostart";

    private const int TaskPriority = 4;

    internal static bool IsEnabled()
    {
        return Run("/query /tn \"" + TaskName + "\"").Succeeded;
    }

    internal static bool TryEnable(out string error)
    {
        string xmlPath = Path.Combine(
            Path.GetTempPath(),
            "screenbridge-autostart.xml");
        try
        {
            File.WriteAllText(
                xmlPath,
                BuildTaskXml(),
                new UnicodeEncoding(false, true));
            CommandResult result = Run(
                "/create /f /tn \"" + TaskName + "\" /xml \"" + xmlPath + "\"");
            error = result.Succeeded ? string.Empty : result.Message;
            if (result.Succeeded)
            {
                RemoveStartupShortcuts();
            }
            return result.Succeeded;
        }
        catch (Exception failure) when (
            failure is IOException or UnauthorizedAccessException)
        {
            error = failure.Message;
            return false;
        }
        finally
        {
            TryDeleteFile(xmlPath);
        }
    }

    internal static bool TryDisable(out string error)
    {
        CommandResult result = Run(
            "/delete /f /tn \"" + TaskName + "\"");
        error = result.Succeeded ? string.Empty : result.Message;
        return result.Succeeded;
    }

    private static void RemoveStartupShortcuts()
    {
        foreach (Environment.SpecialFolder folder in new[]
                 {
                     Environment.SpecialFolder.Startup,
                     Environment.SpecialFolder.CommonStartup,
                 })
        {
            TryDeleteFile(Path.Combine(
                Environment.GetFolderPath(folder),
                "ScreenBridge.lnk"));
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string BuildTaskXml()
    {
        string executable = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "ScreenBridge.App.exe");
        string workingDirectory =
            Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;
        string user = Environment.UserName;
        string domain = Environment.UserDomainName;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2"
                  xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Starts ScreenBridge when you sign in.</Description>
                <URI>\{TaskName}</URI>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{Escape(domain)}\{Escape(user)}</UserId>
                  <Delay>PT0S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{Escape(domain)}\{Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <DisallowStartOnRemoteAppSession>false</DisallowStartOnRemoteAppSession>
                <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>{TaskPriority}</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{Escape(executable)}</Command>
                  <WorkingDirectory>{Escape(workingDirectory)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static string Escape(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }

    private static CommandResult Run(string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using Process? process = Process.Start(startInfo);
            if (process == null)
            {
                return new CommandResult(false, "schtasks.exe did not start.");
            }
            string output = process.StandardOutput.ReadToEnd();
            string errors = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15_000))
            {
                // ExitCode would throw here, so say what actually happened
                // instead of reporting a generic failure.
                process.Kill(entireProcessTree: true);
                return new CommandResult(
                    false,
                    "schtasks.exe did not finish within 15 seconds.");
            }
            string message = errors.Trim().Length > 0
                ? errors.Trim()
                : output.Trim();
            return new CommandResult(process.ExitCode == 0, message);
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            return new CommandResult(false, error.Message);
        }
    }

    private sealed record CommandResult(bool Succeeded, string Message);
}
