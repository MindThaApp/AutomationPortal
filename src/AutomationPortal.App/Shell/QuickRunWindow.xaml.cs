using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Integration;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Portal.Shell.Flyouts;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Shell;

public sealed class QuickRunRow : System.ComponentModel.INotifyPropertyChanged
{
    private string? _subtitle;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public QuickRunRow(QuickRunItem item)
    {
        Item = item;
        Title = item.Title;
        _subtitle = item.Subtitle;
        ActionLabel = item.ActionLabel;
        Symbol = Icons.Parse(item.Icon);
        Brush = AutomationPortal.Editor.HighContrast.Active ? Palette.Gradient(item.Color) : Palette.Category(item.Color) ?? Palette.Gradient(item.Color);
    }

    public QuickRunItem Item { get; }
    public string Title { get; }
    public string? Subtitle
    {
        get => _subtitle;
        set { if (_subtitle == value) return; _subtitle = value; PropertyChanged?.Invoke(this, new(nameof(Subtitle))); }
    }
    public string ActionLabel { get; }
    public SymbolRegular Symbol { get; }
    public Brush Brush { get; }

    /// <summary>What a screen reader announces for the result ("Say Hello, Short code: hi, Run").</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Subtitle, ActionLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>The Quick Run palette: borderless search popup in the middle of the active monitor.</summary>
public partial class QuickRunWindow : LightDismissWindow
{
    private readonly AppHost _host;
    private readonly ObservableCollection<QuickRunRow> _rows = new();
    private CancellationTokenSource? _cts;
    private string? _preset;
    private QuickRunItem? _locked;
    private bool _isAskingAi;
    private bool _hasAnswer;
    private bool _answerSucceeded;
    private string? _answerErrorMessage;
    private string? _aiProviderName;
    private QuickRunModel? _stateModel;

    public QuickRunWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Width = Math.Min(680, SystemParameters.WorkArea.Width * 0.95);
        ResultList.ItemsSource = _rows;

        var flyout = InitializeFlyout(
            RootGrid,
            FlyoutWindowTeardown.DwmCornerRound,
            WindowBackdropType.Acrylic,
            topmost: true,
            closeOnHide: false);
        flyout.CancelAnimations = CancelSlideAndFade;
        flyout.Dismissed += _ => { CancelAsk(); HideAnswer(); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) { CancelAsk(); HideAnswer(); } };

        // A shortcut that is still running shows the same count the tile shows ("12 of 40"), also when this window is opened mid-run.
        EventHandler<RunProgressEventArgs> onRunProgress = (_, e) => ShowProgress(e.ShortcutId, e.CountText ?? e.Text);
        EventHandler<RunStateChangedEventArgs> onRunState = (_, e) => { if (e.State != Services.TileRunState.Running) ShowProgress(e.ShortcutId, null); };
        _host.Runs.ProgressChanged += onRunProgress;
        _host.Runs.StateChanged += onRunState;
        Closed += (_, _) =>
        {
            _host.Runs.ProgressChanged -= onRunProgress;
            _host.Runs.StateChanged -= onRunState;
        };
    }

    private void CancelSlideAndFade()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Slide.Y = 0;
    }

    private void ShowProgress(Guid shortcutId, string? text)
    {
        foreach (var row in _rows.Where(r => r.Item.ShortcutId == shortcutId))
            row.Subtitle = text is null ? row.Item.Subtitle : text.Replace("\n", " ");
    }

    public void Open(string? presetInput)
    {
        _preset = string.IsNullOrWhiteSpace(presetInput) ? null : presetInput;
        _locked = null;
        Box.Text = "";
        UpdateChrome();
        _ = RefreshAsync();

        Opacity = AutomationPortal.Editor.Motion.Reduced ? 1 : 0;
        Flyout.Show(
            layoutBeforeShow: () => WindowPlacement.PlaceTopCenter(this, 0.18),
            afterShow: () =>
            {
                _host.Theme.Refresh(this);
                AutomationPortal.Editor.Motion.Animate(Slide, TranslateTransform.YProperty, -10, 0, AutomationPortal.Editor.MotionRole.Enter);
                AutomationPortal.Editor.Motion.Animate(this, OpacityProperty, 0, 1, AutomationPortal.Editor.MotionRole.Enter);
                Box.Focus();
                Keyboard.Focus(Box);
            });
    }

    // ---- searching -------------------------------------------------------------------------

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_locked is null) _ = RefreshAsync();
        else ShowLockedRow();
    }

    private async Task RefreshAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        var query = Box.Text;
        var context = new QuickRunContext { PresetInput = _preset };
        var failed = 0;
        try
        {
            var tasks = _host.QuickRunProviders.Select(async p =>
            {
                try { return await p.QueryAsync(query, context, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { AppLog.Write("Quick Run provider failed: " + ex.Message); Interlocked.Exchange(ref failed, 1); return Array.Empty<QuickRunItem>(); }
            }).ToList();
            var all = (await Task.WhenAll(tasks)).SelectMany(x => x).OrderByDescending(i => i.Score).Take(8).ToList();
            if (ct.IsCancellationRequested) return;
            _searchFailed = failed != 0;

            _rows.Clear();
            foreach (var item in all)
            {
                var row = new QuickRunRow(item);
                if (item.ShortcutId is { } sid && _host.Runs.IsRunning(sid) && _host.Runs.LatestProgress(sid) is { } p) row.Subtitle = (p.CountText ?? p.Text).Replace("\n", " ");
                _rows.Add(row);
            }
            var typed = query.Trim();
            HideAnswer();
            if (_locked is null && QuickRunFallbacks.Applies(typed, all))
            {
                // Nothing of the user's matched: ask the AI, or describe a new shortcut, instead of a dead end.
                var (ready, privacy, _) = QuickAskService.Status(_host.Services);
                foreach (var item in QuickRunFallbacks.Build(typed, ready, privacy, () => AskInlineAsync(typed), () => { GetAiReadySheet.Show(_host); return Task.CompletedTask; }, () => MakeShortcut(typed)))
                    _rows.Add(new QuickRunRow(item));
            }
            if (_locked is null && QuickRunFallbacks.RetryAt(_searchFailed, _rows.Select(r => r.Item).ToList()) is { } retryAt)
                _rows.Insert(retryAt, new QuickRunRow(QuickRunFallbacks.Retry(RefreshAsync)));
            if (_rows.Count > 0) ResultList.SelectedIndex = QuickRunFallbacks.SelectedAtFirst(_rows.Select(r => r.Item).ToList());
            ApplyStateModel();
            if (_locked is null) _ = AddRelatedAsync(typed, context, ct);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Adds shortcuts that are close in meaning after the text matches, once Portal AI Host has answered. The selection stays where it is.</summary>
    private async Task AddRelatedAsync(string typed, QuickRunContext context, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            var related = await _host.Semantic.RelatedShortcutsAsync(typed, ct);
            if (ct.IsCancellationRequested || related.Count == 0) return;
            var maker = _host.QuickRunProviders.OfType<ShortcutQuickRunProvider>().FirstOrDefault();
            if (maker is null) return;
            var have = new HashSet<Guid>(_rows.Where(r => r.Item.ShortcutId is not null).Select(r => r.Item.ShortcutId!.Value));
            var at = _rows.TakeWhile(r => r.Item.Id != "web-search" && !QuickRunFallbacks.IsFallback(r.Item)).Count();
            foreach (var (shortcut, _) in related.Where(r => r.Shortcut.ShowInQuickRun && have.Add(r.Shortcut.Id)).Take(4))
                _rows.Insert(at++, new QuickRunRow(maker.MakeRelated(shortcut, context)));
            ApplyStateModel();
        }
        catch (OperationCanceledException) { }
    }

    private void ShowLockedRow()
    {
        if (_locked is null) return;
        var item = _locked;
        var typed = Box.Text;
        _rows.Clear();
        _rows.Add(new QuickRunRow(new QuickRunItem
        {
            Id = item.Id, Title = "Run with input: " + (typed.Length == 0 ? "…" : typed), Subtitle = item.Title,
            Icon = item.Icon, Color = item.Color, Score = item.Score, ActionLabel = "Run", ShortcutId = item.ShortcutId,
            AcceptsInput = true, ExecuteAsync = item.ExecuteAsync,
        }));
        ResultList.SelectedIndex = 0;
        ApplyStateModel();
    }

    private string? _hint;
    private bool _searchFailed;

    private void UpdateChrome()
    {
        if (_locked is not null)
        {
            Placeholder.Text = Strings.Get("QuickRunWindow_TypeTheInput");
        }
        else if (_preset is not null)
        {
            Placeholder.Text = Strings.Get("QuickRunWindow_ChooseAShortcutTo");
        }
        else
        {
            Placeholder.Text = _hint ??= QuickRunHints.Next();
        }
        Placeholder.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyStateModel();
    }

    private void ApplyStateModel()
    {
        var model = QuickRunStateModel.Evaluate(new QuickRunInput(
            TotalLibraryCount: _host.Library.All.Count,
            ResultCount: _rows.Count,
            Query: Box.Text,
            LockedShortcutTitle: _locked?.Title,
            PresetText: _preset,
            IsAskingAi: _isAskingAi,
            HasAnswer: _hasAnswer,
            AnswerSucceeded: _answerSucceeded,
            AnswerErrorMessage: _answerErrorMessage,
            AiProviderName: _aiProviderName,
            SearchFailed: _searchFailed));
        _stateModel = model;

        Chip.Visibility = model.ShowChip ? Visibility.Visible : Visibility.Collapsed;
        ChipText.Text = model.ChipText;

        ResultList.Visibility = model.ShowResults ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = model.ShowEmptyState ? Visibility.Visible : Visibility.Collapsed;
        NoMatches.Text = model.StatusLine;
        if (model.ShowEmptyState)
        {
            EmptyStateAction.Content = model.EmptyStateActionLabel;
            EmptyStateAction.Icon = new SymbolIcon(model.PrimaryAction switch
            {
                QuickRunPrimaryAction.CreateShortcut => SymbolRegular.Add24,
                QuickRunPrimaryAction.TryAgain => SymbolRegular.ArrowClockwise24,
                _ => SymbolRegular.Dismiss24,
            });
            EmptyStateAction.ToolTip = model.EmptyStateActionTooltip;
            AutomationProperties.SetHelpText(EmptyStateAction, model.EmptyStateActionTooltip);
        }

        AnswerPanel.Visibility = model.ShowAnswerPanel ? Visibility.Visible : Visibility.Collapsed;
        CopyAnswer.IsEnabled = model.CanCopyAnswer;
        CopyAnswer.Visibility = model.CanCopyAnswer ? Visibility.Visible : Visibility.Collapsed;
        CopyAnswer.ToolTip = model.CopyAnswerTooltip;
        AutomationProperties.SetHelpText(CopyAnswer, model.CopyAnswerTooltip);

        StatusLineText.Text = model.StatusLine;
        StatusLineText.SetResourceReference(
            TextBlock.ForegroundProperty,
            model.IsCautionStatus ? "DsCautionBrush" : "DsTextSecondaryBrush");
        Hints.Text = model.HintsText;
    }

    private void OnEmptyStateAction(object sender, RoutedEventArgs e)
    {
        if (_stateModel is null) return;
        switch (_stateModel.PrimaryAction)
        {
            case QuickRunPrimaryAction.CreateShortcut:
                HideFlyout(FlyoutDismissReason.ProgrammaticHide);
                _host.EditorLauncher.OpenNew(null);
                break;
            case QuickRunPrimaryAction.TryAgain:
                _ = RefreshAsync();
                Box.Focus();
                break;
            case QuickRunPrimaryAction.ClearSearch:
                Box.Text = "";
                Box.Focus();
                Keyboard.Focus(Box);
                break;
        }
    }

    // ---- keys and clicks -------------------------------------------------------------------

    private void OnBoxKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                HideFlyout(FlyoutDismissReason.EscapeKey);
                e.Handled = true;
                break;
            case Key.Down:
                Move(1); e.Handled = true; break;
            case Key.Up:
                Move(-1); e.Handled = true; break;
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                // Shift+Enter peeks at what the shortcut would do, in the launchpad. It never runs anything, so it is always handled here.
                if (QuickRunEnterKey.Decide(true, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), ResultList.SelectedItem is QuickRunRow { Item.ShortcutId: not null }, _locked is not null) == QuickRunEnterAction.Peek
                    && ResultList.SelectedItem is QuickRunRow { Item.ShortcutId: { } peekId })
                { HideFlyout(FlyoutDismissReason.ProgrammaticHide); _host.PeekShortcut(peekId); }
                e.Handled = true; break;
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.Control && ResultList.SelectedItem is QuickRunRow { Item.ShortcutId: { } editId }:
                HideFlyout(FlyoutDismissReason.ProgrammaticHide); _host.EditorLauncher.Open(editId); e.Handled = true; break;
            case Key.Enter:
                _ = ExecuteSelectedAsync(); e.Handled = true; break;
            case Key.Tab:
                if (_locked is null && ResultList.SelectedItem is QuickRunRow row && row.Item.AcceptsInput)
                {
                    _locked = row.Item;
                    Box.Text = "";
                    UpdateChrome();
                    ShowLockedRow();
                }
                e.Handled = true;
                break;
            case Key.Back when _locked is not null && Box.Text.Length == 0:
                _locked = null;
                UpdateChrome();
                _ = RefreshAsync();
                e.Handled = true;
                break;
        }
    }

    private void Move(int delta)
    {
        if (_rows.Count == 0) return;
        var i = ResultList.SelectedIndex + delta;
        if (i < 0) i = _rows.Count - 1;
        if (i >= _rows.Count) i = 0;
        ResultList.SelectedIndex = i;
        ResultList.ScrollIntoView(ResultList.SelectedItem);
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: QuickRunRow row })
        {
            ResultList.SelectedItem = row;
            _ = ExecuteSelectedAsync();
            e.Handled = true;
        }
    }

    private async Task ExecuteSelectedAsync()
    {
        if (ResultList.SelectedItem is not QuickRunRow row) return;
        var typed = Box.Text;
        var input = _locked is not null ? typed : _preset;
        var item = row.Item;
        if (!item.KeepsWindowOpen) HideFlyout(FlyoutDismissReason.ProgrammaticHide);
        try
        {
            await item.ExecuteAsync(new QuickRunInvocation { Query = typed, Input = input });
        }
        catch (UserCancelledException) { }
        catch (Exception ex)
        {
            AppLog.Write("Quick Run failed: " + ex);
            _host.Notifications.Show(Strings.Get("QuickRunWindow_QuickRunCouldntDo"), ex is ActionException ? ex.Message : Strings.Get("QuickRunWindow_SomethingWentWrongTry"));
        }
    }

    // ---- Ask AI and Make a shortcut fall-backs ----------------------------------------------

    private CancellationTokenSource? _askCts;
    private string _answer = "";

    private void CancelAsk()
    {
        _askCts?.Cancel();
        _askCts = null;
    }

    private void HideAnswer()
    {
        CancelAsk();
        var wasVisible = _isAskingAi || _hasAnswer || AnswerPanel.Visibility == Visibility.Visible;
        _isAskingAi = false;
        _hasAnswer = false;
        _answerSucceeded = false;
        _answerErrorMessage = null;
        if (!wasVisible) return;
        UpdateChrome();
    }

    private void ShowAnswer(string text, string privacy, bool canCopy, bool isAsking = false)
    {
        _answer = canCopy ? text : "";
        _isAskingAi = isAsking;
        _hasAnswer = !isAsking;
        _answerSucceeded = canCopy;
        _answerErrorMessage = (!isAsking && !canCopy) ? text : null;
        AnswerText.Text = text;
        AnswerPrivacy.Text = privacy;
        AnswerPrivacy.Visibility = privacy.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CopyAnswer.Content = Strings.Get("QuickRunAnswer_Copy");
        ApplyStateModel();
    }

    private async Task AskInlineAsync(string question)
    {
        CancelAsk();
        var cts = _askCts = new CancellationTokenSource();
        var (_, privacy, name) = QuickAskService.Status(_host.Services);
        _aiProviderName = name;
        ShowAnswer(string.Format(Strings.Get("QuickRunAnswer_Asking"), name.Length > 0 ? name : "AI"), privacy, canCopy: false, isAsking: true);
        try
        {
            var selected = _preset;
            var result = await Task.Run(() => QuickAskService.AskAsync(_host.Services, question, selected, cts.Token));
            if (cts.IsCancellationRequested) return;
            if (result.NeedsSetup) { HideFlyout(FlyoutDismissReason.ProgrammaticHide); GetAiReadySheet.Show(_host); return; }
            ShowAnswer(result.Answer ?? result.Problem ?? "", result.Ok ? result.Privacy : "", result.Ok, isAsking: false);
        }
        catch (OperationCanceledException) { }
    }

    private Task MakeShortcut(string description)
    {
        if (ShortcutAiService.IsReady(_host.Services)) _host.EditorLauncher.OpenNew(null, new AutomationPortal.Editor.EditorOpenOptions(Describe: description));
        else GetAiReadySheet.Show(_host);
        return Task.CompletedTask;
    }

    private async void OnCopyAnswer(object sender, RoutedEventArgs e)
    {
        if (_answer.Length == 0) return;
        try
        {
            await _host.Services.Clipboard.SetAsync(AutomationPortal.Core.ContentValue.Text(_answer));
            CopyAnswer.Content = Strings.Get("QuickRunAnswer_Copied");
        }
        catch (Exception ex) { AppLog.Write("Quick Run copy failed: " + ex.Message); }
    }
}
