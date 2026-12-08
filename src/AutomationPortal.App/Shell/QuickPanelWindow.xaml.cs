using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.ViewModels;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Portal.Shell.Flyouts;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Shell;

/// <summary>Stream Deck style flyout of pinned shortcuts. Opens near the tray or at the mouse pointer.</summary>
public partial class QuickPanelWindow : LightDismissWindow
{
    private readonly AppHost _host;
    private readonly ObservableCollection<ShortcutTileViewModel> _tiles = new();

    public QuickPanelWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        TileList.ItemsSource = _tiles;

        var flyout = InitializeFlyout(
            RootGrid,
            FlyoutWindowTeardown.DwmCornerRound,
            WindowBackdropType.Acrylic,
            topmost: true,
            closeOnHide: false);
        flyout.CancelAnimations = CancelSlideAndFade;

        EventHandler<AppSettings> onSettingsChanged = (_, _) => Dispatcher.BeginInvoke(RefreshPause);
        EventHandler<Services.RunStateChangedEventArgs> onRunStateChanged = (_, e) =>
        {
            var tile = _tiles.FirstOrDefault(t => t.Id == e.ShortcutId);
            if (tile is null) return;
            tile.State = e.State is Services.TileRunState.Running ? e.State : Services.TileRunState.Idle;
            if (e.State != Services.TileRunState.Running) tile.ProgressText = "";
        };
        // The same step line and "12 of 40" count the library tile shows, once a run has lasted long enough.
        EventHandler<Services.RunProgressEventArgs> onRunProgressChanged = (_, e) =>
        {
            var tile = _tiles.FirstOrDefault(t => t.Id == e.ShortcutId);
            if (tile is { State: Services.TileRunState.Running }) tile.ProgressText = e.Text;
        };

        _host.Settings.Changed += onSettingsChanged;
        _host.Runs.StateChanged += onRunStateChanged;
        _host.Runs.ProgressChanged += onRunProgressChanged;
        Closed += (_, _) =>
        {
            _host.Settings.Changed -= onSettingsChanged;
            _host.Runs.StateChanged -= onRunStateChanged;
            _host.Runs.ProgressChanged -= onRunProgressChanged;
        };
    }

    public void Open(bool atPointer)
    {
        _tiles.Clear();
        foreach (var s in _host.Library.All.Where(s => s.Pinned).Take(24))
        {
            var vm = new ShortcutTileViewModel(s, actions: _host.Actions);
            if (_host.Runs.IsRunning(s.Id))
            {
                vm.State = Services.TileRunState.Running;
                if (_host.Runs.LatestProgress(s.Id) is { } p) vm.ProgressText = p.Text;
            }
            _tiles.Add(vm);
        }
        EmptyState.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshPause();

        Opacity = Motion.Reduced ? 1 : 0;
        Flyout.Show(
            layoutBeforeShow: () =>
            {
                if (atPointer)
                {
                    var (x, y) = Monitors.CursorPixels();
                    WindowPlacement.PlaceAt(this, x, y, centerOnPoint: true);
                }
                else
                {
                    WindowPlacement.PlaceAtTray(this);
                }
            },
            afterShow: () =>
            {
                _host.Theme.Refresh(this);
                Motion.Animate(Slide, TranslateTransform.YProperty, 10, 0, MotionRole.EnterLong);
                Motion.Animate(this, OpacityProperty, 0, 1, MotionRole.Enter);
            });
    }

    private void CancelSlideAndFade()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Slide.Y = 0;
    }

    private void RefreshPause()
    {
        var paused = _host.Settings.Current.AutomationsPaused;
        var label = paused ? Strings.Get("QuickPanelWindow_ResumeAutomations") : Strings.Get("TrayService_PauseAutomations");
        PauseButton.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(PauseButton, label);
        PauseButton.Icon = new SymbolIcon(paused ? SymbolRegular.Play24 : SymbolRegular.Pause24);
        var tip = Strings.Get(paused ? "QuickPanelWindow_ResumeAutomations_Tip" : "QuickPanelWindow_PauseAutomations_Tip");
        PauseButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetHelpText(PauseButton, tip);
        PausedNote.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTileRun(object? sender, ShortcutTileViewModel tile)
    {
        HideFlyout(FlyoutDismissReason.ProgrammaticHide);
        _host.Runs.Toggle(tile.Shortcut, RunSource.Library);
    }

    private void OnOpenMain(object sender, RoutedEventArgs e)
    {
        HideFlyout(FlyoutDismissReason.ProgrammaticHide);
        _host.ShowMainWindow();
    }

    private void OnQuickRun(object sender, RoutedEventArgs e)
    {
        HideFlyout(FlyoutDismissReason.ProgrammaticHide);
        _host.ShowQuickRun();
    }

    private void OnRecord(object sender, RoutedEventArgs e)
    {
        HideFlyout(FlyoutDismissReason.ProgrammaticHide);
        _host.RecordNewShortcut();
    }

    private void OnTogglePause(object sender, RoutedEventArgs e) => _host.ToggleAutomationsPaused();
}
