using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Shell;

/// <summary>
/// Tray icon. Left click opens the Quick Panel, right click shows the menu (last failure, pinned shortcuts, Quick Run, Open, Record, Pause, Exit).
/// </summary>
public sealed class TrayService : IDisposable
{
    /// <summary>Whether the tray menu offers "Record a new shortcut" (off for now).</summary>
    internal static readonly bool ShowRecordEntry = false;

    private readonly AppHost _host;
    private TaskbarIcon? _icon;
    private System.Drawing.Icon? _normalIcon;
    private System.Drawing.Icon? _pausedIcon;
    private bool _showingPausedIcon;
    private LastFailure? _lastFailure;
    private readonly Dictionary<Guid, string> _running = new();
    private DispatcherTimer? _timer;
    private EventHandler<AutomationPortal.Core.AppSettings>? _onSettingsChanged;
    private volatile bool _disposed;

    public TrayService(AppHost host) { _host = host; }

    public void Show()
    {
        var uri = new Uri("pack://application:,,,/Assets/automationportal.ico");
        using var stream = Application.GetResourceStream(uri)!.Stream;
        _normalIcon = new System.Drawing.Icon(stream);
        _icon = new TaskbarIcon
        {
            Icon = _normalIcon,
            ToolTipText = Strings.Get("App_AutomationPortal"),
            MenuActivation = PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
            ContextMenu = BuildMenu(),
        };
        if (_host.IsCustomDataRoot || _host.IsPortable)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_host.Paths.LocalRoot));
            _icon.Id = new Guid(hash.AsSpan(0, 16));
        }
        _icon.TrayLeftMouseUp += (_, _) => { if (!_disposed && !_host.IsExiting) _host.ShowQuickPanel(atPointer: false); };
        _icon.TrayContextMenuOpen += (_, _) =>
        {
            if (_disposed || _host.IsExiting) return;
            Portal.Shell.Flyouts.FlyoutInstanceRegistry.Shared.DismissAll(Portal.Shell.Flyouts.FlyoutDismissReason.SupersededByOtherFlyout);
            ResumeIfDue();
            RefreshMenu();
        };
        try { _icon.ForceCreate(enablesEfficiencyMode: false); }
        catch (Exception ex) { AppLog.Write("Tray icon create failed: " + ex.Message); }
        _onSettingsChanged = (_, _) => { if (!_disposed && !_host.IsExiting) _host.Dispatcher.BeginInvoke(UpdateTooltip); };
        _host.Settings.Changed += _onSettingsChanged;
        // The first open after a switch shows the menu that was already there, so it is made again when high contrast changes.
        AutomationPortal.Editor.HighContrast.Changed += RefreshMenu;
        _host.Runs.StateChanged += OnRunStateChanged;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => { ResumeIfDue(); UpdateTooltip(); };
        _timer.Start();
        ResumeIfDue();
        UpdateTooltip();
    }

    private void ResumeIfDue()
    {
        var s = _host.Settings.Current;
        if (s.AutomationsPaused && s.AutomationsPausedUntil is { } until && until <= DateTimeOffset.Now)
            _host.ResumeAutomations();
    }

    private void OnRunStateChanged(object? sender, RunStateChangedEventArgs e)
    {
        _lastFailure = TrayMenuLogic.NextFailure(_lastFailure, e.ShortcutId, e.ShortcutName,
            e.State == TileRunState.Failed && e.Result is not null, e.State == TileRunState.Succeeded, e.Result?.RunId);
        if (e.State == TileRunState.Running) _running[e.ShortcutId] = e.ShortcutName; else _running.Remove(e.ShortcutId);
        UpdateTooltip();
    }

    private bool IsPaused()
    {
        var s = _host.Settings.Current;
        return TrayMenuLogic.IsPaused(s.AutomationsPaused, s.AutomationsPausedUntil, DateTimeOffset.Now);
    }

    private void UpdateTooltip()
    {
        if (_disposed || _host.IsExiting || _icon is null) return;
        var s = _host.Settings.Current;
        var paused = IsPaused();
        var until = s.AutomationsPausedUntil;
        var now = DateTime.Now;
        (string, DateTime)? nextRun = null;
        if (!paused)
        {
            var best = _host.Library.Automations.Where(a => a.Enabled)
                .Select(a => (Automation: a, At: AutomationPortal.Triggers.NextScheduledRun.Find(a.Trigger.TriggerId, a.Trigger.Parameters, now)))
                .Where(x => x.At is not null).OrderBy(x => x.At).FirstOrDefault();
            if (best.Automation is { } na && best.At is { } at && _host.Library.GetById(na.ShortcutId)?.Name is { } name) nextRun = (name, at);
        }
        _icon.ToolTipText = TrayTooltip.Build(
            paused ? TrayMenuLogic.PauseStatus(true, until, DateTimeOffset.Now) : null,
            _running.Values.ToList(), _lastFailure?.Name, nextRun, now);
        if (paused != _showingPausedIcon)
        {
            _showingPausedIcon = paused;
            _pausedIcon ??= MakePausedIcon(_normalIcon!);
            _icon.Icon = paused ? _pausedIcon : _normalIcon;
        }
    }

    /// <summary>A grey, faded copy of the normal icon with two pause bars in the corner.</summary>
    private static System.Drawing.Icon MakePausedIcon(System.Drawing.Icon source)
    {
        const int size = 32;
        using var src = new Icon(source, size, size);
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            var matrix = new ColorMatrix(new[]
            {
                new[] { 0.3f, 0.3f, 0.3f, 0f, 0f },
                new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
                new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
                new[] { 0f, 0f, 0f, 0.55f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f },
            });
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(matrix);
            using var img = src.ToBitmap();
            g.DrawImage(img, new Rectangle(0, 0, size, size), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
            using var bg = new SolidBrush(System.Drawing.Color.FromArgb(230, 40, 40, 40));
            using var fg = new SolidBrush(System.Drawing.Color.White);
            g.FillEllipse(bg, 15, 15, 17, 17);
            g.FillRectangle(fg, 19, 19, 3, 9);
            g.FillRectangle(fg, 25, 19, 3, 9);
        }
        var hIcon = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
        finally { Native.DestroyIcon(hIcon); }
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed || _host.IsExiting) return;
        _host.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _host.IsExiting) return;
            try { _icon?.ShowNotification(title, message, NotificationIcon.Info); }
            catch { }
        });
    }

    internal void ShowTestContextMenu()
    {
        if (_disposed || _host.IsExiting) return;
        Portal.Shell.Flyouts.FlyoutInstanceRegistry.Shared.DismissAll(Portal.Shell.Flyouts.FlyoutDismissReason.SupersededByOtherFlyout);
        ResumeIfDue();
        var menu = BuildMenu();
        if (_icon is not null) _icon.ContextMenu = menu;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
        menu.HorizontalOffset = 120;
        menu.VerticalOffset = 120;
        menu.IsOpen = true;
    }

    private void RefreshMenu()
    {
        if (_disposed || _host.IsExiting || _icon is null) return;
        _icon.ContextMenu = BuildMenu();
    }

    private ContextMenu BuildMenu()
    {
        var menu = AutomationPortal.Editor.RtlLayout.Apply(new ContextMenu());
        Wpf.Ui.Controls.MenuItem Add(ItemsControl parent, string header, SymbolRegular icon, Action action)
        {
            var mi = new Wpf.Ui.Controls.MenuItem { Header = header, Icon = new SymbolIcon(icon) };
            mi.Click += (_, _) => action();
            parent.Items.Add(mi);
            return mi;
        }

        var s = _host.Settings.Current;
        var now = DateTimeOffset.Now;
        var paused = TrayMenuLogic.IsPaused(s.AutomationsPaused, s.AutomationsPausedUntil, now);
        var pinned = _host.Library.All.Where(x => x.Pinned).ToList();
        var model = TrayMenuLogic.Build(paused, s.AutomationsPausedUntil, now, _host.Runs.RunningCount, _lastFailure,
            pinned.Select(x => x.Id).ToList());

        if (model.FailedHeader is not null)
        {
            var failure = _lastFailure!;
            Add(menu, model.FailedHeader, SymbolRegular.ErrorCircle24, () =>
            {
                _lastFailure = null;
                _host.OpenRunHistory(failure.RunId);
            });
            menu.Items.Add(new Separator());
        }

        foreach (var id in model.PinnedShown)
        {
            var shortcut = pinned.First(x => x.Id == id);
            var mi = Add(menu, shortcut.Name, Icons.Parse(shortcut.Icon), () => _host.Runs.Toggle(shortcut, AutomationPortal.Core.RunSource.Library));
            // In high contrast the icon takes the row's text colour, so it stays readable on the highlighted row too.
            if (!AutomationPortal.Editor.HighContrast.Active) mi.Icon = new SymbolIcon(Icons.Parse(shortcut.Icon)) { Foreground = Palette.Solid(shortcut.Color) };
        }
        if (model.ShowMorePinned)
            Add(menu, Strings.Get("TrayService_MorePinned"), SymbolRegular.Pin24, () => _host.ShowFromTray(new NavTarget(AppPage.Pinned)));
        if (pinned.Count > 0) menu.Items.Add(new Separator());

        if (model.StopHeader is not null)
        {
            Add(menu, model.StopHeader, SymbolRegular.Stop24, () => _host.Runs.CancelAll());
            menu.Items.Add(new Separator());
        }

        Add(menu, Strings.Get("AppHost_QuickRun"), SymbolRegular.Search24, () => _host.ShowQuickRun());
        Add(menu, Strings.Get("TrayService_OpenAutomationPortal"), SymbolRegular.Window24, () => _host.ShowFromTray());
        // Hidden for now, as the record-and-repeat spec asks: recording starts from the editor and the New shortcut menu.
        if (ShowRecordEntry) Add(menu, "Record a new shortcut", SymbolRegular.Record24, () => _host.RecordNewShortcut());

        if (paused)
        {
            Add(menu, Strings.Get("TrayService_ResumeNow"), SymbolRegular.Play24, () => _host.ResumeAutomations());
            menu.Items.Add(new Wpf.Ui.Controls.MenuItem { Header = model.PauseStatus, IsEnabled = false });
        }
        else
        {
            var sub = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("TrayService_PauseAutomations"), Icon = new SymbolIcon(SymbolRegular.Pause24) };
            void Choice(string header, PauseChoice c) =>
                Add(sub, header, SymbolRegular.Clock24, () => _host.PauseAutomations(TrayMenuLogic.PauseUntil(c, DateTimeOffset.Now)));
            Choice(Strings.Get("TrayService_For30Minutes"), PauseChoice.ThirtyMinutes);
            Choice(Strings.Get("TrayService_For1Hour"), PauseChoice.OneHour);
            Choice(Strings.Get("TrayService_UntilTomorrow"), PauseChoice.UntilTomorrow);
            Choice(Strings.Get("TrayService_UntilIResume"), PauseChoice.UntilResumed);
            menu.Items.Add(sub);
        }
        menu.Items.Add(new Separator());
        var exitItem = Add(menu, Strings.Get("TrayService_ExitAutomationPortal"), SymbolRegular.Power24, () => _host.Exit());
        System.Windows.Automation.AutomationProperties.SetAutomationId(exitItem, "TrayExitMenuItem");
        System.Windows.Automation.AutomationProperties.SetName(exitItem, Strings.Get("TrayService_ExitAutomationPortal"));
        return menu;
    }

    public void Dispose()
    {
        _disposed = true;
        AutomationPortal.Editor.HighContrast.Changed -= RefreshMenu;
        _timer?.Stop();
        if (_onSettingsChanged is not null)
        {
            _host.Settings.Changed -= _onSettingsChanged;
            _onSettingsChanged = null;
        }
        _host.Runs.StateChanged -= OnRunStateChanged;
        try
        {
            if (_icon?.ContextMenu is { } menu) menu.IsOpen = false;
            _icon?.Dispose();
        }
        catch { }
        try { _normalIcon?.Dispose(); } catch { }
        try { _pausedIcon?.Dispose(); } catch { }
        _normalIcon = null;
        _pausedIcon = null;
        _icon = null;
    }
}
