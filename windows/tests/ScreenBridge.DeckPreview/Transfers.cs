using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static int TestTransfers(string output)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        string run = Path.Combine(output, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(run);
        var results = new List<string>();
        try
        {
            VirtualDeckLayout source = TransferFixture(run);
            string before = JsonSerializer.Serialize(source);
            var studio = source.Profiles[0]; var original = studio.Pages[0].Buttons[0];
            string profilePath = Path.Combine(run, "studio.sbprofile"), componentPath = Path.Combine(run, "control.sbcomponent");
            VirtualDeckPackage.ExportProfile(profilePath, source, studio);
            VirtualDeckPackage.ExportComponent(componentPath, source, original);
            var storage = new VirtualDeckStorage(Path.Combine(run, "import"));
            var profile = VirtualDeckPackage.Read(profilePath, storage, extract: false);
            Check("profile has its own format", profile.Kind == "profile");
            Check("profile includes linked profile dependencies, not unrelated profiles", profile.Layout.Profiles.Select(p => p.Name).SequenceEqual(new[] { "Studio", "Lighting" }));
            Check("profile includes all its pages", profile.Layout.Profiles[0].Pages.Count == 2);
            Check("profile includes only referenced assets, including sound artwork", profile.Layout.Assets.Count == 3);
            Check("previewing an import creates no directories", !Directory.Exists(storage.Root));
            Check("export does not mutate source state or paths", before == JsonSerializer.Serialize(source));

            var component = VirtualDeckPackage.Read(componentPath, storage, extract: false);
            var control = component.Layout.Profiles[0].Pages[0].Buttons[0];
            Check("component has its own format and root", component.Kind == "component" && component.RootButtonId == original.Id);
            Check("component contains only its control and dependencies", component.Layout.Profiles.Count == 1 && component.Layout.Profiles[0].Pages.Count == 1
                && component.Layout.Profiles[0].Pages[0].Buttons.Count == 1 && component.Layout.Assets.Count == 3);
            Check("component preserves every button field, action, condition and setting", JsonSerializer.Serialize(control) == JsonSerializer.Serialize(original));
            component = VirtualDeckPackage.Read(componentPath, storage);
            Check("component image and sound bytes verify after extraction", component.Layout.Assets.All(a => File.Exists(a.Path)
                && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Path))).Equals(a.Sha256, StringComparison.OrdinalIgnoreCase)));
            var library = new VirtualDeckComponentStore(storage);
            string entryId = library.Add(componentPath);
            var loaded = new VirtualDeckComponentStore(storage).LoadAll();
            Check("imported component persists in the reusable library", loaded.Count == 1 && loaded[0].Id == entryId && loaded[0].Name == original.Title);
            Check("custom component library decodes its actual key image", loaded[0].Image != null);
            Check("library stores the complete original control", JsonSerializer.Serialize(loaded[0].Button) == JsonSerializer.Serialize(original));

            var destination = EmptyTransferLayout(); string destinationBefore = JsonSerializer.Serialize(destination);
            var merge = VirtualDeckTransfer.AddProfiles(destination, profile.Layout);
            Check("profile import adds without replacing existing profiles", merge.Layout.Profiles.Count == 3 && merge.Layout.Profiles[0].Id == destination.Profiles[0].Id);
            Check("profile import retains the existing default profile", merge.Layout.DefaultProfileId == destination.DefaultProfileId);
            Check("profile import selects the new primary profile", merge.Layout.Profiles.Single(p => p.Id == merge.SelectedProfileId).Name == "Studio");
            Check("profile import synchronizes all canvas settings", merge.Layout.Columns == 7 && merge.Layout.Rows == 4 && merge.Layout.Orientation == "portrait"
                && merge.Layout.KeyScale == .8 && merge.Layout.PanelOpacity == .67 && merge.Layout.HideEmptyKeys && merge.Layout.FrameColor == "#123456");
            Check("profile import works on a clone", JsonSerializer.Serialize(destination) == destinationBefore);
            var wide = EmptyTransferLayout(); wide.Columns = 12;
            wide.Pages[0].Buttons.Add(new() { Column = 11, Title = "Keep position" });
            var narrowerImport = VirtualDeckTransfer.AddProfiles(wide, profile.Layout);
            Check("a narrower imported canvas cannot hide existing controls", narrowerImport.Layout.Columns == 12
                && narrowerImport.Layout.Pages[0].Buttons[0].Column == 11);
            var twice = VirtualDeckTransfer.AddProfiles(merge.Layout, profile.Layout);
            Check("repeated import gets unique profile names", twice.Layout.Profiles.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 5);
            var allIds = twice.Layout.Profiles.Select(p => p.Id).Concat(twice.Layout.Profiles.SelectMany(p => p.Pages).Select(p => p.Id))
                .Concat(twice.Layout.Profiles.SelectMany(p => p.Pages).SelectMany(p => p.Buttons).Select(b => b.Id)).Concat(twice.Layout.Assets.Select(a => a.Id)).ToArray();
            Check("all imported IDs are remapped without collisions", allIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() == allIds.Length);
            var importedStudio = merge.Layout.Profiles.Single(p => p.Id == merge.SelectedProfileId);
            var importedMain = importedStudio.Pages[0];
            Check("page navigation is remapped", importedMain.Buttons.Single(b => b.Title == "Folder").Actions[0].Value == importedStudio.Pages[1].Id);
            Check("profile navigation is remapped", importedMain.Buttons.Single(b => b.Title == "Lights").Actions[0].Value == merge.Layout.Profiles.Single(p => p.Name == "Lighting").Id);
            var importedControl = importedMain.Buttons[0];
            Check("normal, active and sound references are remapped", merge.Layout.Assets.Any(a => "asset:" + a.Id == importedControl.Icon)
                && merge.Layout.Assets.Any(a => "asset:" + a.Id == importedControl.ActiveIcon)
                && merge.Layout.Assets.Any(a => "asset:" + a.Id == importedControl.Actions[0].GetSetting("sound")));

            var placed = VirtualDeckTransfer.AddComponent(destination, component, destination.DefaultProfileId, destination.Pages[0].Id, 1, 0);
            var placedControl = placed.Layout.Pages[0].Buttons.Single();
            Check("component placement keeps configured dimensions and destination", placedControl.Id == placed.ButtonId && placedControl.Column == 1
                && placedControl.Row == 0 && placedControl.ColumnSpan == 2 && placedControl.RowSpan == 2);
            Check("component placement preserves behavior and appearance", placedControl.Toggle && placedControl.Pinned && placedControl.Control == "fader"
                && placedControl.ExecutionMode == "switch" && placedControl.Color == original.Color && placedControl.ActiveColor == original.ActiveColor
                && placedControl.ShowTitle && placedControl.Actions[1].Press == "long" && placedControl.Actions[1].Condition?.Invert == true);
            Check("component placement does not mutate its destination", JsonSerializer.Serialize(destination) == destinationBefore);
            Reject("overlapping component is rejected without layout mutation", () => VirtualDeckTransfer.AddComponent(placed.Layout, component,
                destination.DefaultProfileId, destination.Pages[0].Id, 1, 0));
            Reject("oversized placement is rejected rather than resizing the component", () => VirtualDeckTransfer.AddComponent(destination, component,
                destination.DefaultProfileId, destination.Pages[0].Id, 3, 2));

            string folderPath = Path.Combine(run, "folder.sbcomponent");
            VirtualDeckPackage.ExportComponent(folderPath, source, studio.Pages[0].Buttons[1]);
            var folder = VirtualDeckPackage.Read(folderPath, storage, extract: false);
            Check("folder export includes its dependent page only", folder.Layout.Profiles.Count == 1 && folder.Layout.Profiles[0].Pages.Count == 2);
            var folderPlaced = VirtualDeckTransfer.AddComponent(destination, folder, destination.DefaultProfileId, destination.Pages[0].Id, 0, 0);
            Check("folder placement rewires links into its new page", folderPlaced.Layout.Pages.Count == 2
                && folderPlaced.Layout.Pages[0].Buttons[0].Actions[0].Value == folderPlaced.Layout.Pages[1].Id
                && folderPlaced.Layout.Pages[1].Buttons[0].Actions[0].Value == folderPlaced.Layout.Pages[0].Id);
            string legacy = Path.Combine(run, "legacy.sbdeck"); VirtualDeckPackage.Export(legacy, source);
            Check("old whole-deck files remain readable", VirtualDeckPackage.Read(legacy, storage, extract: false).Kind == "deck");
            byte[] safe = File.ReadAllBytes(profilePath);
            var broken = VirtualDeckPackage.Clone(source); broken.Assets[0].Path = Path.Combine(run, "missing.png");
            Reject("export with a missing asset fails safely", () => VirtualDeckPackage.ExportProfile(profilePath, broken, broken.Profiles[0]));
            Check("failed export preserves every byte of an existing package", File.ReadAllBytes(profilePath).SequenceEqual(safe));
            Reject("a write failure is reported", () => VirtualDeckPackage.WriteAtomic(profilePath, stream => { stream.WriteByte(3); throw new IOException("Injected disk failure"); }));
            Check("interrupted export preserves the old file and removes its temporary file", File.ReadAllBytes(profilePath).SequenceEqual(safe)
                && !Directory.EnumerateFiles(run, ".sb-transfer-*.tmp").Any());

            string corrupt = Path.Combine(run, "corrupt.sbprofile"); File.Copy(profilePath, corrupt);
            using (var zip = ZipFile.Open(corrupt, ZipArchiveMode.Update))
            {
                var asset = zip.Entries.First(e => e.FullName.StartsWith("assets/", StringComparison.Ordinal));
                string name = asset.FullName; int length = (int)asset.Length; asset.Delete();
                using Stream content = zip.CreateEntry(name).Open(); content.Write(new byte[length]);
            }
            var corruptStorage = new VirtualDeckStorage(Path.Combine(run, "corrupt-cache"));
            Reject("corrupt asset hashes are rejected", () => VirtualDeckPackage.Read(corrupt, corruptStorage));
            Check("invalid archives extract no partial assets", !Directory.Exists(corruptStorage.Root));
            var nullControl = VirtualDeckPackage.Clone(source); nullControl.Profiles[0].Pages[0].Buttons[0].Icon = null!;
            Reject("null component fields are rejected as invalid data", () => VirtualDeckPackage.Validate(nullControl));
            var duplicate = VirtualDeckPackage.Clone(source); duplicate.Profiles[1].Id = duplicate.Profiles[0].Id;
            Reject("duplicate IDs are rejected", () => VirtualDeckPackage.Validate(duplicate));
            var outside = VirtualDeckPackage.Clone(source); outside.Profiles[0].Pages[0].Buttons[0].Column = 7;
            Reject("out-of-bounds controls are rejected before reaching the Host", () => VirtualDeckPackage.Validate(outside));
            var tooLong = VirtualDeckPackage.Clone(source); tooLong.Profiles[0].Name = new string('x', 81);
            Reject("invalid runtime profile names are rejected", () => VirtualDeckPackage.Validate(tooLong));
            var incomplete = VirtualDeckPackage.Clone(source); incomplete.Assets.RemoveAt(0);
            Reject("missing referenced assets cannot produce an incomplete export", () => VirtualDeckPackage.ExportComponent(Path.Combine(run, "missing.sbcomponent"), incomplete,
                incomplete.Profiles[0].Pages[0].Buttons[0]));

            string pluginRoot = Path.Combine(run, "plugins");
            string pluginPath = TransferPlugin(run);
            var plugin = VirtualDeckPluginStore.Install(pluginPath, pluginRoot);
            Check("a real valid plugin archive installs into an isolated root", File.Exists(Path.Combine(plugin.Directory, "fixture.exe")));
            Check("installed plugins and their actions are listed", VirtualDeckPluginStore.LoadAll(pluginRoot) is { Count: 1 } inventory && inventory[0].Actions.Count == 1);
            string update = TransferPlugin(run, "2.0"); VirtualDeckPluginStore.Install(update, pluginRoot);
            Check("plugin updates replace only the same plugin", VirtualDeckPluginStore.LoadAll(pluginRoot)[0].Version == "2.0");
            string badPlugin = TransferPlugin(run, "3.0", unsafePath: true);
            Reject("plugin path traversal is rejected", () => VirtualDeckPluginStore.Install(badPlugin, pluginRoot));
            Check("a failed plugin update leaves the old installation intact", VirtualDeckPluginStore.LoadAll(pluginRoot)[0].Version == "2.0");
            Reject("plugin removal cannot escape its root", () => VirtualDeckPluginStore.Remove(plugin with { Directory = run }, pluginRoot));
            VirtualDeckPluginStore.Remove(plugin, pluginRoot);
            Check("plugin removal cleans the selected installation", VirtualDeckPluginStore.LoadAll(pluginRoot).Count == 0);
            Check("plugin transactions leave no staging folders", !Directory.EnumerateDirectories(pluginRoot).Any());

            string elgato = Path.Combine(run, "check.streamDeckProfile");
            using (var zip = ZipFile.Open(elgato, ZipArchiveMode.Create))
            {
                using (Stream manifest = zip.CreateEntry("Check.sdProfile/manifest.json").Open()) JsonSerializer.Serialize(manifest, new
                { Name = "Imported image", Actions = new Dictionary<string, object> { ["0,0"] = new { UUID = "com.elgato.streamdeck.system.hotkey",
                    States = new[] { new { Title = "Test", Image = "cover.png" } }, Settings = new { } } } });
                using Stream picture = zip.CreateEntry("Check.sdProfile/cover.png").Open(); picture.Write(File.ReadAllBytes(source.Assets[0].Path));
            }
            var elgatoStorage = new VirtualDeckStorage(Path.Combine(run, "elgato"));
            var preview = VirtualDeckPackage.Read(elgato, elgatoStorage, extract: false);
            Check("Stream Deck preview discovers artwork without writing a cache", preview.Layout.Assets.Count == 1 && !Directory.Exists(elgatoStorage.Root));
            var actual = VirtualDeckPackage.Read(elgato, elgatoStorage);
            Check("Stream Deck artwork extracts only into the supplied store", actual.Layout.Assets.Count == 1
                && actual.Layout.Assets.All(asset => asset.Path.StartsWith(elgatoStorage.Images, StringComparison.OrdinalIgnoreCase) && File.Exists(asset.Path)));
        }
        catch (Exception error) { results.Add("FAIL harness: " + error); }
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        return results.Any(line => line.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
        void Check(string label, bool passed) { string line = (passed ? "PASS " : "FAIL ") + label; results.Add(line); Console.WriteLine(line); }
        void Reject(string label, Action action)
        {
            bool rejected = false;
            try { action(); } catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException) { rejected = true; }
            Check(label, rejected);
        }
    }

    private static VirtualDeckLayout EmptyTransferLayout()
    {
        var page = new VirtualDeckPage { Name = "Existing page" };
        var profile = new VirtualDeckProfile { Name = "Existing profile", Pages = [page] };
        return new() { Columns = 4, Rows = 3, Profiles = [profile], DefaultProfileId = profile.Id, Pages = profile.Pages };
    }

    private static VirtualDeckLayout TransferFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6SAAAAABJRU5ErkJggg==");
        var assets = new List<VirtualDeckAsset>();
        foreach (var (id, mime, bytes) in new[] { ("cover", "image/png", png), ("active", "image/png", png),
            ("sound", "audio/wav", TransferWave()), ("unused", "image/png", png) })
        {
            string path = Path.Combine(directory, id + (mime == "audio/wav" ? ".wav" : ".png")); File.WriteAllBytes(path, bytes);
            assets.Add(new() { Id = id, Mime = mime, Path = path, DisplayName = id, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), Length = bytes.Length });
        }
        assets[2].Icon = "asset:cover";
        var control = new VirtualDeckButton
        {
            Id = "configured", Title = "Studio volume", ShowTitle = true, ColumnSpan = 2, RowSpan = 2, Control = "fader", Toggle = true, Pinned = true,
            Icon = "asset:cover", ActiveIcon = "asset:active", Color = "#36D6AF", ActiveColor = "#13AA88", ExecutionMode = "switch", Action = "soundboard", Value = "asset:sound",
            Actions = [new() { Type = "soundboard", Value = "asset:sound", Settings = new() { ["sound"] = "asset:sound", ["volume"] = "47" } },
                new() { Type = "hotkey", Value = "CTRL+M", Press = "long", DelayMs = 125, Condition = new() { Type = "process", Value = "sample.exe", Invert = true } }],
        };
        var main = new VirtualDeckPage { Id = "main", Name = "Main", Buttons = [control] };
        var sub = new VirtualDeckPage { Id = "child", Name = "Sound effects", Buttons = [new() { Title = "Back to main", Action = "page", Value = "main", Actions = [new() { Type = "page", Value = "main" }] }] };
        var studio = new VirtualDeckProfile { Id = "studio", Name = "Studio", Pages = [main, sub] };
        var lighting = new VirtualDeckProfile { Id = "lighting", Name = "Lighting", Pages = [new() { Name = "Lights" }] };
        main.Buttons.Add(new() { Title = "Folder", Column = 3, Action = "page", Value = sub.Id, Actions = [new() { Type = "page", Value = sub.Id }] });
        main.Buttons.Add(new() { Title = "Lights", Column = 4, Action = "profile", Value = lighting.Id, Actions = [new() { Type = "profile", Value = lighting.Id }] });
        return new() { Name = "Transfer fixtures", Columns = 7, Rows = 4, Orientation = "portrait", KeyScale = .8, PanelOpacity = .67,
            HideEmptyKeys = true, FrameColor = "#123456", DefaultProfileId = studio.Id, Profiles = [studio, lighting, new() { Name = "Unrelated", Pages = [new()] }], Pages = studio.Pages, Assets = assets };
    }

    private static string TransferPlugin(string directory, string version = "1.0", bool unsafePath = false)
    {
        string path = Path.Combine(directory, "fixture-" + version + ".sbplugin");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (Stream manifest = zip.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(manifest, new
        { Id = "com.screenbridge.transfer-check", Name = "Transfer check", Version = version, Executable = "fixture.exe", Actions = new[] { new { Id = "test", Name = "Test action" } } });
        using (Stream executable = zip.CreateEntry("fixture.exe").Open()) executable.Write("Not executed: install/remove fixture"u8);
        if (unsafePath) { using Stream unsafeEntry = zip.CreateEntry("../escape.txt").Open(); unsafeEntry.WriteByte(1); }
        return path;
    }

    private static byte[] TransferWave()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("RIFF"u8); writer.Write(36 + 1600); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000);
        writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(1600); writer.Write(new byte[1600]);
        writer.Flush(); return bytes.ToArray();
    }
}
