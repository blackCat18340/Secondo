using System.ComponentModel;
using System.Diagnostics;

namespace ScreenBridge.App;

internal static class DisplayAdapterBootstrap
{
    internal static async Task EnsureAsync(
        string executablePath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("--ensure-adapter");

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException(
                    "無法啟動 ScreenBridge 顯示轉接器安裝程序。");
        }
        catch (Win32Exception error)
            when (error.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException(
                "已取消 Windows 管理員授權，因此沒有建立顯示轉接器。",
                error);
        }

        using (process)
        using (var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await process
                    .WaitForExitAsync(timeout.Token)
                    .ConfigureAwait(false);
            }
            catch
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process
                        .WaitForExitAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                }
                throw;
            }
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "ScreenBridge 顯示轉接器建立失敗。"
                    + "請重新安裝最新版驅動後再試。");
            }
        }
    }
}
