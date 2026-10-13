using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace ScreenBridge.Audio;

/// <summary>
/// Switching the default playback or recording device. Windows exposes no
/// public API for it — the shell uses this undocumented interface — so the
/// placeholder members exist only to put SetDefaultEndpoint in the right
/// vtable slot.
/// </summary>
[ComImport]
[Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat(nint a, nint b);

    [PreserveSig] int GetDeviceFormat(nint a, int b, nint c);

    [PreserveSig] int ResetDeviceFormat(nint a);

    [PreserveSig] int SetDeviceFormat(nint a, nint b, nint c);

    [PreserveSig] int GetProcessingPeriod(nint a, int b, nint c, nint d);

    [PreserveSig] int SetProcessingPeriod(nint a, nint b);

    [PreserveSig] int GetShareMode(nint a, nint b);

    [PreserveSig] int SetShareMode(nint a, nint b);

    [PreserveSig] int GetPropertyValue(nint a, int b, nint c, nint d);

    [PreserveSig] int SetPropertyValue(nint a, int b, nint c, nint d);

    [PreserveSig] int SetDefaultEndpoint(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
        int role);

    [PreserveSig] int SetEndpointVisibility(nint a, int b);
}

public static class DefaultAudioDevice
{
    private static readonly Guid PolicyConfigClient =
        new("870af99c-171d-4f9e-af0d-e63df40c2bc9");

    /// <summary>
    /// Alternates between two devices, so one key is the whole switch rather
    /// than one key per device. With no alternate it simply selects the
    /// first, which is still useful as a "go back to the speakers" key.
    /// </summary>
    public static string Toggle(string first, string alternate, bool recording)
    {
        if (string.IsNullOrWhiteSpace(alternate))
        {
            return Use(first, recording);
        }
        using var enumerator = new MMDeviceEnumerator();
        string current;
        try
        {
            using MMDevice active = enumerator.GetDefaultAudioEndpoint(
                recording ? DataFlow.Capture : DataFlow.Render,
                Role.Multimedia);
            current = active.FriendlyName;
        }
        catch (COMException)
        {
            current = string.Empty;
        }
        // Already on the first one, so this press means "the other one".
        bool onFirst = current.Contains(
            first.Trim(),
            StringComparison.OrdinalIgnoreCase);
        return Use(onFirst ? alternate : first, recording);
    }

    /// <summary>
    /// Makes the endpoint whose name contains <paramref name="match"/> the
    /// default, and returns its name. Matching on the name rather than the id
    /// keeps a deck layout working on another machine, where the ids differ.
    /// </summary>
    public static string Use(string match, bool recording)
    {
        if (string.IsNullOrWhiteSpace(match))
        {
            throw new InvalidOperationException(
                "Name the audio device this key should switch to.");
        }
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? chosen = null;
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(
            recording ? DataFlow.Capture : DataFlow.Render,
            DeviceState.Active))
        {
            if (chosen == null
                && device.FriendlyName.Contains(
                    match.Trim(),
                    StringComparison.OrdinalIgnoreCase))
            {
                chosen = device;
            }
            else
            {
                device.Dispose();
            }
        }
        if (chosen == null)
        {
            throw new InvalidOperationException(
                $"No audio device matches '{match}'.");
        }
        using (chosen)
        {
            Type? type = Type.GetTypeFromCLSID(PolicyConfigClient);
            if (type == null
                || Activator.CreateInstance(type) is not IPolicyConfig config)
            {
                throw new InvalidOperationException(
                    "Windows would not allow the default device to change.");
            }
            try
            {
                // eConsole, eMultimedia and eCommunications: leaving one
                // behind is how a machine ends up playing to two devices.
                foreach (int role in new[] { 0, 1, 2 })
                {
                    int hr = config.SetDefaultEndpoint(chosen.ID, role);
                    if (hr != 0)
                    {
                        Marshal.ThrowExceptionForHR(hr);
                    }
                }
            }
            finally
            {
                _ = Marshal.ReleaseComObject(config);
            }
            return chosen.FriendlyName;
        }
    }
}
