using System.Runtime.InteropServices;

namespace ScreenBridge.Windows.Display;

internal readonly record struct DisplayConfigActivationResult(
    string DeviceName,
    string MonitorDevicePath,
    string Operation,
    int ErrorCode);

internal static class DisplayConfigTopology
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;

    private const uint QdcAllPaths = 0x00000001;
    private const uint QdcVirtualModeAware = 0x00000010;
    private const uint QdcVirtualRefreshRateAware = 0x00000040;

    private const uint DisplayConfigPathActive = 0x00000001;
    private const uint DisplayConfigPathSupportVirtualMode = 0x00000008;
    private const uint DisplayConfigPathBoostRefreshRate = 0x00000010;
    private const ushort DisplayConfigPathModeIndexInvalid = 0xffff;

    private const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    private const uint SdcValidate = 0x00000040;
    private const uint SdcApply = 0x00000080;
    private const uint SdcSaveToDatabase = 0x00000200;
    private const uint SdcVirtualModeAware = 0x00008000;
    private const uint SdcVirtualRefreshRateAware = 0x00020000;

    private const uint DisplayConfigDeviceInfoGetSourceName = 1;
    private const uint DisplayConfigDeviceInfoGetTargetName = 2;
    private const uint DisplayConfigDeviceInfoGetTargetPreferredMode = 3;
    private const uint DisplayConfigModeInfoTypeSource = 1;
    private const uint DisplayConfigModeInfoTypeTarget = 2;
    private const uint DisplayConfigModeInfoTypeDesktopImage = 3;

    internal sealed record Configuration(
        DisplayConfigPathInfo[] Paths,
        DisplayConfigModeInfo[] Modes);

    internal static Configuration CaptureActiveConfiguration()
    {
        int result = QueryAllPaths(out var paths, out var modes, out string operation);
        if (result != ErrorSuccess)
        {
            throw new System.ComponentModel.Win32Exception(result, operation);
        }
        return BuildPreservedConfiguration(paths, modes, null);
    }

    internal static void RestoreExistingConfiguration(Configuration preserved)
    {
        int result = QueryAllPaths(out var paths, out var modes, out string operation);
        if (result != ErrorSuccess)
        {
            throw new System.ComponentModel.Win32Exception(result, operation);
        }
        Configuration desired = BuildPreservedConfiguration(paths, modes, preserved);
        if (ConfigurationMatches(desired, paths, modes))
        {
            return;
        }
        result = ApplyConfiguration(desired);
        if (result != ErrorSuccess)
        {
            throw new System.ComponentModel.Win32Exception(
                result, "Windows could not preserve the existing display configuration.");
        }
        result = QueryAllPaths(out paths, out modes, out operation);
        if (result != ErrorSuccess || !ConfigurationMatches(desired, paths, modes))
        {
            throw new InvalidOperationException(
                "Windows did not retain the requested display positions and modes.");
        }
    }

    internal static DisplayConfigActivationResult?
        TryActivateExtendedPath(
            string gdiDeviceName,
            string monitorDevicePath,
            Configuration? preserved = null)
    {
        int queryResult = QueryAllPaths(
            out DisplayConfigPathInfo[] paths,
            out DisplayConfigModeInfo[] modes,
            out string queryOperation);
        if (queryResult != ErrorSuccess)
        {
            return new DisplayConfigActivationResult(
                gdiDeviceName,
                monitorDevicePath,
                queryOperation,
                queryResult);
        }

        int selectedIndex = FindBestPathMatch(
            paths,
            gdiDeviceName,
            monitorDevicePath,
            preserved);
        if (selectedIndex < 0)
        {
            // IddCx monitor arrival and CCD path enumeration do not become
            // visible atomically. The caller retries while Windows finishes
            // publishing the connected path.
            return new DisplayConfigActivationResult(
                gdiDeviceName,
                monitorDevicePath,
                "QueryDisplayConfig",
                ErrorSuccess);
        }

        if ((paths[selectedIndex].Flags & DisplayConfigPathActive) != 0)
        {
            return new DisplayConfigActivationResult(
                gdiDeviceName,
                monitorDevicePath,
                "SetDisplayConfig",
                ErrorSuccess);
        }

        DisplayConfigPathInfo selected = paths[selectedIndex];
        int preferredResult = GetPreferredMode(selected, out var preferred);
        if (preferredResult != ErrorSuccess)
        {
            return new DisplayConfigActivationResult(
                gdiDeviceName,
                monitorDevicePath,
                "DisplayConfigGetDeviceInfo (preferred mode)",
                preferredResult);
        }
        Configuration desired = BuildExtendedConfiguration(
            paths, modes, selectedIndex, preferred, preserved);
        int result = ApplyConfiguration(desired);
        return new DisplayConfigActivationResult(
            gdiDeviceName,
            monitorDevicePath,
            "SetDisplayConfig (preserving existing modes)",
            result);
    }

    internal delegate int ConfigurationSetter(Configuration configuration, uint flags);

    internal static int ApplyConfiguration(
        Configuration configuration,
        ConfigurationSetter? setConfiguration = null)
    {
        setConfiguration ??= static (configuration, flags) => SetDisplayConfig(
            checked((uint)configuration.Paths.Length), configuration.Paths,
            checked((uint)configuration.Modes.Length), configuration.Modes, flags);
        const uint flags = SdcUseSuppliedDisplayConfig
            | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
        // Supply every existing mode explicitly. Never ask Windows to choose
        // a historical topology or relax the modes of unrelated monitors.
        int result = setConfiguration(configuration, flags | SdcValidate);
        if (result != ErrorSuccess)
        {
            return result;
        }
        return setConfiguration(configuration, flags | SdcApply | SdcSaveToDatabase);
    }

    internal static Configuration BuildExtendedConfiguration(
        IReadOnlyList<DisplayConfigPathInfo> paths,
        IReadOnlyList<DisplayConfigModeInfo> modes,
        int selectedIndex,
        DisplayConfigTargetPreferredMode preferred,
        Configuration? preserved = null)
    {
        Configuration existing = BuildPreservedConfiguration(paths, modes, preserved);
        var builder = new ConfigurationBuilder();
        foreach (DisplayConfigPathInfo path in existing.Paths)
        {
            builder.Add(path, existing.Modes);
        }
        DisplayConfigPathInfo selected = paths[selectedIndex];
        if (builder.Paths.Any(path => SameTarget(path, selected)))
        {
            return builder.Build();
        }
        if (preferred.Width == 0 || preferred.Height == 0)
        {
            throw new InvalidOperationException("The new display has no preferred mode.");
        }
        selected = SelectUnusedSource(selected, paths, builder.Paths);
        selected.Flags = (selected.Flags | DisplayConfigPathActive) & ~DisplayConfigPathBoostRefreshRate;
        selected.TargetInfo.Rotation = 1; // identity; saved orientation is applied later
        selected.TargetInfo.Scaling = 1;
        selected.TargetInfo.RefreshRate = preferred.TargetMode.VSyncFrequency;
        selected.TargetInfo.ScanLineOrdering = preferred.TargetMode.ScanLineOrdering;
        var source = new DisplayConfigModeInfo
        {
            InfoType = DisplayConfigModeInfoTypeSource,
            AdapterId = selected.SourceInfo.AdapterId,
            Id = selected.SourceInfo.Id,
            SourceMode = new DisplayConfigSourceMode
            {
                Width = preferred.Width, Height = preferred.Height, PixelFormat = 4,
            },
        };
        PlaceToRight(ref source.SourceMode, builder.SourceModes);
        var target = new DisplayConfigModeInfo
        {
            InfoType = DisplayConfigModeInfoTypeTarget,
            AdapterId = selected.TargetInfo.AdapterId,
            Id = selected.TargetInfo.Id,
            TargetMode = preferred.TargetMode,
        };
        SetModeIndexes(ref selected, 0, 1, uint.MaxValue);
        builder.Add(selected, [source, target]);
        return builder.Build();
    }

    internal static Configuration BuildPreservedConfiguration(
        IReadOnlyList<DisplayConfigPathInfo> paths,
        IReadOnlyList<DisplayConfigModeInfo> modes,
        Configuration? preserved)
    {
        var builder = new ConfigurationBuilder();
        if (preserved != null)
        {
            foreach (DisplayConfigPathInfo path in preserved.Paths)
            {
                // A monitor unplugged during creation must not be resurrected.
                if (!paths.Any(current => SameTarget(current, path)
                    && current.TargetInfo.TargetAvailable != 0))
                {
                    continue;
                }
                if (!paths.Any(current => SameTarget(current, path)
                    && SameSource(current, path)))
                {
                    throw new InvalidOperationException(
                        "An existing display path is no longer available.");
                }
                builder.Add(path, preserved.Modes);
            }
        }
        var remappedSources = new Dictionary<(LocallyUniqueIdentifier, uint),
            DisplayConfigPathSourceInfo>();
        foreach (DisplayConfigPathInfo current in paths)
        {
            if ((current.Flags & DisplayConfigPathActive) == 0
                || current.TargetInfo.TargetAvailable == 0
                || builder.Paths.Any(path => SameTarget(path, current)))
            {
                continue;
            }
            var key = (current.SourceInfo.AdapterId, current.SourceInfo.Id);
            DisplayConfigPathInfo path = current;
            if (remappedSources.TryGetValue(key, out var remapped))
            {
                path.SourceInfo = remapped;
            }
            else if (preserved != null)
            {
                path = SelectUnusedSource(path, paths, builder.Paths);
                remappedSources.Add(key, path.SourceInfo);
            }
            builder.Add(path, modes, current, placeIfNeeded: preserved != null);
        }
        return builder.Build();
    }

    private static DisplayConfigPathInfo SelectUnusedSource(
        DisplayConfigPathInfo path,
        IReadOnlyList<DisplayConfigPathInfo> available,
        IReadOnlyList<DisplayConfigPathInfo> desired)
    {
        if (!desired.Any(existing => SameSource(existing, path)))
        {
            return path;
        }
        foreach (DisplayConfigPathInfo candidate in available)
        {
            if (candidate.TargetInfo.TargetAvailable != 0
                && SameTarget(candidate, path)
                && !desired.Any(existing => SameSource(existing, candidate)))
            {
                path.SourceInfo.AdapterId = candidate.SourceInfo.AdapterId;
                path.SourceInfo.Id = candidate.SourceInfo.Id;
                return path;
            }
        }
        throw new InvalidOperationException(
            "No independent display source is available for the new monitor.");
    }

    internal static bool ConfigurationMatches(
        Configuration desired,
        IReadOnlyList<DisplayConfigPathInfo> paths,
        IReadOnlyList<DisplayConfigModeInfo> modes)
    {
        DisplayConfigPathInfo[] active = paths.Where(path =>
            (path.Flags & DisplayConfigPathActive) != 0).ToArray();
        if (active.Length != desired.Paths.Length)
        {
            return false;
        }
        foreach (DisplayConfigPathInfo expected in desired.Paths)
        {
            int index = Array.FindIndex(active, path => SameTarget(path, expected));
            if (index < 0)
            {
                return false;
            }
            DisplayConfigPathInfo actual = active[index];
            DisplayConfigModeInfo? desktop = ReadMode(
                expected, desired.Modes, DisplayConfigModeInfoTypeDesktopImage);
            if (!SameSource(expected, actual)
                || expected.TargetInfo.Rotation != actual.TargetInfo.Rotation
                || expected.TargetInfo.Scaling != actual.TargetInfo.Scaling
                || (expected.Flags & DisplayConfigPathBoostRefreshRate)
                    != (actual.Flags & DisplayConfigPathBoostRefreshRate)
                || !RationalEquals(expected.TargetInfo.RefreshRate, actual.TargetInfo.RefreshRate)
                || !ModesEquivalent(
                    ReadMode(expected, desired.Modes, DisplayConfigModeInfoTypeSource),
                    ReadMode(actual, modes, DisplayConfigModeInfoTypeSource))
                || !ModesEquivalent(
                    ReadMode(expected, desired.Modes, DisplayConfigModeInfoTypeTarget),
                    ReadMode(actual, modes, DisplayConfigModeInfoTypeTarget))
                || desktop.HasValue && !ModesEquivalent(
                    desktop, ReadMode(actual, modes, DisplayConfigModeInfoTypeDesktopImage)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ModesEquivalent(DisplayConfigModeInfo? a, DisplayConfigModeInfo? b)
    {
        if (!a.HasValue || !b.HasValue)
        {
            return a.HasValue == b.HasValue;
        }
        DisplayConfigModeInfo left = a.Value, right = b.Value;
        if (left.InfoType != right.InfoType || left.Id != right.Id
            || !left.AdapterId.Equals(right.AdapterId))
        {
            return false;
        }
        return left.InfoType switch
        {
            DisplayConfigModeInfoTypeSource => left.SourceMode.Equals(right.SourceMode),
            DisplayConfigModeInfoTypeTarget => SignalsEquivalent(left.TargetMode, right.TargetMode),
            _ => left.ModeData0 == right.ModeData0 && left.ModeData1 == right.ModeData1
                && left.ModeData2 == right.ModeData2 && left.ModeData3 == right.ModeData3
                && left.ModeData4 == right.ModeData4,
        };
    }

    private static bool RationalEquals(DisplayConfigRational a, DisplayConfigRational b) =>
        a.Denominator == 0 || b.Denominator == 0 ? a.Equals(b)
            : (ulong)a.Numerator * b.Denominator == (ulong)b.Numerator * a.Denominator;

    private static bool SignalsEquivalent(DisplayConfigVideoSignalInfo a, DisplayConfigVideoSignalInfo b) =>
        a.PixelRate == b.PixelRate && a.ActiveWidth == b.ActiveWidth && a.ActiveHeight == b.ActiveHeight
        && a.TotalWidth == b.TotalWidth && a.TotalHeight == b.TotalHeight
        && a.VideoStandard == b.VideoStandard && a.ScanLineOrdering == b.ScanLineOrdering
        && RationalEquals(a.HSyncFrequency, b.HSyncFrequency)
        && RationalEquals(a.VSyncFrequency, b.VSyncFrequency);

    private static bool SameSource(DisplayConfigPathInfo a, DisplayConfigPathInfo b) =>
        a.SourceInfo.AdapterId.Equals(b.SourceInfo.AdapterId)
        && a.SourceInfo.Id == b.SourceInfo.Id;

    private static bool SameTarget(DisplayConfigPathInfo a, DisplayConfigPathInfo b) =>
        a.TargetInfo.AdapterId.Equals(b.TargetInfo.AdapterId)
        && a.TargetInfo.Id == b.TargetInfo.Id;

    private static uint ModeIndex(DisplayConfigPathInfo path, uint type)
    {
        bool virtualMode = (path.Flags & DisplayConfigPathSupportVirtualMode) != 0;
        if (type == DisplayConfigModeInfoTypeSource)
        {
            return virtualMode ? path.SourceInfo.ModeInfoIndex >> 16
                : path.SourceInfo.ModeInfoIndex;
        }
        if (type == DisplayConfigModeInfoTypeDesktopImage)
        {
            return virtualMode ? path.TargetInfo.ModeInfoIndex & 0xffff : uint.MaxValue;
        }
        return virtualMode ? path.TargetInfo.ModeInfoIndex >> 16
            : path.TargetInfo.ModeInfoIndex;
    }

    private static DisplayConfigModeInfo? ReadMode(
        DisplayConfigPathInfo path,
        IReadOnlyList<DisplayConfigModeInfo> modes,
        uint type)
    {
        uint index = ModeIndex(path, type);
        uint invalid = (path.Flags & DisplayConfigPathSupportVirtualMode) != 0
            ? DisplayConfigPathModeIndexInvalid : uint.MaxValue;
        if (index == invalid || index >= modes.Count)
        {
            return null;
        }
        DisplayConfigModeInfo mode = modes[checked((int)index)];
        if (mode.InfoType != type)
        {
            throw new InvalidOperationException("The display mode index has an invalid type.");
        }
        return mode;
    }

    private static void SetModeIndexes(
        ref DisplayConfigPathInfo path, uint source, uint target, uint desktop)
    {
        if ((path.Flags & DisplayConfigPathSupportVirtualMode) != 0)
        {
            if (source >= DisplayConfigPathModeIndexInvalid
                || target >= DisplayConfigPathModeIndexInvalid && target != uint.MaxValue
                || desktop >= DisplayConfigPathModeIndexInvalid && desktop != uint.MaxValue)
            {
                throw new InvalidOperationException("Too many display modes.");
            }
            path.SourceInfo.ModeInfoIndex = (source << 16) | 0xffff;
            path.TargetInfo.ModeInfoIndex = ((target & 0xffff) << 16) | (desktop & 0xffff);
        }
        else
        {
            path.SourceInfo.ModeInfoIndex = source;
            path.TargetInfo.ModeInfoIndex = target;
        }
    }

    private static void PlaceToRight(
        ref DisplayConfigSourceMode source,
        IEnumerable<DisplayConfigSourceMode> existing)
    {
        DisplayConfigSourceMode[] rectangles = existing.ToArray();
        if (rectangles.Length == 0)
        {
            source.PositionX = source.PositionY = 0;
            return;
        }
        DisplayConfigSourceMode anchor = rectangles
            .OrderByDescending(mode => (long)mode.PositionX + mode.Width)
            .ThenBy(mode => mode.PositionY).First();
        source.PositionX = checked((int)((long)anchor.PositionX + anchor.Width));
        source.PositionY = anchor.PositionY;
    }

    private static bool Overlaps(DisplayConfigSourceMode a, DisplayConfigSourceMode b) =>
        a.PositionX < (long)b.PositionX + b.Width
        && (long)a.PositionX + a.Width > b.PositionX
        && a.PositionY < (long)b.PositionY + b.Height
        && (long)a.PositionY + a.Height > b.PositionY;

    private static bool Touches(DisplayConfigSourceMode a, DisplayConfigSourceMode b) =>
        ((long)a.PositionX + a.Width == b.PositionX
            || (long)b.PositionX + b.Width == a.PositionX)
            && a.PositionY < (long)b.PositionY + b.Height
            && (long)a.PositionY + a.Height > b.PositionY
        || ((long)a.PositionY + a.Height == b.PositionY
            || (long)b.PositionY + b.Height == a.PositionY)
            && a.PositionX < (long)b.PositionX + b.Width
            && (long)a.PositionX + a.Width > b.PositionX;

    private sealed class ConfigurationBuilder
    {
        internal List<DisplayConfigPathInfo> Paths { get; } = [];
        private List<DisplayConfigModeInfo> Modes { get; } = [];
        private Dictionary<(uint, LocallyUniqueIdentifier, uint), uint> Indexes { get; } = [];
        internal IEnumerable<DisplayConfigSourceMode> SourceModes => Modes
            .Where(mode => mode.InfoType == DisplayConfigModeInfoTypeSource)
            .Select(mode => mode.SourceMode);

        internal void Add(
            DisplayConfigPathInfo path,
            IReadOnlyList<DisplayConfigModeInfo> modes,
            DisplayConfigPathInfo? original = null,
            bool placeIfNeeded = false)
        {
            DisplayConfigPathInfo input = original ?? path;
            DisplayConfigModeInfo source = ReadMode(input, modes, DisplayConfigModeInfoTypeSource)
                ?? throw new InvalidOperationException("An active display has no source mode.");
            source.Id = path.SourceInfo.Id;
            source.AdapterId = path.SourceInfo.AdapterId;
            var sourceKey = (source.InfoType, source.AdapterId, source.Id);
            if (placeIfNeeded && Indexes.TryGetValue(sourceKey, out uint sharedIndex))
            {
                DisplayConfigModeInfo shared = Modes[checked((int)sharedIndex)];
                if (shared.SourceMode.Width != source.SourceMode.Width
                    || shared.SourceMode.Height != source.SourceMode.Height
                    || shared.SourceMode.PixelFormat != source.SourceMode.PixelFormat)
                {
                    throw new InvalidOperationException("Conflicting modes in a clone group.");
                }
                // Every target in a newly relocated clone group shares its
                // chosen position; do not copy back the old overlapping one.
                source = shared;
            }
            else if (placeIfNeeded)
            {
                DisplayConfigSourceMode[] existing = SourceModes.ToArray();
                if (existing.Length > 0
                    && (existing.Any(mode => Overlaps(source.SourceMode, mode))
                        || !existing.Any(mode => Touches(source.SourceMode, mode))))
                {
                    PlaceToRight(ref source.SourceMode, existing);
                }
            }
            uint sourceIndex = AddMode(source);
            uint targetIndex = CopyMode(input, modes, DisplayConfigModeInfoTypeTarget);
            uint desktopIndex = CopyMode(input, modes, DisplayConfigModeInfoTypeDesktopImage);
            SetModeIndexes(ref path, sourceIndex, targetIndex, desktopIndex);
            path.Flags |= DisplayConfigPathActive;
            Paths.Add(path);
        }

        private uint CopyMode(
            DisplayConfigPathInfo path,
            IReadOnlyList<DisplayConfigModeInfo> modes,
            uint type) => ReadMode(path, modes, type) is DisplayConfigModeInfo mode
                ? AddMode(mode) : uint.MaxValue;

        private uint AddMode(DisplayConfigModeInfo mode)
        {
            var key = (mode.InfoType, mode.AdapterId, mode.Id);
            if (Indexes.TryGetValue(key, out uint index))
            {
                if (!ModesEquivalent(Modes[checked((int)index)], mode))
                {
                    throw new InvalidOperationException("Conflicting display modes for one source.");
                }
                return index;
            }
            index = checked((uint)Modes.Count);
            Modes.Add(mode);
            Indexes.Add(key, index);
            return index;
        }

        internal Configuration Build() => new(Paths.ToArray(), Modes.ToArray());
    }

    internal static int GetPreferredMode(
        DisplayConfigPathInfo path,
        out DisplayConfigTargetPreferredMode preferred)
    {
        preferred = new DisplayConfigTargetPreferredMode
        {
            Header = new DisplayConfigDeviceInfoHeader
            {
                Type = DisplayConfigDeviceInfoGetTargetPreferredMode,
                Size = checked((uint)Marshal.SizeOf<DisplayConfigTargetPreferredMode>()),
                AdapterId = path.TargetInfo.AdapterId,
                Id = path.TargetInfo.Id,
            },
        };
        return DisplayConfigGetPreferredDeviceInfo(ref preferred);
    }

    private static int QueryAllPaths(
        out DisplayConfigPathInfo[] paths,
        out DisplayConfigModeInfo[] modes,
        out string operation)
    {
        const uint flags =
            QdcAllPaths
            | QdcVirtualModeAware
            | QdcVirtualRefreshRateAware;

        paths = [];
        modes = [];
        operation = "GetDisplayConfigBufferSizes";
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int result = GetDisplayConfigBufferSizes(
                flags,
                out uint pathCount,
                out uint modeCount);
            if (result != ErrorSuccess)
            {
                return result;
            }

            try
            {
                paths = new DisplayConfigPathInfo[
                    checked((int)pathCount)];
                modes = new DisplayConfigModeInfo[
                    checked((int)modeCount)];
            }
            catch (OverflowException)
            {
                return 8; // ERROR_NOT_ENOUGH_MEMORY
            }

            operation = "QueryDisplayConfig";
            result = QueryDisplayConfig(
                flags,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                IntPtr.Zero);
            if (result == ErrorInsufficientBuffer)
            {
                operation = "GetDisplayConfigBufferSizes";
                continue;
            }
            if (result != ErrorSuccess)
            {
                return result;
            }

            Array.Resize(ref paths, checked((int)pathCount));
            Array.Resize(ref modes, checked((int)modeCount));
            return ErrorSuccess;
        }

        operation = "QueryDisplayConfig";
        return ErrorInsufficientBuffer;
    }

    private static int FindBestPathMatch(
        IReadOnlyList<DisplayConfigPathInfo> paths,
        string gdiDeviceName,
        string monitorDevicePath,
        Configuration? preserved = null)
    {
        int selectedIndex = -1;
        int selectedScore = 0;
        for (int index = 0; index < paths.Count; index++)
        {
            DisplayConfigPathInfo path = paths[index];
            if (path.TargetInfo.TargetAvailable == 0)
            {
                continue;
            }

            string sourceName = GetSourceName(path.SourceInfo);
            string targetPath = GetTargetDevicePath(path.TargetInfo);
            bool sourceMatches = string.Equals(
                sourceName,
                gdiDeviceName,
                StringComparison.OrdinalIgnoreCase);
            bool targetMatches =
                !string.IsNullOrWhiteSpace(monitorDevicePath)
                && string.Equals(
                    targetPath,
                    monitorDevicePath,
                    StringComparison.OrdinalIgnoreCase);
            if (!sourceMatches && !targetMatches)
            {
                continue;
            }
            // A populated target identity is authoritative. GDI source names
            // are reassigned during arrival and must never select another target.
            if (!string.IsNullOrWhiteSpace(monitorDevicePath) && !targetMatches)
            {
                continue;
            }
            bool sourceInUse = paths.Any(active =>
                (active.Flags & DisplayConfigPathActive) != 0
                && !SameTarget(active, path) && SameSource(active, path))
                || preserved?.Paths.Any(active =>
                    !SameTarget(active, path) && SameSource(active, path)) == true;

            int score =
                (sourceMatches ? 4 : 0)
                + (targetMatches ? 8 : 0)
                + ((path.Flags & DisplayConfigPathActive) != 0 ? 16 : 0)
                + (!sourceInUse ? 32 : 0);
            if (score > selectedScore)
            {
                selectedIndex = index;
                selectedScore = score;
            }
        }
        return selectedIndex;
    }

    private static string GetSourceName(
        DisplayConfigPathSourceInfo sourceInfo)
    {
        var request = new DisplayConfigSourceDeviceName
        {
            Header = new DisplayConfigDeviceInfoHeader
            {
                Type = DisplayConfigDeviceInfoGetSourceName,
                Size = checked(
                    (uint)Marshal.SizeOf<
                        DisplayConfigSourceDeviceName>()),
                AdapterId = sourceInfo.AdapterId,
                Id = sourceInfo.Id,
            },
            ViewGdiDeviceName = string.Empty,
        };
        return DisplayConfigGetSourceDeviceInfo(ref request)
            == ErrorSuccess
            ? request.ViewGdiDeviceName.TrimEnd('\0')
            : string.Empty;
    }

    private static string GetTargetDevicePath(
        DisplayConfigPathTargetInfo targetInfo)
    {
        var request = new DisplayConfigTargetDeviceName
        {
            Header = new DisplayConfigDeviceInfoHeader
            {
                Type = DisplayConfigDeviceInfoGetTargetName,
                Size = checked(
                    (uint)Marshal.SizeOf<
                        DisplayConfigTargetDeviceName>()),
                AdapterId = targetInfo.AdapterId,
                Id = targetInfo.Id,
            },
            MonitorFriendlyDeviceName = string.Empty,
            MonitorDevicePath = string.Empty,
        };
        return DisplayConfigGetTargetDeviceInfo(ref request)
            == ErrorSuccess
            ? request.MonitorDevicePath.TrimEnd('\0')
            : string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LocallyUniqueIdentifier
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigRational
    {
        internal uint Numerator;
        internal uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigSourceMode
    {
        internal uint Width;
        internal uint Height;
        internal uint PixelFormat;
        internal int PositionX;
        internal int PositionY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathSourceInfo
    {
        internal LocallyUniqueIdentifier AdapterId;
        internal uint Id;
        internal uint ModeInfoIndex;
        internal uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathTargetInfo
    {
        internal LocallyUniqueIdentifier AdapterId;
        internal uint Id;
        internal uint ModeInfoIndex;
        internal uint OutputTechnology;
        internal uint Rotation;
        internal uint Scaling;
        internal DisplayConfigRational RefreshRate;
        internal uint ScanLineOrdering;
        internal int TargetAvailable;
        internal uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigPathInfo
    {
        internal DisplayConfigPathSourceInfo SourceInfo;
        internal DisplayConfigPathTargetInfo TargetInfo;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct DisplayConfigModeInfo
    {
        [FieldOffset(0)]
        internal uint InfoType;

        [FieldOffset(4)]
        internal uint Id;

        [FieldOffset(8)]
        internal LocallyUniqueIdentifier AdapterId;

        [FieldOffset(16)]
        internal ulong ModeData0;

        [FieldOffset(16)]
        internal DisplayConfigSourceMode SourceMode;

        [FieldOffset(16)]
        internal DisplayConfigVideoSignalInfo TargetMode;

        [FieldOffset(24)]
        internal ulong ModeData1;

        [FieldOffset(32)]
        internal ulong ModeData2;

        [FieldOffset(40)]
        internal ulong ModeData3;

        [FieldOffset(48)]
        internal ulong ModeData4;

        [FieldOffset(56)]
        internal ulong ModeData5;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigDeviceInfoHeader
    {
        internal uint Type;
        internal uint Size;
        internal LocallyUniqueIdentifier AdapterId;
        internal uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigVideoSignalInfo
    {
        internal ulong PixelRate;
        internal DisplayConfigRational HSyncFrequency;
        internal DisplayConfigRational VSyncFrequency;
        internal uint ActiveWidth;
        internal uint ActiveHeight;
        internal uint TotalWidth;
        internal uint TotalHeight;
        internal uint VideoStandard;
        internal uint ScanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DisplayConfigTargetPreferredMode
    {
        internal DisplayConfigDeviceInfoHeader Header;
        internal uint Width;
        internal uint Height;
        internal DisplayConfigVideoSignalInfo TargetMode;
    }

    [StructLayout(
        LayoutKind.Sequential,
        CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        internal DisplayConfigDeviceInfoHeader Header;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string ViewGdiDeviceName;
    }

    [StructLayout(
        LayoutKind.Sequential,
        CharSet = CharSet.Unicode)]
    private struct DisplayConfigTargetDeviceName
    {
        internal DisplayConfigDeviceInfoHeader Header;
        internal uint Flags;
        internal uint OutputTechnology;
        internal ushort EdidManufactureId;
        internal ushort EdidProductCodeId;
        internal uint ConnectorInstance;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        internal string MonitorFriendlyDeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string MonitorDevicePath;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport(
        "user32.dll",
        EntryPoint = "SetDisplayConfig",
        ExactSpelling = true)]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        [In] DisplayConfigPathInfo[] pathArray,
        uint numModeInfoArrayElements,
        [In] DisplayConfigModeInfo[] modeInfoArray,
        uint flags);

    [DllImport(
        "user32.dll",
        EntryPoint = "DisplayConfigGetDeviceInfo",
        ExactSpelling = true)]
    private static extern int DisplayConfigGetSourceDeviceInfo(
        ref DisplayConfigSourceDeviceName requestPacket);

    [DllImport(
        "user32.dll",
        EntryPoint = "DisplayConfigGetDeviceInfo",
        ExactSpelling = true)]
    private static extern int DisplayConfigGetTargetDeviceInfo(
        ref DisplayConfigTargetDeviceName requestPacket);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", ExactSpelling = true)]
    private static extern int DisplayConfigGetPreferredDeviceInfo(
        ref DisplayConfigTargetPreferredMode requestPacket);
}
