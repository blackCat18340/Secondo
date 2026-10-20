namespace ScreenBridge.App;

/// <summary>A storage boundary for transfers and reusable components. Tests
/// use an explicit workspace root instead of the user's application data.</summary>
internal sealed class VirtualDeckStorage(string? root = null)
{
    internal string Root { get; } = Path.GetFullPath(root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenBridge"));
    internal string Images => Path.Combine(Root, "deck-images");
    internal string Sounds => Path.Combine(Root, "deck-sounds");
    internal string Icons => Path.Combine(Root, "deck-icons");
    internal string Components => Path.Combine(Root, "deck-components");
    internal string Plugins => Path.Combine(Root, "DeckPlugins");
}
