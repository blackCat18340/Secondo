using Microsoft.Win32;
using System.Text.Json;
using System.Windows.Controls.Primitives;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private void ExportButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button anchor) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Top };
        var profile = new MenuItem { Header = FindResource("VirtualDeck.ExportProfile"), Tag = "profile", IsEnabled = _profile != null };
        var component = new MenuItem { Header = FindResource("VirtualDeck.ExportComponent"), Tag = "component", IsEnabled = _selected != null };
        profile.Click += (_, _) => ExportSelection(component: false);
        component.Click += (_, _) => ExportSelection(component: true);
        menu.Items.Add(profile); menu.Items.Add(component);
        anchor.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void ExportSelection(bool component)
    {
        VirtualDeckProfile? profile = _profile;
        VirtualDeckButton? button = _selected;
        if (profile == null || (component && button == null)) return;
        string extension = component ? ".sbcomponent" : ".sbprofile";
        string label = (string)FindResource(component ? "VirtualDeck.ExportComponent" : "VirtualDeck.ExportProfile");
        string name = component ? button!.Title : profile.Name;
        foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(name)) name = component ? "Component" : "Profile";
        var dialog = new SaveFileDialog
        {
            Title = label, Filter = $"{label}|*{extension}", DefaultExt = extension,
            FileName = name + extension, AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (component) VirtualDeckPackage.ExportComponent(dialog.FileName, _layout, button!);
            else VirtualDeckPackage.ExportProfile(dialog.FileName, _layout, profile);
        }
        catch (Exception error) when (TransferError(error)) { ShowTransferError(error, "Common.Export"); }
    }

    private void ImportButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFileDialog
        {
            Title = (string)FindResource("Common.Import"),
            Filter = LocalizationManager.Text(
                "情境與元件|*.sbprofile;*.sbcomponent;*.sbdeck;*.streamDeckProfile|ScreenBridge 情境|*.sbprofile|ScreenBridge 元件|*.sbcomponent|舊版 Deck|*.sbdeck|Stream Deck 情境|*.streamDeckProfile",
                "Profiles and components|*.sbprofile;*.sbcomponent;*.sbdeck;*.streamDeckProfile|ScreenBridge profile|*.sbprofile|ScreenBridge component|*.sbcomponent|Legacy Deck|*.sbdeck|Stream Deck profile|*.streamDeckProfile"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            VirtualDeckImport package = VirtualDeckPackage.Read(dialog.FileName, _storage, extract: false);
            if (package.Kind == VirtualDeckPackage.ComponentKind)
            {
                _componentStore.Add(dialog.FileName);
                RefreshComponentLibrary();
                ActionSearchTextBox.Clear();
                _libraryShut = false;
                ShowLibrary(animate: false);
                CustomLibraryGroup.BringIntoView();
            }
            else
            {
                // Validate the additive merge before extracting assets or adopting any editor state.
                _ = VirtualDeckTransfer.AddProfiles(_layout, package.Layout);
                package = VirtualDeckPackage.Read(dialog.FileName, _storage);
                var merge = VirtualDeckTransfer.AddProfiles(_layout, package.Layout);
                AdoptImportedLayout(merge.Layout, merge.SelectedProfileId);
            }
        }
        catch (Exception error) when (TransferError(error)) { ShowTransferError(error, "Common.Import"); }
    }

    private void AdoptImportedLayout(VirtualDeckLayout layout, string profileId, string? pageId = null)
    {
        _layout = layout;
        EnsureProfiles();
        _selected = null;
        _editingProfile = null;
        _editingPage = null;
        SelectSound(null);
        SyncGridSizeSelectors();
        SyncDeckAppearanceControls();
        RefreshProfiles(_layout.Profiles.First(profile => profile.Id == profileId));
        if (pageId != null) RefreshPages(_profile!.Pages.First(page => page.Id == pageId));
        RefreshSoundLibrary();
        RefreshButtonSizeChoices();
        UpdateDevicePreview();
        UpdateInspector();
        RenderDeck();
    }

    private void RefreshComponentLibrary()
    {
        _componentEntries = _componentStore.LoadAll();
        _libraryActions = _libraryActions.Where(action => action.Group != "custom").Concat(
            _componentEntries.Select(entry => new LibraryActionDefinition("component:" + entry.Id, entry.Name,
                VirtualDeckAsset.ReferencedId(entry.Button.Icon) == null ? entry.Button.Icon : "plugin", "custom",
                entry.Button.Color, entry.Button.ColumnSpan, entry.Button.RowSpan, entry.Image))).ToArray();
        ApplyActionLibraryFilter(ActionSearchTextBox.Text.Trim());
    }

    private VirtualDeckComponentEntry? ComponentEntry(string action) => action.StartsWith("component:", StringComparison.Ordinal)
        ? _componentEntries.FirstOrDefault(entry => entry.Id == action["component:".Length..]) : null;

    private bool AddComponent(VirtualDeckComponentEntry component, int? requestedColumn, int? requestedRow)
    {
        if (_profile == null || _page == null) return false;
        try
        {
            int column, row;
            if (component.Button.ColumnSpan > _layout.Columns || component.Button.RowSpan > _layout.Rows)
            { ReportNoRoom(component.Button.ColumnSpan, component.Button.RowSpan, occupied: false); return false; }
            if (requestedColumn.HasValue && requestedRow.HasValue)
            {
                column = Math.Clamp(requestedColumn.Value, 0, _layout.Columns - component.Button.ColumnSpan);
                row = Math.Clamp(requestedRow.Value, 0, _layout.Rows - component.Button.RowSpan);
            }
            else if (!TryFindOpenPosition(component.Button, out column, out row))
            { ReportNoRoom(component.Button.ColumnSpan, component.Button.RowSpan, occupied: false); return false; }
            if (Overlaps(null, column, row, component.Button.ColumnSpan, component.Button.RowSpan))
            { ReportNoRoom(component.Button.ColumnSpan, component.Button.RowSpan, occupied: true); return false; }
            VirtualDeckImport package = VirtualDeckPackage.Read(component.Path, _storage, extract: false);
            _ = VirtualDeckTransfer.AddComponent(_layout, package, _profile.Id, _page.Id, column, row);
            package = VirtualDeckPackage.Read(component.Path, _storage);
            string profileId = _profile.Id, pageId = _page.Id;
            var merge = VirtualDeckTransfer.AddComponent(_layout, package, profileId, pageId, column, row);
            AdoptImportedLayout(merge.Layout, profileId, pageId);
            _selected = _page!.Buttons.First(button => button.Id == merge.ButtonId);
            UpdateInspector(); RenderDeck();
            return true;
        }
        catch (Exception error) when (TransferError(error)) { ShowTransferError(error, "Common.Import"); return false; }
    }

    private void PluginsButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        var window = new VirtualDeckPluginManagerWindow(storage: _storage) { Owner = this };
        _ = ModalBlur.ShowDialog(window, (UIElement)Content);
        RefreshPluginChoices(SelectedAction()?.Value ?? string.Empty);
    }

    private static bool TransferError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or NotSupportedException or ArgumentException;
    private void ShowTransferError(Exception error, string title) => MessageBox.Show(this, error.Message,
        (string)FindResource(title), MessageBoxButton.OK, MessageBoxImage.Warning);
}
