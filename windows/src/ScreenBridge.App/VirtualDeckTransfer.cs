namespace ScreenBridge.App;

/// <summary>Portable selections and additive imports. All work happens on
/// clones, including ID/reference remapping, before an editor adopts it.</summary>
internal static class VirtualDeckTransfer
{
    internal sealed record ProfileMerge(VirtualDeckLayout Layout, string SelectedProfileId);
    internal sealed record ComponentMerge(VirtualDeckLayout Layout, string ButtonId);

    internal static VirtualDeckLayout Profile(VirtualDeckLayout source, VirtualDeckProfile profile)
    {
        VirtualDeckLayout result = VirtualDeckPackage.Clone(source);
        var selected = result.Profiles.Single(item => item.Id == profile.Id);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { selected.Id };
        bool changed;
        do
        {
            changed = false;
            foreach (string id in result.Profiles.Where(item => keep.Contains(item.Id)).SelectMany(item => item.Pages)
                .SelectMany(page => page.Buttons).SelectMany(ProfileTargets).ToArray())
                if (result.Profiles.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) changed |= keep.Add(id);
                else throw new InvalidDataException("A referenced profile is missing.");
        } while (changed);
        result.Profiles.RemoveAll(item => !keep.Contains(item.Id));
        result.Name = selected.Name; result.DefaultProfileId = selected.Id; result.Pages = selected.Pages;
        KeepReferencedAssets(result);
        return result;
    }

    internal static VirtualDeckLayout Component(VirtualDeckLayout source, VirtualDeckButton button)
    {
        VirtualDeckProfile owner = source.Profiles.Single(profile => profile.Pages.Any(page => page.Buttons.Any(item => item.Id == button.Id)));
        VirtualDeckLayout result = VirtualDeckPackage.Clone(source);
        VirtualDeckProfile selected = result.Profiles.Single(profile => profile.Id == owner.Id);
        VirtualDeckPage root = selected.Pages.Single(page => page.Buttons.Any(item => item.Id == button.Id));
        root.Buttons.RemoveAll(item => item.Id != button.Id);
        var pages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.Id };
        bool changed;
        do
        {
            changed = false;
            foreach (string id in selected.Pages.Where(page => pages.Contains(page.Id)).SelectMany(page => page.Buttons).SelectMany(PageTargets).ToArray())
                if (selected.Pages.Any(page => page.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) changed |= pages.Add(id);
                else throw new InvalidDataException("A referenced page is missing.");
        } while (changed);
        selected.Pages.RemoveAll(page => !pages.Contains(page.Id));
        selected.Pages.Remove(root); selected.Pages.Insert(0, root);
        result.Pages = selected.Pages;
        result = Profile(result, selected);
        result.Name = string.IsNullOrWhiteSpace(button.Title) ? "Component" : button.Title;
        return result;
    }

    internal static ProfileMerge AddProfiles(VirtualDeckLayout existing, VirtualDeckLayout incoming)
    {
        VirtualDeckLayout target = VirtualDeckPackage.Clone(existing), added = Remap(incoming);
        if (target.Profiles.Count + added.Profiles.Count > 32) throw new InvalidDataException("A Deck can contain at most 32 profiles.");
        foreach (VirtualDeckProfile profile in added.Profiles)
        {
            profile.Name = UniqueName(profile.Name, target.Profiles.Select(item => item.Name)); target.Profiles.Add(profile);
        }
        target.Assets.AddRange(added.Assets);
        // Canvas settings currently belong to the Deck. Adopt the imported
        // canvas without reflowing/deleting any existing profile's controls.
        var existingControls = target.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons).ToArray();
        target.Columns = Math.Max(added.Columns, existingControls.Select(button => button.Column + button.ColumnSpan).DefaultIfEmpty(1).Max());
        target.Rows = Math.Max(added.Rows, existingControls.Select(button => button.Row + button.RowSpan).DefaultIfEmpty(1).Max());
        target.Orientation = added.Orientation;
        target.KeyScale = added.KeyScale; target.PanelOpacity = added.PanelOpacity;
        target.HideEmptyKeys = added.HideEmptyKeys; target.FrameColor = added.FrameColor;
        target.Pages = target.Profiles.First(profile => profile.Id == target.DefaultProfileId).Pages;
        VirtualDeckPackage.Validate(target);
        return new(target, added.DefaultProfileId);
    }

    internal static ComponentMerge AddComponent(VirtualDeckLayout existing, VirtualDeckImport package, string profileId, string pageId, int column, int row)
    {
        VirtualDeckLayout target = VirtualDeckPackage.Clone(existing), added = Remap(package.Layout, out var ids);
        var owner = added.Profiles.Single(profile => profile.Pages.Any(page => page.Buttons.Any(button => button.Id == ids[package.RootButtonId])));
        var rootPage = owner.Pages.Single(page => page.Buttons.Any(button => button.Id == ids[package.RootButtonId]));
        VirtualDeckButton control = rootPage.Buttons.Single(button => button.Id == ids[package.RootButtonId]);
        VirtualDeckProfile destinationProfile = target.Profiles.Single(profile => profile.Id == profileId);
        VirtualDeckPage destination = destinationProfile.Pages.Single(page => page.Id == pageId);
        if (column < 0 || row < 0 || column + control.ColumnSpan > target.Columns || row + control.RowSpan > target.Rows)
            throw new InvalidDataException("The component does not fit this page.");
        if (destination.Buttons.Any(button => column < button.Column + button.ColumnSpan && column + control.ColumnSpan > button.Column
            && row < button.Row + button.RowSpan && row + control.RowSpan > button.Row)) throw new InvalidDataException("The component overlaps another control.");
        RewriteNavigation(added, new Dictionary<string, string> { [rootPage.Id] = destination.Id, [owner.Id] = destinationProfile.Id });
        control.Column = column; control.Row = row; destination.Buttons.Add(control);
        destinationProfile.Pages.AddRange(owner.Pages.Where(page => page.Id != rootPage.Id));
        target.Profiles.AddRange(added.Profiles.Where(profile => profile.Id != owner.Id));
        target.Assets.AddRange(added.Assets);
        target.Pages = target.Profiles.First(profile => profile.Id == target.DefaultProfileId).Pages;
        VirtualDeckPackage.Validate(target);
        return new(target, control.Id);
    }

    internal static VirtualDeckLayout Remap(VirtualDeckLayout source) => Remap(source, out _);
    private static VirtualDeckLayout Remap(VirtualDeckLayout source, out Dictionary<string, string> ids)
    {
        VirtualDeckLayout result = VirtualDeckPackage.Clone(source); VirtualDeckPackage.Validate(result);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Replace(string id) { string value = Guid.NewGuid().ToString("N"); map.Add(id, value); return value; }
        foreach (VirtualDeckProfile profile in result.Profiles)
        {
            profile.Id = Replace(profile.Id);
            foreach (VirtualDeckPage page in profile.Pages)
            {
                page.Id = Replace(page.Id);
                foreach (VirtualDeckButton button in page.Buttons) button.Id = Replace(button.Id);
            }
        }
        foreach (VirtualDeckAsset asset in result.Assets) asset.Id = Replace(asset.Id);
        foreach (VirtualDeckButton button in result.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons))
        {
            button.Icon = AssetReference(button.Icon); button.ActiveIcon = AssetReference(button.ActiveIcon); button.Value = AssetReference(button.Value);
            foreach (VirtualDeckAction action in button.Actions)
            {
                action.Value = AssetReference(action.Value);
                foreach (string key in action.Settings.Keys.ToArray()) action.Settings[key] = AssetReference(action.Settings[key]);
            }
        }
        foreach (VirtualDeckAsset asset in result.Assets) asset.Icon = AssetReference(asset.Icon);
        RewriteNavigation(result, map);
        result.DefaultProfileId = map.GetValueOrDefault(result.DefaultProfileId, result.Profiles[0].Id);
        result.Pages = result.Profiles.Single(profile => profile.Id == result.DefaultProfileId).Pages;
        ids = map; return result;
        string AssetReference(string value) => VirtualDeckAsset.ReferencedId(value) is { } id && map.TryGetValue(id, out string? replacement)
            ? VirtualDeckAsset.ReferenceFor(replacement) : value;
    }

    private static void RewriteNavigation(VirtualDeckLayout layout, IReadOnlyDictionary<string, string> ids)
    {
        foreach (VirtualDeckButton button in layout.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons))
        {
            if (button.Action is "page" or "profile") button.Value = ids.GetValueOrDefault(button.Value, button.Value);
            foreach (VirtualDeckAction action in button.Actions)
            {
                if (action.Type is "page" or "profile") action.Value = ids.GetValueOrDefault(action.Value, action.Value);
                foreach (string key in action.Settings.Keys.Where(key => key is "page" or "pageId" or "profile" or "profileId").ToArray())
                    action.Settings[key] = ids.GetValueOrDefault(action.Settings[key], action.Settings[key]);
            }
        }
    }

    private static IEnumerable<string> ProfileTargets(VirtualDeckButton button) => button.Actions.Where(action => action.Type == "profile").Select(action => action.Value)
        .Concat(button.Action == "profile" ? [button.Value] : []);
    private static IEnumerable<string> PageTargets(VirtualDeckButton button) => button.Actions.Where(action => action.Type == "page").Select(action => action.Value)
        .Concat(button.Action == "page" ? [button.Value] : []);
    private static void KeepReferencedAssets(VirtualDeckLayout layout)
    {
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(layout.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
            .SelectMany(button => new[] { button.Icon, button.ActiveIcon, button.Value }.Concat(button.Actions.SelectMany(action => action.Settings.Values.Append(action.Value)))));
        while (pending.TryDequeue(out string? reference))
            if (VirtualDeckAsset.ReferencedId(reference) is { } id && required.Add(id))
            {
                VirtualDeckAsset asset = layout.Assets.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("A component's referenced asset is missing.");
                pending.Enqueue(asset.Icon);
            }
        layout.Assets.RemoveAll(asset => !required.Contains(asset.Id));
    }
    private static string UniqueName(string name, IEnumerable<string> existing)
    {
        var names = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name)) return name;
        for (int suffix = 2; ; suffix++)
        {
            string ending = $" ({suffix})";
            string candidate = name[..Math.Min(name.Length, 80 - ending.Length)] + ending;
            if (!names.Contains(candidate)) return candidate;
        }
    }
}
