using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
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

        EventHandler<AppSettings> onSettingsChanged = (_, _) => Dispatcher.BeginInvoke(ApplyState);
        EventHandler<Services.RunStateChangedEventArgs> onRunStateChanged = (_, e) =>
        {
            var tile = _tiles.FirstOrDefault(t => t.Id == e.ShortcutId);
            if (tile is null) return;
            tile.State = e.State is Services.TileRunState.Running ? e.State : Services.TileRunState.Idle;
            if (e.State != Services.TileRunState.Running) tile.ProgressText = "";
            ApplyState();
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
        foreach (var s in _host.Library.All.Where(s => s.Pinned).Take(QuickPanelStateModel.MaxPinnedTiles))
        {
            var vm = new ShortcutTileViewModel(s, actions: _host.Actions);
            if (_host.Runs.IsRunning(s.Id))
            {
                vm.State = Services.TileRunState.Running;
                if (_host.Runs.LatestProgress(s.Id) is { } p) vm.ProgressText = p.Text;
            }
            _tiles.Add(vm);
        }
        ApplyState();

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

    private void ApplyState()
    {
        var allShortcuts = _host.Library.All;
        var pinnedCount = allShortcuts.Count(s => s.Pinned);
        var runningCount = _tiles.Count(t => t.State == Services.TileRunState.Running);
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: allShortcuts.Count,
            PinnedCount: pinnedCount,
            ShownCount: _tiles.Count,
            RunningCount: runningCount,
            AutomationsPaused: _host.Settings.Current.AutomationsPaused,
            HasAutomations: _host.Library.Automations.Count > 0));

        StatusLineText.Text = model.StatusLine;
        StatusLineText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            model.IsCautionStatus ? "DsCautionBrush" : "DsTextSecondaryBrush");

        TileList.Visibility = model.ShowTileList ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = model.ShowEmptyState ? Visibility.Visible : Visibility.Collapsed;

        QuickRunButton.IsEnabled = model.CanQuickRun;
        QuickRunButton.ToolTip = model.QuickRunTooltip;
        System.Windows.Automation.AutomationProperties.SetHelpText(QuickRunButton, model.QuickRunTooltip);

        PauseButton.IsEnabled = model.CanPauseAutomations;
        PauseButton.Content = model.PauseButtonLabel;
        System.Windows.Automation.AutomationProperties.SetName(PauseButton, model.PauseButtonLabel);
        PauseButton.Icon = new SymbolIcon(model.PauseButtonShowsResume ? SymbolRegular.Play24 : SymbolRegular.Pause24);
        PauseButton.ToolTip = model.PauseButtonTooltip;
        System.Windows.Automation.AutomationProperties.SetHelpText(PauseButton, model.PauseButtonTooltip);

        OpenMainButton.Appearance = model.PrimaryAction == QuickPanelPrimaryAction.OpenLibrary
            ? ControlAppearance.Primary : ControlAppearance.Secondary;
        QuickRunButton.Appearance = model.PrimaryAction == QuickPanelPrimaryAction.QuickRun
            ? ControlAppearance.Primary : ControlAppearance.Secondary;
        RecordButton.Appearance = model.PrimaryAction == QuickPanelPrimaryAction.Record
            ? ControlAppearance.Primary : ControlAppearance.Secondary;
        PauseButton.Appearance = model.PrimaryAction == QuickPanelPrimaryAction.ResumeAutomations
            ? ControlAppearance.Primary : ControlAppearance.Secondary;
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
