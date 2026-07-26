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
    private const ushort DisplayConfigPathModeIndexInvalid = 0xffff;

    private const uint SdcTopologySupplied = 0x00000010;
    private const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    private const uint SdcApply = 0x00000080;
    private const uint SdcSaveToDatabase = 0x00000200;
    private const uint SdcAllowChanges = 0x00000400;
    private const uint SdcAllowPathOrderChanges = 0x00002000;
    private const uint SdcVirtualModeAware = 0x00008000;
    private const uint SdcVirtualRefreshRateAware = 0x00020000;

    private const uint DisplayConfigDeviceInfoGetSourceName = 1;
    private const uint DisplayConfigDeviceInfoGetTargetName = 2;
    private const uint DisplayConfigModeInfoTypeSource = 1;

    internal static DisplayConfigActivationResult?
        TryActivateExtendedPath(
            string gdiDeviceName,
            string monitorDevicePath)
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
            monitorDevicePath);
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

        DisplayConfigPathInfo[] desiredPaths = BuildExtendedTopology(
            paths,
            modes,
            selectedIndex);

        // This is the same two-stage CCD strategy used by Sunshine's
        // libdisplaydevice. Prefer the topology already persisted by Windows.
        // A newly arrived monitor has no database entry yet, so fall back to
        // best-mode logic and save the resulting extended topology.
        uint databaseFlags =
            SdcTopologySupplied
            | SdcApply
            | SdcAllowPathOrderChanges
            | SdcVirtualModeAware
            | SdcVirtualRefreshRateAware;
        int databaseResult = SetDisplayConfigWithoutModes(
            checked((uint)desiredPaths.Length),
            desiredPaths,
            0,
            IntPtr.Zero,
            databaseFlags);
        if (databaseResult == ErrorSuccess
            && IsSelectedPathActive(
                gdiDeviceName,
                monitorDevicePath))
        {
            return new DisplayConfigActivationResult(
                gdiDeviceName,
                monitorDevicePath,
                "SetDisplayConfig",
                ErrorSuccess);
        }

        uint createFlags =
            SdcUseSuppliedDisplayConfig
            | SdcApply
            | SdcSaveToDatabase
            | SdcAllowChanges
            | SdcVirtualModeAware
            | SdcVirtualRefreshRateAware;
        int result = SetDisplayConfigWithoutModes(
            checked((uint)desiredPaths.Length),
            desiredPaths,
            0,
            IntPtr.Zero,
            createFlags);
        return new DisplayConfigActivationResult(
            gdiDeviceName,
            monitorDevicePath,
            $"SetDisplayConfig（CCD database {databaseResult}）",
            result);
    }

    private static bool IsSelectedPathActive(
        string gdiDeviceName,
        string monitorDevicePath)
    {
        int result = QueryAllPaths(
            out DisplayConfigPathInfo[] paths,
            out _,
            out _);
        if (result != ErrorSuccess)
        {
            return false;
        }

        int selectedIndex = FindBestPathMatch(
            paths,
            gdiDeviceName,
            monitorDevicePath);
        return selectedIndex >= 0
            && (paths[selectedIndex].Flags
                & DisplayConfigPathActive) != 0;
    }

    private static DisplayConfigPathInfo[] BuildExtendedTopology(
        IReadOnlyList<DisplayConfigPathInfo> paths,
        IReadOnlyList<DisplayConfigModeInfo> modes,
        int selectedIndex)
    {
        var desiredPaths = new List<DisplayConfigPathInfo>(paths.Count);
        var groupIds =
            new Dictionary<TopologyGroupKey, ushort>();
        ushort nextGroupId = 0;
        foreach (DisplayConfigPathInfo path in paths)
        {
            if ((path.Flags & DisplayConfigPathActive) == 0)
            {
                continue;
            }

            TopologyGroupKey key = GetTopologyGroupKey(
                path,
                modes);
            if (!groupIds.TryGetValue(key, out ushort groupId))
            {
                groupId = nextGroupId++;
                groupIds.Add(key, groupId);
            }
            desiredPaths.Add(PrepareTopologyPath(path, groupId));
        }

        desiredPaths.Add(
            PrepareTopologyPath(
                paths[selectedIndex],
                nextGroupId));
        return desiredPaths.ToArray();
    }

    private static TopologyGroupKey GetTopologyGroupKey(
        DisplayConfigPathInfo path,
        IReadOnlyList<DisplayConfigModeInfo> modes)
    {
        uint sourceIndex =
            path.SourceInfo.ModeInfoIndex >> 16;
        if (sourceIndex != DisplayConfigPathModeIndexInvalid
            && sourceIndex < modes.Count)
        {
            DisplayConfigModeInfo mode =
                modes[checked((int)sourceIndex)];
            if (mode.InfoType == DisplayConfigModeInfoTypeSource)
            {
                return new TopologyGroupKey(
                    true,
                    mode.SourceMode.PositionX,
                    mode.SourceMode.PositionY,
                    0,
                    0,
                    0);
            }
        }

        return new TopologyGroupKey(
            false,
            0,
            0,
            path.SourceInfo.AdapterId.HighPart,
            path.SourceInfo.AdapterId.LowPart,
            path.SourceInfo.Id);
    }

    private static DisplayConfigPathInfo PrepareTopologyPath(
        DisplayConfigPathInfo path,
        ushort groupId)
    {
        path.SourceInfo.ModeInfoIndex =
            ((uint)DisplayConfigPathModeIndexInvalid << 16)
            | groupId;
        path.TargetInfo.ModeInfoIndex = uint.MaxValue;
        path.Flags |= DisplayConfigPathActive;
        return path;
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
        string monitorDevicePath)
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

            int score =
                (sourceMatches ? 4 : 0)
                + (targetMatches ? 8 : 0)
                + ((path.Flags & DisplayConfigPathActive) != 0 ? 1 : 0);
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
    private struct LocallyUniqueIdentifier
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational
    {
        internal uint Numerator;
        internal uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigSourceMode
    {
        internal uint Width;
        internal uint Height;
        internal uint PixelFormat;
        internal int PositionX;
        internal int PositionY;
    }

    private readonly record struct TopologyGroupKey(
        bool HasPosition,
        int PositionX,
        int PositionY,
        int AdapterHighPart,
        uint AdapterLowPart,
        uint SourceId);

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        internal LocallyUniqueIdentifier AdapterId;
        internal uint Id;
        internal uint ModeInfoIndex;
        internal uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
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
    private struct DisplayConfigPathInfo
    {
        internal DisplayConfigPathSourceInfo SourceInfo;
        internal DisplayConfigPathTargetInfo TargetInfo;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DisplayConfigModeInfo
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
    private struct DisplayConfigDeviceInfoHeader
    {
        internal uint Type;
        internal uint Size;
        internal LocallyUniqueIdentifier AdapterId;
        internal uint Id;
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
    private static extern int SetDisplayConfigWithoutModes(
        uint numPathArrayElements,
        [In] DisplayConfigPathInfo[] pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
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
}
