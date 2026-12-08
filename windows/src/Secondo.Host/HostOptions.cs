namespace Secondo.Host;

internal enum HostTransport
{
    Usb,
    Network,
}

internal enum HostMode
{
    Display,
    Touchpad,
    MediaPanel,
    VirtualDeck,
}

internal enum VideoCodec
{
    H264,
    Hevc,
}

internal sealed record HostOptions(
    HostMode Mode,
    int Width,
    int Height,
    int Fps,
    int BitrateMbps,
    VideoCodec Codec,
    string MonitorDevicePath,
    string CapturePath,
    string AdbPath,
    string AdbSerial,
    int AdbPort,
    HostTransport Transport,
    string NetworkAddress,
    int NetworkPort,
    bool TouchEnabled,
    string HostId,
    string PairingToken,
    string MediaLayoutPath,
    string MediaName,
    string VirtualDeckLayoutPath,
    string VirtualDeckName,
    double PointerSpeed,
    bool NaturalScrolling,
    bool TapToClick,
    bool TapDrag,
    bool ThreeFingerDrag,
    bool Haptics,
    bool MultiFingerGestures,
    bool LowLatencyMode = false)
{
    public static HostOptions Parse(string[] args)
    {
        if (args.Length == 0)
        {
            throw new ArgumentException(
                "Secondo.Host must be started by Secondo.App.");
        }

        HostMode mode = args[0].ToLowerInvariant() switch
        {
            "stream" => HostMode.Display,
            "touchpad" => HostMode.Touchpad,
            "media" => HostMode.MediaPanel,
            "deck" => HostMode.VirtualDeck,
            _ => throw new ArgumentException(
                "Secondo.Host must be started by Secondo.App."),
        };
        HostOptions options = Defaults() with
        {
            Mode = mode,
        };
        for (int index = 1; index < args.Length; index++)
        {
            string option = args[index];
            options = option switch
            {
                "--width" => options with
                {
                    Width = ReadInt(args, ref index, option),
                },
                "--height" => options with
                {
                    Height = ReadInt(args, ref index, option),
                },
                "--fps" => options with
                {
                    Fps = ReadInt(args, ref index, option),
                },
                "--bitrate" => options with
                {
                    BitrateMbps = ReadInt(args, ref index, option),
                },
                "--codec" => options with
                {
                    Codec = ReadCodec(args, ref index),
                },
                "--monitor-path" => options with
                {
                    MonitorDevicePath = Read(args, ref index),
                },
                "--capture" => options with
                {
                    CapturePath = Read(args, ref index),
                },
                "--adb" => options with
                {
                    AdbPath = Read(args, ref index),
                },
                "--adb-serial" => options with
                {
                    AdbSerial = Read(args, ref index),
                },
                "--adb-port" => options with
                {
                    AdbPort = ReadInt(args, ref index, option),
                },
                "--transport" => options with
                {
                    Transport = ReadTransport(args, ref index),
                },
                "--network-address" => options with
                {
                    NetworkAddress = Read(args, ref index),
                },
                "--network-port" => options with
                {
                    NetworkPort = ReadInt(args, ref index, option),
                },
                "--touch" => options with
                {
                    TouchEnabled = true,
                },
                "--low-latency" => options with
                {
                    LowLatencyMode = true,
                },
                "--pointer-speed" => options with
                {
                    PointerSpeed = ReadDouble(args, ref index, option),
                },
                "--natural-scroll" => options with
                {
                    NaturalScrolling = true,
                },
                "--no-natural-scroll" => options with
                {
                    NaturalScrolling = false,
                },
                "--no-tap-to-click" => options with
                {
                    TapToClick = false,
                },
                "--no-tap-drag" => options with
                {
                    TapDrag = false,
                },
                "--three-finger-drag" => options with
                {
                    ThreeFingerDrag = true,
                },
                "--no-haptics" => options with
                {
                    Haptics = false,
                },
                "--no-multifinger-gestures" => options with
                {
                    MultiFingerGestures = false,
                },
                "--host-id" => options with
                {
                    HostId = Read(args, ref index),
                },
                "--pairing-token" => options with
                {
                    PairingToken = Read(args, ref index),
                },
                "--media-layout" => options with
                {
                    MediaLayoutPath = Read(args, ref index),
                },
                "--media-name" => options with
                {
                    MediaName = Read(args, ref index),
                },
                "--deck-layout" => options with
                {
                    VirtualDeckLayoutPath = Read(args, ref index),
                },
                "--deck-name" => options with
                {
                    VirtualDeckName = Read(args, ref index),
                },
                _ => throw new ArgumentException($"Unknown option: {option}"),
            };
        }

        if (options.Mode == HostMode.Display
            && (options.Width <= 0
                || options.Height <= 0
                || options.Fps <= 0))
        {
            throw new ArgumentException("Width, height, and fps must be positive.");
        }
        if (options.Mode == HostMode.Display
            && options.BitrateMbps is < 1 or > 150)
        {
            throw new ArgumentException("--bitrate must be between 1 and 150 Mbps.");
        }
        if (options.Mode == HostMode.Display
            && string.IsNullOrWhiteSpace(options.MonitorDevicePath))
        {
            throw new ArgumentException(
                "--monitor-path must identify an active display.");
        }
        if (options.Mode == HostMode.MediaPanel
            && (string.IsNullOrWhiteSpace(options.MediaLayoutPath)
                || !File.Exists(options.MediaLayoutPath)))
        {
            throw new ArgumentException(
                "--media-layout must identify an existing layout file.");
        }
        if (options.Mode == HostMode.VirtualDeck
            && (string.IsNullOrWhiteSpace(options.VirtualDeckLayoutPath)
                || !File.Exists(options.VirtualDeckLayoutPath)))
        {
            throw new ArgumentException(
                "--deck-layout must identify an existing layout file.");
        }
        if (options.PointerSpeed is < 0.35 or > 3.0)
        {
            throw new ArgumentException(
                "--pointer-speed must be between 0.35 and 3.0.");
        }
        if (options.Transport == HostTransport.Usb
            && string.IsNullOrWhiteSpace(options.AdbSerial))
        {
            throw new ArgumentException("--adb-serial is required.");
        }
        if (options.Transport == HostTransport.Network
            && string.IsNullOrWhiteSpace(options.NetworkAddress))
        {
            throw new ArgumentException(
                "--network-address is required for network transport.");
        }
        if (options.NetworkPort is < 1 or > 65535)
        {
            throw new ArgumentException(
                "--network-port must be between 1 and 65535.");
        }
        if (string.IsNullOrWhiteSpace(options.HostId)
            || string.IsNullOrWhiteSpace(options.PairingToken))
        {
            throw new ArgumentException(
                "A Secondo pairing identity and token are required. "
                + "Start the stream from Secondo.App.");
        }
        return options;
    }

    private static HostOptions Defaults()
    {
        return new HostOptions(
            HostMode.Display,
            2560,
            1600,
            120,
            120,
            VideoCodec.H264,
            string.Empty,
            "Secondo.Capture.exe",
            "adb.exe",
            string.Empty,
            27183,
            HostTransport.Usb,
            string.Empty,
            28183,
            false,
            string.Empty,
            string.Empty,
            string.Empty,
            "Media Panel",
            string.Empty,
            "Virtual Deck",
            1.0,
            true,
            true,
            true,
            false,
            true,
            true);
    }

    private static string Read(string[] args, ref int index)
    {
        if (++index >= args.Length)
        {
            throw new ArgumentException("Missing option value.");
        }
        return args[index];
    }

    private static int ReadInt(string[] args, ref int index, string option)
    {
        string value = Read(args, ref index);
        return int.TryParse(value, out int result)
            ? result
            : throw new ArgumentException($"{option} requires an integer.");
    }

    private static double ReadDouble(
        string[] args,
        ref int index,
        string option)
    {
        string value = Read(args, ref index);
        return double.TryParse(
                value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double result)
            ? result
            : throw new ArgumentException($"{option} requires a number.");
    }

    private static HostTransport ReadTransport(
        string[] args,
        ref int index)
    {
        string value = Read(args, ref index);
        return value.ToLowerInvariant() switch
        {
            "usb" => HostTransport.Usb,
            "network" => HostTransport.Network,
            _ => throw new ArgumentException(
                "--transport must be usb or network."),
        };
    }

    private static VideoCodec ReadCodec(
        string[] args,
        ref int index)
    {
        string value = Read(args, ref index);
        return value.ToLowerInvariant() switch
        {
            "h264" => VideoCodec.H264,
            "hevc" => VideoCodec.Hevc,
            _ => throw new ArgumentException(
                "--codec must be h264 or hevc."),
        };
    }
}
