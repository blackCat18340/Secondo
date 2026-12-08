using System.Security.Cryptography;

namespace Secondo.App;

internal static class MediaFonts
{
    internal sealed record Font(string Key, string Name, string Category, string Path, FontFamily Face);

    internal const string ImportedCategory = "user";
    private static IReadOnlyList<Font>? _fonts;
    private static IReadOnlyDictionary<string, string>? _categories;

    internal static string ImportFolder => JsonStore.PathFor("fonts");

    private static string InstalledFolder => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");

    internal static IReadOnlyList<Font> All => _fonts ??= Load();

    internal static Font? Find(string? key) =>
        MediaWidgetStyle.IsFileFont(key) ? All.FirstOrDefault(font => font.Key == key) : null;

    internal static IReadOnlyDictionary<string, string> Categories
    {
        get
        {
            _ = All;
            return _categories!;
        }
    }

    internal static string Import(string source)
    {
        string extension = System.IO.Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".ttf" or ".otf"))
        {
            throw new InvalidOperationException(LocalizationManager.Text(
                "只能匯入 TTF 或 OTF 字型檔。", "Only TTF and OTF font files can be imported."));
        }
        if (Read(source) == null)
        {
            throw new InvalidOperationException(LocalizationManager.Text(
                "這個檔案無法當作字型讀取。", "This file cannot be read as a font."));
        }
        string hash;
        using (FileStream input = File.OpenRead(source))
        {
            hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        }
        string key = "user-" + hash[..16];
        Directory.CreateDirectory(ImportFolder);
        string target = System.IO.Path.Combine(ImportFolder, key + extension);
        if (!File.Exists(target))
        {
            File.Copy(source, target);
        }
        _fonts = null;
        return key;
    }

    private static List<Font> Load()
    {
        var fonts = new List<Font>();
        CatalogData? catalog = JsonStore.Read<CatalogData>(System.IO.Path.Combine(InstalledFolder, "catalog.json"));
        _categories = (catalog?.Categories ?? [])
            .Where(entry => entry.Value.Length == 2)
            .ToDictionary(entry => entry.Key, entry => LocalizationManager.Text(entry.Value[0], entry.Value[1]));
        _categories = new Dictionary<string, string>(_categories)
        {
            [ImportedCategory] = LocalizationManager.Text("匯入的字型", "Imported fonts"),
        };
        foreach (CatalogFont entry in catalog?.Fonts ?? [])
        {
            string path = System.IO.Path.Combine(InstalledFolder, entry.Id, entry.File);
            if (MediaWidgetStyle.IsFileFont(entry.Id) && File.Exists(path))
            {
                fonts.Add(new Font(entry.Id, LocalizationManager.Text(entry.NameZh, entry.Name),
                    entry.Category, path, FaceAt(path, Read(path) ?? entry.Family)));
            }
        }
        if (Directory.Exists(ImportFolder))
        {
            foreach (string path in Directory.EnumerateFiles(ImportFolder).Order(StringComparer.Ordinal))
            {
                string key = System.IO.Path.GetFileNameWithoutExtension(path);
                if (MediaWidgetStyle.IsFileFont(key) && key.StartsWith("user-", StringComparison.Ordinal)
                    && Read(path) is string family)
                {
                    fonts.Add(new Font(key, family, ImportedCategory, path, FaceAt(path, family)));
                }
            }
        }
        return fonts;
    }

    private static string? Read(string path)
    {
        try
        {
            var typeface = new GlyphTypeface(new Uri(path));
            return typeface.FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out string? name)
                ? name
                : typeface.FamilyNames.Values.FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or FileFormatException or UriFormatException
            or UnauthorizedAccessException or NotSupportedException or NullReferenceException)
        {
            return null;
        }
    }

    private static FontFamily FaceAt(string path, string family) =>
        new(new Uri(System.IO.Path.GetDirectoryName(path)! + System.IO.Path.DirectorySeparatorChar), "./#" + family);

    private sealed class CatalogData
    {
        [JsonPropertyName("categories")]
        public Dictionary<string, string[]>? Categories { get; set; }
        [JsonPropertyName("fonts")]
        public List<CatalogFont>? Fonts { get; set; }
    }

    private sealed class CatalogFont
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;
        [JsonPropertyName("category")]
        public string Category { get; set; } = string.Empty;
        [JsonPropertyName("family")]
        public string Family { get; set; } = string.Empty;
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
        [JsonPropertyName("nameZh")]
        public string NameZh { get; set; } = string.Empty;
        [JsonPropertyName("file")]
        public string File { get; set; } = string.Empty;
    }
}
