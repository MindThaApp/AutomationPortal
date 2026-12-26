using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.App.Controls;

/// <summary>
/// The small card that opens on the day stream when a tile is dropped on it (or "Schedule…" is chosen on a tile): a time, "Every day"
/// for today, one primary action and "More options", which opens the automation wizard with the shortcut and time filled in. What
/// shows and which controls work comes from <see cref="ScheduleDropStateModel"/>. Saving only creates an automation record through the
/// wizard's own state and the library; it never touches a file.
/// </summary>
public sealed class ScheduleCard : System.Windows.Controls.Border
{
    private readonly IScheduleHost _host;
    private readonly Guid _shortcutId;
    private readonly DateTime _day;
    private readonly TextBlock _title = new();
    private readonly TextBox _status = new();
    private readonly TextBox _time = new();
    private readonly CheckBox _repeat = new();
    private readonly Wpf.Ui.Controls.Button _primary = new();
    private readonly Button _more;
    private readonly StackPanel _fields = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    private ScheduleDropModel _model = null!;
    private string? _error;
    private bool _busy;

    /// <summary>The card was closed (Esc, the close button, or after scheduling).</summary>
    public event EventHandler? Closed;

    /// <summary>An automation was saved; the stream should show the day it runs on.</summary>
    public event EventHandler<DateTime>? Scheduled;

    /// <summary>The viewed day is over: the stream should start again on today.</summary>
    public event EventHandler? UseTodayRequested;

    public ScheduleCard(IScheduleHost host, Guid shortcutId, DateTime day, DateTime at, Style iconButton, Style linkButton)
    {
        _host = host;
        _shortcutId = shortcutId;
        _day = day.Date;
        CornerRadius = (CornerRadius)Application.Current.FindResource("DsRadiusCard");
        BorderThickness = new Thickness(1);
        Margin = new Thickness(12, 52, 12, 0);
        VerticalAlignment = VerticalAlignment.Top;
        // The card colour is translucent over the window: it sits on a solid floor so the rows behind never show through.
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "DsStrokeBrush");
        Effect = HighContrast.Shadow(24, 4, 0.22);
        Focusable = false;
        AutomationProperties.SetName(this, Strings.Get("Schedule_Name"));
        AutomationProperties.SetIsDialog(this, true);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var root = new StackPanel();

        // Title and the close button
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
        var closeTip = Strings.Get("Schedule_Close_Tip");
        close.ToolTip = closeTip;
        AutomationProperties.SetName(close, Strings.Get("Schedule_Close_Name"));
        AutomationProperties.SetHelpText(close, closeTip);
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        root.Children.Add(head);

        // The one honest status line, selectable
        _status.Style = null;
        _status.FocusVisualStyle = null;
        _status.IsReadOnly = true;
        _status.IsTabStop = false;
        _status.BorderThickness = new Thickness(0);
        _status.Background = System.Windows.Media.Brushes.Transparent;
        _status.Padding = new Thickness(0);
        _status.Margin = new Thickness(0, 4, 4, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.SetResourceReference(TextBox.FontSizeProperty, "DsFontSizeReadable");
        _status.SetResourceReference(TextBox.ForegroundProperty, "DsTextSecondaryBrush");
        AutomationProperties.SetName(_status, Strings.Get("Schedule_Status_Name"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        root.Children.Add(_status);

        // Time and "Every day"
        _time.Text = ScheduleDropStateModel.TimeText(at);
        _time.Width = 76;
        _time.MaxLength = 5;
        _time.VerticalContentAlignment = VerticalAlignment.Center;
        _time.ToolTip = Strings.Get("Schedule_Time_Tip");
        AutomationProperties.SetName(_time, Strings.Get("Schedule_Time_Name"));
        AutomationProperties.SetHelpText(_time, Strings.Get("Schedule_Time_Tip"));
        _time.TextChanged += (_, _) => { _error = null; Evaluate(); };
        _time.GotKeyboardFocus += (_, _) => _time.SelectAll();
        _fields.Children.Add(_time);
        _repeat.Content = Strings.Get("Schedule_Repeat");
        _repeat.Margin = new Thickness(12, 0, 0, 0);
        _repeat.VerticalAlignment = VerticalAlignment.Center;
        _repeat.ToolTip = Strings.Get("Schedule_Repeat_Tip");
        AutomationProperties.SetName(_repeat, Strings.Get("Schedule_Repeat"));
        AutomationProperties.SetHelpText(_repeat, Strings.Get("Schedule_Repeat_Tip"));
        _repeat.Click += (_, _) => { _error = null; Evaluate(); };
        _fields.Children.Add(_repeat);
        root.Children.Add(_fields);

        // The one action, and "More options"
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _primary.Padding = new Thickness(10, 4, 10, 4);
        _primary.Appearance = ControlAppearance.Primary;
        _primary.SetResourceReference(Control.FontSizeProperty, "DsFontSizeReadable");
        _primary.Click += (_, _) => _ = RunPrimaryAsync();
        actions.Children.Add(_primary);
        _more = new Button { Style = linkButton, Margin = new Thickness(12, 0, 0, 0) };
        var moreText = Strings.Get("Schedule_More");
        var moreTip = Strings.Get("Schedule_More_Tip");
        _more.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new SymbolIcon(SymbolRegular.Options16) { FontSize = 14, Margin = new Thickness(0, 0, 4, 0) }, new TextBlock { Text = moreText } },
        };
        _more.ToolTip = moreTip;
        AutomationProperties.SetName(_more, moreText);
        AutomationProperties.SetHelpText(_more, moreTip);
        _more.Click += (_, _) => _ = MoreOptionsAsync();
        actions.Children.Add(_more);
        root.Children.Add(actions);

        var face = new System.Windows.Controls.Border { Padding = new Thickness(14, 10, 10, 12), Child = root, CornerRadius = (CornerRadius)Application.Current.FindResource("DsRadiusCard") };
        face.SetResourceReference(BackgroundProperty, "DsCardBrush");
        Child = face;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && _time.IsKeyboardFocused && _primary.IsEnabled) { _ = RunPrimaryAsync(); e.Handled = true; }
        };
        Evaluate();
    }

    /// <summary>What the card shows now, for tests and the harness.</summary>
    public ScheduleDropModel Model => _model;

    /// <summary>Moves focus into the time field (select-all), the first thing to change.</summary>
    public void FocusTime()
    {
        if (_time.IsVisible) { _time.Focus(); Keyboard.Focus(_time); }
        else _primary.Focus();
    }

    private void Close() => Closed?.Invoke(this, EventArgs.Empty);

    private ScheduleDropModel Compute()
    {
        var now = DateTime.Now;
        var s = _host.Settings.Current;
        var paused = TrayMenuLogic.IsPaused(s.AutomationsPaused, s.AutomationsPausedUntil, DateTimeOffset.Now);
        var shortcut = _host.Library.GetById(_shortcutId);
        var typed = ScheduleDropStateModel.TryParseTime(_time.Text, out var t) ? _day + t.ToTimeSpan() : (DateTime?)null;
        var already = shortcut is not null && typed is { } at && ScheduleDropStateModel.IsAlreadyScheduled(_host.Library.Automations, _shortcutId, at);
        return ScheduleDropStateModel.Evaluate(new ScheduleDropInput(
            shortcut?.Name, _day, _time.Text, _repeat.IsChecked == true, now, paused,
            paused ? TrayMenuLogic.PauseStatus(true, s.AutomationsPausedUntil, DateTimeOffset.Now) : null,
            PlanFull: !_host.CanAddAutomation, already, _host.Library.WhyReadOnly(LibraryChange.Automations)));
    }

    private void Evaluate()
    {
        _model = Compute();
        _title.Text = _model.Title;
        _status.Text = _error ?? _model.StatusLine;
        _fields.Visibility = _model.ShowTimeField ? Visibility.Visible : Visibility.Collapsed;
        _repeat.Visibility = _model.ShowRepeat ? Visibility.Visible : Visibility.Collapsed;
        if (!_model.ShowRepeat) _repeat.IsChecked = false;
        _more.Visibility = _model.ShowMoreOptions ? Visibility.Visible : Visibility.Collapsed;
        _primary.Content = _model.PrimaryLabel;
        _primary.Icon = new SymbolIcon(PrimaryIcon(_model.Primary));
        _primary.ToolTip = _model.PrimaryTip;
        AutomationProperties.SetName(_primary, _model.PrimaryLabel);
        AutomationProperties.SetHelpText(_primary, _model.PrimaryTip);
        _primary.IsEnabled = !_busy;
    }

    private static SymbolRegular PrimaryIcon(ScheduleDropAction a) => a switch
    {
        ScheduleDropAction.Schedule => SymbolRegular.CalendarClock24,
        ScheduleDropAction.NextHour => SymbolRegular.Clock20,
        ScheduleDropAction.UseToday => SymbolRegular.CalendarToday24,
        ScheduleDropAction.Resume => SymbolRegular.Play16,
        ScheduleDropAction.OpenExisting => SymbolRegular.Open16,
        ScheduleDropAction.SeePlans => SymbolRegular.Premium20,
        _ => SymbolRegular.Dismiss16,
    };

    private Window? Owner => Window.GetWindow(this);

    private async Task RunPrimaryAsync()
    {
        if (_busy) return;
        switch (_model.Primary)
        {
            case ScheduleDropAction.Schedule: Save(); break;
            case ScheduleDropAction.NextHour:
                _time.Text = ScheduleDropStateModel.TimeText(ScheduleDropStateModel.NextFullHour(DateTime.Now));
                _time.Focus();
                break;
            case ScheduleDropAction.UseToday:
                // A past day can't hold a schedule: leave this card and start again on today.
                UseTodayRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ScheduleDropAction.Resume: _host.ResumeAutomations(); Evaluate(); break;
            case ScheduleDropAction.SeePlans: _host.AllowNewAutomation(Owner); break;
            case ScheduleDropAction.OpenExisting:
                if (_host is AppHost app && _model.At is { } at && ScheduleDropStateModel.FindScheduled(_host.Library.Automations, _shortcutId, at) is { } existing)
                {
                    _busy = true;
                    try { await AutomationWizardWindow.ShowAsync(app, Owner, null, existing); }
                    finally { _busy = false; }
                    Close();
                }
                break;
            default: Close(); break;
        }
    }

    private void Save()
    {
        if (_model.State != ScheduleDropState.Valid || _model.At is not { } at) return;
        try
        {
            var state = ScheduleDropStateModel.WizardStateFor(_shortcutId, at, _repeat.IsChecked == true && _model.ShowRepeat);
            _host.Library.SaveAutomation(state.Build(_shortcutId));
            Scheduled?.Invoke(this, at);
            Close();
        }
        catch (LibraryException ex)
        {
            _error = Strings.Format("Schedule_Error", ex.Message);
            Evaluate();
        }
    }

    private async Task MoreOptionsAsync()
    {
        if (_busy || _host is not AppHost app || _model.State != ScheduleDropState.Valid || _model.At is not { } at) return;
        var state = ScheduleDropStateModel.WizardStateFor(_shortcutId, at, _repeat.IsChecked == true && _model.ShowRepeat);
        _busy = true;
        try
        {
            var saved = await AutomationWizardWindow.ShowAsync(app, Owner, _shortcutId, null, state.TriggerId, state.TriggerValues);
            if (saved) Scheduled?.Invoke(this, at);
        }
        finally { _busy = false; }
        Close();
    }
}
