using System.Globalization;
using System.Runtime.InteropServices;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.Input;

/// <summary>
/// Reads the default playback device's mute flag and volume through Core
/// Audio. A deck key that toggles mute is worth nothing if it cannot show
/// whether the machine is actually muted - muting from the keyboard has to
/// move the key too.
/// </summary>
internal static class SystemAudioState
{
    internal readonly record struct Reading(bool Muted, int VolumePercent);

    /// <summary>
    /// Null when no playback device is available, which is normal on a
    /// machine with audio disabled and must not be reported as an error.
    /// </summary>
    internal static Reading? TryRead()
    {
        return OperatingSystem.IsWindows() ? ReadCore(DataFlow.Render) : null;
    }

    internal static Reading? TryReadCapture()
    {
        return OperatingSystem.IsWindows() ? ReadCore(DataFlow.Capture) : null;
    }

    /// <summary>
    /// What a volume or microphone key shows from a reading: whether the
    /// machine (or the microphone) is muted, the volume as a key's title,
    /// or where a knob or slider sits. Null for a key that is neither or a
    /// device that could not be read. The phone's session and the desktop
    /// deck both use it, so the two show the same.
    /// </summary>
    internal static VirtualDeckState? StateFor(VirtualDeckButton key, Reading? playback, Reading? capture)
    {
        VirtualDeckAction? action = key.EffectiveActions().FirstOrDefault(item =>
            item.Type.Equals("volume", StringComparison.OrdinalIgnoreCase)
            || item.Type.Equals("microphone", StringComparison.OrdinalIgnoreCase));
        if (action == null) return null;
        bool microphone = action.Type.Equals("microphone", StringComparison.OrdinalIgnoreCase);
        if ((microphone ? capture : playback) is not Reading reading) return null;
        bool mute = microphone || action.Value.Trim().Equals("mute", StringComparison.OrdinalIgnoreCase);
        // A knob or slider shows the volume as where it is set, and keeps
        // its own name; a key shows it as its title.
        bool continuous = !microphone
            && key.Control is VirtualDeckButton.FaderControl or VirtualDeckButton.DialControl;
        return new VirtualDeckState
        {
            ButtonId = key.Id,
            Active = mute && reading.Muted,
            Title = mute || continuous
                ? key.Title
                : reading.VolumePercent.ToString(CultureInfo.InvariantCulture) + "%",
            Enabled = true,
            Level = continuous ? reading.VolumePercent / 100.0 : -1,
        };
    }

    internal static bool SetDefaultCaptureMute(string mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }
        return SetMuteCore(DataFlow.Capture, mode);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Reading? ReadCore(DataFlow dataFlow)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(DeviceEnumeratorClsid);
            if (enumeratorType == null
                || Activator.CreateInstance(enumeratorType)
                    is not IMMDeviceEnumerator created)
            {
                return null;
            }
            enumerator = created;
            if (enumerator.GetDefaultAudioEndpoint(
                    dataFlow,
                    Role.Multimedia,
                    out device) != 0
                || device == null)
            {
                return null;
            }
            if (device.Activate(
                    typeof(IAudioEndpointVolume).GUID,
                    ClsCtxInprocServer,
                    IntPtr.Zero,
                    out object? activated) != 0
                || activated is not IAudioEndpointVolume endpoint)
            {
                return null;
            }
            volume = endpoint;
            if (volume.GetMute(out bool muted) != 0
                || volume.GetMasterVolumeLevelScalar(out float scalar) != 0)
            {
                return null;
            }
            return new Reading(
                muted,
                (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f));
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Release(volume);
            Release(device);
            Release(enumerator);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool SetMuteCore(DataFlow dataFlow, string mode)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(DeviceEnumeratorClsid);
            if (enumeratorType == null
                || Activator.CreateInstance(enumeratorType)
                    is not IMMDeviceEnumerator created)
            {
                throw new InvalidOperationException(
                    "The default audio device is unavailable.");
            }
            enumerator = created;
            if (enumerator.GetDefaultAudioEndpoint(
                    dataFlow,
                    Role.Multimedia,
                    out device) != 0
                || device == null
                || device.Activate(
                    typeof(IAudioEndpointVolume).GUID,
                    ClsCtxInprocServer,
                    IntPtr.Zero,
                    out object? activated) != 0
                || activated is not IAudioEndpointVolume endpoint)
            {
                throw new InvalidOperationException(
                    "The default audio device is unavailable.");
            }
            volume = endpoint;
            if (volume.GetMute(out bool current) != 0)
            {
                throw new InvalidOperationException(
                    "The audio mute state could not be read.");
            }
            bool muted = mode.Trim().ToLowerInvariant() switch
            {
                "toggle" => !current,
                "mute" => true,
                "unmute" => false,
                _ => throw new InvalidOperationException(
                    $"Unsupported microphone action '{mode}'."),
            };
            if (volume.SetMute(muted, IntPtr.Zero) != 0)
            {
                throw new InvalidOperationException(
                    "The audio mute state could not be changed.");
            }
            return muted;
        }
        finally
        {
            Release(volume);
            Release(device);
            Release(enumerator);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Release(object? instance)
    {
        if (instance != null && Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    private const uint ClsCtxInprocServer = 1;

    private enum DataFlow
    {
        Render = 0,
        Capture = 1,
    }

    private enum Role
    {
        Multimedia = 1,
    }

    private static readonly Guid DeviceEnumeratorClsid =
        new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImplementedEnumAudioEndpoints();

        [PreserveSig]
        int GetDefaultAudioEndpoint(
            DataFlow dataFlow,
            Role role,
            out IMMDevice? device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId,
            uint context,
            IntPtr activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int NotImplementedRegisterControlChangeNotify();
        int NotImplementedUnregisterControlChangeNotify();
        int NotImplementedGetChannelCount();
        int NotImplementedSetMasterVolumeLevel();
        int NotImplementedSetMasterVolumeLevelScalar();
        int NotImplementedGetMasterVolumeLevel();

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);

        int NotImplementedSetChannelVolumeLevel();
        int NotImplementedSetChannelVolumeLevelScalar();
        int NotImplementedGetChannelVolumeLevel();
        int NotImplementedGetChannelVolumeLevelScalar();
        [PreserveSig]
        int SetMute(
            [MarshalAs(UnmanagedType.Bool)] bool muted,
            IntPtr eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
