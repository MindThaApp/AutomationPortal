using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationPortal.App.Controls;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.ViewModels;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;
using Xunit.Abstractions;

namespace AutomationPortal.App.Tests;

/// <summary>
/// No input box, tile or label is clipped: the real tile control is laid out at 100 % and 150 % text size, in every tile size and every
/// language, and its name row, family chip, hotkey and Run/Edit buttons must all stay inside the card. The title bar strip is measured per
/// language against the width the navigation model reserves for it; the shelf pill, the folder chips and the day stream rows are checked
/// by their fitting rules (the pill measures itself at run time, the chips trim with an ellipsis, the stream wraps).
/// </summary>
[Collection("Wpf application")]
public class RenderedFitTests
{
    private readonly ITestOutputHelper _out;
    public RenderedFitTests(ITestOutputHelper output) => _out = output;

    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";
    private static readonly string[] Cultures = ["en", "ar", "de", "es", "fr", "hi", "id", "it", "ja", "ko", "nl", "pl", "pt-BR", "ru", "sv", "th", "tr", "vi", "zh-Hans", "zh-Hant"];

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    private static void NewApp(AppSettings settings)
    {
        _ = typeof(AutomationPortal.App.Services.ThemeService).Assembly;
        _ = typeof(AutomationPortal.Editor.Motion).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var d = new ResourceDictionary();
        d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        d.MergedDictionaries.Add(new ControlsDictionary());
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.Light.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
        app.Resources = d;
        AutomationPortal.Editor.AppearanceTokens.Apply(app, settings);
    }

    private static Rect Box(FrameworkElement e, FrameworkElement within) => new(e.TranslatePoint(new Point(0, 0), within), new Size(e.ActualWidth, e.ActualHeight));

    private static string CheckTile(string culture, TileSize size, int scale, string? hotkey)
    {
        var old = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            NewApp(new AppSettings { TextScale = scale, TileSize = size, TileLook = TileLook.Cards });
            var app = Application.Current!;
            var slot = new Size((double)app.Resources["DsTileWidth"], (double)app.Resources["DsTileHeight"]);
            var tile = new ShortcutTile
            {
                Width = slot.Width, Height = slot.Height,
                DataContext = new ShortcutTileViewModel(new Shortcut { Name = "Tidy downloads", Description = "Sorts the folder", Color = "mint", Hotkey = hotkey }, explicitActions: true),
            };
            for (var i = 0; i < 3; i++) { tile.Measure(slot); tile.Arrange(new Rect(slot)); tile.UpdateLayout(); }
            var card = new Rect(0, 0, slot.Width, slot.Height);
            var problems = new List<string>();
            var row = (FrameworkElement)tile.FindName("InfoRow");
            var chip = (FrameworkElement)tile.FindName("FamilyChip");
            var key = (FrameworkElement)tile.FindName("Keycap");
            if (row.ActualWidth > 0)
            {
                var rowBox = new Rect(0, 0, row.ActualWidth + 0.5, row.ActualHeight + 0.5);
                var c = Box(chip, row);
                if (chip.Visibility != Visibility.Visible || chip.ActualWidth < 8) problems.Add("family chip missing");
                if (!rowBox.Contains(c.TopLeft) || c.Right > rowBox.Right) problems.Add($"chip spills out of its row ({c.Left:0}..{c.Right:0} of {row.ActualWidth:0})");
                if (key.Visibility == Visibility.Visible)
                {
                    var k = Box(key, row);
                    if (k.Right > rowBox.Right + 0.5 || k.Left < -0.5) problems.Add($"hotkey spills out of its row ({k.Left:0}..{k.Right:0} of {row.ActualWidth:0})");
                    if (c.IntersectsWith(new Rect(k.X + 0.5, k.Y, Math.Max(0, k.Width - 1), k.Height))) problems.Add("chip and hotkey overlap");
                }
            }
            foreach (var name in new[] { "RunButton", "EditButton", "MoreButton" })
            {
                var b = (FrameworkElement)tile.FindName(name);
                if (b.ActualWidth <= 0) continue;
                var r = Box(b, tile);
                if (r.Left < -0.5 || r.Right > card.Right + 0.5) problems.Add($"{name} is outside the card ({r.Left:0}..{r.Right:0} of {slot.Width:0})");
            }
            var title = (FrameworkElement)tile.FindName("NameText");
            if (title.ActualWidth > 0 && Box(title, tile).Right > card.Right + 0.5) problems.Add("title runs past the card");
            return problems.Count == 0 ? "" : $"{culture} {size} {scale}%: {string.Join("; ", problems)}";
        }
        finally { CultureInfo.CurrentUICulture = old; }
    }

    private static readonly string[] LongTitles =
    {
        "Rename Photos by Date", "Organize Downloads", "Translate Clipboard", "Zip and Email Folder", "Copy as Plain Text", "Toggle Dark Mode", "Start My Workday",
        "Downloads-Ordner aufräumen und sortieren", "Reducir el tamaño de las imágenes", "Renommer les photos par date", "Rinomina le foto per data",
        "Foto's hernoemen op datum", "Zmień nazwy zdjęć według daty", "Renomear fotos por data", "Переименовать фото по дате", "Byt namn på foton efter datum",
    };

    /// <summary>
    /// A shortcut title is never cut where a second line would show it: the real tile is laid out at 100 % and 150 % in every tile size and every UI language
    /// with long titles in several languages, and the title box must be as tall as the title needs whenever that is two lines or fewer (an ellipsis only after
    /// two lines). Before: the default (medium) card allowed one title line, so "Rename Photos by Date" showed as "Rename Phot...".
    /// </summary>
    [Fact]
    public void A_tile_title_wraps_to_two_lines_and_is_cut_only_when_it_needs_more()
    {
        SharedSta.Run(() =>
        {
            var old = CultureInfo.CurrentUICulture;
            var bad = new List<string>();
            try
            {
                foreach (var culture in Cultures)
                    foreach (var scale in new[] { 100, 150 })
                        foreach (var size in new[] { TileSize.Medium, TileSize.Large })
                        {
                            CultureInfo.CurrentUICulture = new CultureInfo(culture);
                            NewApp(new AppSettings { TextScale = scale, TileSize = size, TileLook = TileLook.Cards });
                            var app = Application.Current!;
                            var slot = new Size((double)app.Resources["DsTileWidth"], (double)app.Resources["DsTileHeight"]);
                            foreach (var name in LongTitles)
                            {
                                var tile = new ShortcutTile
                                {
                                    Width = slot.Width, Height = slot.Height,
                                    // The real window rounds layout to whole pixels, which rounds a 36.4 px title box down to 36 and cut the second line; the test lays out the same way.
                                    UseLayoutRounding = true,
                                    DataContext = new ShortcutTileViewModel(new Shortcut { Name = name, Description = "Sorts the folder", Color = "mint" }, explicitActions: true),
                                };
                                for (var i = 0; i < 3; i++) { tile.Measure(slot); tile.Arrange(new Rect(slot)); tile.UpdateLayout(); }
                                var title = (TextBlock)tile.FindName("NameText");
                                var natural = new TextBlock
                                {
                                    Text = name, FontFamily = title.FontFamily, FontSize = title.FontSize, FontWeight = title.FontWeight, TextWrapping = TextWrapping.Wrap,
                                    LineHeight = title.LineHeight, LineStackingStrategy = title.LineStackingStrategy,
                                };
                                // The room the title really has: the card's inner width (the chip row spans the same columns), not the width the laid-out text happens to take.
                                var room = ((FrameworkElement)tile.FindName("InfoRow")).ActualWidth;
                                natural.Measure(new Size(room > 0 ? room : title.ActualWidth, double.PositiveInfinity));
                                var lines = Math.Round(natural.DesiredSize.Height / title.LineHeight);
                                if (lines <= 2 && title.ActualHeight + 0.5 < natural.DesiredSize.Height)
                                    bad.Add($"{culture} {size} {scale}%: \"{name}\" needs {lines} line(s) ({natural.DesiredSize.Height:0.#} px) but its box is {title.ActualHeight:0.#} px");
                                var info = (FrameworkElement)tile.FindName("InfoRow");
                                var stack = (FrameworkElement)tile.FindName("NameStack");
                                if (info.ActualWidth > 0 && Box(stack, tile).Bottom > Box(info, tile).Top + 0.5)
                                    bad.Add($"{culture} {size} {scale}%: \"{name}\" (with the effect pill) runs into the chip row");
                            }
                        }
            }
            finally { CultureInfo.CurrentUICulture = old; }
            Assert.True(bad.Count == 0, string.Join("\n", bad.Take(25)));
        });
    }

    private static string QuickPanelXaml() => File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Shell", "QuickPanelWindow.xaml"));

    /// <summary>One attribute of the Quick Panel's tile element, read from the window's own XAML (a number, or the token a DynamicResource names).</summary>
    private static double QuickTileAttribute(string xaml, string attribute)
    {
        var tag = Regex.Match(xaml, @"<ctl:ShortcutTile\b[^>]*>").Value;
        var m = Regex.Match(tag, @"\s" + attribute + "=\"([^\"]+)\"");
        Assert.True(m.Success, $"the Quick Panel tile has no {attribute}");
        var value = m.Groups[1].Value;
        var token = Regex.Match(value, @"^\{DynamicResource (\w+)\}$");
        return token.Success ? (double)Application.Current!.Resources[token.Groups[1].Value] : double.Parse(value, CultureInfo.InvariantCulture);
    }

    /// <summary>The tile dictionaries the Quick Panel's item list merges (none in the old XAML), so the test lays the tile out under the same resources the window gives it.</summary>
    private static List<ResourceDictionary> QuickPanelTileResources(string xaml)
    {
        var list = new List<ResourceDictionary>();
        foreach (Match m in Regex.Matches(xaml, "<ResourceDictionary Source=\"(pack://[^\"]+)\""))
            list.Add(new ResourceDictionary { Source = new Uri(m.Groups[1].Value, UriKind.Absolute) });
        return list;
    }

    /// <summary>
    /// A Quick Panel tile name is never cut where a second line would show it ("Organize Downloads", "Copy as Plain Text"): the real tile is laid out at the size the
    /// Quick Panel window gives it (read from its XAML), with whole-pixel layout rounding as in the window, at 100 % and 150 % text in every UI language, in every tile
    /// size and look the person can pick, with 16 long titles. The title box must be as tall as the title needs whenever that is two lines or fewer.
    /// Before: the tile was a fixed 144 x 108, which left room for one and a bit lines under the icon, so the second line was cut in half.
    /// </summary>
    [Fact]
    public void The_quick_panel_tile_shows_every_name_that_fits_in_two_lines_in_every_language_size_and_look()
    {
        SharedSta.Run(() =>
        {
            var old = CultureInfo.CurrentUICulture;
            var bad = new List<string>();
            var tiles = 0;
            var xaml = QuickPanelXaml();
            try
            {
                foreach (var culture in Cultures)
                    foreach (var scale in new[] { 100, 150 })
                        foreach (var (size, look) in new[] { (TileSize.Medium, TileLook.Cards), (TileSize.Large, TileLook.Cards), (TileSize.Small, TileLook.Cards), (TileSize.Medium, TileLook.Compact), (TileSize.Large, TileLook.Compact) })
                        {
                            CultureInfo.CurrentUICulture = new CultureInfo(culture);
                            NewApp(new AppSettings { TextScale = scale, TileSize = size, TileLook = look });
                            var slot = new Size(QuickTileAttribute(xaml, "Width"), QuickTileAttribute(xaml, "Height"));
                            foreach (var name in LongTitles)
                            {
                                var tile = new ShortcutTile { Width = slot.Width, Height = slot.Height, ShowMoreButton = false, UseLayoutRounding = true, DataContext = new ShortcutTileViewModel(new Shortcut { Name = name, Color = "mint" }) };
                                var host = new ContentControl { Content = tile };
                                foreach (var d in QuickPanelTileResources(xaml)) host.Resources.MergedDictionaries.Add(d);
                                var hostSize = new Size(slot.Width + 40, slot.Height + 40);
                                for (var i = 0; i < 3; i++) { host.Measure(hostSize); host.Arrange(new Rect(hostSize)); host.UpdateLayout(); }
                                tiles++;
                                var title = (TextBlock)tile.FindName("NameText");
                                var natural = new TextBlock
                                {
                                    Text = name, FontFamily = title.FontFamily, FontSize = title.FontSize, FontWeight = title.FontWeight, TextWrapping = TextWrapping.Wrap,
                                    LineHeight = title.LineHeight, LineStackingStrategy = title.LineStackingStrategy,
                                };
                                // The room the title really has: the card's inner width (the title spans the tile's columns), not the width the laid-out text happens to take.
                                var stack = (FrameworkElement)tile.FindName("NameStack");
                                var room = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(stack).Width - stack.Margin.Left - stack.Margin.Right;
                                natural.Measure(new Size(room, double.PositiveInfinity));
                                var lines = Math.Round(natural.DesiredSize.Height / title.LineHeight);
                                // The row the tile leaves for the name: a name taller than its row is cut by the layout clip even though its own box is tall enough.
                                var rowRoom = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(stack).Height - stack.Margin.Top - stack.Margin.Bottom;
                                // The name has the width of the card, not the thin column left beside the icon (the compact look squeezes it into a few letters at the tile's width).
                                if (room < slot.Width * 0.6)
                                    bad.Add($"{culture} {size}/{look} {scale}%: \"{name}\" gets only {room:0.#} px of the {slot.Width:0.#} px tile (name beside the icon)");
                                else if (lines <= 2 && (title.ActualHeight + 0.5 < natural.DesiredSize.Height || stack.ActualHeight > rowRoom + 0.5))
                                    bad.Add($"{culture} {size}/{look} {scale}%: \"{name}\" needs {lines} line(s) ({natural.DesiredSize.Height:0.#} px); its box is {title.ActualHeight:0.#} px and the tile leaves {rowRoom:0.#} px for it (tile {slot.Width:0.#} x {slot.Height:0.#})");
                            }
                        }
            }
            finally { CultureInfo.CurrentUICulture = old; }
            _out.WriteLine($"{tiles} Quick Panel tiles laid out, {bad.Count} problems");
            // One line per tile size, look and text size (how many tiles are cut, and one example), so the report shows the whole spread, not 25 copies of the first.
            var spread = bad.GroupBy(b => b[(b.IndexOf(' ') + 1)..b.IndexOf(':')]).Select(g => $"{g.Key}: {g.Count()} tiles cut, e.g. {g.First()}");
            Assert.True(bad.Count == 0, $"{bad.Count} of {tiles} tiles are cut:\n" + string.Join("\n", spread));
        });
    }

    [Theory]
    [InlineData(100, null)]
    [InlineData(100, "Ctrl+Alt+Shift+F12")]
    [InlineData(150, null)]
    [InlineData(150, "Ctrl+Alt+Shift+F12")]
    public void The_tile_keeps_name_family_chip_and_hotkey_inside_the_card_in_every_size_and_language(int scale, string? hotkey)
    {
        SharedSta.Run(() =>
        {
            var bad = new List<string>();
            foreach (var size in Enum.GetValues<TileSize>())
                foreach (var culture in Cultures)
                    if (CheckTile(culture, size, scale, hotkey) is { Length: > 0 } p) bad.Add(p);
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        });
    }

    // ---- title bar strip ---------------------------------------------------------------------

    /// <summary>The strip's real buttons are measured (icon, gap, label, padding, border, margin), so the width the model plans with is the width WPF gives them.</summary>
    [Fact]
    public void The_strip_width_the_model_plans_with_matches_a_real_labelled_button()
    {
        SharedSta.Run(() =>
        {
            NewApp(new AppSettings());
            foreach (var label in new[] { "Automations", "Run history", "Settings" })
            {
                var button = new Wpf.Ui.Controls.Button { Content = label, Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Settings24), Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent, Margin = new Thickness(0, 0, 2, 0), FontSize = NavStripFit.FontSize };
                button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var real = button.DesiredSize.Width + 2;   // the left margin the title bar adds beside the 2 px on the right
                var planned = NavStripFit.ButtonWidth(label);
                _out.WriteLine($"{label}: real {real:0.0}, planned {planned:0.0}");
                Assert.InRange(planned, real - 8, real + 8);
            }
        });
    }

    /// <summary>
    /// The title bar strip in every language: wherever the model shows labels, the three labelled buttons (and the trial chip when it shows) plus the title chrome
    /// and the ask bar fit the window and leave the ask bar a usable width; where they would not, the strip is icons only. English keeps its labels at 1100 px.
    /// Before: the model reserved a flat 360 px, but de, es, fr, it, nl, pl, pt-BR, ru and sv need 430 to 480 px, so the strip crowded the ask bar.
    /// </summary>
    [Fact]
    public void The_title_bar_strip_fits_in_every_language_at_every_width_and_drops_labels_where_it_cannot()
    {
        SharedSta.Run(() =>
        {
            var old = CultureInfo.CurrentUICulture;
            var bad = new List<string>();
            try
            {
                foreach (var culture in Cultures)
                {
                    CultureInfo.CurrentUICulture = new CultureInfo(culture);
                    var labels = NavStripFit.LabelsWidth();
                    var firstLabelled = double.NaN;
                    foreach (var window in new double[] { 1100, 1105, 1120, 1150, 1200, 1280, 1366, 1440, 1600, 1920, 2560 })
                        foreach (var trial in new int?[] { null, 3 })
                        {
                            var m = NavigationStateModel.Evaluate(new NavInput(AppPage.Library, null, [], window, trial, labels));
                            if (m.Layout != NavStripLayout.Labels) { Assert.All(m.Buttons.Where(b => b.Shown), b => Assert.False(b.ShowLabel)); continue; }
                            if (double.IsNaN(firstLabelled) && trial is null) firstLabelled = window;
                            var used = NavigationStateModel.TitleChrome + labels + (m.TrialShown ? NavigationStateModel.TrialLabelWidth : 0) + m.SearchWidth;
                            if (used > window + 0.5) bad.Add($"{culture} @{window}{(trial is null ? "" : " + trial")}: needs {used:0} of {window:0}");
                            if (m.SearchWidth < NavigationStateModel.MinSearchWithLabels) bad.Add($"{culture} @{window}: ask bar only {m.SearchWidth:0}");
                        }
                    _out.WriteLine($"{culture}: labels need {labels:0}, shown from {firstLabelled:0}");
                }
                CultureInfo.CurrentUICulture = new CultureInfo("en");
                Assert.Equal(NavStripLayout.Labels, NavigationStateModel.Evaluate(new NavInput(AppPage.Library, null, [], 1100, null, NavStripFit.LabelsWidth())).Layout);
            }
            finally { CultureInfo.CurrentUICulture = old; }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        });
    }

    // ---- shelf pill, folder chips, day stream rows ------------------------------------------------

    [Fact]
    public void The_shelf_pill_measures_itself_and_drops_labels_to_icons_so_no_name_is_cut_mid_word()
    {
        var page = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml.cs"));
        Assert.Contains("ShelfPillFit.Fit(", page);
        Assert.Contains("ShelfPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity))", page);
        // Hidden labels stay reachable: every chip carries its name as the automation name and a tooltip.
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml"));
        foreach (var chip in new[] { "PinnedShelf", "AllShelf", "SnippetsShelf", "GalleryShelf" })
        {
            var at = xaml.IndexOf($"x:Name=\"{chip}\"", StringComparison.Ordinal);
            Assert.True(at > 0, chip);
            var tag = xaml.Substring(at, xaml.IndexOf('>', at) - at);
            Assert.Contains("AutomationProperties.Name", tag);
            Assert.Contains("ToolTip", tag);
        }
    }

    [Fact]
    public void The_day_stream_rows_wrap_instead_of_trimming()
    {
        var code = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Controls", "DayStream.xaml.cs"));
        Assert.DoesNotContain("TextTrimming", code);
        Assert.DoesNotContain("TextWrapping.NoWrap", code);
        Assert.Contains("TextWrapping = TextWrapping.Wrap", code);
    }

    // ---- Settings > Appearance choice boxes ------------------------------------------------------

    private static readonly string[] ChoiceKeys = { "SettingsPage_Mica", "SettingsPage_Acrylic", "SettingsPage_CornersRounded", "SettingsPage_DensityStandard", "SettingsPage_MotionFollow", "SettingsPage_TileCards" };

    /// <summary>Lays out one choice box at the given width and reports how its selected text fits ("" when it does).</summary>
    private static string CheckChoice(string text, double boxWidth, bool styled)
    {
        var box = new ComboBox { Width = boxWidth, FontSize = (double)Application.Current!.Resources["DsFontSizeBody"] };
        if (styled) box.SetResourceReference(FrameworkElement.StyleProperty, "ChoiceBox");
        box.Items.Add(new ComboBoxItem { Content = text });
        box.SelectedIndex = 0;
        var host = new Grid { Width = boxWidth, Height = 400 };
        host.Children.Add(box);
        var size = new Size(boxWidth, 400);
        for (var i = 0; i < 3; i++) { host.Measure(size); host.Arrange(new Rect(size)); host.UpdateLayout(); }
        var tb = Descendants(box).OfType<TextBlock>().FirstOrDefault(t => t.Text == text);
        if (tb is null) return "selected text not found";
        var site = (FrameworkElement)VisualTreeHelper.GetParent(tb);
        while (site is not ContentPresenter) site = (FrameworkElement)VisualTreeHelper.GetParent(site);
        var problems = new List<string>();
        if (tb.ActualWidth > site.ActualWidth + 0.5) problems.Add($"text is {tb.ActualWidth:0} px wide in a {site.ActualWidth:0} px area (clipped)");
        if (Box(tb, box).Bottom > box.ActualHeight + 0.5) problems.Add("text runs below the box");
        if (!Equals(tb.ToolTip, text)) problems.Add("no tooltip with the full text");
        return string.Join("; ", problems);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    /// <summary>
    /// The Appearance choice boxes ("Mica (soft, default)" and the others) show their whole text, wrapped when the box is narrow, with the full text as the tooltip,
    /// at 100 % and 150 % text, in a 480 px window (the card gives the box about 150 px) and an 860 px one (220 px), in every shipped language.
    /// Before: the text was one line cut at the box edge ("Mica (soft, defau"); the same check on an unstyled box (below) reports exactly that.
    /// </summary>
    [Theory]
    [InlineData(100, 150)]
    [InlineData(150, 150)]
    [InlineData(100, 220)]
    [InlineData(150, 220)]
    public void The_appearance_choice_boxes_wrap_their_text_and_carry_it_as_a_tooltip(int scale, int boxWidth)
    {
        SharedSta.Run(() =>
        {
            var old = CultureInfo.CurrentUICulture;
            var bad = new List<string>();
            try
            {
                foreach (var culture in Cultures)
                {
                    CultureInfo.CurrentUICulture = new CultureInfo(culture);
                    NewApp(new AppSettings { TextScale = scale });
                    foreach (var key in ChoiceKeys)
                        if (CheckChoice(Strings.Get(key), boxWidth, styled: true) is { Length: > 0 } p) bad.Add($"{culture} {key} {scale}% @{boxWidth}: {p}");
                }
            }
            finally { CultureInfo.CurrentUICulture = old; }
            Assert.True(bad.Count == 0, string.Join("\n", bad.Take(25)));
        });
    }

    [Fact]
    public void The_fit_check_catches_the_old_one_line_box_and_the_settings_page_uses_the_wrapping_style()
    {
        SharedSta.Run(() =>
        {
            NewApp(new AppSettings());
            var clipped = CheckChoice("Mica (soft, default)", 150, styled: false);
            _out.WriteLine("unstyled box: " + clipped);
            Assert.Contains("clipped", clipped);
        });
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml"));
        foreach (var name in new[] { "ThemeBox", "AccentBox", "MaterialBox", "CornerBox", "DensityBox", "MotionBox", "TileLookBox", "TileSizeBox", "TileColourBox", "TextSizeBox" })
        {
            var at = xaml.IndexOf($"<ComboBox x:Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(at > 0, name);
            Assert.Contains("Style=\"{DynamicResource ChoiceBox}\"", xaml.Substring(at, xaml.IndexOf('>', at) - at));
        }
    }
}
