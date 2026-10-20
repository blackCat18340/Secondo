namespace ScreenBridge.App;

/// <summary>A device's full Windows name, presented without mixing the
/// endpoint label and hardware description into one long line.</summary>
internal sealed record AudioEndpointChoice(string Id, string Name)
{
    private int DescriptionStart => Name.EndsWith(')')
        ? Name.IndexOf(" (", StringComparison.Ordinal) : -1;

    public string DisplayName => DescriptionStart > 0
        ? Name[..DescriptionStart] : Name;

    public string Description => DescriptionStart > 0
        ? Name[(DescriptionStart + 2)..^1] : string.Empty;
}
