using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Services;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

public sealed class HistoryRowVm
{
    public HistoryRowVm(RunRecord r)
    {
        Record = r;
        Name = r.ShortcutName;
        When = FriendlyTime(r.Started);
        Duration = FriendlyDuration(r.DurationMs);
        StatusSymbol = r.Status switch { RunStatus.Succeeded => SymbolRegular.CheckmarkCircle24, RunStatus.Failed => SymbolRegular.ErrorCircle24, RunStatus.Cancelled => SymbolRegular.DismissCircle24, _ => SymbolRegular.RecordStop24 };
        StatusBrushKey = r.Status switch { RunStatus.Succeeded => "DsSuccessBrush", RunStatus.Failed => "DsCriticalBrush", RunStatus.Cancelled => "DsTextSecondaryBrush", _ => "DsCautionBrush" };
        SourceSymbol = r.Source switch
        {
            RunSource.Editor => SymbolRegular.Edit24, RunSource.Library => SymbolRegular.Apps24, RunSource.Hotkey => SymbolRegular.Keyboard24,
            RunSource.Automation => SymbolRegular.FlashAuto24, RunSource.Cli => SymbolRegular.Code24, RunSource.SendTo => SymbolRegular.Send24,
            RunSource.QuickRun => SymbolRegular.Search24, RunSource.Link => SymbolRegular.Link24, RunSource.Nested => SymbolRegular.ArrowRepeatAll24, RunSource.Ai => SymbolRegular.Code24,
            _ => SymbolRegular.Alert24,
        };
        SourceText = SourceName(r.Source);
        Day = RunHistoryGrouping.DayLabel(r.Started.ToLocalTime().Date, DateTime.Now.Date);
    }

    public string Day { get; }

    public RunRecord Record { get; }
    public string Name { get; }
    public string When { get; }
    public string Duration { get; }
    public SymbolRegular StatusSymbol { get; }
    /// <summary>The token of the status mark's colour.</summary>
    public string StatusBrushKey { get; }
    public SymbolRegular SourceSymbol { get; }
    public string SourceText { get; }

    public override string ToString() => $"{Name}, {StatusName(Record.Status)}, {When}, {Duration}";

    public static string SourceName(RunSource s) => s switch
    {
        RunSource.Editor => "Run from the editor", RunSource.Library => "Run from your library", RunSource.Hotkey => "Run with a hotkey",
        RunSource.Automation => "Run by an automation", RunSource.Cli => "Run from the command line", RunSource.SendTo => "Run from Explorer",
        RunSource.QuickRun => "Run from Quick Run", RunSource.Link => "Run from a link", RunSource.Nested => "Run by another shortcut", RunSource.Ai => "Run by an AI assistant", _ => "Run by a reminder",
    };

    public static string StatusName(RunStatus s) => s switch
    {
        RunStatus.Succeeded => "Finished", RunStatus.Failed => "Didn't finish", RunStatus.Cancelled => "You stopped it", _ => "Stopped itself",
    };

    public static string FriendlyTime(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var today = DateTime.Now.Date;
        if (local.Date == today) return "Today at " + local.ToString("t");
        if (local.Date == today.AddDays(-1)) return "Yesterday at " + local.ToString("t");
        return local.ToString("d") + " at " + local.ToString("t");
    }

    public static string FriendlyDuration(double ms) =>
        ms < 1000 ? $"{Math.Max(1, (int)ms)} ms" : ms < 60_000 ? $"{ms / 1000:0.#} s" : $"{(int)(ms / 60_000)} min {(int)(ms / 1000 % 60)} s";
}

public partial class RunHistoryPage : UserControl, IAppPage
{
    private readonly AppHost _host;
    private readonly EventHandler<RunStateChangedEventArgs> _onRunStateChanged;
    private string? _wantedRun;
    private bool _loading;
    private bool _subscribed;

    public RunHistoryPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        _loading = true;
        StatusBox.ItemsSource = new[] { Strings.Get("RunHistoryPage_AllRuns"), "Finished", "Didn't finish", Strings.Get("RunHistoryPage_YouStoppedIt"), Strings.Get("RunHistoryPage_StoppedItself") };
        StatusBox.SelectedIndex = 0;
        SourceBox.ItemsSource = new[] { Strings.Get("RunHistoryPage_AllSources"), "Manual", "Automations", Strings.Get("RunHistoryPage_LinksAndOtherApps") };
        SourceBox.SelectedIndex = 0;
        _loading = false;
        _onRunStateChanged = (_, e) => { if (e.State is TileRunState.Succeeded or TileRunState.Failed && IsVisible) Dispatcher.BeginInvoke(Reload); };
        Loaded += (_, _) => { Subscribe(); UpdateResponsiveLayout(); };
        Unloaded += (_, _) => Unsubscribe();
        SizeChanged += (_, _) => UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var w = ActualWidth;
        var narrowHeader = w > 0 && w < 860;
        Grid.SetRow(FilterBar, narrowHeader ? 1 : 0);
        Grid.SetColumn(FilterBar, narrowHeader ? 0 : 1);
        Grid.SetColumnSpan(FilterBar, narrowHeader ? 2 : 1);
        FilterBar.HorizontalAlignment = narrowHeader ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        FilterBar.Margin = narrowHeader ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);

        var narrow = w > 0 && w < 740;
        if (narrow)
        {
            RunListCol.Width = new GridLength(1, GridUnitType.Star);
            RunListCol.MinWidth = 0;
            RunGapCol.Width = new GridLength(0);
            DetailsCol.Width = new GridLength(0);
            RunListRow.Height = GridLength.Auto;
            RunGapRow.Height = new GridLength(12);
            DetailsRow.Height = new GridLength(1, GridUnitType.Star);
            RunList.MaxHeight = 220;
            Grid.SetRow(DetailsCard, 2);
            Grid.SetColumn(DetailsCard, 0);
        }
        else
        {
            RunListCol.Width = new GridLength(380);
            RunListCol.MinWidth = 280;
            RunGapCol.Width = new GridLength(12);
            DetailsCol.Width = new GridLength(1, GridUnitType.Star);
            RunListRow.Height = new GridLength(1, GridUnitType.Star);
            RunGapRow.Height = new GridLength(0);
            DetailsRow.Height = new GridLength(0);
            RunList.MaxHeight = double.PositiveInfinity;
            Grid.SetRow(DetailsCard, 0);
            Grid.SetColumn(DetailsCard, 2);
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Runs.StateChanged += _onRunStateChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Runs.StateChanged -= _onRunStateChanged;
    }

    private void OnOpenShortcuts(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateTo(new NavTarget(AppPage.Library));

    private int _damagedLines;

    private void OnRetry(object sender, RoutedEventArgs e) => Reload();

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        _loading = true;
        FilterBox.Text = "";
        StatusBox.SelectedIndex = 0;
        SourceBox.SelectedIndex = 0;
        _loading = false;
        Reload();
        FilterBox.Focus();
    }

    public void Navigated(NavTarget target)
    {
        _wantedRun = target.Item;
        Reload();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) { if (!_loading) Reload(); }
    private void OnStatusChanged(object sender, SelectionChangedEventArgs e) { if (!_loading) Reload(); }

    private void Reload()
    {
        var filter = new RunHistoryFilter { Limit = 300, Text = string.IsNullOrWhiteSpace(FilterBox.Text) ? null : FilterBox.Text.Trim() };
        filter.Status = StatusBox.SelectedIndex switch { 1 => RunStatus.Succeeded, 2 => RunStatus.Failed, 3 => RunStatus.Cancelled, 4 => RunStatus.Stopped, _ => null };
        var group = (SourceGroup)Math.Max(0, SourceBox.SelectedIndex);
        // Read once, so the list, the counts and what is said about them always come from the same look at the files.
        var read = _host.History.Read(new RunHistoryFilter { Limit = JsonlRunHistory.MaxRecords });
        var all = read.Runs;
        var records = RunHistoryActions.Shown(all, filter, group);
        var previous = (RunList.SelectedItem as HistoryRowVm)?.Record.RunId;
        var rows = records.Select(r => new HistoryRowVm(r)).ToList();
        var view = new System.Windows.Data.ListCollectionView(rows);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(HistoryRowVm.Day)));
        RunList.ItemsSource = view;

        var filtered = filter.Text is not null || filter.Status is not null || group != SourceGroup.All;
        _damagedLines = read.DamagedLines;
        var summaryOverride = !filtered ? RunCounts.Text(all, DateTimeOffset.Now) : null;
        var state = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(all.Count, rows.Count, filtered, summaryOverride, read.DamagedLines, read.FileProblem));
        ApplyState(state);

        TimeSavedText.Visibility = Visibility.Collapsed;
        if (!filtered && all.Count > 0 && TimeSaved.Text(all, id => _host.Library.GetById(id)?.MinutesByHand, DateTimeOffset.Now) is { } saved)
        {
            TimeSavedText.Text = saved;
            TimeSavedText.Visibility = Visibility.Visible;
        }

        var wanted = _wantedRun ?? previous;
        _wantedRun = null;
        RunList.SelectedItem = rows.FirstOrDefault(r => r.Record.RunId == wanted) ?? rows.FirstOrDefault();
        if (RunList.SelectedItem is not null) RunList.ScrollIntoView(RunList.SelectedItem);
    }

    private void ApplyState(RunHistoryPageModel state)
    {
        SubtitleText.Text = state.StatusLine;
        ContentGrid.Visibility = state.ShowContentGrid ? Visibility.Visible : Visibility.Collapsed;
        EmptyReveal.Set(EmptyState, state.ShowEmptyState);

        FilterBox.IsEnabled = state.FiltersEnabled;
        StatusBox.IsEnabled = state.FiltersEnabled;
        SourceBox.IsEnabled = state.FiltersEnabled;
        FilterBox.ToolTip = state.FiltersTooltip;
        StatusBox.ToolTip = state.FiltersTooltip;
        SourceBox.ToolTip = state.FiltersTooltip;

        ClearButton.IsEnabled = state.ClearHistoryEnabled;
        ClearButton.ToolTip = state.ClearHistoryTooltip;
        AutomationProperties.SetHelpText(ClearButton, state.ClearHistoryTooltip);

        if (state.ShowEmptyState)
        {
            EmptyTitle.Text = state.EmptyTitle;
            EmptyText.Text = state.EmptyBody;
            EmptyClearFiltersButton.Visibility = state.ShowClearFiltersButton ? Visibility.Visible : Visibility.Collapsed;
            EmptyOpenButton.Visibility = state.ShowOpenShortcutsButton ? Visibility.Visible : Visibility.Collapsed;
            EmptyRetryButton.Visibility = state.ShowTryAgainButton ? Visibility.Visible : Visibility.Collapsed;
            EmptyOpenButton.Appearance = state.OpenShortcutsIsPrimary ? ControlAppearance.Primary : ControlAppearance.Secondary;
        }
    }

    private void OnRunSelected(object sender, SelectionChangedEventArgs e)
    {
        DetailsPanel.Children.Clear();
        if (RunList.SelectedItem is not HistoryRowVm row) return;
        var r = row.Record;

        // Header
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var status = new SymbolIcon(row.StatusSymbol) { FontSize = 30, Margin = new Thickness(0, 0, 12, 0) };
        status.SetResourceReference(Control.ForegroundProperty, row.StatusBrushKey);
        head.Children.Add(status);
        var titles = new StackPanel();
        titles.Children.Add(Ui.Text(r.ShortcutName, size: 20, weight: FontWeights.SemiBold));
        var meta = Ui.SelectableText($"{HistoryRowVm.StatusName(r.Status)}  ·  {row.When}  ·  {row.Duration}", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false);
        System.Windows.Documents.Typography.SetNumeralAlignment(meta, FontNumeralAlignment.Tabular);
        titles.Children.Add(meta);
        head.Children.Add(titles);
        DetailsPanel.Children.Add(head);
        var src = Ui.Text(row.SourceText, secondary: true, size: 12);
        src.Margin = new Thickness(0, 6, 0, 0);
        DetailsPanel.Children.Add(src);
        DetailsPanel.Children.Add(BuildActions(r));
        if (BuildFilesChanged(r) is { } changed) DetailsPanel.Children.Add(changed);

        // Problem
        if (r.Status == RunStatus.Failed && !string.IsNullOrWhiteSpace(r.ErrorMessage))
        {
            var err = new Border { Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(14, 10, 14, 10), CornerRadius = AutomationPortal.Editor.Radius.Card, Child = Ui.SelectableText(r.ErrorMessage!, size: 14) };
            err.SetResourceReference(Border.BackgroundProperty, "DsCriticalBackgroundBrush");
            DetailsPanel.Children.Add(err);
        }
        if (r.Status == RunStatus.Failed && _host.Library.GetById(r.ShortcutId) is { } failedShortcut)
            DetailsPanel.Children.Add(Services.ExplainFix.PanelFor(_host, failedShortcut, r));

        // Output
        if (!string.IsNullOrWhiteSpace(r.OutputPreview))
        {
            DetailsPanel.Children.Add(Heading("Result"));
            var box = new Border { Padding = new Thickness(12, 8, 12, 8), CornerRadius = AutomationPortal.Editor.Radius.Card, Child = Ui.SelectableText(r.OutputPreview, size: 13) };
            box.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            DetailsPanel.Children.Add(box);
        }

        // Steps
        DetailsPanel.Children.Add(Heading(r.Steps.Count == 0 ? "Steps" : $"Steps ({r.Steps.Count})"));
        if (r.Steps.Count == 0) DetailsPanel.Children.Add(Ui.SelectableText("No steps were recorded for this run.", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false));
        var n = 0;
        foreach (var s in r.Steps)
        {
            n++;
            DetailsPanel.Children.Add(StepRow(n, s, s.Uid == r.FailedStepUid));
        }
    }

    private UIElement BuildActions(RunRecord r)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        var shortcut = _host.Library.GetById(r.ShortcutId);
        var deleted = shortcut is null && _host.LibraryStore.RecentlyDeleted.List().Any(d => d.ShortcutId == r.ShortcutId);
        var again = RunHistoryActions.RunAgain(shortcut, deleted);

        row.Children.Add(ActionButton(again.AsksForFiles ? Strings.Get("RunHistoryPage_RunAgain") : Strings.Get("RunHistoryPage_RunAgain2"), SymbolRegular.ArrowRepeatAll20, again.Enabled, again.Tooltip, () => RunAgainAsync(r.ShortcutId, again.AsksForFiles)));
        if (r.Status == RunStatus.Failed)
        {
            var step = RunHistoryActions.FailedStep(r);
            var canOpen = shortcut is not null;
            var tip = !canOpen ? Strings.Get("RunHistoryPage_ThisShortcutNoLonger") : Strings.Get("RunHistoryPage_OpenTheEditorWith");
            row.Children.Add(ActionButton(Strings.Get("RunHistoryPage_OpenAtFailedStep"), SymbolRegular.Edit20, canOpen, tip, () => OpenAtFailedStep(r, step)));
        }
        if (RunUndo.CanUndo(_host.Paths, r.RunId))
        {
            UIElement? undo = null;
            undo = ActionButton(Strings.Get("RunHistoryPage_UndoFileChanges"), SymbolRegular.ArrowUndo20, true,
                Strings.Get("RunHistoryPage_PutBackTheFiles"), () => UndoFileChangesAsync(r, undo!));
            row.Children.Add(undo);
        }
        row.Children.Add(ActionButton(Strings.Get("RunHistoryPage_CopyDetails"), SymbolRegular.Copy20, true, Strings.Get("RunHistoryPage_CopyAShortSummary"), () => CopyDetails(r)));
        return row;
    }

    private static UIElement ActionButton(string text, SymbolRegular icon, bool enabled, string tooltip, Action click)
    {
        var b = new Wpf.Ui.Controls.Button { Content = text, Icon = new SymbolIcon(icon), Margin = new Thickness(0, 0, 8, 6), IsEnabled = enabled, ToolTip = tooltip, Focusable = true };
        AutomationProperties.SetName(b, text);
        AutomationProperties.SetHelpText(b, tooltip);
        b.Click += (_, _) => click();
        if (enabled) return b;
        // A disabled button can't show its tooltip, so the wrapper carries it.
        var holder = new Border { Child = b, ToolTip = tooltip, Background = Brushes.Transparent };
        ToolTipService.SetShowOnDisabled(b, true);
        return holder;
    }

    /// <summary>"Files changed": what the run did on disk, from its own record, with a link to each item. Null when it changed no files.</summary>
    private UIElement? BuildFilesChanged(RunRecord r)
    {
        var journal = new FileJournal(_host.Paths);
        if (!journal.Has(r.RunId)) return null;
        var changes = journal.Read(r.RunId)?.Changes;
        if (changes is { Count: 0 }) return null;
        if (changes is null)
        {
            var unread = new StackPanel();
            unread.Children.Add(Heading(Strings.Get("RunHistoryPage_FilesChanged")));
            unread.Children.Add(Ui.SelectableText(Strings.Get("RunUndo_CantRead"), size: 13, brush: "DsTextSecondaryBrush"));
            return unread;
        }

        var panel = new StackPanel();
        panel.Children.Add(Heading(Strings.Get("RunHistoryPage_FilesChanged")));
        var summary = Ui.Text(char.ToUpperInvariant(RunResultText.Summary(changes)[0]) + RunResultText.Summary(changes)[1..] + ".", secondary: true, size: 12);
        summary.Margin = new Thickness(0, -4, 0, 6);
        panel.Children.Add(summary);
        var (shown, more) = RunHistoryGrouping.FileRows(changes, 4);
        foreach (var row in shown)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Ui.Text(row.Name, size: 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            g.Children.Add(name);
            var what = Ui.Text(row.What, secondary: true, size: 13);
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            what.Margin = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(what, 1);
            g.Children.Add(what);
            var path = row.Path;
            var show = new Wpf.Ui.Controls.HyperlinkButton { Content = Strings.Get("ResultView_ShowInFolder"), Padding = new Thickness(0), IsEnabled = File.Exists(path) || Directory.Exists(path) };
            AutomationProperties.SetName(show, "Show " + row.Name + " in its folder");
            show.Click += (_, _) => OpenOutside.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }, Window.GetWindow(this));
            Grid.SetColumn(show, 2);
            g.Children.Add(show);
            panel.Children.Add(g);
        }
        if (more > 0) panel.Children.Add(Ui.Text($"and {more} more", secondary: true, size: 12));
        return panel;
    }

    private async void RunAgainAsync(Guid shortcutId, bool askForFiles = false) =>
        await RunAgain.RunAsync(_host, Window.GetWindow(this), shortcutId, askForFiles);

    private async void UndoFileChangesAsync(RunRecord r, UIElement button)
    {
        if (!button.IsEnabled) return;
        button.IsEnabled = false;
        var reload = false;
        try { reload = await RunUndo.RunAsync(Window.GetWindow(this), _host.Paths, r.RunId); }
        catch (Exception ex)
        {
            AppLog.Write("Undo file changes failed: " + ex.Message);
            await Prompts.MessageAsync(Window.GetWindow(this), Strings.Get("RunHistoryPage_UndoFileChanges"), Strings.Format("RunHistoryPage_UndoFailed", ex.Message));
        }
        finally { button.IsEnabled = true; }
        if (reload) Reload();
    }

    private async void OpenAtFailedStep(RunRecord r, StepLog? step)
    {
        try
        {
            var uid = step?.Uid;
            var found = _host.EditorLauncher.OpenAtStep(r.ShortcutId, uid);
            if (found) return;
            var why = uid is null
                ? Strings.Get("RunHistoryPage_ThisRunDidntRecord")
                : Strings.Get("RunHistoryPage_TheShortcutHasChanged");
            await Prompts.MessageAsync(Window.GetWindow(this), "Couldn't select the step", why);
        }
        catch (Exception ex)
        {
            AppLog.Write("Open at failed step failed: " + ex.Message);
        }
    }

    private void CopyDetails(RunRecord r)
    {
        var text = RunHistoryActions.Summary(r, HistoryRowVm.SourceName(r.Source), HistoryRowVm.StatusName(r.Status));
        try { Clipboard.SetText(text); }
        catch (Exception ex) { AppLog.Write("Copy details failed: " + ex.Message); }
    }

    private static TextBlock Heading(string text)
    {
        var t = Ui.Text(text, size: 14, weight: FontWeights.SemiBold);
        t.Margin = new Thickness(0, 20, 0, 8);
        AutomationProperties.SetHeadingLevel(t, System.Windows.Automation.AutomationHeadingLevel.Level2);
        return t;
    }

    private UIElement StepRow(int number, StepLog s, bool failed)
    {
        var failedStep = failed || !string.IsNullOrEmpty(s.Error);
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = _host.Actions.Describe(s.ActionId);
        var chip = Ui.Chip(info?.Icon ?? "Flash24", info?.Color ?? "gray", 30, 16);
        chip.Margin = new Thickness(0, 0, 12, 0);
        chip.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(chip);

        var text = new StackPanel();
        var title = Ui.Text($"{number}. {(string.IsNullOrWhiteSpace(s.Title) ? info?.Title ?? s.ActionId : s.Title)}", weight: FontWeights.SemiBold);
        text.Children.Add(title);
        if (failedStep && !string.IsNullOrWhiteSpace(s.Error))
        {
            var e = Ui.SelectableText(s.Error!, size: 13, brush: "DsCriticalBrush");
            text.Children.Add(e);
        }
        else if (!string.IsNullOrWhiteSpace(s.OutputPreview))
            text.Children.Add(Ui.Text(s.OutputPreview, secondary: true, size: 12));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var durText = AutomationPortal.Editor.RtlLayout.KeepLtr(Ui.Text(HistoryRowVm.FriendlyDuration(s.DurationMs), secondary: true, size: 12));
        System.Windows.Documents.Typography.SetNumeralAlignment(durText, FontNumeralAlignment.Tabular);
        right.Children.Add(durText);
        var mark = new SymbolIcon(failedStep ? SymbolRegular.DismissCircle20 : SymbolRegular.CheckmarkCircle20) { FontSize = 18, Margin = new Thickness(10, 0, 0, 0) };
        mark.SetResourceReference(Control.ForegroundProperty, failedStep ? "DsCriticalBrush" : "DsSuccessBrush");
        right.Children.Add(mark);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var clear = new System.Windows.Controls.MenuItem { Header = Strings.Get("RunHistoryPage_ClearHistory"), Icon = new SymbolIcon(SymbolRegular.Delete20) };
        clear.Click += (_, _) => OnClear(sender, e);
        ClearButton.ContextMenu = AutomationPortal.Editor.RtlLayout.Apply(new ContextMenu { PlacementTarget = ClearButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, Items = { clear } });
        ClearButton.ContextMenu.IsOpen = true;
    }

    private async void OnClear(object sender, RoutedEventArgs e)
    {
        if (!await Prompts.ConfirmAsync(Window.GetWindow(this), Strings.Get("RunHistoryPage_ClearRunHistory"),
            Strings.Get("RunHistoryPage_DeleteTheWholeRun") + (_damagedLines > 0 ? " " + Strings.Get("RunHistoryPage_State_SomeUnread") : ""), Strings.Get("RunHistoryPage_ClearHistory2"), danger: true)) return;
        try { _host.History.Clear(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Clear run history: " + ex.Message);
            await Prompts.MessageAsync(Window.GetWindow(this), Strings.Get("RunHistoryPage_ClearRunHistory"), Strings.Format("RunHistoryPage_ClearFailed", ex.Message));
        }
        Reload();
    }
}
