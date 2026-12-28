using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using AutomationPortal.Triggers;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

public partial class AutomationsPage : UserControl, IAppPage
{
    private readonly AppHost _host;
    private readonly EventHandler<LibraryChangedEventArgs> _onLibraryChanged;
    private readonly EventHandler<AppSettings> _onSettingsChanged;
    private readonly EventHandler<AutomationRanEventArgs> _onAutomationRan;
    private readonly EventHandler<Guid> _onStatusChanged;
    private readonly EventHandler<RunStateChangedEventArgs> _onRunStateChanged;
    private bool _loading;
    private bool _reloadQueued;
    private bool _subscribed;
    private AutomationsPageModel? _pageState;
    private RunResult? _testResult;

    public AutomationsPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        _onLibraryChanged = (_, e) =>
        {
            if (!(e.What.HasFlag(LibraryChange.Automations) || e.What.HasFlag(LibraryChange.Shortcuts)) || _reloadQueued) return;
            _reloadQueued = true;
            Dispatcher.BeginInvoke(() => { _reloadQueued = false; Reload(); });
        };
        _onSettingsChanged = (_, _) => Dispatcher.BeginInvoke(RefreshPaused);
        _onAutomationRan = (_, _) => Dispatcher.BeginInvoke(Reload);
        _onStatusChanged = (_, _) => Dispatcher.BeginInvoke(Reload);
        _onRunStateChanged = (_, e) =>
        {
            Dispatcher.BeginInvoke(UpdateTestButtons);
            if (e.Source == RunSource.Automation && e.State is TileRunState.Succeeded or TileRunState.Failed) Dispatcher.BeginInvoke(Reload);
        };
        Loaded += (_, _) => { Subscribe(); UpdateResponsiveLayout(); };
        Unloaded += (_, _) => Unsubscribe();
        SizeChanged += (_, _) => UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var w = ActualWidth;
        var narrowHeader = w > 0 && w < 640;
        Grid.SetRow(HeaderButtons, narrowHeader ? 1 : 0);
        Grid.SetColumn(HeaderButtons, narrowHeader ? 0 : 1);
        Grid.SetColumnSpan(HeaderButtons, narrowHeader ? 2 : 1);
        HeaderButtons.HorizontalAlignment = narrowHeader ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeaderButtons.Margin = narrowHeader ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);

        var narrowRow = w > 0 && w < 700;
        foreach (var card in RowsHost.Children.OfType<Border>())
        {
            if (card.Tag is WrapPanel right)
            {
                Grid.SetRow(right, narrowRow ? 1 : 0);
                Grid.SetColumn(right, narrowRow ? 1 : 2);
                right.HorizontalAlignment = narrowRow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                right.Margin = narrowRow ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
            }
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Library.Changed += _onLibraryChanged;
        _host.Settings.Changed += _onSettingsChanged;
        _host.TriggerHost.Automations.AutomationRan += _onAutomationRan;
        _host.TriggerHost.Automations.StatusChanged += _onStatusChanged;
        _host.Runs.StateChanged += _onRunStateChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Library.Changed -= _onLibraryChanged;
        _host.Settings.Changed -= _onSettingsChanged;
        _host.TriggerHost.Automations.AutomationRan -= _onAutomationRan;
        _host.TriggerHost.Automations.StatusChanged -= _onStatusChanged;
        _host.Runs.StateChanged -= _onRunStateChanged;
    }

    private Window? Owner => Window.GetWindow(this);

    public void Navigated(NavTarget target)
    {
        TestBar.Visibility = Visibility.Collapsed;
        Reload();
    }

    private void RefreshPaused()
    {
        var automations = _host.Library.Automations.OrderBy(a => a.CreatedAt).ToList();
        ApplyPageState(EvaluateState(automations));
    }

    private void OnPauseToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var paused = PauseToggle.IsChecked == true;
        _host.Settings.Update(s => { s.AutomationsPaused = paused; s.AutomationsPausedUntil = null; });
    }

    private AutomationsPageModel EvaluateState(IReadOnlyList<Automation> automations)
    {
        var enabledCount = 0;
        var problemCount = 0;
        Guid? firstProblemId = null;
        foreach (var a in automations)
        {
            if (!a.Enabled) continue;
            enabledCount++;
            var sentence = AutomationSentence.Build(a, _host.Triggers, _host.Conditions, _host.Library);
            var status = _host.TriggerHost.Automations.GetStatus(a.Id);
            if (sentence.TriggerMissing || sentence.ShortcutMissing || status.Error is { Length: > 0 })
            {
                problemCount++;
                firstProblemId ??= a.Id;
            }
        }

        var settings = _host.Settings.Current;
        return AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: automations.Count,
            EnabledCount: enabledCount,
            ProblemCount: problemCount,
            AutomationsPaused: settings.AutomationsPaused,
            AutomationsPausedUntil: settings.AutomationsPausedUntil,
            Now: DateTimeOffset.Now,
            FirstProblemAutomationId: firstProblemId,
            ReadOnlyReason: _host.Library.WhyReadOnly(LibraryChange.Automations),
            CanEnableAny: automations.Any(a => !a.Enabled && !IsReadOnly(a))));
    }

    private void ApplyPageState(AutomationsPageModel model)
    {
        _pageState = model;
        _loading = true;
        SubtitleText.Text = model.StatusLine;
        PauseToggle.Visibility = model.ShowPauseToggle ? Visibility.Visible : Visibility.Collapsed;
        ReadOnlyUi.Set(PauseToggle, model.PauseToggleEnabled ? null : model.PauseToggleTooltip, model.PauseToggleTooltip);
        PauseToggle.IsChecked = model.PauseToggleChecked;
        NewAutomationButton.Appearance = model.NewAutomationIsPrimary ? ControlAppearance.Primary : ControlAppearance.Secondary;
        ReadOnlyUi.Set(NewAutomationButton, model.CanChange ? null : model.StatusLine, Strings.Get("AutomationsPage_NewAutomation_Tip"));
        StatusBannerActionButton.Visibility = model.PrimaryAction == AutomationsPrimaryAction.None ? Visibility.Collapsed : Visibility.Visible;

        StatusBanner.Visibility = model.ShowStatusBanner ? Visibility.Visible : Visibility.Collapsed;
        if (model.ShowStatusBanner)
        {
            StatusBannerText.Text = model.StatusLine;
            StatusBannerActionButton.Content = model.PrimaryActionLabel;
            StatusBannerActionButton.ToolTip = model.PrimaryActionTooltip;
            System.Windows.Automation.AutomationProperties.SetName(StatusBannerActionButton, model.PrimaryActionLabel);
            System.Windows.Automation.AutomationProperties.SetHelpText(StatusBannerActionButton, model.PrimaryActionTooltip);

            var (bgKey, fgKey, icon, actionIcon) = model.BannerSeverity switch
            {
                AutomationsBannerSeverity.Critical => ("DsCriticalBackgroundBrush", "DsCriticalBrush", SymbolRegular.ErrorCircle24, SymbolRegular.Wrench24),
                AutomationsBannerSeverity.Caution => ("DsCautionBackgroundBrush", "DsCautionBrush", SymbolRegular.PauseCircle24, SymbolRegular.Play20),
                _ => ("DsCardBrush", "DsTextSecondaryBrush", SymbolRegular.Info24, SymbolRegular.Play20),
            };
            StatusBanner.SetResourceReference(Border.BackgroundProperty, bgKey);
            StatusBannerIcon.SetResourceReference(Control.ForegroundProperty, fgKey);
            StatusBannerIcon.Symbol = icon;
            StatusBannerActionButton.Icon = new SymbolIcon(actionIcon);
        }

        EmptyReveal.Set(EmptyState, model.ShowEmptyState);
        _loading = false;
    }

    private void OnStatusBannerAction(object sender, RoutedEventArgs e)
    {
        if (_pageState is null) return;
        switch (_pageState.PrimaryAction)
        {
            case AutomationsPrimaryAction.ResumeAll:
                _host.Settings.Update(s => { s.AutomationsPaused = false; s.AutomationsPausedUntil = null; });
                break;
            case AutomationsPrimaryAction.EnableAll:
                foreach (var a in _host.Library.Automations.ToList())
                {
                    if (!a.Enabled && !IsReadOnly(a)) SetEnabled(a, true);
                }
                break;
            case AutomationsPrimaryAction.FixFirstProblem:
                var target = _pageState.FirstProblemAutomationId is { } id
                    ? _host.Library.Automations.FirstOrDefault(a => a.Id == id)
                    : _host.Library.Automations.FirstOrDefault(a => a.Enabled);
                if (target is not null) _ = EditAsync(target);
                break;
        }
    }

    // ---- list ------------------------------------------------------------------------------

    private void Reload()
    {
        var automations = _host.Library.Automations.OrderBy(a => a.CreatedAt).ToList();
        var model = EvaluateState(automations);
        ApplyPageState(model);
        RowsHost.Children.Clear();
        _testButtons.Clear();
        if (!model.ShowList) return;

        var history = _host.History.Read(new RunHistoryFilter { Limit = JsonlRunHistory.MaxRecords });
        _historyComplete = history.Complete;
        var all = history.Runs.Where(r => r.Source == RunSource.Automation).ToList();
        var recent = all.Take(400).ToList();
        foreach (var a in automations) RowsHost.Children.Add(BuildRow(a, recent, all));
        UpdateTestButtons();
    }

    private readonly List<(Wpf.Ui.Controls.Button Button, Guid ShortcutId)> _testButtons = new();
    private bool _historyComplete = true;

    /// <summary>A shortcut runs once at a time, so its "Test now" waits until it is done.</summary>
    private void UpdateTestButtons()
    {
        foreach (var (button, id) in _testButtons)
            ReadOnlyUi.Set(button, _host.Runs.IsRunning(id) ? Strings.Get("AutomationsPage_AlreadyRunning") : null, Strings.Get("AutomationsPage_RunTheShortcutOnce"));
    }

    private UIElement BuildRow(Automation a, IReadOnlyList<RunRecord> recent, IReadOnlyList<RunRecord> all)
    {
        var model = AutomationSentence.Build(a, _host.Triggers, _host.Conditions, _host.Library);
        var trigger = _host.Triggers.Get(a.Trigger.TriggerId)?.Descriptor;

        var card = new Border { Style = (Style)FindResource("SurfaceCard"), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(16, 14, 16, 14) };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chip = Ui.Chip(trigger?.Icon ?? "Question24", "blue", 42, 22);
        chip.Margin = new Thickness(0, 0, 14, 0);
        chip.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(chip);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var sentence = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 15 };
        sentence.SetResourceReference(TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
        foreach (var part in model.Parts)
        {
            var run = new System.Windows.Documents.Run(part.Text);
            if (part.Kind == SentencePartKind.Token) { run.FontWeight = FontWeights.SemiBold; run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DsAccentTextBrush"); }
            else if (part.Kind == SentencePartKind.Shortcut) run.FontWeight = FontWeights.SemiBold;
            sentence.Inlines.Add(run);
        }
        text.Children.Add(sentence);
        if (model.ConditionsText.Length > 0) text.Children.Add(Ui.Text(model.ConditionsText, secondary: true, size: 12));

        var last = recent.FirstOrDefault(r => r.ShortcutId == a.ShortcutId);
        var (ranCount, ranLast) = RanTimes.For(a.ShortcutId, all);
        var lastLine = AutomationSentence.LastRunText(a.LastRun ?? (last is { Status: RunStatus.Succeeded or RunStatus.Failed } ? last.Started : null), DateTimeOffset.Now);
        // "Hasn't run yet" is only said when the whole history could be read.
        if (a.LastRun is null && last is null && !_historyComplete) lastLine = Strings.Get("RunHistoryPage_State_Unread");
        var lastTb = Ui.Text(lastLine, secondary: true, size: 12);
        System.Windows.Documents.Typography.SetNumeralAlignment(lastTb, FontNumeralAlignment.Tabular);
        text.Children.Add(lastTb);
        if (RanTimes.Text(ranCount, ranLast, DateTimeOffset.Now) is { } ranLine)
        {
            var ranTb = Ui.Text(ranLine, secondary: true, size: 12);
            System.Windows.Documents.Typography.SetNumeralAlignment(ranTb, FontNumeralAlignment.Tabular);
            text.Children.Add(ranTb);
        }
        if (last is { Status: RunStatus.Failed, ErrorMessage: { Length: > 0 } err } && (a.LastRun is null || last.Started >= a.LastRun.Value.AddMinutes(-1)))
        {
            var e = Ui.SelectableText(Strings.Format("AutomationsPage_LastRunDidntFinish", err), size: 12, brush: "DsCriticalBrush");
            text.Children.Add(e);
            text.Children.Add(FixButton(Strings.Get("AutomationsPage_SeeWhatHappened"), SymbolRegular.History24, () => _host.OpenRunHistory(last.RunId)));
        }
        if (!a.Enabled && a.PausedReason is { Length: > 0 } paused)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var p = Ui.SelectableText(Strings.Format("AutomationsPage_PausedReason", paused), size: 12, brush: "DsCautionBrush");
            p.VerticalAlignment = VerticalAlignment.Center;
            var resume = new Wpf.Ui.Controls.Button { Content = Strings.Get("DayStream_Action_Resume"), Icon = new SymbolIcon(SymbolRegular.Play20), Margin = new Thickness(10, 0, 0, 0),
                ToolTip = Strings.Get("AutomationsPage_TurnThisAutomationBack") };
            resume.Click += (_, _) => SetEnabled(a, true);
            row.Children.Add(p);
            if (!IsReadOnly(a)) row.Children.Add(resume);
            text.Children.Add(row);
        }
        var status = _host.TriggerHost.Automations.GetStatus(a.Id);
        if (status.Error is { Length: > 0 })
        {
            var err2 = Ui.SelectableText(Strings.Format("AutomationsPage_ProblemReason", status.Error), size: 12, brush: "DsCriticalBrush");
            text.Children.Add(err2);
            text.Children.Add(FixButton(Strings.Get("AutomationsPage_EditAutomation"), SymbolRegular.Edit24, () => _ = EditAsync(a, AutomationProblem.TriggerError)));
        }
        else if (status.LastSkipReason is { Length: > 0 }) text.Children.Add(Ui.SelectableText(Strings.Format("AutomationsPage_SkippedLastTime", status.LastSkipReason), size: 12, brush: "DsTextSecondaryBrush"));
        if (model.TriggerMissing)
        {
            text.Children.Add(Ui.SelectableText(Strings.Get("AutomationsPage_ThisAutomationCantRun"), size: 12, brush: "DsTextSecondaryBrush"));
            text.Children.Add(FixButton(Strings.Get("AutomationsPage_PickAnotherTrigger"), SymbolRegular.Edit24, () => _ = EditAsync(a, AutomationProblem.TriggerMissing)));
        }
        if (model.ShortcutMissing)
        {
            text.Children.Add(Ui.SelectableText(Strings.Get("AutomationsPage_TheShortcutItRuns"), size: 12, brush: "DsTextSecondaryBrush"));
            text.Children.Add(FixButton(Strings.Get("AutomationsPage_ChooseAnotherShortcut"), SymbolRegular.Edit24, () => _ = EditAsync(a, AutomationProblem.ShortcutMissing)));
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var narrowRow = ActualWidth > 0 && ActualWidth < 700;
        var right = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = narrowRow ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Margin = narrowRow ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0),
        };
        var test = new Wpf.Ui.Controls.Button { Content = Strings.Get("AutomationsPage_TestNow"), Icon = new SymbolIcon(SymbolRegular.Play20), Margin = new Thickness(0, 2, 0, 2), ToolTip = Strings.Get("AutomationsPage_RunTheShortcutOnce"), IsEnabled = !model.ShortcutMissing };
        test.Click += (_, _) => _ = TestAsync(a);
        if (!model.ShortcutMissing) _testButtons.Add((test, a.ShortcutId));
        var more = new Wpf.Ui.Controls.Button { Icon = new SymbolIcon(SymbolRegular.MoreHorizontal24), Appearance = ControlAppearance.Transparent, Margin = new Thickness(6, 2, 0, 2), ToolTip = Strings.Get("AutomationsPage_MoreOptions") };
        System.Windows.Automation.AutomationProperties.SetName(more, Strings.Get("AutomationsPage_MoreOptions"));
        more.Click += (_, _) => ShowMenu(a, more);
        var toggle = new ToggleSwitch { IsChecked = a.Enabled, Margin = new Thickness(10, 2, 0, 2), ToolTip = Strings.Get("AutomationsPage_TurnThisAutomationOn") };
        AutomationProperties.SetName(toggle, Strings.Get("AutomationsPage_TurnThisAutomationOn"));
        toggle.Click += (_, _) => SetEnabled(a, toggle.IsChecked == true);
        ReadOnlyUi.Disable(toggle, WhyReadOnly(a));
        var act = new Wpf.Ui.Controls.Button { Content = Strings.Get("AutomationsPage_Activity"), Appearance = ControlAppearance.Transparent, Margin = new Thickness(6, 2, 0, 2), ToolTip = Strings.Get("AutomationsPage_SeeWhenThisAutomation") };
        act.Click += (_, _) => _ = AutomationActivityDialog.ShowAsync(Owner, _host.TriggerHost.Automations.Activity, a.Id, ActivityTitle(a));
        right.Children.Add(test);
        right.Children.Add(act);
        right.Children.Add(more);
        right.Children.Add(toggle);
        Grid.SetRow(right, narrowRow ? 1 : 0);
        Grid.SetColumn(right, narrowRow ? 1 : 2);
        grid.Children.Add(right);
        card.Tag = right;

        card.Child = grid;
        card.Opacity = a.Enabled ? 1 : 0.6;
        card.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2 && e.OriginalSource is not (System.Windows.Controls.Primitives.ButtonBase or ToggleSwitch)) _ = EditAsync(a); };
        return card;
    }

    /// <summary>A button under a problem line. It only opens a window; nothing changes until the person confirms there.</summary>
    private static Wpf.Ui.Controls.Button FixButton(string label, SymbolRegular icon, Action open)
    {
        var b = new Wpf.Ui.Controls.Button { Content = label, Icon = new SymbolIcon(icon), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => open();
        return b;
    }

    private string ActivityTitle(Automation a) => _host.Library.GetById(a.ShortcutId)?.Name ?? "automation";

    private void SetEnabled(Automation a, bool enabled) => AutomationToggle.SetEnabled(_host.Library, a, enabled);

    private void ShowMenu(Automation a, FrameworkElement anchor)
    {
        var menu = AutomationPortal.Editor.RtlLayout.Apply(new ContextMenu());
        var edit = new Wpf.Ui.Controls.MenuItem { Header = "Edit", Icon = new SymbolIcon(SymbolRegular.Edit24) };
        edit.Click += (_, _) => _ = EditAsync(a);
        var activity = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("AutomationsPage_Activity"), Icon = new SymbolIcon(SymbolRegular.History24) };
        activity.Click += (_, _) => _ = AutomationActivityDialog.ShowAsync(Owner, _host.TriggerHost.Automations.Activity, a.Id, ActivityTitle(a));
        AutomationProperties.SetName(activity, "Activity");
        var open = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("AutomationsPage_OpenTheShortcut"), Icon = new SymbolIcon(SymbolRegular.Open24) };
        open.Click += (_, _) => _host.EditorLauncher.Open(a.ShortcutId);
        open.IsEnabled = _host.Library.GetById(a.ShortcutId) is not null;
        var delete = new Wpf.Ui.Controls.MenuItem { Header = "Delete", Icon = new SymbolIcon(SymbolRegular.Delete24) };
        delete.Click += async (_, _) =>
        {
            if (await Prompts.ConfirmAsync(Owner, Strings.Get("AutomationsPage_DeleteAutomation"), Strings.Get("AutomationsPage_DeleteThisAutomationThe"), "Delete", danger: true))
                _host.Library.DeleteAutomation(a.Id);
        };
        if (IsReadOnly(a))
            foreach (var item in new[] { edit, delete }) ReadOnlyUi.Disable(item, WhyReadOnly(a));
        menu.Items.Add(edit);
        menu.Items.Add(open);
        menu.Items.Add(activity);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---- actions ---------------------------------------------------------------------------

    /// <summary>Why it can't be switched, edited or deleted right now, or null.</summary>
    private string? WhyReadOnly(Automation a) => _host.Library.WhyReadOnly(LibraryChange.Automations) ?? (a.SchemaVersion > Automation.CurrentSchemaVersion ? a.PausedReason : null);
    private bool IsReadOnly(Automation a) => WhyReadOnly(a) is not null;

    private Task EditAsync(Automation a, AutomationProblem problem) => IsReadOnly(a) ? SayReadOnlyAsync(a) : AutomationWizardWindow.ShowAsync(_host, Owner, null, a, focus: AutomationFixTarget.For(problem));

    private Task EditAsync(Automation a) => IsReadOnly(a) ? SayReadOnlyAsync(a) : AutomationWizardWindow.ShowAsync(_host, Owner, null, a);

    private Task SayReadOnlyAsync(Automation a) => Prompts.MessageAsync(Owner, Strings.Get("AutomationsPage_EditAutomation"), WhyReadOnly(a) ?? "");

    private void OnNewAutomation(object sender, RoutedEventArgs e) => _ = AutomationWizardWindow.ShowAsync(_host, Owner);

    private void OnBrowseGallery(object sender, RoutedEventArgs e) => (Owner as MainWindow)?.NavigateTo(new NavTarget(AppPage.Gallery));

    /// <summary>
    /// Only the trigger's input is a sample: every step runs for real, including steps with their own fixed paths.
    /// The prompt says so and names the steps that can change or delete things.
    /// </summary>
    private string TestPrompt(Shortcut shortcut) => TestPromptText(shortcut, _host.Actions);

    internal static string TestPromptText(Shortcut shortcut, ActionRegistry actions)
    {
        var risky = shortcut.Actions
            .Where(x => x.Flow is not { Role: not FlowRole.Start })
            .Select(x => actions.Describe(x.ActionId) is { } d && d.IsDestructiveFor(x) ? d.Title : null)
            .OfType<string>().Distinct().ToList();
        var text = $"This runs \"{shortcut.Name}\" once now. Only what the trigger hands over is a sample (files in a temporary folder); every step runs for real, so steps that use their own folders or files act on them.";
        return risky.Count == 0 ? text : text + $"\n\nSteps that can change or delete things: {string.Join(", ", risky)}.";
    }

    private async Task TestAsync(Automation a)
    {
        if (_host.Library.GetById(a.ShortcutId) is not { } shortcut) return;
        if (_host.Runs.IsRunning(shortcut.Id)) { UpdateTestButtons(); return; }
        if (!await Prompts.ConfirmAsync(Owner, Strings.Get("AutomationsPage_TestNow"), TestPrompt(shortcut), Strings.Get("AutomationsPage_TestNow"))) return;

        // Sample files, pictures and folders live in a fresh temp sandbox, never in Documents or on a drive.
        SampleSandbox sandbox;
        try { sandbox = SampleSandbox.Create(_host.Paths); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Test now could not make the sample files: " + ex.Message);
            ShowTest(Strings.Get("AutomationsPage_TheTestDidntStart"), PlainCause.SampleFiles(ex), null, SymbolRegular.ErrorCircle24, failed: true);
            return;
        }
        RunResult? result;
        ShowTest(Strings.Get("AutomationsPage_Testing"), Strings.Format("AutomationsPage_TestingRunning", shortcut.Name), null, SymbolRegular.Play24, running: true);
        try { result = await _host.Runs.RunAsync(shortcut, SampleInputs.For(a, _host.Triggers, sandbox), RunSource.Automation); }
        finally { sandbox.Dispose(); }
        var kept = sandbox.HasLeftovers ? " " + Strings.Format("AutomationsPage_TestingLeftovers", sandbox.Folder) : "";

        _testResult = result;
        if (result is null) { ShowTest(Strings.Get("AutomationsPage_AlreadyRunning"), Strings.Format("AutomationsPage_TestingAlreadyRunning", shortcut.Name), null, SymbolRegular.Info24); return; }
        switch (result.Status)
        {
            case RunStatus.Succeeded or RunStatus.Stopped:
                ShowTest(Strings.Get("AutomationsPage_TheTestWorked"), Strings.Format("AutomationsPage_TestingNoProblems", shortcut.Name) + kept, result, SymbolRegular.CheckmarkCircle24, success: true);
                break;
            case RunStatus.Cancelled:
                ShowTest(Strings.Get("AutomationsPage_TheTestWasCancelled"), Strings.Get("AutomationsPage_YouStoppedTheShortcut") + kept, null, SymbolRegular.DismissCircle24);
                break;
            default:
                ShowTest(Strings.Get("AutomationsPage_TheTestDidntFinish"), (result.ErrorMessage ?? Strings.Get("UnattendedFailure_SomethingWentWrong")) + kept, result, SymbolRegular.ErrorCircle24, failed: true);
                break;
        }
    }

    private void ShowTest(string title, string message, RunResult? result, SymbolRegular icon, bool running = false, bool success = false, bool failed = false)
    {
        TestTitle.Text = title;
        TestMessage.Text = message;
        TestIcon.Symbol = icon;
        TestIcon.SetResourceReference(Control.ForegroundProperty, failed ? "DsCriticalBrush" : success ? "DsSuccessBrush" : "DsTextSecondaryBrush");
        TestBar.SetResourceReference(Border.BackgroundProperty, failed ? "DsCriticalBackgroundBrush" : success ? "DsSuccessBackgroundBrush" : "DsCardBrush");
        TestDetails.Visibility = result is not null && !running ? Visibility.Visible : Visibility.Collapsed;
        TestBar.Visibility = Visibility.Visible;
    }

    private void OnTestDetails(object sender, RoutedEventArgs e) => _host.OpenRunHistory(_testResult?.RunId);
    private void OnDismissTest(object sender, RoutedEventArgs e) => TestBar.Visibility = Visibility.Collapsed;
}
