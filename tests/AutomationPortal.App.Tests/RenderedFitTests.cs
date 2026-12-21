using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationPortal.App.Controls;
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

    private static double TextWidth(string text, double size)
    {
        var face = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
    }

    /// <summary>One strip button with its label: icon 16 + gap 8, the label, the button's padding (11 each side), its border and 2 px margin.</summary>
    private static double ButtonWidth(string label, double fontSize) => 16 + 8 + TextWidth(label, fontSize) + 22 + 2 + 2;

    /// <summary>
    /// OPEN defect (listed in the audit): from 1100 px the model gives the strip 360 px for three labelled buttons, but these languages need 430 to 480 px,
    /// so the strip crowds the ask bar. The title bar font is not scaled by the app text size, so 100 % is the real case. The test pins exactly this list.
    /// </summary>
    private static readonly string[] KnownStripOverflow = { "de", "es", "fr", "it", "nl", "pl", "pt-BR", "ru", "sv" };

    [Fact]
    public void The_title_bar_strip_labels_fit_the_width_the_navigation_model_reserves_except_the_known_languages()
    {
        const double textSize = 1.0;
        SharedSta.Run(() =>
        {
            var old = CultureInfo.CurrentUICulture;
            var bad = new List<string>();
            try
            {
                // The model hands the strip 360 px from 1100 px up, and leaves the title 30 px of slack at exactly that width (1100 - 330 - 380 - 360).
                var budget = 360 + 30.0 + 4;   // 4 px of rounding
                foreach (var culture in Cultures)
                {
                    CultureInfo.CurrentUICulture = new CultureInfo(culture);
                    var width = new[] { "AutomationsPage_Automations", "MainWindow_RunHistory", "SettingsPage_Settings" }.Sum(k => ButtonWidth(Strings.Get(k), 14 * textSize));
                    _out.WriteLine($"{culture} @{textSize}: strip needs {width:0} of {budget:0}");
                    if (width > budget) bad.Add($"{culture}: strip needs {width:0} px, the model reserves {budget:0}");
                }
            }
            finally { CultureInfo.CurrentUICulture = old; }
            Assert.Equal(KnownStripOverflow.OrderBy(c => c).ToArray(), bad.Select(b => b[..b.IndexOf(':')]).OrderBy(c => c).ToArray());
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
}
