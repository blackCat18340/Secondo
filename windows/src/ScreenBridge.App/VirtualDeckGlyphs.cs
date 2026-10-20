using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;

namespace ScreenBridge.App;

/// <summary>
/// The drawing for a deck icon, shared with the Android client.
/// </summary>
/// <remarks>
/// These used to be Segoe Fluent Icons code points here and hand-written
/// Canvas paths in the Android client -- two sets of artwork for one set of
/// names, so the same key looked like two different buttons depending on
/// which screen it was on, and nothing noticed because the check only
/// compared the names.
///
/// Now there is one drawing per icon, in assets/deck-icons.json, which the
/// desktop embeds and the phone carries as an asset. The shapes are Phosphor
/// Icons in the fill weight (MIT): solid, which is what a key glanced at from
/// across a desk needs, and legal to ship in an APK -- Segoe Fluent is not,
/// as Microsoft's own documentation says in as many words ("you may not ship
/// it to another platform").
///
/// ponytail: a flat name-to-path dictionary read once. No icon registry, no
/// theming layer -- a key draws one shape in one colour.
/// </remarks>
internal static class VirtualDeckGlyphs
{
    /// <summary>The grid every drawing is laid out on.</summary>
    internal const double DesignSize = 256;

    /// <summary>
    /// How much of an icon's nominal size the ink actually takes.
    /// </summary>
    /// <remarks>
    /// A font glyph never filled the size it was set at -- the ink inside
    /// the em square was about two thirds of it -- and the drawings that
    /// replaced the font do fill what they are given. Everything looked a
    /// size too large until this put it back. The phone uses the same
    /// fraction, from the same measurement.
    /// </remarks>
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

    /// <summary>Every name that has a drawing, for the icon check.</summary>
    internal static IReadOnlyCollection<string> Names => Paths.Keys;

    /// <summary>The path data for an icon, or an empty string.</summary>
    internal static string For(string icon) =>
        Paths.GetValueOrDefault(icon.ToLowerInvariant(), string.Empty);

    /// <summary>
    /// The icon as a geometry on its own 256 grid, frozen and kept.
    /// </summary>
    /// <remarks>
    /// The library list rebuilds on every keystroke in its search box, and
    /// parsing eighty paths each time is work nobody asked for.
    /// </remarks>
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
