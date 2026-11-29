using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestHeaderToolbarUi(string output)
    {
        Directory.CreateDirectory(output);
        var results = new List<string>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (int width in new[] { 1120, 1380 })
        {
            var layout = new VirtualDeckLayout
            {
                Columns = 5, Rows = 3,
                Profiles = [new VirtualDeckProfile { Name = "Preview", Pages = [new() { Name = "Spotify" }, new() { Name = "Tools" }] },
                    new VirtualDeckProfile { Name = "Gaming", Pages = [new() { Name = "Main" }] }],
            };
            var editor = new VirtualDeckEditor(layout, "Desktop", 1920, 1080)
                { Width = width, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
            try
            {
                editor.Show(); Pump();
                var header = (Border)editor.FindName("EditorHeader");
                var context = (StackPanel)editor.FindName("HeaderContext");
                var drag = (Border)editor.FindName("HeaderDragRegion");
                var profile = (ComboBox)editor.FindName("ProfileComboBox");
                var page = (ComboBox)editor.FindName("PageComboBox");
                // The window is the deck editor; naming the application
                // inside its own content, and summarising the page under it,
                // both said what the content already shows.
                Check("the header names the deck and the page, nothing else",
                    editor.FindName("EditorHeaderTitle") == null
                    && editor.FindName("PageSummaryText") == null);
                Check("profile and page form one left-aligned navigation row", context.Orientation == Orientation.Horizontal
                    && profile.TranslatePoint(new Point(), header).X < page.TranslatePoint(new Point(), header).X
                    && profile.TranslatePoint(new Point(profile.ActualWidth, 0), header).X < page.TranslatePoint(new Point(), header).X
                    && page.TranslatePoint(new Point(page.ActualWidth, 0), header).X < width * .75);
                Check("header retains its compact height", header.ActualHeight == 52 && profile.ActualHeight == 34 && page.ActualHeight == 34);
                Check("both selectors have visible accessible labels and keyboard search", profile.Focusable && page.Focusable
                    && AutomationProperties.GetLabeledBy(profile) != null && AutomationProperties.GetLabeledBy(page) != null
                    && TextSearch.GetTextPath(profile) == "Name" && TextSearch.GetTextPath(page) == "Name");
                // The words "Profile" and "Page" in front of the selectors
                // were labelling what the chevrons already announce; the
                // names themselves still have to sit on one line.
                Check("both selector names sit on the same line",
                    Center(ClosedName(profile)) - Center(ClosedName(page)) is > -1.5 and < 1.5);
                Check("caption space remains draggable while the selectors stay interactive", drag.ActualWidth >= 200
                    && !WindowChrome.GetIsHitTestVisibleInChrome(drag)
                    && WindowChrome.GetIsHitTestVisibleInChrome((StackPanel)editor.FindName("HeaderSelectors"))
                    && WindowChrome.GetWindowChrome(editor).CaptionHeight == 52);
                Check("closed selectors use names, not object representations or edit fields", ClosedName(profile).Text == "Preview"
                    && ClosedName(page).Text == "Spotify" && !AuditChildren(profile).OfType<TextBox>().Any(box => box.IsVisible));
                SaveHeader("header");
                SaveAuditBitmap(Path.Combine(output, $"editor-{width}.png"), CaptureAuditElement(editor, width, 840));

                var working = (VirtualDeckLayout)typeof(VirtualDeckEditor).GetField("_layout", flags)!.GetValue(editor)!;
                var currentProfile = (VirtualDeckProfile)profile.SelectedItem;
                profile.IsDropDownOpen = true; Pump();
                var profileItem = (ComboBoxItem)profile.ItemContainerGenerator.ContainerFromItem(currentProfile);
                Check("profile menu retains default, rename and delete actions", AuditChildren(profileItem).OfType<Button>()
                    .Count(button => button.Name is "ProfileRowDefault" or "ProfileRowEdit" or "ProfileRowRemove") == 3);
                SaveMenu(profile, "profile-menu");
                RowButton(profileItem, "ProfileRowEdit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                profileItem = (ComboBoxItem)profile.ItemContainerGenerator.ContainerFromItem(currentProfile);
                var profileName = AuditChildren(profileItem).OfType<TextBox>().Single(box => box.Name == "ProfileRowNameBox");
                Check("profile settings still edit inside the menu", profileName.IsVisible
                    && AuditChildren(profileItem).OfType<TextBox>().Any(box => box.Name == "ProfileRowApplicationBox" && box.IsVisible));
                profileName.Text = "Studio profile"; Pump();
                Check("inline profile rename refreshes the closed name and tooltip", ClosedName(profile).Text == "Studio profile"
                    && profile.ToolTip as string == "Studio profile" && header.ActualHeight == 52);
                RowButton(profileItem, "ProfileRowDefault").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("default profile action remains functional", working.DefaultProfileId == currentProfile.Id);
                profile.IsDropDownOpen = false; Pump();

                page.SelectedItem = currentProfile.Pages[1]; Pump();
                Check("page switching updates the closed label", ClosedName(page).Text == "Tools");
                page.IsDropDownOpen = true; Pump();
                var currentPage = (VirtualDeckPage)page.SelectedItem;
                var pageItem = (ComboBoxItem)page.ItemContainerGenerator.ContainerFromItem(currentPage);
                SaveMenu(page, "page-menu");
                var editPage = AuditChildren(pageItem).OfType<Button>().Single(button => button.ToolTip as string == (string)editor.FindResource("VirtualDeck.RenamePage"));
                editPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                pageItem = (ComboBoxItem)page.ItemContainerGenerator.ContainerFromItem(currentPage);
                var pageName = AuditChildren(pageItem).OfType<TextBox>().Single(box => box.Name == "PageRowNameBox");
                pageName.Text = "Studio tools"; Pump();
                Check("inline page rename refreshes the closed label and tooltip", ClosedName(page).Text == "Studio tools"
                    && page.ToolTip as string == "Studio tools" && header.ActualHeight == 52);
                page.IsDropDownOpen = false; Pump();
                profile.SelectedItem = working.Profiles[1]; Pump();
                Check("profile switching updates both selectors", ClosedName(profile).Text == "Gaming" && ClosedName(page).Text == "Main");
                profile.SelectedItem = currentProfile; Pump();

                profile.IsDropDownOpen = true; Pump();
                profile.SelectedItem = profile.Items.OfType<ComboBoxItem>().Single(item => item.Tag as string == "new-profile"); Pump();
                Check("add profile still works from the menu", working.Profiles.Count == 3 && profile.SelectedItem is VirtualDeckProfile { Name: "Profile 3" });
                var addedProfile = (VirtualDeckProfile)profile.SelectedItem;
                profileItem = (ComboBoxItem)profile.ItemContainerGenerator.ContainerFromItem(addedProfile);
                RowButton(profileItem, "ProfileRowRemove").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("delete profile still works from the menu", working.Profiles.Count == 2 && !working.Profiles.Contains(addedProfile));
                profile.IsDropDownOpen = false; Pump(); profile.SelectedItem = currentProfile; Pump();
                int pageCount = currentProfile.Pages.Count;
                page.IsDropDownOpen = true; Pump();
                page.SelectedItem = page.Items.OfType<ComboBoxItem>().Single(item => item.Tag as string == "new-page"); Pump();
                Check("add page still works from the menu", currentProfile.Pages.Count == pageCount + 1);
                var addedPage = (VirtualDeckPage)page.SelectedItem;
                pageItem = (ComboBoxItem)page.ItemContainerGenerator.ContainerFromItem(addedPage);
                var removePage = AuditChildren(pageItem).OfType<Button>().Single(button => button.ToolTip as string == (string)editor.FindResource("Common.Remove"));
                removePage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("delete page still works from the menu", currentProfile.Pages.Count == pageCount && !currentProfile.Pages.Contains(addedPage));
                // Pages reorder by dragging a row's handle onto another row.
                var before = currentProfile.Pages.ToList();
                Pump();
                var firstRow = (ComboBoxItem)page.ItemContainerGenerator.ContainerFromItem(before[0]);
                Check("each page row has a drag handle", AuditChildren(firstRow).OfType<TextBlock>().Any(text => text.Name == "PageRowGrip"));
                typeof(VirtualDeckEditor).GetMethod("MovePage", flags)!.Invoke(editor, [before[1], before[0]]); Pump();
                Check("a page dropped on another takes its place", currentProfile.Pages[0] == before[1] && currentProfile.Pages[1] == before[0]
                    && page.Items.OfType<VirtualDeckPage>().SequenceEqual(currentProfile.Pages));
                typeof(VirtualDeckEditor).GetMethod("MovePage", flags)!.Invoke(editor, [before[1], before[0]]); Pump();
                Check("and moves back down the same way", currentProfile.Pages.SequenceEqual(before));
                page.IsDropDownOpen = false; Pump();

                // Long names stay available without widening the header.
                currentProfile.Name = new string('W', 80);
                ((VirtualDeckPage)page.SelectedItem).Name = new string('頁', 80);
                typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!.Invoke(editor, null); Pump();
                Check("long names remain accessible without shifting or overflowing the header", profile.ToolTip as string == currentProfile.Name
                    && page.ToolTip as string == ((VirtualDeckPage)page.SelectedItem).Name
                    && ClosedName(profile).TextTrimming == TextTrimming.CharacterEllipsis && drag.ActualWidth >= 200
                    && header.ActualHeight == 52 && !AuditChildren(profile).OfType<TextBox>().Any(box => box.IsVisible));
                SaveHeader("header-long-names");

                TextBlock ClosedName(ComboBox selector) => (TextBlock)selector.Template.FindName("SelectedName", selector);
                double Center(FrameworkElement element) => element.TranslatePoint(new Point(0, element.ActualHeight / 2), header).Y;
                Button RowButton(ComboBoxItem item, string name) => AuditChildren(item).OfType<Button>().Single(button => button.Name == name);
                void SaveHeader(string name)
                {
                    var bitmap = CaptureAuditElement(editor, width, 840);
                    SaveAuditBitmap(Path.Combine(output, $"{name}-{width}.png"), new CroppedBitmap(bitmap, new Int32Rect(1, 1, width - 2, 52)));
                }
                void SaveMenu(ComboBox selector, string name)
                {
                    var surface = (FrameworkElement)((Popup)selector.Template.FindName("PART_Popup", selector)).Child;
                    Check("selector menu is wide enough for its management controls", surface.ActualWidth >= 280);
                    SaveAuditBitmap(Path.Combine(output, $"{name}-{width}.png"), CaptureAuditElement(surface,
                        (int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight)));
                }
                void Check(string name, bool passed)
                {
                    if (!passed) throw new InvalidOperationException(name + $" (width {width})");
                    results.Add("PASS " + name + $" (width {width})");
                }
            }
            finally { editor.Close(); }
        }
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
    }
}
