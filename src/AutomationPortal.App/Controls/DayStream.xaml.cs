using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Automation = AutomationPortal.Core.Automation;

namespace AutomationPortal.App.Controls;

/// <summary>
/// The day stream beside the launchpad: the day's runs above a Now line, the automations still to come below it as their sentences,
/// and event automations with switches at the bottom. It shows what already exists and reuses its machinery: the run history, each
/// run's own file-change record with the result bar's Undo (<see cref="RunUndo"/>), Run History for details, "Run again"
/// (<see cref="RunAgain"/>), the automations with the scheduler's next-run calculation, the automation wizard and the automation
/// switches (<see cref="AutomationToggle"/>). What it shows and which controls work comes from <see cref="DayStreamStateModel"/>.
/// </summary>
public partial class DayStream : UserControl
{
    private AppHost? _host;
    private IScheduleHost? _scheduleHost;
    private DateTime _day = DateTime.Today;
    private bool _followToday = true;
    private bool _subscribed;
    private int _loadToken;
    private DayData? _data;
    private DayStreamModel? _model;
    private readonly HashSet<string> _shownKeys = new();
    private KeyedRows? _rows;
    private KeyedRows? _eventRows;
    private readonly Dictionary<string, string> _notes = new();
    private readonly DispatcherTimer _minute = new(DispatcherPriority.Background);
    private Window? _hostWindow;
    private Grid? _nowLine;
    private TextBlock? _nowText;
    private bool _narrow;
    private bool _overlayOpen;

    /// <summary>The rail was clicked (narrow window): the page opens the stream over the launchpad.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>The overlay's close button or Esc.</summary>
    public event EventHandler? CloseRequested;

    public DayStream()
    {
        InitializeComponent();
        _minute.Tick += (_, _) => OnMinute();
        Loaded += (_, _) => { Subscribe(); Refresh(); };
        Unloaded += (_, _) => Unsubscribe();
        PreviewKeyDown += OnPreviewKeyDown;
        RailTrack.SizeChanged += (_, _) => DrawRail();
        AllowDrop = true;
        DragEnter += OnShortcutDragOver;
        DragOver += OnShortcutDragOver;
        DragLeave += (_, _) => ShowDropHint(false);
        Drop += OnShortcutDrop;
    }

    // ---- drag to schedule --------------------------------------------------------------------

    private ScheduleCard? _card;
    private Border? _dropHint;

    /// <summary>The schedule card is open (so Esc closes it before anything else).</summary>
    public bool IsScheduling => _card is not null;

    private static Guid? DraggedShortcut(DragEventArgs e) =>
        e.Data.GetDataPresent(LibraryPage.DragFormat) && Guid.TryParse(e.Data.GetData(LibraryPage.DragFormat) as string, out var id) ? id : null;

    /// <summary>A tile from the launchpad over the stream: it can be dropped to schedule, unless the stream is folded into its rail.</summary>
    private void OnShortcutDragOver(object sender, DragEventArgs e)
    {
        var ok = DraggedShortcut(e) is not null && _scheduleHost is not null && _model is { ShowRail: false };
        e.Effects = ok && (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDropHint(e.Effects != DragDropEffects.None);
        e.Handled = true;
    }

    private void OnShortcutDrop(object sender, DragEventArgs e)
    {
        ShowDropHint(false);
        e.Handled = true;
        if (e.Effects == DragDropEffects.None || DraggedShortcut(e) is not { } id) return;
        AcceptDroppedShortcut(id);
    }

    /// <summary>
    /// A shortcut was dropped on the stream: opens the schedule card for it on the day shown. The real drop and the test route (see
    /// <see cref="DayStreamAutomationPeer"/>) both end here; the card's own state model (<see cref="ScheduleDropStateModel"/>) decides
    /// whether it can be scheduled (missing shortcut, paused, plan, past day). False when nothing opened: the stream is folded into its
    /// rail, or has no app to ask.
    /// </summary>
    public bool AcceptDroppedShortcut(Guid shortcutId)
    {
        if (_scheduleHost is null || _model is { ShowRail: true }) return false;
        BeginSchedule(shortcutId, _day);
        return _card is not null;
    }

    /// <summary>The UI Automation route that hands a shortcut to <see cref="AcceptDroppedShortcut"/> exists (developer and test mode only; see <see cref="AppHost.AutomationDropRouteEnabled"/>).</summary>
    public bool AutomationDropRouteEnabled { get; internal set; }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DayStreamAutomationPeer(this);

    /// <summary>The test route: "schedule shortcut &lt;name or id&gt;" resolves the shortcut and drops it. An unknown name drops an id that matches nothing, so the card says so.</summary>
    internal bool DropByAutomation(string command)
    {
        const string verb = "schedule shortcut ";
        if (!AutomationDropRouteEnabled || _scheduleHost is null) return false;
        var text = command.Trim();
        if (!text.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) return false;
        var target = text[verb.Length..].Trim();
        var id = Guid.TryParse(target, out var g) ? g
            : _scheduleHost.Library.All.FirstOrDefault(x => string.Equals(x.Name, target, StringComparison.OrdinalIgnoreCase))?.Id ?? Guid.Empty;
        return AcceptDroppedShortcut(id);
    }

    private void ShowDropHint(bool show)
    {
        if (_dropHint is null)
        {
            if (!show || Content is not Grid root) return;
            var text = new TextBlock
            {
                Text = Strings.Get("Schedule_Drop"), FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetResourceReference(TextBlock.FontSizeProperty, "DsFontSizeBody");
            text.SetResourceReference(TextBlock.ForegroundProperty, "DsAccentTextBrush");
            _dropHint = new Border
            {
                IsHitTestVisible = false, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(2), Child = text,
                CornerRadius = (CornerRadius)FindResource("DsRadiusCard"), Opacity = 0.96,
            };
            _dropHint.SetResourceReference(Border.BorderBrushProperty, "FlowIdentityBrush");
            _dropHint.SetResourceReference(Border.BackgroundProperty, "DsHoverBrush");
            Panel.SetZIndex(_dropHint, 20);
            root.Children.Add(_dropHint);
        }
        _dropHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Opens the schedule card for a shortcut: from a drop on the stream, or from "Schedule…" on a tile (the keyboard path). Starts at the
    /// next full hour today, or the default morning time on another day.
    /// </summary>
    public void BeginSchedule(Guid shortcutId, DateTime? day = null)
    {
        if (_scheduleHost is null || Content is not Grid root) return;
        CloseSchedule();
        ClosePeek();
        var now = DateTime.Now;
        var d = (day ?? (_day < now.Date ? now.Date : _day)).Date;
        var card = new ScheduleCard(_scheduleHost, shortcutId, d, ScheduleDropStateModel.DefaultAt(d, now), (Style)FindResource("StreamIconButton"), (Style)FindResource("StreamLink"));
        card.Closed += (_, _) => { if (ReferenceEquals(_card, card)) CloseSchedule(); };
        card.Scheduled += (_, at) =>
        {
            if (at.Date != _day.Date) GoTo(at.Date);
            else Refresh();
        };
        card.UseTodayRequested += (_, _) => BeginSchedule(shortcutId, DateTime.Today);
        Panel.SetZIndex(card, 30);
        root.Children.Add(card);
        _card = card;
        card.RenderTransform = new TranslateTransform();
        Motion.Animate(card, OpacityProperty, 0, 1, MotionRole.Enter);
        Motion.Animate((TranslateTransform)card.RenderTransform, TranslateTransform.YProperty, -8, 0, MotionRole.Enter);
        Dispatcher.BeginInvoke(card.FocusTime, DispatcherPriority.Input);
    }

    private void CloseSchedule()
    {
        if (_card is null) return;
        var card = _card;
        _card = null;
        (Content as Grid)?.Children.Remove(card);
        // Focus goes back into the stream, not nowhere.
        Dispatcher.BeginInvoke(() => MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
    }

    /// <summary>The card, for tests and the harness.</summary>
    public ScheduleCard? Card => _card;

    /// <summary>Tests: a stand-in for the app, so a drop can be checked without starting it.</summary>
    internal void AttachScheduleHost(IScheduleHost host) => _scheduleHost = host;

    // ---- peek before run ---------------------------------------------------------------------

    private PeekCard? _peek;

    /// <summary>The peek card, for tests and the harness.</summary>
    public PeekCard? Peek => _peek;

    /// <summary>
    /// Opens the Peek card for a shortcut over the stream and starts the peek: what it would do, step by step, with nothing changed.
    /// One card at a time: it replaces an open schedule card or an earlier peek.
    /// </summary>
    public void BeginPeek(Guid shortcutId)
    {
        if (_scheduleHost is null || Content is not Grid root) return;
        CloseSchedule();
        ClosePeek();
        var card = new PeekCard(_host, shortcutId, (Style)FindResource("StreamIconButton"));
        card.Closed += (_, _) => { if (ReferenceEquals(_peek, card)) ClosePeek(); };
        Panel.SetZIndex(card, 30);
        root.Children.Add(card);
        _peek = card;
        card.RenderTransform = new TranslateTransform();
        Motion.Animate(card, OpacityProperty, 0, 1, MotionRole.Enter);
        Motion.Animate((TranslateTransform)card.RenderTransform, TranslateTransform.YProperty, -8, 0, MotionRole.Enter);
        Dispatcher.BeginInvoke(async () => { await card.PeekAsync(); card.FocusPrimary(); }, DispatcherPriority.Input);
    }

    private void ClosePeek()
    {
        if (_peek is null) return;
        var card = _peek;
        _peek = null;
        (Content as Grid)?.Children.Remove(card);
        Dispatcher.BeginInvoke(() => MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
    }

    public void Attach(AppHost host)
    {
        _host = host;
        _scheduleHost = host;
        AutomationDropRouteEnabled = host.AutomationDropRouteEnabled;
        if (IsLoaded) { Subscribe(); Refresh(); }
    }

    /// <summary>Set by the page from the window width (below 900 px the stream is a rail) and whether the overlay is open.</summary>
    public void SetLayout(bool narrow, bool overlayOpen)
    {
        if (_narrow == narrow && _overlayOpen == overlayOpen) return;
        _narrow = narrow;
        _overlayOpen = overlayOpen;
        Render(animate: false);
    }

    /// <summary>The status line, for tests and the page.</summary>
    public DayStreamModel? Model => _model;

    // ---- data -------------------------------------------------------------------------------

    /// <summary>What a load of the day found. Runs and their file-change records are read off the UI thread.</summary>
    private sealed record DayData(DateTime Day, IReadOnlyList<RunRecord> Runs, IReadOnlyDictionary<string, RunResultBarModel?> Bars, bool AnyRunsEver, string? HistoryError);

    private void Subscribe()
    {
        if (_subscribed || _host is null) return;
        _subscribed = true;
        _host.Runs.StateChanged += OnRunStateChanged;
        _host.Library.Changed += OnLibraryChanged;
        _host.Settings.Changed += OnSettingsChanged;
        AttachHostWindow();
        ArmMinute();
    }

    private void Unsubscribe()
    {
        if (!_subscribed || _host is null) return;
        _subscribed = false;
        _host.Runs.StateChanged -= OnRunStateChanged;
        _host.Library.Changed -= OnLibraryChanged;
        _host.Settings.Changed -= OnSettingsChanged;
        DetachHostWindow();
        _minute.Stop();
    }

    private bool IsHostWindowVisible =>
        _hostWindow is null || (_hostWindow.IsVisible && _hostWindow.WindowState != WindowState.Minimized);

    private void AttachHostWindow()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(_hostWindow, window)) return;
        DetachHostWindow();
        _hostWindow = window;
        if (_hostWindow is null) return;
        _hostWindow.IsVisibleChanged += OnHostIsVisibleChanged;
        _hostWindow.StateChanged += OnHostStateChanged;
    }

    private void DetachHostWindow()
    {
        if (_hostWindow is null) return;
        _hostWindow.IsVisibleChanged -= OnHostIsVisibleChanged;
        _hostWindow.StateChanged -= OnHostStateChanged;
        _hostWindow = null;
    }

    private void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => OnHostVisibilityChanged();

    private void OnHostStateChanged(object? sender, EventArgs e) => OnHostVisibilityChanged();

    private void OnHostVisibilityChanged()
    {
        if (!IsHostWindowVisible)
        {
            _minute.Stop();
            return;
        }
        if (_nowText is not null) _nowText.Text = NowLabel(DateTime.Now);
        Refresh();
        if (_subscribed) ArmMinute();
    }

    private void OnRunStateChanged(object? sender, RunStateChangedEventArgs e)
    {
        if (e.State is TileRunState.Succeeded or TileRunState.Failed) Dispatcher.BeginInvoke(Refresh);
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e) => Dispatcher.BeginInvoke(Refresh);

    private void OnSettingsChanged(object? sender, AppSettings e) => Dispatcher.BeginInvoke(() => Render(animate: false));

    /// <summary>Wakes on the next minute: the Now bubble's time, items that have come due, and midnight.</summary>
    private void ArmMinute()
    {
        if (!IsHostWindowVisible) return;
        var now = DateTime.Now;
        _minute.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(80);
        _minute.Start();
    }

    private void OnMinute()
    {
        _minute.Stop();
        var now = DateTime.Now;
        if (_followToday && _day != now.Date) { _day = now.Date; Refresh(); }
        else if (_data is not null && _day == now.Date && UpcomingItems(now).Count != _lastUpcoming) Refresh();   // something came due: it crosses the line
        else if (_nowText is not null) _nowText.Text = NowLabel(now);
        if (_subscribed) ArmMinute();
    }

    private int _lastUpcoming;

    /// <summary>Reads the day again (runs, file-change records) off the UI thread, then shows it. A newer call wins.</summary>
    public async void Refresh()
    {
        if (_host is null || !IsLoaded) return;
        var token = ++_loadToken;
        var day = _day;
        var now = DateTime.Now;
        if (_data is null || _data.Day != day) { _data = null; Render(animate: false); }   // loading
        var history = _host.History;
        var paths = _host.Paths;
        DayData data;
        try
        {
            data = await Task.Run(() => Load(history, paths, day, now));
        }
        catch (Exception ex)
        {
            AppLog.Write("Day stream couldn't read the run history: " + ex.Message);
            data = new DayData(day, Array.Empty<RunRecord>(), new Dictionary<string, RunResultBarModel?>(), false, ex.Message);
        }
        if (token != _loadToken || !IsLoaded) return;
        _data = data;
        Render(animate: true);
    }

    private static DayData Load(IRunHistory history, AutomationPortalPaths paths, DateTime day, DateTime now)
    {
        if (day.Date > now.Date) return new DayData(day, Array.Empty<RunRecord>(), new Dictionary<string, RunResultBarModel?>(), true, null);
        IReadOnlyList<RunRecord> runs;
        bool any;
        try
        {
            var start = new DateTimeOffset(day.Date);
            runs = DayStreamItems.RunsOn(history.Query(new RunHistoryFilter { Since = start, Limit = 500 }), day);
            any = runs.Count > 0 || history.Query(new RunHistoryFilter { Limit = 1 }).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return new DayData(day, Array.Empty<RunRecord>(), new Dictionary<string, RunResultBarModel?>(), false, ex.Message);
        }
        // Each run's own record of file changes, as the result bar reads it (what it did, and whether undo can put it back).
        var journal = new FileJournal(paths);
        var bars = new Dictionary<string, RunResultBarModel?>();
        foreach (var r in runs)
        {
            try { bars[r.RunId] = RunResultText.ForRun(r.ShortcutName, r.RunId, journal.Read(r.RunId)); }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { bars[r.RunId] = null; }
        }
        return new DayData(day, runs, bars, any, null);
    }

    private ShortcutFamily? FamilyOf(Guid shortcutId) =>
        _host?.Library.GetById(shortcutId) is { } s ? ShortcutFamilies.Of(s, _host.Actions) : null;

    private IReadOnlyList<PastStreamItem> PastItems() =>
        _data is null ? Array.Empty<PastStreamItem>()
            : _data.Runs.Select(r => DayStreamItems.Past(r, _data.Bars.GetValueOrDefault(r.RunId), FamilyOf(r.ShortcutId))).ToList();

    private IReadOnlyList<UpcomingStreamItem> UpcomingItems(DateTime now)
    {
        if (_host is null || _day < now.Date) return Array.Empty<UpcomingStreamItem>();
        var rows = new List<(Automation, string, string, ShortcutFamily?)>();
        foreach (var a in _host.Library.Automations)
        {
            if (!DayStreamItems.IsSchedule(a.Trigger.TriggerId) || _host.Library.GetById(a.ShortcutId) is not { } s) continue;
            var sentence = AutomationSentence.Build(a, _host.Triggers, _host.Conditions, _host.Library);
            var when = DayStreamItems.WhenSentence(WhenSummary.Text(a.Trigger.TriggerId, a.Trigger.Parameters, _host.Triggers), a.RunMode == RunMode.AskFirst, sentence.ConditionsText);
            rows.Add((a, s.Name, when, ShortcutFamilies.Of(s, _host.Actions)));
        }
        return DayStreamItems.Upcoming(rows, _day, now);
    }

    private IReadOnlyList<(Automation Automation, EventStreamItem Item)> EventItems()
    {
        if (_host is null) return Array.Empty<(Automation, EventStreamItem)>();
        var list = new List<(Automation, EventStreamItem)>();
        foreach (var a in _host.Library.Automations.OrderBy(a => a.CreatedAt))
        {
            if (DayStreamItems.IsSchedule(a.Trigger.TriggerId)) continue;
            var s = _host.Library.GetById(a.ShortcutId);
            var when = WhenSummary.Text(a.Trigger.TriggerId, a.Trigger.Parameters, _host.Triggers);
            if (string.IsNullOrWhiteSpace(when)) when = Strings.Get("AutomationSentence_ThisTriggerIsntAvailable");
            list.Add((a, new EventStreamItem(a.Id, when, s?.Name ?? "", a.Enabled, s is null ? null : ShortcutFamilies.Of(s, _host.Actions))));
        }
        return list;
    }

    // ---- render -----------------------------------------------------------------------------

    private void Render(bool animate)
    {
        if (_host is null) return;
        var now = DateTime.Now;
        var past = PastItems();
        var upcoming = UpcomingItems(now);
        var events = EventItems();
        _lastUpcoming = upcoming.Count;
        var s = _host.Settings.Current;
        var paused = TrayMenuLogic.IsPaused(s.AutomationsPaused, s.AutomationsPausedUntil, DateTimeOffset.Now);
        var model = DayStreamStateModel.Evaluate(new DayStreamInput(
            Loading: _data is null, HistoryError: _data?.HistoryError, Day: _day, Now: now,
            Ran: past.Count, Upcoming: upcoming.Count, Events: events.Count, EventsOn: events.Count(e => e.Item.Enabled),
            AnyRunsEver: _data?.AnyRunsEver ?? false, Paused: paused,
            PauseText: paused ? TrayMenuLogic.PauseStatus(true, s.AutomationsPausedUntil, DateTimeOffset.Now) : null,
            Narrow: _narrow, OverlayOpen: _overlayOpen,
            AutomationsAwayReason: LibraryPageStateModel.AwayReason(_host.Library.WhyReadOnly(LibraryChange.Automations), _host.LibraryStore.IsLibraryMissing, _host.LibraryStore.FolderState)));
        _model = model;

        StreamPanel.Visibility = model.ShowRail ? Visibility.Collapsed : Visibility.Visible;
        Underlay.Visibility = _overlayOpen && !model.ShowRail ? Visibility.Visible : Visibility.Collapsed;
        Rail.Visibility = model.ShowRail ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(Rail, Strings.Format("DayStream_Rail_Name", model.StatusLine));
        AutomationProperties.SetHelpText(Rail, model.PrimaryTip);
        Rail.ToolTip = model.StatusLine + "\n" + model.PrimaryTip;

        DayTitle.Text = model.DayTitle;
        DaySubtitle.Text = model.DaySubtitle;
        StatusText.Text = model.StatusLine;
        SetNav(BackButton, model.CanGoBack, model.BackTip, "DayStream_Back_Name");
        SetNav(ForwardButton, model.CanGoForward, model.ForwardTip, "DayStream_Forward_Name");
        CloseButton.Visibility = model.ShowClose ? Visibility.Visible : Visibility.Collapsed;

        // One action: in the header, or on the empty state when the day is empty (never both).
        var hasPrimary = model.Primary is not DayStreamAction.None and not DayStreamAction.OpenStream;
        PrimaryButton.Visibility = hasPrimary && !model.ShowEmpty ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButton.Content = model.PrimaryLabel;
        PrimaryButton.Icon = new SymbolIcon(PrimaryIcon(model.Primary));
        AutomationProperties.SetName(PrimaryButton, model.PrimaryLabel);
        ReadOnlyUi.Set(PrimaryButton, model.PrimaryEnabled ? null : model.PrimaryTip, model.PrimaryTip);

        EmptyReveal.Set(EmptyPanel, model.ShowEmpty);
        EmptyTitle.Text = model.EmptyTitle;
        EmptyButton.Visibility = hasPrimary ? Visibility.Visible : Visibility.Collapsed;
        EmptyButton.Content = model.PrimaryLabel;
        AutomationProperties.SetName(EmptyButton, model.PrimaryLabel);
        ReadOnlyUi.Set(EmptyButton, model.PrimaryEnabled ? null : model.PrimaryTip, model.PrimaryTip);

        ErrorPanel.Visibility = model.ShowErrorDetails ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Text = _data?.HistoryError ?? "";
        ListScroll.Visibility = model.ShowList ? Visibility.Visible : Visibility.Collapsed;

        BuildRows(model, past, upcoming, paused, now, animate);
        BuildEvents(model, events);
        DrawRail(past, upcoming, now);
    }

    private static void SetNav(Button b, bool enabled, string tip, string nameKey)
    {
        b.IsEnabled = enabled;
        b.ToolTip = tip;
        AutomationProperties.SetName(b, Strings.Get(nameKey));
        AutomationProperties.SetHelpText(b, tip);
    }

    private static SymbolRegular PrimaryIcon(DayStreamAction a) => a switch
    {
        DayStreamAction.Retry => SymbolRegular.ArrowClockwise16,
        DayStreamAction.NewAutomation => SymbolRegular.Add16,
        DayStreamAction.AllHistory => SymbolRegular.History20,
        DayStreamAction.Automations => SymbolRegular.Flash16,
        DayStreamAction.Resume => SymbolRegular.Play16,
        _ => SymbolRegular.CalendarToday24,
    };

    private static string NowLabel(DateTime now) => Strings.Format("DayStream_Now", now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));

    private void BuildRows(DayStreamModel model, IReadOnlyList<PastStreamItem> past, IReadOnlyList<UpcomingStreamItem> upcoming, bool paused, DateTime now, bool animate)
    {
        // Where the Now line was, so it can glide to its new place (the shared settle curve) instead of jumping.
        double? oldNowY = _nowLine is { IsVisible: true } && Rows.Children.Contains(_nowLine) ? _nowLine.TranslatePoint(new Point(0, 0), Rows).Y : null;
        var firstShow = _shownKeys.Count == 0;
        _rows ??= new KeyedRows(Rows);
        if (!model.ShowList) { _rows.Sync(Array.Empty<object>()); _shownKeys.Clear(); return; }

        // Patched in place by key: a row whose content is unchanged stays the same element (keeps focus, hover and scroll); only new or changed rows are built.
        var sequence = new List<object>();
        foreach (var p in past) sequence.Add(PastKeyedRow(p));
        if (model.ShowNowLine)
        {
            _nowLine ??= MakeNowLine();
            _nowText!.Text = NowLabel(now);
            sequence.Add(_nowLine);
        }
        foreach (var u in upcoming) sequence.Add(UpcomingKeyedRow(u, paused));
        var built = _rows.Sync(sequence);
        // A row that wasn't there before (a run that just finished, an item that crossed the line) cross-fades in.
        if (animate && !firstShow)
            foreach (var key in built)
                if (!_shownKeys.Contains(key) && _rows.Get(key) is { } fresh) Motion.Animate(fresh, OpacityProperty, 0, 1, MotionRole.EnterLong);
        _shownKeys.Clear();
        _shownKeys.UnionWith(_rows.Keys);

        // When the day first shows, bring Now into view with what just ran above it and what comes next below.
        if (firstShow && model.ShowNowLine && _nowLine is { } line)
            Dispatcher.BeginInvoke(() =>
            {
                if (!Rows.Children.Contains(line)) return;
                var y = line.TranslatePoint(new Point(0, 0), Rows).Y;
                ListScroll.ScrollToVerticalOffset(Math.Max(0, y - ListScroll.ViewportHeight * 0.55));
            }, DispatcherPriority.Loaded);

        if (_nowLine is not null && model.ShowNowLine && oldNowY is double was && animate)
        {
            Rows.UpdateLayout();
            var nowY = _nowLine.TranslatePoint(new Point(0, 0), Rows).Y;
            if (Math.Abs(nowY - was) > 0.5 && _nowLine.RenderTransform is TranslateTransform slide)
                Motion.Animate(slide, TranslateTransform.YProperty, was - nowY, 0, MotionRole.EnterLong, Motion.Settle);
        }
    }

    /// <summary>Everything that changes how a run's row looks or what its buttons do: when any of it changes the row is built again, otherwise it is kept.</summary>
    private KeyedRow PastKeyedRow(PastStreamItem p)
    {
        var note = _notes.TryGetValue(p.RunId, out var n) ? n : p.Note;
        var again = p.Outcome == StreamOutcome.DidntFinish && _host is not null
            ? RunHistoryActions.RunAgain(_host.Library.GetById(p.ShortcutId), inRecentlyDeleted: false) : null;
        var signature = string.Join("\u001f", p.RunId, p.ShortcutId, p.Name, p.At.Ticks, p.Outcome, p.Family, p.What, note, p.CanUndo, again?.Enabled, again?.Tooltip, again?.AsksForFiles);
        return new KeyedRow("run:" + p.RunId, signature, () => PastRow(p));
    }

    private KeyedRow UpcomingKeyedRow(UpcomingStreamItem u, bool paused) =>
        new($"next:{u.AutomationId}:{u.At:yyyyMMddHHmm}", string.Join("\u001f", u.Name, u.When, u.Family, u.AsksFirst, paused, u.ShortcutId), () => UpcomingRow(u, paused));

    private Grid MakeNowLine()
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 12), RenderTransform = new TranslateTransform(), IsHitTestVisible = false };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var bubble = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 2, 9, 2), Margin = new Thickness(30, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        bubble.SetResourceReference(Border.BackgroundProperty, "FlowNowBubbleBrush");
        _nowText = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _nowText.SetResourceReference(TextBlock.FontSizeProperty, "DsFontSizeReadable");
        _nowText.SetResourceReference(TextBlock.ForegroundProperty, "FlowNowBubbleTextBrush");
        System.Windows.Documents.Typography.SetNumeralAlignment(_nowText, FontNumeralAlignment.Tabular);
        bubble.Child = _nowText;
        g.Children.Add(bubble);
        var line = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-1, 0, 0, 0) };
        line.SetResourceReference(Shape.FillProperty, "FlowIdentityBrush");
        line.OpacityMask = new LinearGradientBrush(Colors.Black, Color.FromArgb(0, 0, 0, 0), 0);
        Grid.SetColumn(line, 1);
        g.Children.Add(line);
        AutomationProperties.SetName(g, Strings.Get("DayStream_NowLine_Name"));
        return g;
    }

    /// <summary>The row's three columns: time, the dot on the axis, the body.</summary>
    private static Grid RowGrid(DateTime at, FrameworkElement node, FrameworkElement body)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var time = new TextBlock { Text = at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) };
        time.SetResourceReference(TextBlock.FontSizeProperty, "DsFontSizeReadable");
        time.SetResourceReference(TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
        System.Windows.Documents.Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        g.Children.Add(time);
        node.Margin = new Thickness(0, 4, 0, 0);
        node.HorizontalAlignment = HorizontalAlignment.Center;   // on the axis line
        node.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(node, 1);
        g.Children.Add(node);
        body.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(body, 2);
        g.Children.Add(body);
        return g;
    }

    private static Border Dot(string fillKey, SymbolRegular glyph)
    {
        var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2) };
        dot.SetResourceReference(Border.BackgroundProperty, fillKey);
        dot.SetResourceReference(Border.BorderBrushProperty, "DsCardBrush");
        var icon = new SymbolIcon(glyph) { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(SymbolIcon.ForegroundProperty, Logic.StateDotInk.ForFill(fillKey));
        dot.Child = icon;
        return dot;
    }

    /// <summary>Read-only text that can be selected and copied (all text in the stream can).</summary>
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

    /// <summary>A click on the row's text opens the row like a click anywhere else, unless it selected some text to copy.</summary>
    private void ClickThrough(TextBox t, Action open) =>
        t.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(() => { if (t.SelectionLength == 0) open(); }, DispatcherPriority.Input);

    private static Button Link(string label, SymbolRegular icon, string tip, Action click, FrameworkElement styleSource)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new SymbolIcon(icon) { FontSize = 14, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, ToolTip = tip, Style = (Style)styleSource.FindResource("StreamLink") };
        AutomationProperties.SetName(b, label);
        AutomationProperties.SetHelpText(b, tip);
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private FrameworkElement PastRow(PastStreamItem p)
    {
        var (fill, glyph) = p.Outcome switch
        {
            StreamOutcome.Ran => ("FlowSuccessBrush", SymbolRegular.Checkmark16),
            StreamOutcome.DidntFinish => ("FlowFailBrush", SymbolRegular.Dismiss16),
            _ => ("DsTextSecondaryBrush", SymbolRegular.RecordStop16),
        };
        var body = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), BorderThickness = new Thickness(1) };
        body.SetResourceReference(Border.BackgroundProperty, p.Family is { } f ? ShortcutFamilies.TintKey(f) : "DsHoverBrush");
        body.SetResourceReference(Border.BorderBrushProperty, HighContrast.Active ? "DsStrokeBrush" : "FlowHoverBorderBrush");
        var stack = new StackPanel();
        void Open() => _host?.OpenRunHistory(p.RunId);
        var name = Selectable(p.Name, strong: true);
        ClickThrough(name, Open);
        stack.Children.Add(name);
        var outcome = Strings.Get(DayStreamItems.OutcomeKey(p.Outcome));
        var what = Selectable(string.IsNullOrEmpty(p.What) ? outcome : outcome + " · " + p.What, secondary: true);
        ClickThrough(what, Open);
        stack.Children.Add(what);
        var note = _notes.TryGetValue(p.RunId, out var n) ? n : p.Note;
        if (!string.IsNullOrEmpty(note)) { var nt = Selectable(note, secondary: true); nt.Margin = new Thickness(0, 2, 0, 0); stack.Children.Add(nt); }

        var links = new WrapPanel();
        if (p.CanUndo)
        {
            Button? undo = null;
            undo = Link(Strings.Get("DayStream_Undo"), SymbolRegular.ArrowUndo16, Strings.Get("DayStream_Undo_Tip"), () => UndoAsync(p, undo!), this);
            links.Children.Add(undo);
        }
        links.Children.Add(Link(Strings.Get("DayStream_Details"), SymbolRegular.Info16, Strings.Get("DayStream_Details_Tip"), Open, this));
        if (p.Outcome == StreamOutcome.DidntFinish && _host is not null)
        {
            var shortcut = _host.Library.GetById(p.ShortcutId);
            var again = RunHistoryActions.RunAgain(shortcut, inRecentlyDeleted: false);
            var run = Link(Strings.Get("DayStream_RunAgain"), SymbolRegular.ArrowRepeatAll16, again.Tooltip, () => _ = RunAgain.RunAsync(_host, Window.GetWindow(this), p.ShortcutId, again.AsksForFiles), this);
            run.IsEnabled = again.Enabled;
            links.Children.Add(run);
            links.Children.Add(Link(Strings.Get("DayStream_CopyDetails"), SymbolRegular.Copy16, Strings.Get("DayStream_CopyDetails_Tip"), () => CopyDetails(p.Record), this));
        }
        stack.Children.Add(links);
        body.Child = stack;

        var row = new Button { Style = (Style)FindResource("StreamRow"), Content = RowGrid(p.At, Dot(fill, glyph), body), ToolTip = Strings.Get("DayStream_Details_Tip") };
        AutomationProperties.SetName(row, Strings.Format("DayStream_RowRun_Name", p.Name, outcome, p.At.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) + (string.IsNullOrEmpty(p.What) ? "" : ". " + p.What));
        AutomationProperties.SetHelpText(row, Strings.Get("DayStream_Details_Tip"));
        row.Click += (_, _) => Open();
        HoverRim(row, body);
        return row;
    }

    private FrameworkElement UpcomingRow(UpcomingStreamItem u, bool paused)
    {
        var body = new Grid();
        var dash = new Rectangle { RadiusX = 8, RadiusY = 8, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
        dash.SetResourceReference(Shape.StrokeProperty, "DsStrokeBrush");
        body.Children.Add(dash);
        var stack = new StackPanel { Margin = new Thickness(10, 7, 10, 7) };
        void Edit()
        {
            if (_host?.Library.Automations.FirstOrDefault(a => a.Id == u.AutomationId) is { } automation)
                _ = AutomationWizardWindow.ShowAsync(_host, Window.GetWindow(this), null, automation);
        }
        var name = Selectable(u.Name, strong: true);
        ClickThrough(name, Edit);
        stack.Children.Add(name);
        var when = Selectable(u.When, secondary: true);
        ClickThrough(when, Edit);
        stack.Children.Add(when);
        body.Children.Add(stack);
        var row = new Button { Style = (Style)FindResource("StreamRow"), Content = RowGrid(u.At, Dot(u.Family is { } f ? ShortcutFamilies.BrushKey(f) : "DsTextSecondaryBrush", SymbolRegular.Clock16), body), ToolTip = Strings.Get("DayStream_Upcoming_Tip") };
        row.Opacity = paused ? 0.6 : 1;
        AutomationProperties.SetName(row, Strings.Format("DayStream_RowUpcoming_Name", u.Name, u.At.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), u.When));
        AutomationProperties.SetHelpText(row, Strings.Get("DayStream_Upcoming_Tip"));
        row.Click += (_, _) => Edit();
        return row;
    }

    /// <summary>A rim on hover (and in high contrast a system-colour border), so hover never rests on a fill alone.</summary>
    private static void HoverRim(Button row, Border body)
    {
        row.MouseEnter += (_, _) => body.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        row.MouseLeave += (_, _) => body.SetResourceReference(Border.BorderBrushProperty, HighContrast.Active ? "DsStrokeBrush" : "FlowHoverBorderBrush");
    }

    private void BuildEvents(DayStreamModel model, IReadOnlyList<(Automation Automation, EventStreamItem Item)> events)
    {
        EventsPanel.Visibility = model.ShowEvents ? Visibility.Visible : Visibility.Collapsed;
        _eventRows ??= new KeyedRows(EventRows);
        if (!model.ShowEvents || _host is null) { _eventRows.Sync(Array.Empty<object>()); return; }
        EventsCount.Text = Strings.Format("DayStream_EventsOn", events.Count(e => e.Item.Enabled));
        // The reason why the library can't be changed is part of the signature: the switch goes off, or on again, with it.
        var readOnly = _host.Library.WhyReadOnly(LibraryChange.Automations);
        // Patched in place by automation: after a click the switch the user used is the same control (it keeps focus); its value and the sentence are updated.
        var sequence = new List<object>();
        foreach (var (automation, e) in events)
            sequence.Add(new KeyedRow("event:" + automation.Id, DayStreamStateModel.EventRowSignature(e.When, e.ShortcutName, e.Family, readOnly), () => EventRow(automation, e),
                el => { if (((Grid)el).Tag is ToggleSwitch t && t.IsChecked != e.Enabled) t.IsChecked = e.Enabled; }));
        _eventRows.Sync(sequence);
    }

    private FrameworkElement EventRow(Automation automation, EventStreamItem e)
    {
        {
            var g = new Grid { MinHeight = 36 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new SymbolIcon(SymbolRegular.Flash16) { FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            icon.SetResourceReference(SymbolIcon.ForegroundProperty, e.Family is { } f ? ShortcutFamilies.BrushKey(f) : "DsTextSecondaryBrush");
            if (HighContrast.Active) icon.SetResourceReference(SymbolIcon.ForegroundProperty, "DsTextPrimaryBrush");
            g.Children.Add(icon);
            var sentence = Selectable(string.IsNullOrEmpty(e.ShortcutName) ? e.When : e.When + " → " + e.ShortcutName);
            sentence.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(sentence, 1);
            g.Children.Add(sentence);
            var toggle = new ToggleSwitch { IsChecked = e.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            var label = string.IsNullOrEmpty(e.ShortcutName) ? e.When : e.ShortcutName;
            AutomationProperties.SetName(toggle, Strings.Format("DayStream_EventToggle_Name", label));
            AutomationProperties.SetHelpText(toggle, Strings.Get("DayStream_EventToggle_Tip"));
            toggle.ToolTip = Strings.Get("DayStream_EventToggle_Tip");
            toggle.Click += (_, _) => { if (_host is not null) AutomationToggle.SetEnabled(_host.Library, automation, toggle.IsChecked == true); };
            Infrastructure.ReadOnlyUi.Disable(toggle, _host?.Library.WhyReadOnly(LibraryChange.Automations));
            Grid.SetColumn(toggle, 2);
            g.Children.Add(toggle);
            g.Tag = toggle;
            return g;
        }
    }

    // ---- rail -------------------------------------------------------------------------------

    private void DrawRail()
    {
        if (_model?.ShowRail == true) DrawRail(PastItems(), UpcomingItems(DateTime.Now), DateTime.Now);
    }

    /// <summary>The narrow rail: the day from midnight (top) to midnight (bottom), a dot per run and per automation to come, and the Now mark.</summary>
    private void DrawRail(IReadOnlyList<PastStreamItem> past, IReadOnlyList<UpcomingStreamItem> upcoming, DateTime now)
    {
        RailDots.Children.Clear();
        if (_model?.ShowRail != true) return;
        var h = RailTrack.ActualHeight;
        var w = RailTrack.ActualWidth;
        if (h <= 0 || w <= 0) return;
        double Y(DateTime t) => Math.Clamp((t - _day.Date).TotalHours / 24.0, 0, 1) * (h - 8);
        void RailDot(DateTime at, string key, bool hollow)
        {
            var e = new Ellipse { Width = 8, Height = 8, StrokeThickness = hollow ? 2 : 0 };
            if (hollow) { e.SetResourceReference(Shape.StrokeProperty, key); e.SetResourceReference(Shape.FillProperty, "DsCardBrush"); }
            else e.SetResourceReference(Shape.FillProperty, key);
            Canvas.SetLeft(e, w / 2 - 4);
            Canvas.SetTop(e, Y(at));
            RailDots.Children.Add(e);
        }
        foreach (var p in past) RailDot(p.At, p.Outcome == StreamOutcome.DidntFinish ? "FlowFailBrush" : p.Outcome == StreamOutcome.Ran ? "FlowSuccessBrush" : "DsTextSecondaryBrush", false);
        foreach (var u in upcoming) RailDot(u.At, u.Family is { } f ? ShortcutFamilies.BrushKey(f) : "DsTextSecondaryBrush", true);
        if (_day == now.Date)
        {
            var mark = new Border { Width = 22, Height = 4, CornerRadius = new CornerRadius(2) };
            mark.SetResourceReference(Border.BackgroundProperty, "FlowIdentityBrush");
            Canvas.SetLeft(mark, w / 2 - 11);
            Canvas.SetTop(mark, Y(now) + 2);
            RailDots.Children.Add(mark);
        }
    }

    // ---- actions ----------------------------------------------------------------------------

    /// <summary>
    /// The result bar's Undo, unchanged: within a few minutes of the run it undoes at once and says what it did; later it shows what it
    /// would undo and asks first (<see cref="RunUndo.AskFirst"/>). Nothing is overwritten; anything changed since the run is left alone.
    /// </summary>
    private async void UndoAsync(PastStreamItem p, Button button)
    {
        if (_host is null || !button.IsEnabled) return;
        button.IsEnabled = false;
        var paths = _host.Paths;
        try
        {
            var ask = await Task.Run(() => RunUndo.AskFirst(RunUndo.Read(paths, p.RunId), DateTimeOffset.Now));
            if (ask) await RunUndo.RunAsync(Window.GetWindow(this), paths, p.RunId);
            else
            {
                var (title, message, _) = await RunUndo.UndoWithoutAskingAsync(paths, p.RunId);
                _notes[p.RunId] = title + ". " + message;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Undo from the day stream failed: " + ex.Message);
            _notes[p.RunId] = Strings.Get("LibraryPage_CouldntUndo") + ". " + Strings.Get("LibraryPage_CouldntUndoWhy");
        }
        Refresh();
    }

    private static void CopyDetails(RunRecord r)
    {
        var text = RunHistoryActions.Summary(r, HistoryRowVm.SourceName(r.Source), HistoryRowVm.StatusName(r.Status));
        try { Clipboard.SetText(text); }
        catch (Exception ex) { AppLog.Write("Copy details failed: " + ex.Message); }
    }

    private void OnCopyError(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Strings.Get("DayStream_Status_HistoryUnavailable") + "\n" + ErrorText.Text); }
        catch (Exception ex) { AppLog.Write("Copy details failed: " + ex.Message); }
    }

    private void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_host is null || _model is null) return;
        switch (_model.Primary)
        {
            case DayStreamAction.Retry: _data = null; Refresh(); break;
            case DayStreamAction.NewAutomation: _ = AutomationWizardWindow.ShowAsync(_host, Window.GetWindow(this)); break;
            case DayStreamAction.AllHistory: _host.OpenRunHistory(); break;
            case DayStreamAction.Automations: (Window.GetWindow(this) as MainWindow)?.NavigateTo(new NavTarget(AppPage.Automations)); break;
            case DayStreamAction.Resume: _host.ResumeAutomations(); break;
            case DayStreamAction.OpenStream: OpenRequested?.Invoke(this, EventArgs.Empty); break;
        }
    }

    private void OnOpenRail(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnBack(object sender, RoutedEventArgs e) => GoTo(_day.AddDays(-1));

    private void OnForward(object sender, RoutedEventArgs e) => GoTo(_day.AddDays(1));

    private void GoTo(DateTime day)
    {
        var offset = (day.Date - DateTime.Today).Days;
        if (offset < -DayStreamStateModel.MaxDaysBack || offset > DayStreamStateModel.MaxDaysAhead) return;
        _day = day.Date;
        _followToday = offset == 0;
        _shownKeys.Clear();
        Refresh();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _peek is not null) { ClosePeek(); e.Handled = true; }
        else if (e.Key == Key.Escape && _card is not null) { CloseSchedule(); e.Handled = true; }
        else if (e.Key == Key.Escape && _overlayOpen) { CloseRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left && BackButton.IsEnabled) { GoTo(_day.AddDays(-1)); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right && ForwardButton.IsEnabled) { GoTo(_day.AddDays(1)); e.Handled = true; }
    }
}
