namespace ScreenBridge.App;

internal sealed record DesktopDeckMonitor(
    string Id,
    Rect WorkArea,
    bool IsPrimary);

internal sealed record DesktopDeckSavedPlacement(
    string MonitorId,
    double X,
    double Y,
    double Width,
    double Height);

internal sealed class DesktopDeckPlacementData
{
    public int Version { get; set; } = 1;
    public List<DesktopDeckSavedPlacement> Monitors { get; set; } = [];
}

internal sealed class DesktopDeckPlacementHistory
{
    private readonly string _path;
    private readonly List<DesktopDeckSavedPlacement> _monitors;

    internal DesktopDeckPlacementHistory(string? path = null)
    {
        _path = path ?? JsonStore.PathFor("desktop-deck-placement.json");
        DesktopDeckPlacementData? data = JsonStore.Read<DesktopDeckPlacementData>(_path);
        _monitors = data is { Version: 1, Monitors: not null }
            ? data.Monitors.Where(IsValid)
                .DistinctBy(item => item.MonitorId, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
    }

    internal DesktopDeckMonitor? SelectMonitor(
        IReadOnlyList<DesktopDeckMonitor> connected)
    {
        foreach (DesktopDeckSavedPlacement saved in _monitors)
        {
            DesktopDeckMonitor? match = connected.FirstOrDefault(
                monitor => SameMonitor(monitor.Id, saved.MonitorId));
            if (match != null)
            {
                return match;
            }
        }
        return connected.FirstOrDefault(monitor => monitor.IsPrimary)
            ?? connected.FirstOrDefault();
    }

    internal bool HasPosition(string monitorId) => _monitors.Any(
        item => SameMonitor(item.MonitorId, monitorId));

    internal Rect RestoreBounds(
        DesktopDeckMonitor monitor,
        double scale,
        Size defaultSize,
        Size minimumSize)
    {
        DesktopDeckSavedPlacement? saved = _monitors.FirstOrDefault(
            item => SameMonitor(item.MonitorId, monitor.Id));
        Rect work = monitor.WorkArea;
        double width = Math.Min(work.Width, Math.Max(
            minimumSize.Width * scale,
            (saved?.Width ?? defaultSize.Width) * scale));
        double height = Math.Min(work.Height, Math.Max(
            minimumSize.Height * scale,
            (saved?.Height ?? defaultSize.Height) * scale));
        double x = saved == null ? (work.Width - width) / 2 : saved.X * scale;
        double y = saved == null ? (work.Height - height) / 2 : saved.Y * scale;
        return new Rect(
            Math.Round(work.Left + Math.Clamp(x, 0, work.Width - width)),
            Math.Round(work.Top + Math.Clamp(y, 0, work.Height - height)),
            Math.Round(width),
            Math.Round(height));
    }

    internal void Remember(
        DesktopDeckMonitor monitor,
        Rect bounds,
        double scale,
        bool preferMonitor)
    {
        var saved = new DesktopDeckSavedPlacement(
            monitor.Id,
            (bounds.Left - monitor.WorkArea.Left) / scale,
            (bounds.Top - monitor.WorkArea.Top) / scale,
            bounds.Width / scale,
            bounds.Height / scale);
        if (!IsValid(saved))
        {
            return;
        }
        int index = _monitors.FindIndex(item => SameMonitor(item.MonitorId, monitor.Id));
        if (index >= 0)
        {
            _monitors.RemoveAt(index);
        }
        // A missing preferred monitor stays ahead of automatic fallback monitors.
        _monitors.Insert(preferMonitor ? 0 : index >= 0 ? index : _monitors.Count, saved);
        try
        {
            JsonStore.Write(_path, new DesktopDeckPlacementData { Monitors = _monitors });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Warning("DesktopDeckPlacementSaveFailed",
                $"The desktop deck position could not be saved: {error.Message}");
        }
    }

    private static bool IsValid(DesktopDeckSavedPlacement? item) => item != null
        && !string.IsNullOrWhiteSpace(item.MonitorId)
        && double.IsFinite(item.X) && double.IsFinite(item.Y)
        && double.IsFinite(item.Width) && double.IsFinite(item.Height)
        && item.Width > 0 && item.Height > 0;

    private static bool SameMonitor(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase);
}
