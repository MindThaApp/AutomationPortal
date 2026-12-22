using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Pages;
using AutomationPortal.Core;
using AutomationPortal.Core.Shell;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using TextBox = System.Windows.Controls.TextBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using Path = System.IO.Path;

namespace AutomationPortal.App.Services;

/// <summary>
/// Check runs only (--contrast-check): draws every page, menu and dialog, takes the real pixels of each visible text and icon
/// and writes contrast.txt into the data folder. It repeats this after live theme switches. The run ends with one line,
/// "CONTRAST PASS" or "CONTRAST FAIL".
/// </summary>
public sealed class ContrastCheck
{
    private const double Scale = 2;

    private readonly AppHost _host;
    private readonly MainWindow _window;
    private readonly List<string> _failures = [];
    private readonly List<string> _notes = [];
    private readonly HashSet<string> _seen = [];
    private string _pictures = "";
    private int _pictureCount;
    private int _checked;
    private int _disabled;
    private int _clipped;
    private int _gradient;
    private string _stage = "";
    private bool _dark;
    private Guid? _folderId;
    private string? _historyRunId;
    private Guid? _firstShortcutId;

    private uint Base => _dark ? 0x202020u : 0xF3F3F3u;

    public ContrastCheck(AppHost host, MainWindow window)
    {
        _host = host;
        _window = window;
    }

    public async Task RunAsync(string folder)
    {
        var report = Path.Combine(folder, "contrast.txt");
        _pictures = Directory.CreateDirectory(Path.Combine(folder, "contrast-pictures")).FullName;
        var imitatedWindows = ContrastCheckArgs.WindowsTheme(Environment.GetCommandLineArgs(), folder);
        try
        {
            await WaitForLoadedAsync(_window);
            Seed();

            var startTheme = _host.Settings.Current.Theme switch
            {
                ThemeSetting.Light => ThemeSetting.Light,
                ThemeSetting.Dark => ThemeSetting.Dark,
                _ => _host.Theme.Effective == ApplicationTheme.Dark ? ThemeSetting.Dark : ThemeSetting.Light,
            };
            var other = startTheme == ThemeSetting.Dark ? ThemeSetting.Light : ThemeSetting.Dark;

            await StageAsync("start", startTheme);
            await ApplyThemeAsync(other);
            await StageAsync("live theme", other);
            await ApplyThemeAsync(startTheme);
            await StageAsync("live back", startTheme);
        }
        catch (Exception ex)
        {
            _failures.Add("CHECK STOPPED: " + ex);
        }

        var lines = new List<string> { "windows=" + (imitatedWindows ?? (_host.Theme.Effective == ApplicationTheme.Dark ? "dark" : "light")) };
        lines.AddRange(_failures);
        lines.AddRange(_notes);
        lines.Add(string.Create(CultureInfo.InvariantCulture, $"checked={_checked} failed={_failures.Count} disabled={_disabled} outOfView={_clipped} gradient={_gradient}"));
        lines.Add(_failures.Count == 0 && _checked > 0 ? "CONTRAST PASS" : "CONTRAST FAIL");
        var part = report + ".part";
        await File.WriteAllLinesAsync(part, lines);
        File.Move(part, report, overwrite: true);
    }

    private static void RetryIo(Action action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 8 && ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50 * (attempt + 1));
            }
        }
    }

    private void Seed()
    {
        if (_host.Library.All.Count == 0)
        {
            var items = _host.GallerySections().SelectMany(s => s.Items).Take(8).ToList();
            var saved = new List<Shortcut>();
            for (var i = 0; i < items.Count; i++)
            {
                var s = items[i].Shortcut.Clone();
                s.Id = Guid.NewGuid();
                s.Pinned = i < 4;
                s.Hotkey = i == 0 ? "Ctrl+Alt+G" : i == 1 ? "Ctrl+Alt+W" : null;
                s.SortOrder = i;
                RetryIo(() => _host.Library.Save(s));
                saved.Add(s);
            }

            if (saved.Count > 0)
            {
                var work = new ShortcutFolder { Name = "Work", Icon = "Briefcase24", SortOrder = 0 };
                var photos = new ShortcutFolder { Name = "Photos", Icon = "Image24", SortOrder = 1 };
                RetryIo(() => _host.Library.SaveFolder(work));
                RetryIo(() => _host.Library.SaveFolder(photos));
                foreach (var s in saved.Take(2))
                {
                    s.FolderId = work.Id;
                    RetryIo(() => _host.Library.Save(s));
                }
                _folderId = work.Id;
                _firstShortcutId = saved[0].Id;

                RetryIo(() => _host.Library.SaveAutomation(new Automation
                {
                    ShortcutId = saved[0].Id,
                    Trigger = new TriggerInstance
                    {
                        TriggerId = "time.daily",
                        Parameters = { ["time"] = ParamValue.Time("08:30"), ["days"] = ParamValue.List(["mon", "tue", "wed", "thu", "fri"]) }
                    }
                }));
                if (saved.Count > 1)
                {
                    RetryIo(() => _host.Library.SaveAutomation(new Automation
                    {
                        ShortcutId = saved[1].Id,
                        Enabled = false,
                        Trigger = new TriggerInstance { TriggerId = "time.interval", Parameters = { ["every"] = ParamValue.Text("90") } }
                    }));
                }

                var history = _host.History;
                var now = DateTimeOffset.Now;
                var steps1 = saved[0].Actions.Select(a => new StepLog { Uid = a.Uid, ActionId = a.ActionId, Title = "", DurationMs = 600, OutputPreview = "Done" }).ToList();
                history.Add(new RunRecord
                {
                    RunId = "run-demo-1",
                    ShortcutId = saved[0].Id,
                    ShortcutName = saved[0].Name,
                    Source = RunSource.Automation,
                    Started = now.AddHours(-2),
                    DurationMs = 1200,
                    Status = RunStatus.Succeeded,
                    OutputPreview = "Done",
                    Steps = steps1,
                });
                if (saved.Count > 1)
                {
                    var steps2 = saved[1].Actions.Select((a, idx) => new StepLog
                    {
                        Uid = a.Uid,
                        ActionId = a.ActionId,
                        Title = "",
                        DurationMs = 300,
                        OutputPreview = idx == saved[1].Actions.Count - 1 ? "" : "Done",
                        Error = idx == saved[1].Actions.Count - 1 ? "The folder couldn't be found." : null,
                    }).ToList();
                    history.Add(new RunRecord
                    {
                        RunId = "run-demo-2",
                        ShortcutId = saved[1].Id,
                        ShortcutName = saved[1].Name,
                        Source = RunSource.Library,
                        Started = now.AddHours(-5),
                        DurationMs = 600,
                        Status = RunStatus.Failed,
                        ErrorMessage = "The folder couldn't be found.",
                        FailedStepUid = steps2.LastOrDefault()?.Uid,
                        Steps = steps2,
                    });
                }
                _historyRunId = "run-demo-1";
            }

            RetryIo(() => _host.Library.SaveSnippet(new Snippet { Abbreviation = ";sig", Text = "Best regards,\nAlex Morgan" }));
            RetryIo(() => _host.Library.SaveSnippet(new Snippet { Abbreviation = ";date", Text = "{date}" }));
        }
        else
        {
            _folderId ??= _host.Library.Folders.FirstOrDefault()?.Id;
            _firstShortcutId ??= _host.Library.All.FirstOrDefault()?.Id;
            _historyRunId ??= _host.History.Query().FirstOrDefault()?.RunId;
        }
    }

    private async Task ApplyThemeAsync(ThemeSetting theme)
    {
        _host.Settings.Update(s => s.Theme = theme);
        await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(350);
    }

    private async Task StageAsync(string name, ThemeSetting theme)
    {
        _dark = theme == ThemeSetting.Dark;
        _stage = $"{name}/{theme}";

        var pages = new List<(string Name, NavTarget Target)>
        {
            ("library", new NavTarget(AppPage.Library)),
            ("pinned", new NavTarget(AppPage.Pinned)),
        };
        if (_folderId is { } fid)
            pages.Add(("folder", new NavTarget(AppPage.Folder, fid)));
        pages.Add(("snippets", new NavTarget(AppPage.Snippets)));
        pages.Add(("gallery", new NavTarget(AppPage.Gallery)));
        pages.Add(("automations", new NavTarget(AppPage.Automations)));
        pages.Add(("history", new NavTarget(AppPage.History, Item: _historyRunId)));
        pages.Add(("settings", new NavTarget(AppPage.Settings)));

        foreach (var (pageName, target) in pages)
        {
            try
            {
                _window.NavigateTo(target);
            }
            catch (Exception ex)
            {
                _failures.Add($"FAIL {_stage} {pageName}: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
                continue;
            }

            await CheckWindowAsync(pageName, _window);
        }

        await CheckPopupsAsync();
    }

    private async Task CheckPopupsAsync()
    {
        var entries = new List<(string Name, Action Open)>
        {
            ("palette", () => _window.OpenPalette()),
            ("quickrun", () => _host.ShowQuickRun()),
            ("panel", () => _host.ShowQuickPanel(false)),
            ("tour", () => _host.ShowTour(_window)),
            ("whatsnew", () => _host.ShowWhatsNew()),
            ("wizard", () => _ = AutomationWizardWindow.ShowAsync(_host, _window)),
            ("welcome", () =>
            {
                var w = new WelcomeWindow(_host);
                _ = w.ShowAsync(_window);
            }),
        };
        if (_firstShortcutId is { } sid)
            entries.Add(("editor", () => _host.EditorLauncher.Open(sid)));

        foreach (var (name, open) in entries)
        {
            var beforeVisible = Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).ToHashSet();
            try
            {
                open();
            }
            catch (Exception ex)
            {
                _failures.Add($"FAIL {_stage} {name}: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
                continue;
            }

            var target = await WaitForPopupWindowAsync(beforeVisible, TimeSpan.FromSeconds(3));
            if (target is null)
            {
                _failures.Add($"FAIL {_stage} {name}: did not open");
                continue;
            }

            try
            {
                await CheckWindowAsync(name, target);
            }
            finally
            {
                ClosePopupWindow(target);
                await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(250);
            }
        }
    }

    private async Task<Window?> WaitForPopupWindowAsync(HashSet<Window> beforeVisible, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var hit = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => !ReferenceEquals(w, _window) && w.IsVisible && !beforeVisible.Contains(w) && w.ActualWidth > 0 && w.ActualHeight > 0);
            if (hit is not null) return hit;
            await Task.Delay(60);
        }
        return null;
    }

    private static void ClosePopupWindow(Window target)
    {
        try
        {
            if (target is Portal.Shell.Flyouts.LightDismissWindow ldw)
                ldw.HideFlyout(Portal.Shell.Flyouts.FlyoutDismissReason.ProgrammaticHide);
            else
                target.Close();
        }
        catch { }
    }

    private static async Task WaitForLoadedAsync(Window window)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && (!window.IsLoaded || !window.IsVisible || window.ActualWidth <= 0 || window.ActualHeight <= 0))
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(50);
        }
    }

    private async Task CheckWindowAsync(string page, Window target)
    {
        await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(350);
        target.UpdateLayout();
        var top = TopVisual(target);
        if (top is null || top.ActualWidth <= 0 || top.ActualHeight <= 0)
        {
            _failures.Add($"FAIL {_stage} {page}: empty layout");
            return;
        }
        await CheckTreeAsync(page, top);
    }

    private static FrameworkElement? TopVisual(Window window)
    {
        if (VisualTreeHelper.GetChildrenCount(window) > 0 && VisualTreeHelper.GetChild(window, 0) is FrameworkElement root)
            return root;
        return window.Content as FrameworkElement;
    }

    private sealed record Spot(FrameworkElement Element, FrameworkElement Surface, Rect Box, string Name, double Minimum, bool Enabled, bool JudgeSurface, bool OnGradient);

    private async Task CheckTreeAsync(string page, FrameworkElement top)
    {
        var spots = new List<Spot>();
        Collect(top, top, new Rect(0, 0, top.ActualWidth, top.ActualHeight), enabled: true, ownScroll: false, judge: true, onGradient: IsGradientNode(top), spots);
        foreach (var group in spots.GroupBy(s => s.Surface))
        {
            var surface = group.Key;
            var sw = surface.ActualWidth;
            var sh = surface.ActualHeight;
            if (sw < 1 || sh < 1) continue;

            var pw = Math.Max(1, (int)Math.Ceiling(sw * Scale));
            var ph = Math.Max(1, (int)Math.Ceiling(sh * Scale));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Colour(0xFF000000 | Base)), null, new Rect(0, 0, sw, sh));
                var bounds = VisualTreeHelper.GetDescendantBounds(surface);
                var target = bounds.IsEmpty ? new Rect(0, 0, sw, sh) : bounds;
                var vb = new VisualBrush(surface)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                };
                dc.DrawRectangle(vb, null, target);
            }

            var bitmap = new RenderTargetBitmap(pw, ph, 96.0 * Scale, 96.0 * Scale, PixelFormats.Pbgra32);
            bitmap.Render(dv);
            var pixels = new byte[pw * ph * 4];
            bitmap.CopyPixels(pixels, pw * 4, 0);

            var sx = pw / sw;
            var sy = ph / sh;
            var before = _failures.Count;
            foreach (var spot in group)
                Judge(page, spot, pixels, pw, ph, sx, sy);

            if (_failures.Count > before && _pictureCount < 40)
                await SavePictureAsync($"{++_pictureCount:00}-{page}-{_stage}", bitmap);
        }
    }

    private static Color Colour(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private static uint? WantedInk(FrameworkElement element)
    {
        var brush = element switch
        {
            TextBlock block => block.Foreground,
            Wpf.Ui.Controls.IconElement icon => icon.Foreground,
            Control control => control.Foreground,
            _ => null,
        };
        if (brush is not SolidColorBrush { Color: var colour } solid) return null;

        var opacity = solid.Opacity;
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement ui) opacity *= ui.Opacity;

        return (uint)Math.Round(colour.A * opacity) << 24 | (uint)colour.R << 16 | (uint)colour.G << 8 | colour.B;
    }

    /// <summary>Keeps a picture of a surface with a failure, so the report can be looked at.</summary>
    private async Task SavePictureAsync(string name, RenderTargetBitmap bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var safe = name.Replace('/', '-').Replace('\\', '-');
        await using var file = new FileStream(Path.Combine(_pictures, safe + ".png"), FileMode.CreateNew);
        encoder.Save(file);
    }

    private void Judge(string page, Spot spot, byte[] pixels, int pixelWidth, int pixelHeight, double sx, double sy)
    {
        var reading = PixelContrast.Read(pixels, pixelWidth, pixelHeight,
            (int)Math.Floor(spot.Box.X * sx), (int)Math.Floor(spot.Box.Y * sy), (int)Math.Ceiling(spot.Box.Width * sx), (int)Math.Ceiling(spot.Box.Height * sy), Base);
        if (reading is not { } found) return;

        if (WantedInk(spot.Element) is { } wanted)
            found = PixelContrast.WithFullInk(found, wanted);

        var text = string.Create(CultureInfo.InvariantCulture, $"{page} {spot.Name} at {spot.Box.X:F0},{spot.Box.Y:F0} {PixelReading.Hex(found.Ink)} on {PixelReading.Hex(found.Background)} {found.Ratio:F2}");
        if (!spot.Enabled)
        {
            _disabled++;
            if (_seen.Add(page + spot.Name + _stage))
                _notes.Add($"disabled {_stage} {text}");
            return;
        }

        if (spot.OnGradient)
        {
            _gradient++;
            if (_seen.Add("grad" + page + spot.Name + _stage))
                _notes.Add($"gradient {_stage} {text}");
            return;
        }

        _checked++;
        if (found.Ratio < spot.Minimum)
        {
            if (_seen.Add(_stage + text))
                _failures.Add(string.Create(CultureInfo.InvariantCulture, $"FAIL {_stage} {text} (needs {spot.Minimum:F1})"));
        }
        else if (spot.JudgeSurface && PixelContrast.IsOtherThemeSurface(found.Background, _dark))
        {
            if (_seen.Add(_stage + text))
                _failures.Add($"FAIL {_stage} {text} (surface of the other theme)");
        }
    }

    // Content of a page's own scroll viewer is drawn whole, so what is below the fold is checked too. Lists and text boxes are read as shown.
    private void Collect(DependencyObject node, FrameworkElement surface, Rect clip, bool enabled, bool ownScroll, bool judge, bool onGradient, List<Spot> spots)
    {
        if (node is UIElement ui)
        {
            if (!ui.IsVisible || ui.Visibility != Visibility.Visible || ui.Opacity < 0.05) return;
            enabled &= ui.IsEnabled;
            if (ui.OpacityMask is GradientBrush) onGradient = true;
        }

        onGradient |= IsGradientNode(node);

        if (node is Control control && control is ItemsControl or TextBox or PasswordBox)
            ownScroll = true;

        if (node is FrameworkElement element)
        {
            if (Describe(element) is { } what)
            {
                Add(element, surface, clip, what.Name, what.Minimum, enabled, judge, onGradient, spots);
                if (element is not (TextBox or PasswordBox)) return;
            }

            if (element is ScrollViewer scroller)
            {
                if (!ownScroll && scroller.Content is FrameworkElement { IsVisible: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 } content)
                {
                    CollectWhole(content, enabled, judge, onGradient, spots);
                    return;
                }

                clip.Intersect(BoxOf(element, surface));
                if (clip.IsEmpty) return;
            }
            else if (element.ClipToBounds)
            {
                clip.Intersect(BoxOf(element, surface));
                if (clip.IsEmpty) return;
            }
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            Collect(VisualTreeHelper.GetChild(node, i), surface, clip, enabled, ownScroll, judge, onGradient, spots);
    }

    private static bool IsGradientNode(DependencyObject node) => node switch
    {
        Border { Background: GradientBrush } => true,
        Panel { Background: GradientBrush } => true,
        Control { Background: GradientBrush } => true,
        Shape { Fill: GradientBrush } => true,
        _ => false,
    };

    // A picture is kept under 4000 pixels high; a longer page is drawn part by part to keep its text sharp.
    private void CollectWhole(FrameworkElement content, bool enabled, bool judge, bool onGradient, List<Spot> spots)
    {
        onGradient |= IsGradientNode(content);
        if (content is UIElement ui && (!ui.IsVisible || ui.Visibility != Visibility.Visible || ui.Opacity < 0.05)) return;
        if (content is UIElement uie) enabled &= uie.IsEnabled;

        if (content is Panel panel && content.ActualHeight * Scale > 4000)
        {
            foreach (var child in panel.Children)
                if (child is FrameworkElement { IsVisible: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 } part)
                    CollectWhole(part, enabled, judge, onGradient, spots);
            return;
        }

        Collect(content, content, new Rect(0, 0, content.ActualWidth, content.ActualHeight), enabled, true, judge, onGradient, spots);
    }

    private static (string Name, double Minimum)? Describe(FrameworkElement element)
    {
        switch (element)
        {
            case TextBlock { Text.Length: > 0 } block when !string.IsNullOrWhiteSpace(block.Text):
                if (IsPrivateUseGlyphs(block.Text))
                    return ($"icon U+{char.ConvertToUtf32(block.Text, 0):X4}{NameOf(block)}", PixelContrast.LargeMinimum);
                var large = block.FontSize >= 24 || (block.FontSize >= 18.66 && block.FontWeight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight());
                return ($"\"{Short(block.Text)}\"{NameOf(block)}", large ? PixelContrast.LargeMinimum : PixelContrast.TextMinimum);
            case TextBox { Text.Length: > 0 } box:
                return ($"typed \"{Short(box.Text)}\"{NameOf(box)}", PixelContrast.TextMinimum);
            case Wpf.Ui.Controls.SymbolIcon si:
                return si.Symbol == Wpf.Ui.Controls.SymbolRegular.Empty ? null : ($"icon {si.Symbol}{NameOf(si)}", PixelContrast.LargeMinimum);
            case Wpf.Ui.Controls.FontIcon fi:
                return string.IsNullOrEmpty(fi.Glyph) ? null : ($"icon U+{char.ConvertToUtf32(fi.Glyph, 0):X4}{NameOf(fi)}", PixelContrast.LargeMinimum);
            case Wpf.Ui.Controls.ImageIcon:
                return null;
            case Wpf.Ui.Controls.IconElement icon:
                return (icon.GetType().Name + NameOf(icon), PixelContrast.LargeMinimum);
            default:
                return null;
        }
    }

    private static bool IsPrivateUseGlyphs(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var cp = char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text, i++) : text[i];
            if (cp is (< 0xE000 or > 0xF8FF) and (< 0xF0000 or > 0xFFFFD)) return false;
        }
        return true;
    }

    private void Add(FrameworkElement element, FrameworkElement surface, Rect clip, string name, double minimum, bool enabled, bool judge, bool onGradient, List<Spot> spots)
    {
        var part = element is TextBox ? FindPart(element, "PART_ContentHost") ?? element : element;
        if (part.ActualWidth < 1 || part.ActualHeight < 1) return;

        var box = BoxOf(part, surface);
        var shown = box;
        shown.Intersect(clip);
        if (shown.IsEmpty || shown.Width * shown.Height < box.Width * box.Height / 2)
        {
            _clipped++;
            return;
        }

        // A filled icon can cover most of its box, so only text tells the colour of the surface.
        spots.Add(new Spot(element, surface, shown, name, minimum, enabled, judge && element is not Wpf.Ui.Controls.IconElement && !name.StartsWith("icon", StringComparison.Ordinal), onGradient));
    }

    private static Rect BoxOf(FrameworkElement element, FrameworkElement surface) =>
        ReferenceEquals(element, surface)
            ? new Rect(0, 0, element.ActualWidth, element.ActualHeight)
            : element.TransformToVisual(surface).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static FrameworkElement? FindPart(DependencyObject node, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is FrameworkElement element && element.Name == name) return element;
            if (FindPart(child, name) is { } found) return found;
        }
        return null;
    }

    private static string NameOf(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement { Name.Length: > 0 } named) return " in " + named.Name;
        return "";
    }

    private static string Short(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= 32 ? line : line[..32] + "...";
    }
}
