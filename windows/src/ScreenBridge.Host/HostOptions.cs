namespace ScreenBridge.Host;

internal enum HostTransport
{
    Usb,
    Network,
}

internal enum VideoCodec
{
    H264,
    Hevc,
}

internal sealed record HostOptions(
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
    string PairingToken)
{
    public static HostOptions Parse(string[] args)
    {
        if (args.Length == 0
            || !args[0].Equals(
                "stream",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "ScreenBridge.Host must be started by ScreenBridge.App.");
        }

        HostOptions options = Defaults();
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
                "--host-id" => options with
                {
                    HostId = Read(args, ref index),
                },
                "--pairing-token" => options with
                {
                    PairingToken = Read(args, ref index),
                },
                _ => throw new ArgumentException($"Unknown option: {option}"),
            };
        }

        if (options.Width <= 0 || options.Height <= 0 || options.Fps <= 0)
        {
            throw new ArgumentException("Width, height, and fps must be positive.");
        }
        if (options.BitrateMbps is < 1 or > 150)
        {
            throw new ArgumentException("--bitrate must be between 1 and 150 Mbps.");
        }
        if (string.IsNullOrWhiteSpace(options.MonitorDevicePath))
        {
            throw new ArgumentException(
                "--monitor-path must identify an active display.");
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
                "A ScreenBridge pairing identity and token are required. "
                + "Start the stream from ScreenBridge.App.");
        }
        return options;
    }

    private static HostOptions Defaults()
    {
        return new HostOptions(
            2560,
            1600,
            120,
            120,
            VideoCodec.H264,
            string.Empty,
            "ScreenBridge.Capture.exe",
            "adb.exe",
            string.Empty,
            27183,
            HostTransport.Usb,
            string.Empty,
            28183,
            false,
            string.Empty,
            string.Empty);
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
