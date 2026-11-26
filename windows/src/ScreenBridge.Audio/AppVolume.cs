using NAudio.CoreAudioApi;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ScreenBridge.Audio;

/// <summary>
/// The volume of one application, rather than the whole machine: turn the
/// game down without turning the call down. Windows keeps these as audio
/// sessions on the default playback device.
/// </summary>
public static class AppVolume
{
    /// <summary>
    /// Sets an application's volume. <paramref name="delta"/> moves it by
    /// that many points, <paramref name="level"/> puts it at one.
    /// Returns the level it ended on, 0 to 100.
    /// </summary>
    public static int Apply(string app, int? level, int delta)
    {
        AudioSessionControl[] sessions = Sessions(app);
        if (sessions.Length == 0)
        {
            throw new InvalidOperationException(
                $"Nothing called '{app}' is playing audio right now.");
        }
        float target = level is int wanted
            ? Math.Clamp(wanted, 0, 100) / 100f
            : Math.Clamp(
                sessions[0].SimpleAudioVolume.Volume + (delta / 100f),
                0f,
                1f);
        foreach (AudioSessionControl session in sessions)
        {
            session.SimpleAudioVolume.Volume = target;
            session.SimpleAudioVolume.Mute = false;
        }
        return (int)Math.Round(target * 100);
    }

    /// <summary>
    /// An application's current volume, 0 to 100, or -1 when it is not
    /// making any sound. Unlike <see cref="Apply"/> this answers rather
    /// than throws, because a key that shows a level is read on a timer
    /// and an app being quiet is not an error.
    /// </summary>
    public static int Level(string app)
    {
        AudioSessionControl[] sessions = Sessions(app);
        return sessions.Length == 0
            ? -1
            : (int)Math.Round(Math.Clamp(sessions[0].SimpleAudioVolume.Volume, 0f, 1f) * 100);
    }

    /// <summary>
    /// Sets the whole machine's volume, the default playback device's own
    /// level, and unmutes it the way turning a knob up would. Returns the
    /// level, 0 to 100.
    /// </summary>
    public static int SetSystem(int level)
    {
        int wanted = Math.Clamp(level, 0, 100);
        using var enumerator = new MMDeviceEnumerator();
        using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = wanted / 100f;
        device.AudioEndpointVolume.Mute = false;
        return wanted;
    }

    /// <summary>Mutes or unmutes an application. Returns the new state.</summary>
    public static bool Mute(string app, bool? mute)
    {
        AudioSessionControl[] sessions = Sessions(app);
        if (sessions.Length == 0)
        {
            throw new InvalidOperationException(
                $"Nothing called '{app}' is playing audio right now.");
        }
        bool state = mute ?? !sessions[0].SimpleAudioVolume.Mute;
        foreach (AudioSessionControl session in sessions)
        {
            session.SimpleAudioVolume.Mute = state;
        }
        return state;
    }

    /// <summary>Every application currently making sound, for the editor.</summary>
    public static IReadOnlyList<string> Playing()
    {
        var names = new List<string>();
        foreach (AudioSessionControl session in All())
        {
            string name = Name(session);
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }
        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names;
    }

    private static AudioSessionControl[] Sessions(string app)
    {
        string wanted = app.Trim();
        if (wanted.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            wanted = wanted[..^4];
        }
        return All()
            .Where(session => Name(session).Contains(
                wanted,
                StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
    }

    private static IEnumerable<AudioSessionControl> All()
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice device;
        try
        {
            device = enumerator.GetDefaultAudioEndpoint(
                DataFlow.Render,
                Role.Multimedia);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException)
        {
            yield break;
        }
        using (device)
        {
            SessionCollection sessions = device.AudioSessionManager.Sessions;
            for (int index = 0; index < sessions.Count; index++)
            {
                yield return sessions[index];
            }
        }
    }

    /// <summary>
    /// What to call a session. The display name is usually empty, so this
    /// falls back to the process behind it, which is what someone types.
    /// System Sounds names itself with a resource reference
    /// ("@%SystemRoot%\System32\AudioSrv.Dll,-202"), read here as the name
    /// Windows shows for it.
    /// </summary>
    private static string Name(AudioSessionControl session)
    {
        try
        {
            string display = session.DisplayName ?? string.Empty;
            if (display.StartsWith('@'))
            {
                var resolved = new StringBuilder(260);
                display = SHLoadIndirectString(Environment.ExpandEnvironmentVariables(display),
                    resolved, resolved.Capacity, 0) == 0 ? resolved.ToString() : string.Empty;
            }
            if (!string.IsNullOrWhiteSpace(display))
            {
                return display;
            }
            uint id = session.GetProcessID;
            if (id == 0)
            {
                return string.Empty;
            }
            using Process process = Process.GetProcessById((int)id);
            return process.ProcessName;
        }
        catch (Exception error) when (
            error is ArgumentException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception
                or System.Runtime.InteropServices.COMException)
        {
            return string.Empty;
        }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int capacity, nint reserved);
}
