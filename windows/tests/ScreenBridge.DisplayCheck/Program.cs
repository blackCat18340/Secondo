using System.Runtime.InteropServices;
using ScreenBridge.Windows.Display;
using static ScreenBridge.Windows.Display.DisplayConfigTopology;

int passed = 0;
void Check(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
    passed++;
}
void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
void Reject(Action action)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException("An unsafe configuration was accepted.");
}

LocallyUniqueIdentifier Adapter(uint id) => new() { LowPart = id, HighPart = 1 };
DisplayConfigVideoSignalInfo Signal(uint width, uint height, uint hz = 144) => new()
{
    PixelRate = (ulong)width * height * hz,
    HSyncFrequency = new() { Numerator = height * hz, Denominator = 1 },
    VSyncFrequency = new() { Numerator = hz, Denominator = 1 },
    ActiveWidth = width, ActiveHeight = height, TotalWidth = width, TotalHeight = height,
    ScanLineOrdering = 1,
};
DisplayConfigTargetPreferredMode Preferred(uint width = 2560, uint height = 1600) => new()
{
    Width = width, Height = height, TargetMode = Signal(width, height),
};
Configuration Fixture(params (uint Adapter, uint Source, uint Target, int X, int Y,
    uint Width, uint Height, bool Virtual)[] items)
{
    var paths = new List<DisplayConfigPathInfo>();
    var modes = new List<DisplayConfigModeInfo>();
    foreach (var item in items)
    {
        uint sourceIndex = (uint)modes.Count;
        modes.Add(new()
        {
            InfoType = 1, Id = item.Source, AdapterId = Adapter(item.Adapter),
            SourceMode = new()
            {
                Width = item.Width, Height = item.Height, PixelFormat = 4,
                PositionX = item.X, PositionY = item.Y,
            },
        });
        uint targetIndex = (uint)modes.Count;
        modes.Add(new()
        {
            InfoType = 2, Id = item.Target, AdapterId = Adapter(item.Adapter),
            TargetMode = Signal(item.Width, item.Height),
        });
        paths.Add(new()
        {
            SourceInfo = new()
            {
                AdapterId = Adapter(item.Adapter), Id = item.Source,
                ModeInfoIndex = item.Virtual ? (sourceIndex << 16) | 0xffff : sourceIndex,
            },
            TargetInfo = new()
            {
                AdapterId = Adapter(item.Adapter), Id = item.Target,
                ModeInfoIndex = item.Virtual ? (targetIndex << 16) | 0xffff : targetIndex,
                TargetAvailable = 1, Rotation = 1, Scaling = 1,
                RefreshRate = new() { Numerator = 144, Denominator = 1 },
                ScanLineOrdering = 1,
            },
            Flags = item.Virtual ? 9u : 1u,
        });
    }
    return new(paths.ToArray(), modes.ToArray());
}
DisplayConfigPathInfo Pending(uint adapter = 2, uint source = 0, uint target = 90,
    bool virtualMode = true) => new()
{
    SourceInfo = new() { AdapterId = Adapter(adapter), Id = source, ModeInfoIndex = uint.MaxValue },
    TargetInfo = new()
    {
        AdapterId = Adapter(adapter), Id = target, TargetAvailable = 1,
        ModeInfoIndex = uint.MaxValue,
    },
    Flags = virtualMode ? 8u : 0u,
};
DisplayConfigSourceMode Source(Configuration configuration, uint target, uint adapter = 1)
{
    var path = configuration.Paths.Single(path => path.TargetInfo.Id == target
        && path.TargetInfo.AdapterId.LowPart == adapter);
    uint index = (path.Flags & 8) != 0 ? path.SourceInfo.ModeInfoIndex >> 16
        : path.SourceInfo.ModeInfoIndex;
    return configuration.Modes[(int)index].SourceMode;
}
void Preserved(Configuration before, Configuration after)
{
    foreach (var original in before.Paths)
    {
        var current = after.Paths.Single(path => path.TargetInfo.Id == original.TargetInfo.Id
            && path.TargetInfo.AdapterId.Equals(original.TargetInfo.AdapterId));
        Require(current.SourceInfo.Id == original.SourceInfo.Id, "Source assignment changed.");
        Require(Source(before, original.TargetInfo.Id, original.TargetInfo.AdapterId.LowPart)
            .Equals(Source(after, original.TargetInfo.Id, original.TargetInfo.AdapterId.LowPart)),
            "Existing position or resolution changed.");
        Require(current.TargetInfo.Rotation == original.TargetInfo.Rotation, "Orientation changed.");
        Require(current.TargetInfo.RefreshRate.Equals(original.TargetInfo.RefreshRate), "Refresh changed.");
        uint index = (current.Flags & 8) != 0 ? current.TargetInfo.ModeInfoIndex >> 16
            : current.TargetInfo.ModeInfoIndex;
        uint originalIndex = (original.Flags & 8) != 0 ? original.TargetInfo.ModeInfoIndex >> 16
            : original.TargetInfo.ModeInfoIndex;
        Require(after.Modes[(int)index].TargetMode.Equals(before.Modes[(int)originalIndex].TargetMode),
            "Existing target timing changed.");
    }
}

Check("Native structure sizes", () =>
{
    Require(Marshal.SizeOf<DisplayConfigPathInfo>() == 72, "Path ABI mismatch.");
    Require(Marshal.SizeOf<DisplayConfigModeInfo>() == 64, "Mode ABI mismatch.");
    Require(Marshal.SizeOf<DisplayConfigVideoSignalInfo>() == 48, "Signal ABI mismatch.");
    Require(Marshal.SizeOf<DisplayConfigTargetPreferredMode>() == 80, "Preferred ABI mismatch.");
});
foreach (bool virtualMode in new[] { false, true })
foreach (int count in Enumerable.Range(1, 6))
{
    Check($"Extend preserves {count} {(virtualMode ? "virtual-aware" : "legacy")} displays", () =>
    {
        int originIndex = count == 1 ? 0 : 1;
        var items = Enumerable.Range(0, count).Select(index =>
            (1u, (uint)index, (uint)index + 10, (index - originIndex) * 1920,
                index == originIndex || index % 2 != 0 ? 0 : -120,
                1920u, 1080u, virtualMode)).ToArray();
        Configuration before = Fixture(items);
        var all = before.Paths.Concat([Pending(2, 0, 90, virtualMode)]).ToArray();
        Configuration after = BuildExtendedConfiguration(all, before.Modes, count, Preferred());
        Preserved(before, after);
        Require(after.Paths.Length == count + 1, "Wrong display count.");
        var newMode = Source(after, 90, 2);
        Require(newMode.PositionX == (count - originIndex) * 1920
            && newMode.PositionY == items.Last().Item5,
            "New display is not adjacent to the rightmost monitor.");
        Require(newMode.Width == 2560 && newMode.Height == 1600, "Preferred resolution lost.");
    });
}
Check("Primary at origin and portrait display above remain unchanged", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 2560, 1440, true),
        (1, 1, 11, -1080, -300, 1080, 1920, true), (3, 0, 12, 0, -2160, 3840, 2160, false));
    before.Paths[1].TargetInfo.Rotation = 2;
    var after = BuildExtendedConfiguration(before.Paths.Concat([Pending()]).ToArray(),
        before.Modes, 3, Preferred());
    Preserved(before, after);
    Require(Source(after, 10).PositionX == 0 && Source(after, 10).PositionY == 0,
        "Primary moved.");
    Require(Source(after, 90, 2).PositionY == -2160, "Wrong attachment edge.");
});
Check("Cloned displays retain their shared source", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true),
        (1, 0, 11, 0, 0, 1920, 1080, true));
    var after = BuildExtendedConfiguration(before.Paths.Concat([Pending()]).ToArray(),
        before.Modes, 2, Preferred());
    Preserved(before, after);
    Require(after.Paths[0].SourceInfo.ModeInfoIndex == after.Paths[1].SourceInfo.ModeInfoIndex,
        "Clone source modes separated.");
    Require(after.Modes.Count(mode => mode.InfoType == 1) == 2, "Duplicate source records.");
});
Check("Occupied source uses a free source on the same adapter", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var all = before.Paths.Concat([Pending(1), Pending(1, 1)]).ToArray();
    var after = BuildExtendedConfiguration(all, before.Modes, 1, Preferred());
    Preserved(before, after);
    Require(after.Paths.Last().SourceInfo.Id == 1, "Existing source stolen.");
});
Check("No free source fails without modifying inputs", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var all = before.Paths.Concat([Pending(1)]).ToArray();
    Reject(() => BuildExtendedConfiguration(all, before.Modes, 1, Preferred()));
    Require(Source(before, 10).PositionX == 0 && before.Paths[0].Flags == 9, "Input mutated.");
});
Check("Automatic Windows rearrangement restores the pre-arrival snapshot", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 2560, 1440, true),
        (1, 1, 11, -1080, 0, 1080, 1920, false));
    before.Paths[1].TargetInfo.Rotation = 2;
    var changed = Fixture((1, 0, 10, 1600, 0, 1920, 1080, true),
        (1, 1, 11, 3520, 0, 1920, 1080, false), (2, 0, 90, 0, 0, 1600, 1200, true));
    var after = BuildPreservedConfiguration(changed.Paths, changed.Modes, before);
    Preserved(before, after);
    Require(Source(after, 90, 2).PositionX == 2560, "New monitor overlaps restored primary.");
    Require(Source(changed, 10).PositionX == 1600, "Input snapshot mutated.");
    Require(!ConfigurationMatches(after, changed.Paths, changed.Modes), "Changed topology not detected.");
    Require(ConfigurationMatches(after, after.Paths, after.Modes), "Restored topology not verified.");
});
Check("Detached saved display is re-enabled without moving the others", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var current = Fixture((2, 0, 90, 0, 0, 1600, 1200, true));
    var old = before.Paths[0]; old.Flags &= ~1u;
    var after = BuildPreservedConfiguration(current.Paths.Concat([old]).ToArray(), current.Modes, before);
    Preserved(before, after);
    Require((after.Paths[0].Flags & 1) != 0, "Saved display remains detached.");
});
Check("Already active new display is not added twice", () =>
{
    var current = Fixture((1, 0, 10, 0, 0, 1920, 1080, true),
        (2, 0, 90, 1920, 0, 1600, 1200, true));
    var after = BuildExtendedConfiguration(current.Paths, current.Modes, 1, Preferred());
    Require(after.Paths.Length == 2, "Duplicate target appended.");
    Preserved(current, after);
});
Check("Empty desktop adds only the new primary at origin", () =>
{
    var after = BuildExtendedConfiguration([Pending()], [], 0, Preferred());
    Require(after.Paths.Length == 1 && Source(after, 90, 2).PositionX == 0
        && Source(after, 90, 2).PositionY == 0, "Bad headless placement.");
});
Check("Missing preferred resolution is rejected", () =>
    Reject(() => BuildExtendedConfiguration([Pending()], [], 0, Preferred(0, 0))));
Check("Unplugged target is not resurrected", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true),
        (1, 1, 11, 1920, 0, 1920, 1080, true));
    var current = before.Paths.ToArray(); current[1].TargetInfo.TargetAvailable = 0;
    var after = BuildPreservedConfiguration(current, before.Modes, before);
    Require(after.Paths.Length == 1 && after.Paths[0].TargetInfo.Id == 10,
        "Unplugged display resurrected.");
});
Check("A valid adjacent new position is retained", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var current = Fixture((1, 0, 10, 0, 0, 1920, 1080, true),
        (2, 0, 90, -1600, -40, 1600, 1200, true));
    var after = BuildPreservedConfiguration(current.Paths, current.Modes, before);
    Require(Source(after, 90, 2).PositionX == -1600 && Source(after, 90, 2).PositionY == -40,
        "Valid new location replaced.");
    Require(ConfigurationMatches(after, current.Paths, current.Modes), "No-op not detected.");
});
Check("Disconnected new geometry moves only the new monitor", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var current = Fixture((1, 0, 10, 0, 0, 1920, 1080, true),
        (2, 0, 90, 6000, -9000, 1600, 1200, true));
    var after = BuildPreservedConfiguration(current.Paths, current.Modes, before);
    Preserved(before, after);
    Require(Source(after, 90, 2).PositionX == 1920 && Source(after, 90, 2).PositionY == 0,
        "Gap not repaired.");
});
Check("Unused native mode padding is not treated as a layout change", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var changed = new Configuration(before.Paths.ToArray(), before.Modes.ToArray());
    changed.Modes[0].ModeData5 = 987654321;
    Require(ConfigurationMatches(before, changed.Paths, changed.Modes), "Source padding compared.");
});
Check("Wrong native mode type is rejected", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    before.Modes[0].InfoType = 2;
    Reject(() => BuildPreservedConfiguration(before.Paths, before.Modes, null));
});
Check("Unreferenced mode entries are excluded from the supplied configuration", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var unused = before.Modes[0]; unused.Id = 999;
    var after = BuildPreservedConfiguration(before.Paths, before.Modes.Concat([unused]).ToArray(), null);
    Require(after.Modes.Length == 2, "Unused source mode supplied.");
});
Check("New clone group is moved as one source", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var current = Fixture((1, 0, 10, 1600, 0, 1920, 1080, true),
        (2, 0, 90, 0, 0, 1600, 1200, true), (2, 0, 91, 0, 0, 1600, 1200, true));
    var after = BuildPreservedConfiguration(current.Paths, current.Modes, before);
    Preserved(before, after);
    Require(Source(after, 90, 2).PositionX == 1920
        && Source(after, 91, 2).PositionX == 1920, "New clone group separated.");
});
Check("Source assignment changes cannot steal a preserved source", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var current = Fixture((1, 1, 10, 1600, 0, 1920, 1080, true),
        (1, 0, 90, 0, 0, 1600, 1200, true));
    var old = before.Paths[0]; old.Flags &= ~1u;
    var all = current.Paths.Concat([old, Pending(1, 1)]).ToArray();
    var after = BuildPreservedConfiguration(all, current.Modes, before);
    Preserved(before, after);
    Require(after.Paths.Single(path => path.TargetInfo.Id == 90).SourceInfo.Id == 1,
        "Source assignment was not repaired.");
});
Check("Validate failure never applies or enables best-mode fallback", () =>
{
    int calls = 0;
    var configuration = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    int result = ApplyConfiguration(configuration, (desired, flags) =>
    {
        calls++;
        Require((flags & 0x40) != 0 && (flags & 0x80) == 0, "Unexpected apply after validation failure.");
        Require((flags & (0x10 | 0x400 | 0x2000)) == 0, "Unsafe topology flags used.");
        Preserved(configuration, desired);
        return 1610;
    });
    Require(calls == 1 && result == 1610, "Validation failure ignored.");
});
Check("Apply validates first and commits exact supplied modes", () =>
{
    int calls = 0;
    var configuration = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    int result = ApplyConfiguration(configuration, (desired, flags) =>
    {
        calls++;
        Require((flags & 0x20) != 0 && (flags & (0x10 | 0x400 | 0x2000)) == 0,
            "Unsafe mode selection allowed.");
        Require(calls == 1 ? (flags & 0x40) != 0 : (flags & (0x80 | 0x200)) == (0x80 | 0x200),
            "Wrong validation/apply sequence.");
        Preserved(configuration, desired);
        return 0;
    });
    Require(calls == 2 && result == 0, "Configuration was not committed once.");
});
Check("Apply failure is reported without an unrestricted retry", () =>
{
    int calls = 0;
    var configuration = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    int result = ApplyConfiguration(configuration, (_, _) => ++calls == 1 ? 0 : 87);
    Require(calls == 2 && result == 87, "Unsafe retry followed an apply failure.");
});
Check("Desktop image mode indexes are remapped with their virtual paths", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var desktop = new DisplayConfigModeInfo
    {
        InfoType = 3, Id = 10, AdapterId = Adapter(1), ModeData0 = 123,
        ModeData1 = 456, ModeData2 = 789, ModeData3 = 987, ModeData4 = 654,
    };
    before = new(before.Paths, before.Modes.Concat([desktop]).ToArray());
    before.Paths[0].TargetInfo.ModeInfoIndex = (1u << 16) | 2;
    var after = BuildExtendedConfiguration(before.Paths.Concat([Pending()]).ToArray(),
        before.Modes, 1, Preferred());
    uint index = after.Paths[0].TargetInfo.ModeInfoIndex & 0xffff;
    Require(after.Modes[(int)index].InfoType == 3
        && after.Modes[(int)index].ModeData4 == 654, "Desktop image mode lost.");
    Preserved(before, after);
});
Check("Equivalent refresh fractions do not trigger a mode reset", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var changed = new Configuration(before.Paths.ToArray(), before.Modes.ToArray());
    changed.Paths[0].TargetInfo.RefreshRate = new() { Numerator = 144000, Denominator = 1000 };
    changed.Modes[1].TargetMode.VSyncFrequency = new() { Numerator = 144000, Denominator = 1000 };
    Require(ConfigurationMatches(before, changed.Paths, changed.Modes), "Equivalent refresh was rejected.");
});
Check("Refresh boost state changes are detected", () =>
{
    var before = Fixture((1, 0, 10, 0, 0, 1920, 1080, true));
    var changed = new Configuration(before.Paths.ToArray(), before.Modes.ToArray());
    changed.Paths[0].Flags |= 0x10;
    Require(!ConfigurationMatches(before, changed.Paths, changed.Modes), "Refresh boost change ignored.");
});
Console.WriteLine($"{passed} display topology checks passed.");
if (args.Contains("--live-read"))
{
    // Read-only native API check: never calls SetDisplayConfig.
    Configuration live = CaptureActiveConfiguration();
    Require(ConfigurationMatches(live, live.Paths, live.Modes), "Live snapshot does not match itself.");
    Console.WriteLine($"Native read-only snapshot: {live.Paths.Length} targets, {live.Modes.Length} modes.");
    foreach (var path in live.Paths)
    {
        int result = GetPreferredMode(path, out var preferred);
        Require(result == 0 && preferred.Width > 0 && preferred.Height > 0,
            "Native preferred-mode query failed.");
        Console.WriteLine($"Native preferred mode: {preferred.Width}x{preferred.Height}.");
    }
}
