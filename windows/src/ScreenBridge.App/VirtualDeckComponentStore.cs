using System.IO.Compression;
using System.Windows.Media.Imaging;

namespace ScreenBridge.App;

internal sealed record VirtualDeckComponentEntry(string Id, string Path, string Name, VirtualDeckButton Button, ImageSource? Image);

internal sealed class VirtualDeckComponentStore(VirtualDeckStorage storage)
{
    private string CategoriesPath => System.IO.Path.Combine(storage.Root, "editor-library.json");

    internal HashSet<string> LoadCollapsedCategories()
    {
        if (!File.Exists(CategoriesPath)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            using FileStream input = File.OpenRead(CategoriesPath);
            string[] names = System.Text.Json.JsonSerializer.Deserialize<string[]>(input) ?? [];
            return new(names.Where(name => !string.IsNullOrWhiteSpace(name)), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Cannot read editor library preferences: {0}", error.Message);
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static readonly object PreferencesGate = new();

    internal void SaveCollapsedCategories(IEnumerable<string> categories, bool mediaCategories = false)
    {
        lock (PreferencesGate)
        {
            bool Owned(string name) => name.StartsWith("media.", StringComparison.OrdinalIgnoreCase) == mediaCategories;
            string[] names = LoadCollapsedCategories().Where(name => !Owned(name))
                .Concat(categories.Where(Owned)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            VirtualDeckPackage.WriteAtomic(CategoriesPath,
                output => System.Text.Json.JsonSerializer.Serialize(output, names));
        }
    }

    internal string Add(string path)
    {
        VirtualDeckImport package = VirtualDeckPackage.Read(path, storage, extract: false);
        if (package.Kind != VirtualDeckPackage.ComponentKind) throw new InvalidDataException("This is not a component package.");
        string destination = System.IO.Path.Combine(storage.Components, Guid.NewGuid().ToString("N") + ".sbcomponent");
        VirtualDeckPackage.WriteAtomic(destination, output => { using Stream input = File.OpenRead(path); input.CopyTo(output); });
        return System.IO.Path.GetFileNameWithoutExtension(destination);
    }

    internal IReadOnlyList<VirtualDeckComponentEntry> LoadAll()
    {
        if (!Directory.Exists(storage.Components)) return [];
        var result = new List<VirtualDeckComponentEntry>();
        foreach (string path in Directory.EnumerateFiles(storage.Components, "*.sbcomponent"))
        {
            try
            {
                VirtualDeckImport package = VirtualDeckPackage.Read(path, storage, extract: false, verifyAssets: false);
                if (package.Kind != VirtualDeckPackage.ComponentKind) continue;
                VirtualDeckButton button = package.Layout.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
                    .Single(button => button.Id == package.RootButtonId);
                ImageSource? preview = null;
                try { preview = Preview(path, package.Layout, button.Icon); }
                catch (Exception error) when (error is IOException or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException)
                { /* Keep the reusable control even when its optional preview cannot be decoded. */ }
                result.Add(new(System.IO.Path.GetFileNameWithoutExtension(path), path, package.Layout.Name, button, preview));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException or NotSupportedException)
            { /* An invalid library file cannot become an executable control. */ }
        }
        return result.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static ImageSource? Preview(string path, VirtualDeckLayout layout, string icon)
    {
        VirtualDeckAsset? asset = layout.Assets.FirstOrDefault(asset => asset.Id == VirtualDeckAsset.ReferencedId(icon));
        if (asset == null || !asset.IsImage || asset.Mime == "image/svg+xml") return null;
        using var archive = ZipFile.OpenRead(path);
        ZipArchiveEntry? entry = archive.GetEntry(asset.Path);
        if (entry == null || entry.Length > 16 * 1024 * 1024) return null;
        using Stream input = entry.Open();
        using var bytes = new MemoryStream(); input.CopyTo(bytes); bytes.Position = 0;
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 72; image.StreamSource = bytes; image.EndInit(); image.Freeze(); return image;
    }
}
