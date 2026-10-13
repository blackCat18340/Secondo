using System.Diagnostics;
using System.ComponentModel;

namespace ScreenBridge.Host.Input;

internal interface ISpotifyDesktopApp
{
    string DeviceName { get; }
    bool IsRunning { get; }
    void Start();
}

internal sealed class SpotifyDesktopApp : ISpotifyDesktopApp
{
    public string DeviceName => Environment.MachineName;

    public bool IsRunning
    {
        get
        {
            using Process current = Process.GetCurrentProcess();
            bool running = false;
            foreach (Process process in Process.GetProcessesByName("Spotify"))
            {
                using (process)
                {
                    try { running |= process.SessionId == current.SessionId; }
                    catch (InvalidOperationException) { }
                }
            }
            return running;
        }
    }

    public void Start()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo("spotify:")
            {
                UseShellExecute = true,
            });
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException(
                "Spotify could not be opened on this PC. Install the Spotify desktop app and sign in to the account connected to ScreenBridge.", error);
        }
    }
}
