using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using AutomationPortal.App.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Services;
using AutomationPortal.App.ViewModels;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Clicking a control never rebuilds the page: no refresh, scroll jump or focus loss. The real tile grid (the library's ItemsControl, the real
/// tile control, the same Sync that the library calls) is scrolled, then a tile is selected through the UI Automation SelectionItem pattern,
/// a shortcut is pinned and a run state flips: the scroll offset and every tile control instance stay as they were (an instance that is
/// replaced is a rebuild, and loses keyboard focus). No window is shown, no input is sent. The contracts below pin the code paths that
/// would rebuild.
/// </summary>
[Collection("Wpf application")]
public class ClickNeverRebuildsTests
{
    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Repo(), "src", "AutomationPortal.App" }.Concat(parts).ToArray()));

    private static void NewApp()
    {
        _ = typeof(AutomationPortal.App.Services.ThemeService).Assembly;
        _ = typeof(AutomationPortal.Editor.Motion).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Built once: the lazily loaded style dictionary resolves its colours from the dictionaries beside it, which only works for the instance it was loaded with.
        if (app.Resources.Contains("RowsAuditClickGrid")) return;
        var d = new ResourceDictionary();
        d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        d.MergedDictionaries.Add(new ControlsDictionary());
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.Light.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
        d["RowsAuditClickGrid"] = true;
        // The status marks read these through StaticResource from the lazily loaded style dictionary; give it the two colours directly so the lookup cannot depend on which other test ran first.
        d["DsCategoryGreenColor"] = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1A7F37");
        d["DsCategoryRedColor"] = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#C93434");
        d["FlowSuccessBrush"] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)d["DsCategoryGreenColor"]);
        d["FlowFailBrush"] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)d["DsCategoryRedColor"]);
        app.Resources = d;
        AutomationPortal.Editor.AppearanceTokens.Apply(app, new AppSettings());
        _ = app.TryFindResource("FlowSuccessBrush");
    }

    private sealed class Grid2
    {
        public ScrollViewer Scroll = null!;
        public ItemsControl List = null!;
        public ObservableCollection<object> Items = new();
        public Dictionary<Guid, ShortcutTileViewModel> Tiles = new();
        public List<Shortcut> Shortcuts = new();
        public List<string> Raised = new();

        public IEnumerable<ShortcutTile> Containers() =>
            Items.Select(i => List.ItemContainerGenerator.ContainerFromItem(i)).OfType<ContentPresenter>()
                 .Select(cp => VisualTreeHelper2.Find<ShortcutTile>(cp)).OfType<ShortcutTile>();

        public void Layout(Size size)
        {
            Scroll.Measure(size); Scroll.Arrange(new Rect(size)); Scroll.UpdateLayout();
        }
    }

    private static class VisualTreeHelper2
    {
        public static T? Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) return t;
                if (Find<T>(c) is { } deep) return deep;
            }
            return null;
        }
    }

    private static Grid2 NewGrid(int count)
    {
        NewApp();
        var g = new Grid2();
        var template = new DataTemplate(typeof(ShortcutTileViewModel)) { VisualTree = new FrameworkElementFactory(typeof(ShortcutTile)) };
        template.VisualTree.SetValue(FrameworkElement.WidthProperty, 138.0);
        template.VisualTree.SetValue(FrameworkElement.HeightProperty, 118.0);
        g.List = new ItemsControl { ItemsSource = g.Items, ItemTemplate = template, ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))) };
        g.Scroll = new ScrollViewer { Content = g.List, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        for (var i = 0; i < count; i++)
        {
            var s = new Shortcut { Id = Guid.NewGuid(), Name = "Shortcut " + i, Color = "mint" };
            g.Shortcuts.Add(s);
            var vm = new ShortcutTileViewModel(s, explicitActions: true);
            g.Tiles[s.Id] = vm;
            g.Items.Add(vm);
        }
        g.Layout(new Size(420, 260));
        return g;
    }

    /// <summary>What the library does on a change: keep every view model, update it in place, and Sync the same instances.</summary>
    private static void ReloadLikeTheLibrary(Grid2 g)
    {
        var desired = new List<object>();
        foreach (var s in g.Shortcuts) { g.Tiles[s.Id].Update(s); desired.Add(g.Tiles[s.Id]); }
        TileMotion.Sync(g.Items, desired);
    }

    [Fact]
    public void Selecting_a_tile_through_automation_and_pinning_keep_the_scroll_offset_and_every_tile_control()
    {
        SharedSta.Run(() =>
        {
            var g = NewGrid(40);
            Assert.True(g.Scroll.ScrollableHeight > 100, "the grid must scroll for this test to mean anything");
            g.Scroll.ScrollToVerticalOffset(g.Scroll.ScrollableHeight / 2);
            g.Layout(new Size(420, 260));
            var offset = g.Scroll.VerticalOffset;
            Assert.True(offset > 0);
            var before = g.Containers().ToList();
            Assert.NotEmpty(before);
            var target = g.Items.OfType<ShortcutTileViewModel>().Skip(12).First();
            var tile = g.Containers().First(t => ReferenceEquals(t.DataContext, target));

            // Select through the SelectionItem pattern (what a screen reader's "select" does), and mark it the way the library does.
            tile.SelectRequested += (_, vm) => { foreach (var t in g.Tiles.Values) t.IsSelected = ReferenceEquals(t, vm); };
            ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(tile.Button).GetPattern(PatternInterface.SelectionItem)!).Select();
            g.Layout(new Size(420, 260));
            Assert.True(target.IsSelected);
            Assert.Equal(offset, g.Scroll.VerticalOffset);

            // Pin it: the library updates the same view model and syncs the list.
            var shortcut = g.Shortcuts.First(s => s.Id == target.Id);
            shortcut.Pinned = true;
            ReloadLikeTheLibrary(g);
            g.Layout(new Size(420, 260));
            Assert.True(target.Pinned);

            // A run starts and ends on another tile.
            var other = g.Items.OfType<ShortcutTileViewModel>().Skip(13).First();
            other.State = TileRunState.Running;
            other.State = TileRunState.Succeeded;
            g.Layout(new Size(420, 260));

            Assert.Equal(offset, g.Scroll.VerticalOffset);
            var after = g.Containers().ToList();
            Assert.Equal(before.Count, after.Count);
            for (var i = 0; i < before.Count; i++)
                Assert.True(ReferenceEquals(before[i], after[i]), $"tile control {i} was replaced: a rebuild loses focus and scroll");
        });
    }

    [Fact]
    public void Sync_with_the_same_tiles_in_the_same_order_changes_nothing()
    {
        SharedSta.Run(() =>
        {
            var g = NewGrid(8);
            var changes = 0;
            g.Items.CollectionChanged += (_, _) => changes++;
            ReloadLikeTheLibrary(g);
            Assert.Equal(0, changes);
        });
    }

    // ---- the paths that would rebuild, pinned ------------------------------------------------------

    [Fact]
    public void The_library_never_resets_its_tile_list_on_a_click_and_nothing_asks_for_a_full_rebuild()
    {
        var code = Src("Pages", "LibraryPage.xaml.cs");
        // The list is bound once, to one collection.
        Assert.Equal(1, Regex.Matches(code, @"TileList\.ItemsSource\s*=").Count);
        // The only Clear() of the tile collection sits behind the explicit rebuild flag, and no caller sets it.
        Assert.Equal(1, Regex.Matches(code, @"_items\.Clear\(\)").Count);
        Assert.Contains("if (rebuild) _items.Clear();", code);
        foreach (var f in Directory.GetFiles(Path.Combine(Repo(), "src"), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("rebuild: true", File.ReadAllText(f));
        // Selecting a tile only flips IsSelected on the view models; it never reloads or navigates.
        var start = code.IndexOf("private void OnTileSelect", StringComparison.Ordinal);
        var body = code.Substring(start, code.IndexOf("\n    }", start, StringComparison.Ordinal) - start);
        Assert.DoesNotContain("Reload(", body);
        Assert.DoesNotContain("NavigateTo", body);
        Assert.DoesNotContain("Navigated(", body);
        // A library change reloads through Sync, which keeps the view models and the controls.
        Assert.Contains("TileMotion.Sync(_items, desired)", code);
        Assert.Contains("vm.Update(s)", code);
    }

    [Fact]
    public void The_launchpad_redraws_its_folder_chips_only_when_something_about_them_changed()
    {
        var code = Src("Pages", "LaunchpadPage.xaml.cs");
        var start = code.IndexOf("private void BuildFolderChips", StringComparison.Ordinal);
        var body = code.Substring(start, 700);
        Assert.Contains("if (sig == _chipSignature) return;", body);
        // A tile selection reaches the launchpad as a status refresh, not a re-navigation.
        var sel = code.Substring(code.IndexOf("private void OnSelectionChanged", StringComparison.Ordinal), 160);
        Assert.Contains("Refresh();", sel);
        Assert.DoesNotContain("NavigateTo", sel);
        // The status refresh sets text and the shelf marks in place.
        var refresh = code.Substring(code.IndexOf("private void Refresh()", StringComparison.Ordinal), 1200);
        Assert.DoesNotContain("Children.Clear", refresh);
        Assert.DoesNotContain("ItemsSource", refresh);
    }

    [Fact]
    public void Changing_an_appearance_setting_applies_live_without_navigating_or_reloading_the_page()
    {
        var code = Src("Pages", "SettingsPage.xaml.cs");
        var start = code.IndexOf("private void OnAppearanceChanged", StringComparison.Ordinal);
        var body = code.Substring(start, code.IndexOf("\n    }", start, StringComparison.Ordinal) - start);
        Assert.Contains("_host.Settings.Update(", body);
        Assert.DoesNotContain("NavigateTo", body);
        Assert.DoesNotContain("Reload(", body);
        Assert.DoesNotContain("Restart", body);
        // The tile size is a token the tiles read with DynamicResource, so the open grid resizes in place.
        var xaml = Src("Pages", "LibraryPage.xaml");
        Assert.Contains("Width=\"{DynamicResource DsTileWidth}\"", xaml);
    }

    /// <summary>
    /// The day stream used to throw its rows away and build them again on every refresh, and a refresh follows a switch click and every settings change, so the
    /// switch the user had just used was replaced (keyboard focus lost). The stream now patches its rows by key (<see cref="KeyedRows"/>): this runs the same
    /// sync the stream calls, with real panels, scroll viewer and switches, and checks that the clicked switch is the same control afterwards.
    /// </summary>
    [Fact]
    public void Toggling_an_automation_switch_in_the_day_stream_keeps_the_switch_control()
    {
        var code = Src("Controls", "DayStream.xaml.cs");
        Assert.DoesNotContain("EventRows.Children.Clear()", code);
        Assert.DoesNotContain("Rows.Children.Clear()", code);
        Assert.Contains("new KeyedRows(EventRows)", code);
        Assert.Contains("new KeyedRows(Rows)", code);

        SharedSta.Run(() =>
        {
            NewApp();
            var panel = new StackPanel();
            var scroll = new ScrollViewer { Content = panel, Height = 80, Width = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var rows = new KeyedRows(panel);
            var built = new Dictionary<string, int>();
            var enabled = new Dictionary<string, bool> { ["a"] = true, ["b"] = false, ["c"] = true, ["d"] = false };
            KeyedRow Row(string key) => new("event:" + key, "sentence " + key, () =>
            {
                built[key] = built.GetValueOrDefault(key) + 1;
                var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = enabled[key], Height = 36 };
                return new Grid { Height = 36, Tag = toggle, Children = { toggle } };
            }, el => { if (((Grid)el).Tag is Wpf.Ui.Controls.ToggleSwitch t && t.IsChecked != enabled[key]) t.IsChecked = enabled[key]; });
            void Layout() { scroll.Measure(new Size(300, 80)); scroll.Arrange(new Rect(0, 0, 300, 80)); scroll.UpdateLayout(); }

            rows.Sync(new object[] { Row("a"), Row("b"), Row("c"), Row("d") });
            Layout();
            scroll.ScrollToVerticalOffset(50);
            Layout();
            var offset = scroll.VerticalOffset;
            Assert.True(offset > 0);
            var rowA = rows.Get("event:a"); var rowD = rows.Get("event:d");
            var switchB = (Wpf.Ui.Controls.ToggleSwitch)((Grid)rows.Get("event:b")!).Tag;

            // The user flips switch b; the library changes and the stream refreshes: b's value follows, nothing is rebuilt, the scroll offset stays.
            switchB.IsChecked = true; enabled["b"] = true;
            rows.Sync(new object[] { Row("a"), Row("b"), Row("c"), Row("d") });
            Layout();
            Assert.Same(switchB, ((Grid)rows.Get("event:b")!).Tag);
            Assert.Same(switchB, ((Grid)panel.Children[1]).Tag);
            Assert.True(switchB.IsChecked);
            Assert.All(built.Values, n => Assert.Equal(1, n));
            Assert.Equal(offset, scroll.VerticalOffset);
            Assert.Equal(4, panel.Children.Count);

            // Another refresh with an unrelated change (a new row on top, one removed): the rows that stay are the same controls, in the new order.
            enabled["e"] = false;
            rows.Sync(new object[] { Row("e"), Row("a"), Row("b"), Row("d") });
            Layout();
            Assert.Equal(new[] { "event:a", "event:b", "event:d", "event:e" }, rows.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Same(rows.Get("event:e"), panel.Children[0]);
            Assert.Same(rowA, panel.Children[1]);
            Assert.Same(switchB, ((Grid)panel.Children[2]).Tag);
            Assert.Same(rowD, panel.Children[3]);
            Assert.Equal(1, built["e"]);
            Assert.Equal(1, built["a"]);
            Assert.Equal(1, built["d"]);
            Assert.Equal(4, panel.Children.Count);

            // A row whose own content changed is the one that is built again.
            var changed = new KeyedRow("event:a", "a new sentence", () => { built["a"]++; return new Grid { Height = 36, Tag = new Wpf.Ui.Controls.ToggleSwitch() }; });
            rows.Sync(new object[] { Row("e"), changed, Row("b"), Row("d") });
            Assert.Equal(2, built["a"]);
            Assert.Equal(1, built["b"]);
            Assert.Same(switchB, ((Grid)panel.Children[2]).Tag);
        });
    }

    [Fact]
    public void A_fixed_element_such_as_the_Now_line_keeps_its_place_between_the_rows_as_they_change()
    {
        SharedSta.Run(() =>
        {
            NewApp();
            var panel = new StackPanel();
            var rows = new KeyedRows(panel);
            var now = new Grid();
            KeyedRow Row(string key) => new(key, key, () => new Border());
            rows.Sync(new object[] { Row("run:1"), now, Row("next:1"), Row("next:2") });
            var run1 = rows.Get("run:1");
            var next1 = rows.Get("next:1");
            // next:1 became due: it crosses the line and is a different row (a run), the Now line stays the same element.
            rows.Sync(new object[] { Row("run:1"), Row("run:2"), now, Row("next:2") });
            Assert.Same(now, panel.Children[2]);
            Assert.Same(run1, panel.Children[0]);
            Assert.Equal(4, panel.Children.Count);
            Assert.DoesNotContain(next1, panel.Children.Cast<object>());
            rows.Sync(Array.Empty<object>());
            Assert.Empty(panel.Children);
        });
    }

    [Fact]
    public void The_known_day_stream_rebuild_sites_are_the_only_ones_in_the_launchpad_surfaces()
    {
        // Pins the audit: if a new Children.Clear() or Items.Clear() appears on a surface a click can reach, this fails and asks for a review.
        int Count(string file, string needle) => Regex.Matches(Src(file.Split('/')), Regex.Escape(needle)).Count;
        Assert.Equal(1, Count("Controls/DayStream.xaml.cs", ".Children.Clear()"));   // the rail's dots (decoration only); rows and event rows are patched by key
        Assert.Equal(1, Count("Pages/LaunchpadPage.xaml.cs", "FolderChips.Children.Clear()"));   // behind the signature guard
        Assert.Equal(2, Count("Controls/PeekCard.cs", ".Children.Clear()"));   // SetChildren (only when the set of buttons changes) and the steps (only when a new result arrives)
        Assert.Equal(0, Count("Pages/LibraryPage.xaml.cs", "StartHereItems.Children.Clear()"));   // the Start here row is patched by key
    }
}
