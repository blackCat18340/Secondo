using System.Reflection;

namespace Secondo.App;

internal static class VirtualDeckGlyphs
{
    internal const double InkRatio = 0.65;

    private static readonly Dictionary<string, string> Paths = Load();
    private static readonly Dictionary<string, Geometry> Shapes = [];

    private static Dictionary<string, string> Load()
    {
        using Stream? file = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("deck-icons.json");
        if (file == null) return [];
        using JsonDocument document = JsonDocument.Parse(file);
        var paths = new Dictionary<string, string>();
        if (document.RootElement.TryGetProperty("icons", out JsonElement icons))
        {
            foreach (JsonProperty icon in icons.EnumerateObject())
            {
                if (icon.Value.GetString() is { Length: > 0 } drawing)
                {
                    paths[icon.Name] = drawing;
                }
            }
        }
        return paths;
    }

    internal static IReadOnlyCollection<string> Names => Paths.Keys;

    internal static string For(string icon) =>
        Paths.GetValueOrDefault(icon.ToLowerInvariant(), string.Empty);

    internal static Geometry? Shape(string icon)
    {
        string name = icon.ToLowerInvariant();
        lock (Shapes)
        {
            if (Shapes.TryGetValue(name, out Geometry? found)) return found;
            string drawing = For(name);
            Geometry? shape = null;
            if (drawing.Length > 0)
            {
                try
                {
                    shape = Geometry.Parse(drawing);
                    shape.Freeze();
                }
                catch (FormatException)
                {
                    shape = null;
                }
            }
            Shapes[name] = shape!;
            return shape;
        }
    }
}
