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
    public List<DesktopDeckGridSize> GridSizes { get; set; } = [];
}

internal sealed record DesktopDeckGridSize(string MonitorId, int Columns, int Rows, double Width, double Height)
{
    public double KeyScale { get; init; } = 1;
}

internal sealed class DesktopDeckPlacementHistory
{
    private readonly string _path;
    private readonly List<DesktopDeckSavedPlacement> _monitors;
    private readonly List<DesktopDeckGridSize> _gridSizes;

    internal DesktopDeckPlacementHistory(string? path = null)
    {
        _path = path ?? JsonStore.PathFor("desktop-deck-placement.json");
        DesktopDeckPlacementData? data = JsonStore.Read<DesktopDeckPlacementData>(_path);
        _monitors = data is { Version: 1, Monitors: not null }
            ? data.Monitors.Where(IsValid)
                .DistinctBy(item => item.MonitorId, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
        _gridSizes = data is { Version: 1, GridSizes: not null }
            ? data.GridSizes.Where(item => item != null
                && !string.IsNullOrWhiteSpace(item.MonitorId)
                && item.Columns is > 0 and <= VirtualDeckLayout.MaximumColumns
                && item.Rows is > 0 and <= VirtualDeckLayout.MaximumRows
                && double.IsFinite(item.Width) && item.Width > 0
                && double.IsFinite(item.Height) && item.Height > 0)
                .Where(item => double.IsFinite(item.KeyScale) && item.KeyScale is >= .64 and <= 1)
                .DistinctBy(item => (item.MonitorId.ToUpperInvariant(), item.Columns, item.Rows, item.KeyScale)).ToList()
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

    internal bool HasGridSize(string monitorId, int columns, int rows, double keyScale = 1) =>
        GridSize(monitorId, columns, rows, keyScale) != null;

    private DesktopDeckGridSize? GridSize(string monitorId, int columns, int rows, double keyScale) =>
        _gridSizes.FirstOrDefault(item => SameMonitor(item.MonitorId, monitorId)
            && item.Columns == columns && item.Rows == rows && item.KeyScale == keyScale);

    internal Rect RestoreBounds(
        DesktopDeckMonitor monitor,
        double scale,
        Size defaultSize,
        Size minimumSize,
        int columns = 0,
        int rows = 0,
        double keyScale = 1)
    {
        DesktopDeckSavedPlacement? saved = _monitors.FirstOrDefault(
            item => SameMonitor(item.MonitorId, monitor.Id));
        Rect work = monitor.WorkArea;
        DesktopDeckGridSize? grid = GridSize(monitor.Id, columns, rows, keyScale);
        // Older records contain one size for every grid. Keep their position
        // and monitor preference, but derive a fresh size for a new grid.
        double savedWidth = columns > 0 ? grid?.Width ?? defaultSize.Width : saved?.Width ?? defaultSize.Width;
        double savedHeight = rows > 0 ? grid?.Height ?? defaultSize.Height : saved?.Height ?? defaultSize.Height;
        // The deck used to carry an 8-DIP transparent margin on every side.
        // A size saved as that old default is today's default, not 16 DIPs
        // of empty frame.
        if (Math.Abs(savedWidth - defaultSize.Width - 16) < 1 && Math.Abs(savedHeight - defaultSize.Height - 16) < 1)
            (savedWidth, savedHeight) = (defaultSize.Width, defaultSize.Height);
        double width = Math.Min(work.Width, Math.Max(
            minimumSize.Width * scale,
            savedWidth * scale));
        double height = Math.Min(work.Height, Math.Max(
            minimumSize.Height * scale,
            savedHeight * scale));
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
        bool preferMonitor,
        int columns = 0,
        int rows = 0,
        double keyScale = 1)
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
        if (columns > 0 && rows > 0)
        {
            _gridSizes.RemoveAll(item => SameMonitor(item.MonitorId, monitor.Id)
                && item.Columns == columns && item.Rows == rows && item.KeyScale == keyScale);
            _gridSizes.Add(new DesktopDeckGridSize(monitor.Id, columns, rows, saved.Width, saved.Height)
                { KeyScale = keyScale });
        }
        try
        {
            JsonStore.Write(_path, new DesktopDeckPlacementData { Monitors = _monitors, GridSizes = _gridSizes });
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
