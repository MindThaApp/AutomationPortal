using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Logic;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;

namespace AutomationPortal.App.Pages;

/// <summary>
/// The home of the app: a shelf switcher (Pinned, All, Snippets, Gallery) over the page that holds that shelf. The shelves are the existing
/// Library, Snippets and Gallery pages; this page hosts one at a time and keeps the switcher, the status line and its one action honest
/// through <see cref="LaunchpadStateModel"/>.
/// </summary>
public partial class LaunchpadPage : UserControl, IAppPage
{
    private readonly AppHost _host;
    private NavTarget _target = new(AppPage.Library);
    private FrameworkElement? _hosted;
    private string? _selected;
    private bool _subscribed;

    public LaunchpadPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Stream.Attach(host);
        Stream.RenderTransform = _streamSlide;
        Stream.OpenRequested += (_, _) => SetStreamOverlay(true);
        Stream.CloseRequested += (_, _) => SetStreamOverlay(false);
        SizeChanged += (_, _) => UpdateStreamLayout();
        ShelfHeader.SizeChanged += (_, e) => { if (e.WidthChanged) FitShelfHeader(); };
        foreach (var chip in new[] { PinnedShelf, AllShelf, SnippetsShelf, GalleryShelf }) chip.Checked += (_, _) => FitShelfHeader();
        // A click outside the opened stream closes it, like any flyout.
        PreviewMouseDown += (_, e) =>
        {
            if (_streamOverlay && e.OriginalSource is DependencyObject d && !Stream.IsAncestorOf(d) && !ReferenceEquals(d, Stream)) SetStreamOverlay(false);
        };
        // Drop a tile on the Pinned chip to pin it, on All to take it out of its folder (what the left pane's two top items did).
        WireShortcutDrop(PinnedShelf, $"{Strings.Get("MainWindow_Pinned_Tip")} (Ctrl+1)", sid => Main?.GetPage<LibraryPage>()?.PinShortcut(sid));
        WireShortcutDrop(AllShelf, $"{Strings.Get("MainWindow_AllShortcuts_Tip")} (Ctrl+2)", sid => Main?.GetPage<LibraryPage>()?.MoveToFolder(sid, null));
        Loaded += (_, _) => { Subscribe(); Refresh(); UpdateStreamLayout(); };
        Unloaded += (_, _) => Unsubscribe();
    }

    private MainWindow? Main => Window.GetWindow(this) as MainWindow ?? _host.MainWindow;

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Library.Changed += OnLibraryChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Library.Changed -= OnLibraryChanged;
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e) => Dispatcher.BeginInvoke(Refresh);

    /// <summary>Puts the page that holds the current shelf into the host. The main window picks it (it owns the page cache).</summary>
    public void Attach(FrameworkElement shelfPage)
    {
        if (ReferenceEquals(_hosted, shelfPage)) return;
        if (_hosted is LibraryPage old) { old.SelectionChanged -= OnSelectionChanged; old.Hosted = false; }
        _hosted = shelfPage;
        Host.Content = shelfPage;
        if (shelfPage is LibraryPage lib) { lib.Hosted = true; lib.SelectionChanged += OnSelectionChanged; }
        _selected = (shelfPage as LibraryPage)?.SelectedName;
    }

    /// <summary>The item that asks for the day stream itself (opens it over a narrow window).</summary>
    public const string DayItem = "day";

    public void Navigated(NavTarget target)
    {
        if (target.Item == DayItem)
        {
            target = target with { Item = null };
            _dayRequested = true;
            Dispatcher.BeginInvoke(UpdateStreamLayout, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        _target = target;
        (_hosted as IAppPage)?.Navigated(target);
        if (_hosted is LibraryPage lib) _selected = lib.SelectedName;
        Refresh();
    }

    private void OnSelectionChanged(object? sender, string? name)
    {
        _selected = name;
        Refresh();
    }

    public static LaunchpadShelf ShelfOf(AppPage page) => page switch
    {
        AppPage.Pinned => LaunchpadShelf.Pinned,
        AppPage.Snippets => LaunchpadShelf.Snippets,
        AppPage.Gallery => LaunchpadShelf.Gallery,
        _ => LaunchpadShelf.All,
    };

    public static NavTarget TargetOf(LaunchpadShelf shelf) => shelf switch
    {
        LaunchpadShelf.Pinned => new NavTarget(AppPage.Pinned),
        LaunchpadShelf.Snippets => new NavTarget(AppPage.Snippets),
        LaunchpadShelf.Gallery => new NavTarget(AppPage.Gallery),
        _ => new NavTarget(AppPage.Library),
    };

    private void Refresh()
    {
        var shelf = ShelfOf(_target.Page);
        var nav = EvaluateNav();
        var all = _host.Library.All;
        var pinned = all.Count(s => s.Pinned);
        var snippets = _host.Library.Snippets.Count;
        PinnedCount.Text = pinned.ToString();
        AllCount.Text = all.Count.ToString();
        FitShelfHeader();
        PinnedShelf.IsChecked = nav.HighlightedShelf == LaunchpadShelf.Pinned;
        AllShelf.IsChecked = nav.HighlightedShelf == LaunchpadShelf.All;
        SnippetsShelf.IsChecked = nav.HighlightedShelf == LaunchpadShelf.Snippets;
        GalleryShelf.IsChecked = nav.HighlightedShelf == LaunchpadShelf.Gallery;
        BuildFolderChips(nav);

        var store = _host.LibraryStore;
        var model = LaunchpadStateModel.Evaluate(new LaunchpadInput(shelf, LibraryLoaded: true, all.Count, pinned, snippets, _target.Query, _selected, AiReady(),
            ShortcutsAwayReason: LibraryPageStateModel.AwayReason(_host.Library.WhyReadOnly(LibraryChange.Shortcuts), store.IsLibraryMissing, store.FolderState),
            SnippetsAwayReason: LibraryPageStateModel.AwayReason(_host.Library.WhyReadOnly(LibraryChange.Snippets), store.IsLibraryMissing, store.FolderState)));
        StatusText.Text = model.StatusLine;
    }

    private NavigationModel EvaluateNav() =>
        NavigationStateModel.Evaluate(new NavInput(_target.Page, _target.FolderId,
            _host.Library.Folders.Select(f => new NavFolder(f.Id, f.Name, f.Icon)).ToList(), Window.GetWindow(this)?.ActualWidth ?? ActualWidth, null));

    private string? _chipSignature;

    /// <summary>Draws the folder chips from the navigation model; rebuilt only when the folders or the open folder change. With no folders the row holds one labelled "New folder" chip.</summary>
    private void BuildFolderChips(NavigationModel nav)
    {
        var sig = string.Join("|", nav.Chips.Select(c => $"{c.Id}:{c.Name}:{c.Icon}:{c.Current}")) + "#" + nav.FoldersState;
        if (sig == _chipSignature) return;
        _chipSignature = sig;
        FolderChips.Children.Clear();
        foreach (var c in nav.Chips)
        {
            var folderId = c.Id;
            var chip = CreateFolderChip(c, (Style)Resources["ShelfChip"], Strings.Get("MainWindow_Folder_Tip"),
                () => Main?.NavigateTo(new NavTarget(AppPage.Folder, folderId)), sid => Main?.GetPage<LibraryPage>()?.MoveToFolder(sid, folderId));
            var folder = _host.Library.Folders.FirstOrDefault(f => f.Id == folderId);
            if (folder is not null && Main is { } main) chip.ContextMenu = main.BuildFolderMenu(folder);
            FolderChips.Children.Add(chip);
        }
        var add = new Wpf.Ui.Controls.Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.FolderAdd24),
            Content = nav.NewFolderShowLabel ? Strings.Get("MainWindow_NewFolder2") : null,
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent, Margin = new Thickness(1, 0, 0, 4), ToolTip = nav.NewFolderTip,
        };
        System.Windows.Automation.AutomationProperties.SetName(add, Strings.Get("MainWindow_NewFolder"));
        System.Windows.Automation.AutomationProperties.SetHelpText(add, nav.NewFolderTip);
        System.Windows.Automation.AutomationProperties.SetAutomationId(add, "NewFolderChip");
        add.Click += async (_, _) => { if (Main is { } main) await main.CreateFolderAsync(); };
        Infrastructure.ReadOnlyUi.Disable(add, _host.Library.WhyReadOnly(LibraryChange.Folders));
        FolderChips.Children.Add(add);
    }

    /// <summary>The widest a folder chip's name gets before it is cut with an ellipsis. Names up to this width show in full; the tooltip always carries the whole name.</summary>
    public const double FolderChipMaxLabelWidth = 240;

    /// <summary>The chip's tooltip: the full folder name, then the drop hint on its own line.</summary>
    public static string FolderChipTip(string name, string dropHint) => string.IsNullOrWhiteSpace(dropHint) ? name : name + Environment.NewLine + dropHint;

    /// <summary>One folder chip: icon and name (trimmed with an ellipsis only past <see cref="FolderChipMaxLabelWidth"/>), the full name plus the drop hint as its tooltip, and a drop target for shortcut tiles.</summary>
    public static RadioButton CreateFolderChip(NavFolderChip c, Style? style, string dropHint, Action onClick, Action<Guid> onDrop)
    {
        var label = new TextBlock { Text = c.Name, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = FolderChipMaxLabelWidth, TextTrimming = TextTrimming.CharacterEllipsis };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Wpf.Ui.Controls.SymbolIcon(AutomationPortal.App.Infrastructure.Icons.Parse(c.Icon)) { FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(label);
        var chip = new RadioButton { Content = content, GroupName = "Folder", IsChecked = c.Current, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(1, 1, 6, 5), MinWidth = 44 };
        if (style is not null) chip.Style = style;
        System.Windows.Automation.AutomationProperties.SetName(chip, c.Name);
        System.Windows.Automation.AutomationProperties.SetAutomationId(chip, "FolderChip_" + c.Id);
        chip.Click += (_, _) => onClick();
        WireShortcutDrop(chip, FolderChipTip(c.Name, dropHint), onDrop);
        return chip;
    }

    /// <summary>Makes an element accept a dragged shortcut (the tile drag format) and hand its id on; moved here unchanged from the left pane.</summary>
    private static void WireShortcutDrop(FrameworkElement item, string toolTip, Action<Guid> onDrop)
    {
        item.AllowDrop = true;
        item.ToolTip = toolTip;
        System.Windows.Automation.AutomationProperties.SetHelpText(item, toolTip);
        item.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(LibraryPage.DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        item.Drop += (_, e) =>
        {
            if (SidebarDrop.TryParseShortcutId(e.Data.GetData(LibraryPage.DragFormat), out var sid))
            {
                onDrop(sid);
                e.Handled = true;
            }
        };
    }

    private bool AiReady()
    {
        try { return ShortcutAiService.IsReady(_host.Services); }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return false; }
    }

    private bool _streamOverlay;
    private bool _dayRequested;
    private readonly System.Windows.Media.TranslateTransform _streamSlide = new();

    /// <summary>Below 900 px window width the stream folds into a 48 px rail; opening it lays it over the launchpad.</summary>
    private void UpdateStreamLayout()
    {
        var width = Window.GetWindow(this)?.ActualWidth ?? ActualWidth;
        var narrow = width > 0 && width < DayStreamStateModel.NarrowBelow;
        if (!narrow) _streamOverlay = false;
        if (_dayRequested && width > 0)
        {
            _dayRequested = false;
            if (narrow) { _streamOverlay = true; Dispatcher.BeginInvoke(() => SetStreamOverlay(true, force: true)); }
        }
        StreamColumn.Width = new GridLength(narrow ? 48 + 16 + 8 : 360 + 16);
        FitShelfHeader();
        var overlay = narrow && _streamOverlay;
        Grid.SetColumn(Stream, overlay ? 0 : 1);
        Grid.SetColumnSpan(Stream, overlay ? 2 : 1);
        Stream.Width = narrow && !overlay ? 48 : 360;
        Panel.SetZIndex(Stream, overlay ? 10 : 0);
        Stream.Effect = overlay ? AutomationPortal.Editor.HighContrast.Shadow(24, 4, 0.22) : null;
        Stream.SetLayout(narrow, overlay);
    }

    /// <summary>In a narrow window the shelf labels give way to icons and counts (see <see cref="ShelfPillFit"/>); the names stay in each chip's tooltip and automation name.</summary>
    private void FitShelfLabels()
    {
        var chips = new[] { (PinnedShelf, PinnedLabel), (AllShelf, AllLabel), (SnippetsShelf, SnippetsLabel), (GalleryShelf, GalleryLabel) };
        double WidthWith(Func<RadioButton, bool> show)
        {
            foreach (var (chip, label) in chips) label.Visibility = show(chip) ? Visibility.Visible : Visibility.Collapsed;
            // A visibility change only dirties the label until the next layout pass, so dirty the whole pill to measure it now.
            InvalidateTree(ShelfPill);
            ShelfPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return ShelfPill.DesiredSize.Width;
        }
        var all = WidthWith(_ => true);
        var selected = WidthWith(c => c.IsChecked == true);
        // The header grows to its content, so what the switcher may take is what is left of the page beside the stream column.
        var left = Math.Max(Root.ColumnDefinitions[0].MinWidth, ActualWidth - StreamColumn.Width.Value);
        var available = left - ShelfHeader.Margin.Left - ShelfHeader.Margin.Right;
        var fit = ShelfPillFit.Fit(ActualWidth > 0 ? available : 0, all, selected);
        foreach (var (chip, label) in chips)
            label.Visibility = fit == ShelfLabels.All || (fit == ShelfLabels.SelectedOnly && chip.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void InvalidateTree(DependencyObject o)
    {
        if (o is UIElement e) e.InvalidateMeasure();
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) InvalidateTree(System.Windows.Media.VisualTreeHelper.GetChild(o, i));
    }

    /// <summary>The status line sits beside the shelf switcher, or under it when that would squeeze it into a narrow column.</summary>
    private void FitShelfHeader()
    {
        FitShelfLabels();
        ShelfPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var room = ShelfHeader.ActualWidth - ShelfPill.DesiredSize.Width - 16;
        var below = ShelfHeader.ActualWidth > 0 && room < 260;
        Grid.SetRow(StatusHost, below ? 1 : 0);
        Grid.SetColumn(StatusHost, below ? 0 : 1);
        Grid.SetColumnSpan(StatusHost, below ? 2 : 1);
        StatusHost.Margin = below ? new Thickness(4, 8, 0, 0) : new Thickness(16, 0, 0, 0);
    }

    private void SetStreamOverlay(bool open, bool force = false)
    {
        if (_streamOverlay == open && !force) return;
        _streamOverlay = open;
        UpdateStreamLayout();
        if (open)
        {
            // Slides in from the rail's side with the shared settle curve; reduced motion makes it a short fade.
            AutomationPortal.Editor.Motion.Animate(_streamSlide, System.Windows.Media.TranslateTransform.XProperty, 24, 0, AutomationPortal.Editor.MotionRole.EnterLong);
            AutomationPortal.Editor.Motion.Animate(Stream, OpacityProperty, 0, 1, AutomationPortal.Editor.MotionRole.EnterLong);
            Dispatcher.BeginInvoke(() => Stream.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First)), System.Windows.Threading.DispatcherPriority.Input);
        }
        else Dispatcher.BeginInvoke(() => Stream.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First)), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>"Schedule…" on a tile: opens the stream (over the launchpad when it is a rail) with the schedule card for that shortcut.</summary>
    public void ScheduleShortcut(Guid shortcutId)
    {
        UpdateStreamLayout();
        var width = Window.GetWindow(this)?.ActualWidth ?? ActualWidth;
        if (width > 0 && width < DayStreamStateModel.NarrowBelow) SetStreamOverlay(true);
        Dispatcher.BeginInvoke(() => Stream.BeginSchedule(shortcutId), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Developer aid (throwaway data root only): schedules a shortcut by name through the stream's UI Automation route, as an out-of-process test would.</summary>
    public void ScheduleThroughAutomation(string shortcutName)
    {
        UpdateStreamLayout();
        var width = Window.GetWindow(this)?.ActualWidth ?? ActualWidth;
        if (width > 0 && width < DayStreamStateModel.NarrowBelow) SetStreamOverlay(true);
        Dispatcher.BeginInvoke(() =>
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Stream);
            (peer?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Value) as System.Windows.Automation.Provider.IValueProvider)?.SetValue("schedule shortcut " + shortcutName);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>"Peek" on a tile (or Space): opens the stream (over the launchpad when it is a rail) with the Peek card for that shortcut.</summary>
    public void PeekShortcut(Guid shortcutId)
    {
        UpdateStreamLayout();
        var width = Window.GetWindow(this)?.ActualWidth ?? ActualWidth;
        if (width > 0 && width < DayStreamStateModel.NarrowBelow) SetStreamOverlay(true);
        Dispatcher.BeginInvoke(() => Stream.BeginPeek(shortcutId), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnShelfClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<LaunchpadShelf>(tag, out var shelf))
            Main?.NavigateTo(TargetOf(shelf));
    }
}
