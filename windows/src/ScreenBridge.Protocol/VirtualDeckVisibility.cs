namespace ScreenBridge.Protocol;

public static class VirtualDeckVisibility
{
    public static IReadOnlyList<VirtualDeckButton> Buttons(VirtualDeckProfile profile, VirtualDeckPage page)
    {
        var keys = new List<VirtualDeckButton>(page.Buttons);
        foreach (var key in profile.Pages.Where(candidate => !ReferenceEquals(candidate, page))
            .SelectMany(candidate => candidate.Buttons).Where(candidate => candidate.Pinned))
            if (!keys.Any(existing => key.Column < existing.Column + existing.ColumnSpan
                && existing.Column < key.Column + key.ColumnSpan
                && key.Row < existing.Row + existing.RowSpan && existing.Row < key.Row + key.RowSpan)) keys.Add(key);
        return keys;
    }
}
