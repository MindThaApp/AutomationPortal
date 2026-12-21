using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.App.Controls;

/// <summary>
/// "Peek before run": a side card over the day stream that shows, step by step, what a shortcut would do, worked out by
/// <see cref="ShortcutPeek"/> (the runner's existing no-change modes). What shows and which buttons work comes from
/// <see cref="PeekStateModel"/>. Peeking never changes a file; only Run for real runs the shortcut, through the normal run.
/// </summary>
public sealed class PeekCard : Border
{
    private readonly AppHost _host;
    private readonly Guid _shortcutId;
    private readonly TextBlock _title = new();
    private readonly TextBox _status;
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _steps = new();
    private readonly ScrollViewer _stepsScroll;
    private readonly Border _details = new();
    private readonly TextBox _detailsText;
    // The primary action on a full-width row; the others share the row below in equal widths, so long labels still fit.
    private readonly StackPanel _actions = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly UniformGrid _secondary = new() { Rows = 1, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Dictionary<PeekAction, Wpf.Ui.Controls.Button> _buttons = new();
    private CancellationTokenSource? _cts;
    private PeekResult? _result;
    private bool _previewing;
    private PeekModel _model = null!;

    /// <summary>The card was closed (Esc, the close button, Run for real, Edit).</summary>
    public event EventHandler? Closed;

    public PeekCard(AppHost host, Guid shortcutId, Style iconButton)
    {
        _host = host;
        _shortcutId = shortcutId;
        CornerRadius = (CornerRadius)Application.Current.FindResource("DsRadiusCard");
        BorderThickness = new Thickness(1);
        Margin = new Thickness(12, 52, 12, 12);
        VerticalAlignment = VerticalAlignment.Stretch;
        // The card colour is translucent over the window: it sits on a solid floor so the rows behind never show through.
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "DsStrokeBrush");
        Effect = HighContrast.Shadow(24, 4, 0.22);
        Focusable = false;
        AutomationProperties.SetName(this, Strings.Get("Peek_Menu"));
        AutomationProperties.SetIsDialog(this, true);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // title
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // progress
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // steps
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // details
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // actions

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _title.FontWeight = FontWeights.SemiBold;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.SetResourceReference(TextBlock.FontSizeProperty, "DsFontSizeBody");
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level2);
        head.Children.Add(_title);
        var close = new Button { Style = iconButton, Content = new SymbolIcon(SymbolRegular.Dismiss20) { FontSize = 16 } };
        close.ToolTip = Strings.Get("Peek_Close_Tip");
        AutomationProperties.SetName(close, Strings.Get("Peek_Close"));
        AutomationProperties.SetHelpText(close, Strings.Get("Peek_Close_Tip"));
        close.Click += (_, _) => Close();
        _closeButton = close;
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        root.Children.Add(head);

        // The one honest status line, selectable
        _status = Selectable("", secondary: true);
        _status.Margin = new Thickness(0, 4, 4, 0);
        AutomationProperties.SetName(_status, Strings.Get("Peek_Status_Name"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Grid.SetRow(_status, 1);
        root.Children.Add(_status);

        _progress.SetResourceReference(Control.ForegroundProperty, "DsAccentBrush");
        AutomationProperties.SetName(_progress, Strings.Get("Peek_Status_Name"));
        Grid.SetRow(_progress, 2);
        root.Children.Add(_progress);

        _stepsScroll = new ScrollViewer
        {
            Content = _steps, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 10, 0, 0), Focusable = false,
        };
        _steps.Margin = new Thickness(0, 0, 12, 0);   // keeps the text clear of the overlay scroll bar
        AutomationProperties.SetName(_stepsScroll, Strings.Get("Peek_StepsList_Name"));
        Grid.SetRow(_stepsScroll, 3);
        root.Children.Add(_stepsScroll);

        // What went wrong, selectable, with Copy details
        var detailsRoot = new DockPanel();
        var copy = MakeButton(Strings.Get("Peek_CopyDetails"), SymbolRegular.Copy16, Strings.Get("Peek_CopyDetails_Tip"));
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 8, 0, 0);
        copy.Click += (_, _) => CopyDetails();
        DockPanel.SetDock(copy, Dock.Bottom);
        detailsRoot.Children.Add(copy);
        _detailsText = Selectable("");
        _detailsText.MaxHeight = 120;
        _detailsText.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _detailsText.IsTabStop = true;
        AutomationProperties.SetName(_detailsText, Strings.Get("Peek_Details_Name"));
        detailsRoot.Children.Add(_detailsText);
        _details.Child = detailsRoot;
        _details.Padding = new Thickness(10, 8, 10, 8);
        _details.Margin = new Thickness(0, 10, 0, 0);
        _details.BorderThickness = new Thickness(1);
        _details.CornerRadius = (CornerRadius)Application.Current.FindResource("DsRadiusControl");
        _details.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        _details.SetResourceReference(Border.BackgroundProperty, "DsHoverBrush");
        Grid.SetRow(_details, 4);
        root.Children.Add(_details);

        foreach (var (action, icon) in new[]
                 {
                     (PeekAction.RunForReal, SymbolRegular.Play16), (PeekAction.Stop, SymbolRegular.Stop16), (PeekAction.PeekAgain, SymbolRegular.ArrowClockwise16),
                     (PeekAction.Edit, SymbolRegular.Edit16), (PeekAction.Close, SymbolRegular.Dismiss16),
                 })
        {
            var b = MakeButton("", icon, "");
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(3, 0, 3, 0);
            var a = action;
            b.Click += (_, _) => Do(a);
            // A disabled button still says why in its tooltip.
            ToolTipService.SetShowOnDisabled(b, true);
            _buttons[action] = b;
        }
        Grid.SetRow(_actions, 5);
        root.Children.Add(_actions);

        var face = new Border { Padding = new Thickness(14, 10, 10, 12), Child = root, CornerRadius = (CornerRadius)Application.Current.FindResource("DsRadiusCard") };
        face.SetResourceReference(BackgroundProperty, "DsCardBrush");
        Child = face;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Space)
            {
                // Space opened the peek (Quick Look), so Space closes it. On a button it still presses that button, but never on key-repeat.
                if (e.IsRepeat) e.Handled = true;
                else if (e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase) { Close(); e.Handled = true; }
            }
        };
        Loaded += (_, _) => { _host.Library.Changed += OnLibraryChanged; _host.Runs.StateChanged += OnRunStateChanged; };
        Unloaded += (_, _) => { _host.Library.Changed -= OnLibraryChanged; _host.Runs.StateChanged -= OnRunStateChanged; _cts?.Cancel(); };
        Evaluate();
    }

    /// <summary>What the card shows now, for tests and the harness.</summary>
    public PeekModel Model => _model;

    /// <summary>What the last finished peek found, or null.</summary>
    public PeekResult? Result => _result;

    private Shortcut? Current => _host.Library.GetById(_shortcutId);

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e) => Dispatcher.BeginInvoke(Evaluate);
    private void OnRunStateChanged(object? sender, RunStateChangedEventArgs e) { if (e.ShortcutId == _shortcutId) Dispatcher.BeginInvoke(Evaluate); }

    /// <summary>Starts a peek on the shortcut as it is now. Never changes anything; a shortcut that asks for files shows the picker first.</summary>
    public async Task PeekAsync()
    {
        if (_previewing || Current is not { } shortcut || !ShortcutPeek.HasSteps(shortcut)) { Evaluate(); return; }
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _previewing = true;
        _result = null;
        Evaluate();
        PeekResult result;
        try
        {
            result = await Task.Run(() => ShortcutPeek.RunAsync(_host.Runner, _host.Actions, shortcut, ContentValue.Empty, DescribeStep, cts.Token, _host.Library));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("Peek failed: " + ex);
            result = new PeekResult
            {
                ShortcutId = shortcut.Id, ShortcutName = shortcut.Name, Stamp = ShortcutPeek.Stamp(shortcut, _host.Library),
                Outcome = cts.IsCancellationRequested ? PeekOutcome.Cancelled : PeekOutcome.Failed,
                Steps = Array.Empty<PeekStep>(), Plan = new FileChangePlan(), Error = ex.Message,
            };
        }
        if (!ReferenceEquals(_cts, cts)) return;   // a newer peek took over
        _previewing = false;
        _result = result;
        Evaluate();
    }

    /// <summary>The step's sentence, or null (the action's title) when a token holds text with variables in it: the sentence would
    /// drop them and read "It's . Right now it's ,".</summary>
    private string? DescribeStep(ActionInstance x)
    {
        if (_host.Actions.Describe(x.ActionId) is not { } d) return null;
        foreach (var seg in d.SummarySegments)
            if (seg.IsToken && seg.ParamKey is { } key && x.Parameters.TryGetValue(key, out var v) && v is TextValue t && t.Parts.Any(p => p.Var is not null))
                return null;
        return AutomationSentence.RenderSummary(d.SummarySegments, d.Parameters, x.Parameters);
    }

    private PeekInput Input()
    {
        var shortcut = Current;
        return new PeekInput(
            shortcut?.Name, shortcut is not null && ShortcutPeek.HasSteps(shortcut), _previewing, _result?.Outcome,
            _result?.ChangeCount ?? 0, _result?.CantPreviewCount ?? 0, _result?.Error, _result?.FailedStepTitle, _result?.FailedStepNumber,
            ChangedSincePeek: shortcut is not null && _result is not null && ShortcutPeek.Stamp(shortcut, _host.Library) != _result.Stamp,
            RunningNow: shortcut is not null && _host.Runs.IsRunning(shortcut.Id));
    }

    private PeekResult? _shownSteps;

    private void Evaluate()
    {
        _model = PeekStateModel.Evaluate(Input());
        _title.Text = _model.Title;
        _title.ToolTip = _model.Title;
        _status.Text = _model.StatusLine;
        _status.SetResourceReference(TextBox.ForegroundProperty, _model.IsCaution ? "DsCautionBrush" : "DsTextSecondaryBrush");
        _progress.Visibility = _model.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        _stepsScroll.Visibility = _model.ShowSteps ? Visibility.Visible : Visibility.Collapsed;
        _stepsScroll.Opacity = _model.State == PeekState.ChangedSincePeek ? 0.6 : 1;
        if (_model.ShowSteps && !ReferenceEquals(_shownSteps, _result)) ShowSteps();
        _details.Visibility = _model.ShowDetails ? Visibility.Visible : Visibility.Collapsed;
        _detailsText.Text = _model.ShowDetails ? _result?.Error ?? "" : "";

        var primaryButtons = new List<UIElement>();
        var secondaryButtons = new List<UIElement>();
        foreach (var c in _model.Controls.Where(c => c.Visible))
        {
            var b = _buttons[c.Action];
            ((StackPanel)b.Content).Children.OfType<TextBlock>().First().Text = c.Label;
            b.IsEnabled = c.Enabled;
            b.ToolTip = c.Tip;
            AutomationProperties.SetName(b, c.Label);
            AutomationProperties.SetHelpText(b, c.Tip);
            b.Appearance = c.Action == _model.Primary ? ControlAppearance.Primary : ControlAppearance.Secondary;
            (c.Action == _model.Primary ? primaryButtons : secondaryButtons).Add(b);
        }
        // The buttons are the same instances every time: only a change in which ones show, or their order, touches the panels (a button the user just used keeps its focus).
        SetChildren(_secondary, secondaryButtons);
        _secondary.Columns = Math.Max(1, secondaryButtons.Count);
        if (secondaryButtons.Count > 0) primaryButtons.Add(_secondary);
        SetChildren(_actions, primaryButtons);
    }

    /// <summary>Makes the panel hold exactly these children in this order, leaving it untouched when it already does.</summary>
    private static void SetChildren(Panel panel, IReadOnlyList<UIElement> wanted)
    {
        if (panel.Children.Count == wanted.Count && wanted.Select((c, i) => ReferenceEquals(panel.Children[i], c)).All(same => same)) return;
        panel.Children.Clear();
        foreach (var c in wanted) panel.Children.Add(c);
    }

    private void ShowSteps()
    {
        _shownSteps = _result;
        _steps.Children.Clear();
        if (_result is null) return;
        foreach (var s in _result.Steps)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 4, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(Dot(s));
            var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            var title = Selectable(s.Title, strong: true);
            AutomationProperties.SetName(title, Strings.Format("Peek_StepName", s.Number, s.Title));
            text.Children.Add(title);
            var line = Selectable(PeekStateModel.StepLine(s) + (s.Times > 1 ? " · " + Strings.Format("Peek_Kind_Times", s.Times) : ""), secondary: true);
            if (s.Kind == PeekStepKind.CantPreview) line.SetResourceReference(TextBox.ForegroundProperty, "DsCautionBrush");
            else if (s.Kind == PeekStepKind.Failed) line.SetResourceReference(TextBox.ForegroundProperty, "FlowFailBrush");
            text.Children.Add(line);
            var changes = PeekStateModel.ChangeLines(s);
            if (changes.Count > 0)
            {
                var list = Selectable(string.Join("\n", changes));
                list.Margin = new Thickness(0, 4, 0, 0);
                text.Children.Add(list);
            }
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            _steps.Children.Add(row);
        }
        // The list settles in rather than popping (reduced motion makes it a short fade).
        Motion.Animate(_steps, OpacityProperty, 0, 1, MotionRole.Enter);
    }

    private static FrameworkElement Dot(PeekStep s)
    {
        var (glyph, brush) = s.Kind switch
        {
            PeekStepKind.WouldChange => (SymbolRegular.DocumentEdit16, "FlowIdentityBrush"),
            PeekStepKind.CantPreview => (SymbolRegular.EyeOff16, "DsCautionBrush"),
            PeekStepKind.Failed => (SymbolRegular.ErrorCircle16, "FlowFailBrush"),
            PeekStepKind.Skipped => (SymbolRegular.ArrowForward16, "DsTextSecondaryBrush"),
            PeekStepKind.Flow => (SymbolRegular.BranchFork16, "DsTextSecondaryBrush"),
            PeekStepKind.Simulated => (SymbolRegular.Clock16, "DsTextSecondaryBrush"),
            _ => (SymbolRegular.Eye16, "DsTextSecondaryBrush"),
        };
        var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        dot.SetResourceReference(Border.BackgroundProperty, brush);
        var icon = new SymbolIcon(glyph) { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(SymbolIcon.ForegroundProperty, HighContrast.Active ? "DsTextPrimaryBrush" : Logic.StateDotInk.ForFill(brush));
        if (HighContrast.Active) { dot.Background = Brushes.Transparent; dot.BorderThickness = new Thickness(1); dot.BorderBrush = SystemColors.WindowTextBrush; }
        dot.Child = icon;
        AutomationProperties.SetName(dot, s.Number.ToString(System.Globalization.CultureInfo.CurrentCulture));
        return dot;
    }

    private void Do(PeekAction a)
    {
        switch (a)
        {
            case PeekAction.Stop: _cts?.Cancel(); break;
            case PeekAction.PeekAgain: _ = PeekAsync(); break;
            case PeekAction.Edit: _host.EditorLauncher.Open(_shortcutId); break;
            case PeekAction.RunForReal: RunForReal(); break;
            default: Close(); break;
        }
    }

    /// <summary>
    /// Runs the shortcut through the normal run (result bar, Undo, history), on the files picked while peeking. Only offered when the
    /// peek was of the shortcut as it is now and it isn't running. Having peeked counts as the one-time "before the first run" check.
    /// </summary>
    private void RunForReal()
    {
        Evaluate();
        if (!_model.Control(PeekAction.RunForReal).Enabled || Current is not { } s) return;
        _host.Settings.Update(x => { if (!x.FileChangeCheckedShortcutIds.Contains(s.Id)) x.FileChangeCheckedShortcutIds.Add(s.Id); });
        var picks = _result?.Picks is { IsEmpty: false } p ? p : null;
        _ = _host.Runs.RunAsync(s, null, RunSource.Library, previewPicks: picks);
        Close();
    }

    private void CopyDetails()
    {
        try { Clipboard.SetText(PeekStateModel.Details(_model, _result)); }
        catch (Exception ex) { AppLog.Write("Copy details failed: " + ex.Message); }
    }

    private void Close()
    {
        _cts?.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private System.Windows.Controls.Control? _closeButton;

    /// <summary>Moves focus to the close button, or to the primary button when that isn't "Run for real" (see <see cref="PeekStateModel.InitialFocusAfterPeek"/>).</summary>
    public void FocusPrimary()
    {
        System.Windows.Controls.Control? target = PeekStateModel.InitialFocusAfterPeek(_model) is { } a && _buttons.TryGetValue(a, out var b) ? b : _closeButton;
        if (target is { IsVisible: true, IsEnabled: true }) { target.Focus(); Keyboard.Focus(target); }
    }

    private static Wpf.Ui.Controls.Button MakeButton(string label, SymbolRegular icon, string tip)
    {
        var b = new Wpf.Ui.Controls.Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new SymbolIcon(icon) { FontSize = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            },
            Padding = new Thickness(8, 4, 8, 4),
            ToolTip = tip,
        };
        b.SetResourceReference(Control.FontSizeProperty, "DsFontSizeReadable");
        AutomationProperties.SetName(b, label);
        AutomationProperties.SetHelpText(b, tip);
        return b;
    }

    /// <summary>Read-only text that can be selected and copied.</summary>
    private static TextBox Selectable(string text, bool strong = false, bool secondary = false)
    {
        var t = new TextBox
        {
            Text = text, IsReadOnly = true, IsTabStop = false, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Padding = new Thickness(0), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            FocusVisualStyle = null,
        };
        t.Style = null;
        t.SetResourceReference(Control.FontSizeProperty, "DsFontSizeReadable");
        t.SetResourceReference(Control.ForegroundProperty, secondary ? "DsTextSecondaryBrush" : "DsTextPrimaryBrush");
        return t;
    }
}
