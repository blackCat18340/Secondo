using System.Windows.Media.Imaging;
using System.Runtime.InteropServices.ComTypes;

namespace ScreenBridge.App;

internal static class VirtualDeckIconRenderer
{
    private const int IconPixels = 144;

    internal static VirtualDeckAsset? EnsureIcon(
        VirtualDeckLayout layout,
        VirtualDeckButton button,
        string? iconRoot = null)
    {
        string root = iconRoot ?? Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "deck-icons");
        Directory.CreateDirectory(root);

        string? referencedId = VirtualDeckAsset.ReferencedId(button.Icon);
        VirtualDeckAsset? referenced = referencedId == null
            ? null
            : layout.Assets.FirstOrDefault(asset => asset.Id.Equals(
                referencedId,
                StringComparison.OrdinalIgnoreCase));
        if (referenced != null
            && !IsGeneratedIcon(referenced.Path, root))
        {
            return null;
        }

        // Only the key's first step gives it its look: a program launched
        // by a later step must not swap the icon of a key made for something
        // else.
        VirtualDeckAction? launch = button.EffectiveActions().FirstOrDefault() is { } first
            && first.Type.Equals("launch", StringComparison.OrdinalIgnoreCase) ? first : null;
        string? target = launch == null ? null : LaunchTarget(launch.Value);
        if (target == null)
        {
            // ponytail: an icon name is drawn by the editor, the desktop deck
            // and the phone from one table, so baking a flat white bitmap here
            // only made the key disagree with the library tile and lose its
            // colour. A launch target's own icon is the one thing a name
            // cannot express, so that is all this renders.
            if (referenced != null)
            {
                button.Icon = IconForButton(button);
            }
            return null;
        }
        byte[] png = ApplicationIcon(target) ?? GlyphIcon("launch");

        string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(png))
            .ToLowerInvariant();
        VirtualDeckAsset? existing = layout.Assets.FirstOrDefault(asset =>
            asset.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)
            && File.Exists(asset.Path));
        if (existing != null)
        {
            return existing;
        }

        string destination = Path.Combine(root, hash + ".png");
        if (!File.Exists(destination))
        {
            File.WriteAllBytes(destination, png);
        }
        var result = new VirtualDeckAsset
        {
            Mime = "image/png",
            Path = destination,
            DisplayName = target == null
                ? "Generated icon"
                : Path.GetFileName(target),
            Sha256 = hash,
            Length = png.LongLength,
        };
        layout.Assets.Add(result);
        return result;
    }

    private static bool IsGeneratedIcon(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static string? LaunchTarget(string value)
    {
        string candidate = Environment.ExpandEnvironmentVariables(
            (value ?? string.Empty).Trim());
        if (candidate.Length == 0)
        {
            return null;
        }
        if (candidate[0] == '"')
        {
            int closingQuote = candidate.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                candidate = candidate[1..closingQuote];
            }
        }
        if (File.Exists(candidate))
        {
            return candidate;
        }
        int executableEnd = candidate.IndexOf(
            ".exe",
            StringComparison.OrdinalIgnoreCase);
        if (executableEnd >= 0)
        {
            candidate = candidate[..(executableEnd + 4)].Trim(' ', '"');
        }
        return File.Exists(candidate) ? candidate : null;
    }

    private static byte[]? ApplicationIcon(string path)
    {
        try
        {
            IconSource source = ResolveIconSource(path);
            byte[]? extracted = ExtractIcon(source.Path, source.Index);
            if (extracted != null)
            {
                return extracted;
            }

            using System.Drawing.Icon? icon =
                System.Drawing.Icon.ExtractAssociatedIcon(source.Path);
            if (icon == null)
            {
                return null;
            }
            return RenderIcon(icon);
        }
        catch (Exception error) when (error is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or COMException)
        {
            return null;
        }
    }

    private static IconSource ResolveIconSource(string path)
    {
        if (!Path.GetExtension(path).Equals(
                ".lnk",
                StringComparison.OrdinalIgnoreCase))
        {
            return new IconSource(path, 0);
        }

        IShellLinkW? shortcut = null;
        try
        {
            shortcut = (IShellLinkW)(object)new ShellLink();
            ((IPersistFile)shortcut).Load(path, 0);

            var iconPath = new StringBuilder(32768);
            shortcut.GetIconLocation(iconPath, iconPath.Capacity, out int index);
            string configuredIcon = NormalizeShellPath(iconPath.ToString());
            if (File.Exists(configuredIcon))
            {
                return new IconSource(configuredIcon, index);
            }

            var targetPath = new StringBuilder(32768);
            shortcut.GetPath(
                targetPath,
                targetPath.Capacity,
                IntPtr.Zero,
                ShellLinkGetPathRaw);
            string target = NormalizeShellPath(targetPath.ToString());
            return File.Exists(target)
                ? new IconSource(target, 0)
                : new IconSource(path, 0);
        }
        finally
        {
            if (shortcut != null)
            {
                Marshal.FinalReleaseComObject(shortcut);
            }
        }
    }

    private static string NormalizeShellPath(string path)
    {
        return Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
    }

    private static byte[]? ExtractIcon(string path, int index)
    {
        var handles = new IntPtr[1];
        var resourceIds = new uint[1];
        uint count = PrivateExtractIcons(
            path,
            index,
            IconPixels,
            IconPixels,
            handles,
            resourceIds,
            1,
            0);
        if (count == 0 || count == uint.MaxValue || handles[0] == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            using System.Drawing.Icon icon =
                (System.Drawing.Icon)System.Drawing.Icon.FromHandle(
                    handles[0]).Clone();
            return RenderIcon(icon);
        }
        finally
        {
            DestroyIcon(handles[0]);
        }
    }

    private static byte[] RenderIcon(System.Drawing.Icon icon)
    {
        using System.Drawing.Bitmap bitmap = icon.ToBitmap();
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        png.Position = 0;
            var decoder = new PngBitmapDecoder(
                png,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames[0];
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawImage(
                    frame,
                    new Rect(16, 16, IconPixels - 32, IconPixels - 32));
            }
            return Encode(visual);
    }

    private static byte[] GlyphIcon(string icon)
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            Geometry? shape = VirtualDeckGlyphs.Shape(icon);
            if (shape != null && !shape.IsEmpty())
            {
                // Fitted to the ink and centred: the drawings are laid out on
                // a 256 square but none of them fills it.
                Rect ink = shape.Bounds;
                double side = Math.Max(ink.Width, ink.Height);
                if (side > 0)
                {
                    // 76 was the font size this used; the ink was about two
                    // thirds of it.
                    double scale = 76 * VirtualDeckGlyphs.InkRatio / side;
                    var fitted = shape.Clone();
                    fitted.Transform = new TransformGroup
                    {
                        Children =
                        {
                            new TranslateTransform(-ink.X - ink.Width / 2, -ink.Y - ink.Height / 2),
                            new ScaleTransform(scale, scale),
                            new TranslateTransform(IconPixels / 2.0, IconPixels / 2.0),
                        },
                    };
                    context.DrawGeometry(
                        new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xF7)), null, fitted);
                }
            }
        }
        return Encode(visual);
    }

    private static byte[] Encode(DrawingVisual visual)
    {
        var bitmap = new RenderTargetBitmap(
            IconPixels,
            IconPixels,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string IconForButton(VirtualDeckButton button)
    {
        VirtualDeckAction action = button.EffectiveActions().First();
        string type = action.Type.ToLowerInvariant();
        string value = action.Value.ToLowerInvariant();
        string operation = action.GetSetting("operation", action.Value)
            .ToLowerInvariant();
        return type switch
        {
            "launch" => action.GetSetting("targetKind").Equals(
                    "folder",
                    StringComparison.OrdinalIgnoreCase)
                ? "folder"
                : "launch",
            "url" => "url",
            "http" => "cloud",
            "text" => "text",
            "media" => value switch
            {
                "previous" => "previous",
                "next" => "next",
                "stop" => "stop",
                _ => "play",
            },
            "soundboard" => operation.Equals("stop", StringComparison.Ordinal)
                ? "soundboard-stop"
                : "soundboard-play",
            "volume" => value switch
            {
                "up" or "set" => "volumeup",
                "down" => "volumedown",
                _ => "mute",
            },
            "microphone" => value switch
            {
                "mute" => "micoff",
                "unmute" => "micon",
                _ => "mic",
            },
            "spotify" => value switch
            {
                "next" => "next",
                "previous" => "previous",
                "playpause" => "play",
                "volumeup" => "volumeup",
                "volumedown" => "volumedown",
                "like" => "spotifylike",
                "shuffle" => "spotifyshuffle",
                "repeat" => "spotifyrepeat",
                "play" or "tracklist" => "spotifylist",
                "nowplaying" => "spotifynow",
                "seekforward" => "seekforward",
                "seekback" => "seekback",
                "volume" => "spotifyvolume",
                _ => "spotify",
            },
            "page" => "jump",
            "close" => "close",
            "script" => "script",
            "windowhotkey" => "windowhotkey",
            "windowmove" => "windowmove",
            "audiodevice" => "audiodevice",
            "back" => "back",
            "home" => "home",
            "system" => value switch
            {
                "taskmanager" => "tasklist",
                "lock" => "lock",
                "sleep" or "shutdown" or "restart" or "signout" or "displayoff" => value,
                "extend" or "duplicate" or "internal" => "display" + value,
                "external" => "monitor",
                _ => "desktop",
            },
            "monitor" => value.StartsWith("memory.", StringComparison.Ordinal)
                ? "memory"
                : value.StartsWith("cpu.", StringComparison.Ordinal)
                    ? "chip"
                    : "monitor",
            "delay" => "delay",
            "plugin" => "plugin",
            "obs" => operation switch
            {
                "togglestream" => "broadcast",
                "togglerecord" => "record",
                "togglerecordpause" => "pause",
                "togglereplaybuffer" => "replay",
                "savereplay" => "save",
                "scene" => "scene",
                "previewscene" => "preview",
                "scenecollection" => "layers",
                "sourcevisibility" => "visibility",
                "inputmute" => "mute",
                "media" => "play",
                "studiomode" => "studiomode",
                "transition" => "transition",
                "filter" => "filter",
                "screenshot" => "screenshot",
                "chaptermarker" => "marker",
                "virtualcamera" => "camera",
                _ => "broadcast",
            },
            _ => "hotkey",
        };
    }


    private const uint ShellLinkGetPathRaw = 0x0004;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string fileName,
        int iconIndex,
        int iconWidth,
        int iconHeight,
        [Out] IntPtr[] icons,
        [Out] uint[] resourceIds,
        uint iconCount,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    private sealed record IconSource(string Path, int Index);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLink;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,
            int pathLength,
            IntPtr findData,
            uint flags);

        void GetIDList(out IntPtr itemIdList);
        void SetIDList(IntPtr itemIdList);
        void GetDescription(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description,
            int descriptionLength);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetWorkingDirectory(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory,
            int directoryLength);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetArguments(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments,
            int argumentsLength);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath,
            int iconPathLength,
            out int iconIndex);
        void SetIconLocation(
            [MarshalAs(UnmanagedType.LPWStr)] string iconPath,
            int iconIndex);
        void SetRelativePath(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
