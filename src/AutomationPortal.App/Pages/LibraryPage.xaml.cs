using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationPortal.App.Controls;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.App.ViewModels;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

public partial class LibraryPage : UserControl, IAppPage
{
    /// <summary>Raised when the selected tile changes: its name, or null when nothing is selected. The launchpad's status line follows it.</summary>
    public event EventHandler<string?>? SelectionChanged;
    /// <summary>True while the launchpad hosts this page: the shelf switcher and the launchpad's status line say what the title and the count would.</summary>
    public bool Hosted { get; set; }

    public string? SelectedName => _tiles.Values.FirstOrDefault(t => t.IsSelected)?.Name;

    public const string DragFormat = "autoportal.shortcut.id";

    private readonly AppHost _host;
    private readonly ObservableCollection<object> _items = new();
    private readonly Dictionary<Guid, ShortcutTileViewModel> _tiles = new();
    private readonly NewShortcutTile _newTile = new();
    private NavTarget _target = new(AppPage.Library);
    private bool _reloadQueued;
    private Point _dragStart;
    private ShortcutTileViewModel? _dragTile;
    private ShortcutTileViewModel? _dropTile;
    // What the result bar shows: the run its details open, and its Undo (a run's file changes, or a delete).
    private string? _barRunId;
    private Func<Task>? _barUndo;
    private int _barToken;

    private readonly EventHandler<RunProgressEventArgs> _onRunProgressChanged;
    private bool _subscribed;
    private LibraryPageModel? _stateModel;

    public LibraryPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        TileList.ItemsSource = _items;
        _onRunProgressChanged = (_, e) => { if (_tiles.TryGetValue(e.ShortcutId, out var tile) && tile.State == TileRunState.Running) tile.ProgressText = e.Text; };
        Loaded += (_, _) => { Subscribe(); UpdateHeaderLayout(); };
        Unloaded += (_, _) => Unsubscribe();
        SizeChanged += (_, _) => UpdateHeaderLayout();
        PreviewKeyDown += OnPreviewKeyDown;
        WireBarHold();
        _fileDrop = new TileFileDrop(RunWithDroppedFiles);
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Library.Changed += OnLibraryChanged;
        _host.Runs.StateChanged += OnRunStateChanged;
        _host.Runs.ProgressChanged += _onRunProgressChanged;
        _host.Plan.Changed += OnPlanChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Library.Changed -= OnLibraryChanged;
        _host.Runs.StateChanged -= OnRunStateChanged;
        _host.Runs.ProgressChanged -= _onRunProgressChanged;
        _host.Plan.Changed -= OnPlanChanged;
        _relatedCts?.Cancel();
        _relatedCts?.Dispose();
        _relatedCts = null;
        _barToken++;
    }

    private void OnPlanChanged(object? sender, EventArgs e)
    {
        if (_reloadQueued) return;
        _reloadQueued = true;
        Dispatcher.BeginInvoke(() => { _reloadQueued = false; Reload(); });
    }

    private readonly TileFileDrop _fileDrop;

    private MainWindow? Main => Window.GetWindow(this) as MainWindow ?? _host.MainWindow;

    private void UpdateHeaderLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 560;
        Grid.SetRow(HeaderButtons, narrow ? 1 : 0);
        Grid.SetColumn(HeaderButtons, narrow ? 0 : 1);
        Grid.SetColumnSpan(HeaderButtons, narrow ? 2 : 1);
        HeaderButtons.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeaderButtons.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    public void Navigated(NavTarget target)
    {
        _target = target;
        HideBar(animate: false);
        Reload();
        _ = LoadRelatedAsync();
    }

    // Shortcuts that are close in meaning to the search text, found by Portal AI Host when it is ready. They follow the text matches.
    private IReadOnlyList<Shortcut> _related = Array.Empty<Shortcut>();
    private string? _relatedQuery;
    private CancellationTokenSource? _relatedCts;

    private async Task LoadRelatedAsync()
    {
        _relatedCts?.Cancel();
        var query = _target.Query?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            _related = Array.Empty<Shortcut>();
            _relatedQuery = null;
            return;
        }
        if (_relatedQuery == query) return;
        var cts = _relatedCts = new CancellationTokenSource();
        try
        {
            var hits = await _host.Semantic.RelatedShortcutsAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            _related = hits.Select(h => h.Shortcut).ToList();
            _relatedQuery = query;
            if (_related.Count > 0) Reload();
        }
        catch (OperationCanceledException) { }
    }

    private List<Shortcut> RelatedFor(string query, IReadOnlyCollection<Shortcut> already)
    {
        if (_relatedQuery != query.Trim()) return new List<Shortcut>();
        var have = new HashSet<Guid>(already.Select(s => s.Id));
        return _related.Select(s => _host.Library.GetById(s.Id)).OfType<Shortcut>().Where(s => have.Add(s.Id)).ToList();
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (!e.What.HasFlag(LibraryChange.Shortcuts) && !e.What.HasFlag(LibraryChange.Folders)) return;
        if (_reloadQueued) return;
        _reloadQueued = true;
        Dispatcher.BeginInvoke(() => { _reloadQueued = false; Reload(animate: true); });
    }

    // ---- loading ---------------------------------------------------------------------------

    private IReadOnlyList<Shortcut> VisibleShortcuts()
    {
        IEnumerable<Shortcut> all = _host.Library.All;
        all = _target.Page switch
        {
            AppPage.Pinned => all.Where(s => s.Pinned),
            AppPage.Folder => all.Where(s => s.FolderId == _target.FolderId),
            _ => all,
        };
        if (!string.IsNullOrWhiteSpace(_target.Query))
        {
            var q = _target.Query!;
            return _host.Library.All
                .Select(s => (s, score: FuzzyMatcher.ScoreNameAndAlias(q, s.Name, s.Alias)))
                .Where(x => x.score is not null).OrderByDescending(x => x.score).Select(x => x.s).ToList();
        }
        return all.ToList();
    }

    /// <param name="animate">True for a change in the library itself (delete, restore, reorder): tiles slide, fade and shrink. False for opening a page.</param>
    /// <param name="rebuild">True when every tile must be built again, for example after the tile style changed.</param>
    private void Reload(bool animate = false, bool rebuild = false)
    {
#if DEBUG
        var sw = System.Diagnostics.Stopwatch.StartNew();
#endif
        var recentlyDeletedCount = GetRecentlyDeletedCount();
        var textMatches = VisibleShortcuts();
        var searching = !string.IsNullOrWhiteSpace(_target.Query);
        var relatedMatches = searching ? RelatedFor(_target.Query!, textMatches) : new List<Shortcut>();
        IReadOnlyList<Shortcut> list = relatedMatches.Count == 0 ? textMatches : textMatches.Concat(relatedMatches).ToList();

        var totalLibraryCount = _host.Library.All.Count;
        var model = _stateModel = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: _target.Page,
            SearchQuery: _target.Query,
            TotalLibraryCount: totalLibraryCount,
            ShownCount: list.Count,
            TextMatchCount: textMatches.Count,
            RelatedMatchCount: relatedMatches.Count,
            CanAddMoreShortcuts: _host.Plan.CanAddShortcuts(totalLibraryCount, 1),
            ShortcutCap: _host.Plan.ShortcutCap,
            RecentlyDeletedCount: recentlyDeletedCount,
            HideStartHere: _host.Settings.Current.HideStartHere,
            LibraryMissing: _host.LibraryStore.IsLibraryMissing,
            ReadOnlyReason: _host.Library.WhyReadOnly(LibraryChange.Shortcuts),
            FolderState: _host.LibraryStore.FolderState,
            SettingsProblem: _host.Paths.SettingsProblem,
            LibraryFolder: _host.Paths.LibraryFolder,
            FolderHoldsLibrary: _host.LibraryStore.IsLibraryMissing && AutomationPortalPaths.HoldsLibrary(_host.Paths.LibraryFolder),
            FolderHoldsOnlyLists: totalLibraryCount == 0 && _host.LibraryStore.IsLibraryMissing && AutomationPortalPaths.HoldsOnlyLists(_host.Paths.LibraryFolder),
            SettingsStuck: _host.SettingsStuck));

        // Keep existing view models so a running spinner survives a reload.
        var keep = new HashSet<Guid>(list.Select(s => s.Id));
        foreach (var gone in _tiles.Keys.Where(k => !keep.Contains(k)).ToList()) _tiles.Remove(gone);
        var desired = new List<object>(list.Count + 1);
        foreach (var s in list)
        {
            if (_tiles.TryGetValue(s.Id, out var vm)) vm.Update(s);
            else
            {
                _tiles[s.Id] = vm = new ShortcutTileViewModel(s, explicitActions: true, _host.Actions);
                if (_host.Runs.IsRunning(s.Id)) vm.State = TileRunState.Running;
            }
            desired.Add(vm);
        }
        if (model.ShowNewShortcutTile) desired.Add(_newTile);
        if (rebuild) _items.Clear();

        var slide = animate && !Motion.Reduced && TileList.IsLoaded && _items.Count > 0 ? TileMotion.Capture(TileList, _items, desired, GhostLayer) : null;
        TileMotion.Sync(_items, desired);
        slide?.Play();
#if DEBUG
        // Speed budget (library drawn within 2.5 s of a cold start): the time to list the tiles is logged in debug builds.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => AppLog.Write($"Library: {_items.Count} tiles drawn {sw.ElapsedMilliseconds} ms after the reload began."));
#endif

        // Header
        var folder = _target.Page == AppPage.Folder ? _host.Library.Folders.FirstOrDefault(f => f.Id == _target.FolderId) : null;
        TitleText.Text = searching ? Strings.Get("LibraryPage_SearchResults") : _target.Page switch
        {
            AppPage.Pinned => Strings.Get("ShortcutTileViewModel_Pinned"),
            AppPage.Folder => folder?.Name ?? Strings.Get("SnippetsPage_Folder_Name"),
            _ => Strings.Get("LibraryPage_AllShortcuts"),
        };
        ApplyStateModel(model);
        RefreshStartHere(model.ShowStartHere);

        // Empty state
        EmptyReveal.Set(EmptyState, model.ShowEmptyState);
        if (model.ShowEmptyState) ConfigureEmptyState(model);
        SelectionChanged?.Invoke(this, SelectedName);
    }

    private void ApplyStateModel(LibraryPageModel model)
    {
        SubtitleText.Text = model.StatusLine;
        var searching = model.State is LibraryPageState.SearchResults or LibraryPageState.SearchNoMatches;
        // Hosted by the launchpad, the shelf switcher names the shelf and the launchpad's status line covers the ready and search states.
        TitleText.Visibility = Hosted && _target.Page != AppPage.Folder ? Visibility.Collapsed : Visibility.Visible;
        SubtitleText.Visibility = Hosted && (model.State == LibraryPageState.Ready || searching) ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchButton.Visibility = model.ShowClearSearch ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchButton.Appearance = model.PrimaryAction == LibraryPrimaryAction.ClearSearch ? ControlAppearance.Primary : ControlAppearance.Secondary;

        RecentlyDeletedButton.Content = model.RecentlyDeletedLabel;
        RecentlyDeletedButton.Visibility = model.ShowRecentlyDeleted ? Visibility.Visible : Visibility.Collapsed;

        UpgradeButton.Visibility = model.ShowUpgradeButton ? Visibility.Visible : Visibility.Collapsed;
        UpgradeButton.Appearance = model.PrimaryAction == LibraryPrimaryAction.UpgradePlan ? ControlAppearance.Primary : ControlAppearance.Secondary;
        UpgradeButton.Content = model.UpgradeButtonLabel;
        UpgradeButton.ToolTip = model.UpgradeButtonTooltip;
        System.Windows.Automation.AutomationProperties.SetName(UpgradeButton, model.UpgradeButtonLabel);
        System.Windows.Automation.AutomationProperties.SetHelpText(UpgradeButton, model.UpgradeButtonTooltip);

        NewButton.IsEnabled = model.CanCreateShortcut;
        NewButton.Appearance = model.PrimaryAction == LibraryPrimaryAction.NewShortcut ? ControlAppearance.Primary : ControlAppearance.Secondary;
        var newTip = model.CanCreateShortcut ? Strings.Get("LibraryPage_CreateANewShortcut_Tip") : model.CreateDisabledTooltip ?? Strings.Get("LibraryPage_CreateANewShortcut_Tip");
        NewButton.ToolTip = newTip;
        System.Windows.Automation.AutomationProperties.SetHelpText(NewButton, newTip);

        TileList.Visibility = model.ShowTileList ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The "Start here" row: up to four Gallery shortcuts that need no questions and aren't in the library yet.</summary>
    private void RefreshStartHere(bool show)
    {
        // Patched by gallery file: a card that is still offered stays the same element across library reloads; only a card that appears or goes changes.
        _startHere ??= new KeyedRows(StartHereItems);
        var cards = new List<object>();
        if (show)
        {
            var have = new HashSet<string>(_host.Library.All.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            var offered = new List<(string FileName, GalleryItem Item)>();
            foreach (var section in _host.GallerySections())
                foreach (var item in section.Items.Where(i => i.Shortcut.ImportQuestions.Count == 0 && !have.Contains(i.Shortcut.Name)))
                    offered.Add((item.FilePath, item));
            foreach (var item in FirstRun.PickStarters(offered, 4))
                cards.Add(new KeyedRow("start:" + item.FilePath, string.Join("\u001f", item.Shortcut.Name, item.Shortcut.Description, item.Shortcut.Icon, item.Shortcut.Color), () => BuildStartCard(item)));
        }
        _startHere.Sync(cards);
        show = show && cards.Count > 0;
        StartHerePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private KeyedRows? _startHere;

    private FrameworkElement BuildStartCard(GalleryItem item)
    {
        var s = item.Shortcut;
        var card = new Border { Width = 182, Margin = new Thickness(6, 0, 6, 8), Padding = new Thickness(12), CornerRadius = AutomationPortal.Editor.Radius.Card, BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.CornerRadiusProperty, "DsRadiusCard");
        card.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        var stack = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Chip(s.Icon, s.Color, 28, 16));
        var name = Ui.Text(s.Name, size: 13, weight: FontWeights.SemiBold);
        name.Margin = new Thickness(8, 0, 0, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.MaxWidth = 120;
        row.Children.Add(name);
        stack.Children.Add(row);
        var desc = Ui.Text(s.Description ?? "", secondary: true, size: 12);
        desc.MaxHeight = 34; desc.TextTrimming = TextTrimming.CharacterEllipsis; desc.Margin = new Thickness(0, 6, 0, 8);
        stack.Children.Add(desc);
        var add = new Wpf.Ui.Controls.Button { Content = Strings.Get("Common_Add"), Icon = new SymbolIcon(SymbolRegular.Add16), Padding = new Thickness(12, 3, 12, 3), FontSize = 12 };
        System.Windows.Automation.AutomationProperties.SetName(add, Strings.Format("LibraryPage_AddShortcutName", s.Name));
        add.Click += (_, _) => _ = NewShortcutMenu.AddGalleryItemAsync(_host, item, Main);
        stack.Children.Add(add);
        card.Child = stack;
        return card;
    }

    private void OnHideStartHere(object sender, RoutedEventArgs e)
    {
        _host.Settings.Update(x => x.HideStartHere = true);
        StartHerePanel.Visibility = Visibility.Collapsed;
    }

    private void ConfigureEmptyState(LibraryPageModel model)
    {
        EmptyButtons.Visibility = Visibility.Visible;
        EmptyClearSearchButton.Visibility = Visibility.Collapsed;
        EmptyShowAllButton.Visibility = Visibility.Collapsed;
        var missing = model.Missing is not null;
        foreach (var (b, show) in new (FrameworkElement, bool?)[]
                 { (MissingText, missing), (MissingRetryButton, model.Missing?.ShowRetry), (MissingUseButton, model.Missing?.ShowUseThis), (MissingChooseButton, model.Missing?.ShowChoose), (MissingNewButton, model.Missing?.ShowNew),
                   (MissingUseAnywayButton, model.Missing?.ShowUseAnyway), (MissingUpdateButton, model.Missing?.ShowUpdate), (MissingOpenSettingsButton, model.Missing?.ShowOpenSettings) })
            b.Visibility = show == true ? Visibility.Visible : Visibility.Collapsed;
        MissingChooseButton.Appearance = model.PrimaryAction == LibraryPrimaryAction.ChooseFolder ? ControlAppearance.Primary : ControlAppearance.Secondary;
        EmptyText.Visibility = missing ? Visibility.Collapsed : Visibility.Visible;
        EmptyGalleryButton.Visibility = Visibility.Visible;
        EmptyGalleryButton.Appearance = model.PrimaryAction == LibraryPrimaryAction.BrowseGallery ? ControlAppearance.Primary : ControlAppearance.Secondary;
        EmptyCreateButton.Visibility = Visibility.Visible;
        EmptyCreateButton.IsEnabled = model.CanCreateShortcut;
        var createTip = model.CanCreateShortcut ? Strings.Get("LibraryPage_CreateANewShortcut_Tip2") : model.CreateDisabledTooltip ?? Strings.Get("LibraryPage_CreateANewShortcut_Tip2");
        EmptyCreateButton.ToolTip = createTip;
        System.Windows.Automation.AutomationProperties.SetHelpText(EmptyCreateButton, createTip);
        EmptyDescribeButton.Visibility = Visibility.Visible;
        EmptyDescribeButton.IsEnabled = model.CanCreateShortcut;
        var describeTip = model.CanCreateShortcut ? Strings.Get("LibraryPage_SayWhatYouWant_Tip") : model.CreateDisabledTooltip ?? Strings.Get("LibraryPage_SayWhatYouWant_Tip");
        EmptyDescribeButton.ToolTip = describeTip;
        System.Windows.Automation.AutomationProperties.SetHelpText(EmptyDescribeButton, describeTip);

        switch (model.State)
        {
            case LibraryPageState.LibraryMissing:
                EmptyIcon.Symbol = SymbolRegular.FolderProhibited24;
                EmptyTitle.Text = model.Missing!.Title;
                MissingText.Text = model.Missing.Text;
                MissingRetryButton.ToolTip = model.Missing.RetryTooltip;
                System.Windows.Automation.AutomationProperties.SetHelpText(MissingRetryButton, model.Missing.RetryTooltip);
                EmptyGalleryButton.Visibility = Visibility.Collapsed;
                EmptyCreateButton.Visibility = Visibility.Collapsed;
                EmptyDescribeButton.Visibility = Visibility.Collapsed;
                break;
            case LibraryPageState.SearchNoMatches:
                EmptyIcon.Symbol = SymbolRegular.SearchInfo24;
                EmptyTitle.Text = Strings.Get("LibraryPage_NothingMatchesYourSearch");
                EmptyText.Text = Strings.Get("LibraryPage_CheckTheSpellingOr");
                EmptyClearSearchButton.Visibility = Visibility.Visible;
                break;
            case LibraryPageState.PinnedEmpty:
                EmptyIcon.Symbol = SymbolRegular.Pin24;
                EmptyTitle.Text = Strings.Get("LibraryPage_NothingIsPinnedYet");
                EmptyText.Text = Strings.Get("LibraryPage_PinTheShortcutsYou");
                EmptyShowAllButton.Visibility = Visibility.Visible;
                EmptyGalleryButton.Visibility = Visibility.Collapsed;
                EmptyCreateButton.Visibility = Visibility.Collapsed;
                EmptyDescribeButton.Visibility = Visibility.Collapsed;
                break;
            case LibraryPageState.FolderEmpty:
                EmptyIcon.Symbol = SymbolRegular.Folder24;
                EmptyTitle.Text = Strings.Get("LibraryPage_ThisFolderIsEmpty");
                EmptyText.Text = Strings.Get("LibraryPage_DragShortcutsHereFrom");
                break;
            default:
                EmptyIcon.Symbol = SymbolRegular.Flash24;
                EmptyTitle.Text = Strings.Get("LibraryPage_LetsMakeSomethingHappen");
                EmptyText.Text = Strings.Get("LibraryPage_AShortcutIsA");
                break;
        }
    }

    // ---- the library folder wasn't found ------------------------------------------------------

    private async void OnMissingRetry(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _host.LookForLibraryAgain(byPerson: true));
        if (_host.LibraryStore.IsLibraryMissing) ShowBar(BarLook.Problem, LibraryPageStateModel.MissingTitle(_host.LibraryStore.FolderState), _host.Library.WhyReadOnly(LibraryChange.Shortcuts) ?? "", null, null);
    }

    private async void OnMissingUseAnyway(object sender, RoutedEventArgs e) => await LibraryRecovery.UseAnywayAsync(_host, Main);

    private void OnMissingUpdate(object sender, RoutedEventArgs e) => _host.OpenStorePage();

    private void OnMissingOpenSettings(object sender, RoutedEventArgs e) => SettingsPage.OpenFolder(_host.Paths.RoamingRoot);

    private async void OnMissingUse(object sender, RoutedEventArgs e) => await LibraryRecovery.UseFolderAsync(_host, Main, _host.Paths.LibraryFolder);

    private async void OnMissingChoose(object sender, RoutedEventArgs e)
    {
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.Folder, Strings.Get("LibraryPage_Missing_Choose_Tip"), Owner: Main)) is { } folder) await LibraryRecovery.UseFolderAsync(_host, Main, folder);
    }

    private async void OnMissingNew(object sender, RoutedEventArgs e) => await LibraryRecovery.StartNewAsync(_host, Main);

    private void OnShowAllShortcuts(object sender, RoutedEventArgs e) => Main?.NavigateTo(new NavTarget(AppPage.Library));

    // ---- run -------------------------------------------------------------------------------

    private void OnTileRun(object? sender, ShortcutTileViewModel tile)
    {
        HideBar();
        if (SaysReadOnly(tile.Shortcut)) return;
        TileRunGate.Start(tile.Shortcut, _host.Settings.Current, _host.Actions,
            steps => _ = RunAfterCheckAsync(tile, steps), () => _host.Runs.Toggle(tile.Shortcut, RunSource.Library));
    }

    /// <summary>
    /// Items dropped on a tile: shortcut files among them are added through the usual review; the items the shortcut takes become its
    /// Shortcut Input. A shortcut that changes files always asks first (see <see cref="TileRunGate.DropAsksFirst"/>), and the run has
    /// the same result bar and Undo as any library run.
    /// </summary>
    private async void RunWithDroppedFiles(ShortcutTileViewModel tile, IReadOnlyList<string> paths)
    {
        var s = tile.Shortcut;
        try
        {
            HideBar();
            foreach (var f in paths.Where(DroppedFiles.IsShortcutFile)) await _host.ImportFromFileAsync(f, fromLink: false);
            if (!paths.Any(p => !DroppedFiles.IsShortcutFile(p)) || !CanOpenSheet(s)) return;
            try
            {
                var drop = await Task.Run(() => DroppedFiles.Select(s, paths, Directory.Exists, DroppedFiles.IsNetworkPath));
                if (drop.Accepted.Count == 0)
                {
                    ShowBar(BarLook.Problem, s.Name, Strings.Format("DropRun_NothingItTakes", s.Name), null, null);
                    return;
                }
                if (TileRunGate.DropAsksFirst(s, _host.Actions, drop)) await ConfirmDropAsync(s, drop);
                else RunWithInput(s, drop.Input, null);
            }
            finally { _sheets.Release(s.Id); }
        }
        catch (Exception ex) { AppLog.Write("Run with dropped files failed: " + ex); }
    }

    /// <summary>Asks before a run with dropped items: what was dropped (and left out), a preview, Run or Cancel. No "don't ask again".</summary>
    private async Task ConfirmDropAsync(Shortcut s, DroppedSelection drop)
    {
        var steps = FileChangeCheck.CheckedSteps(s, _host.Actions);
        var body = new StackPanel();
        if (steps.Count > 0) body.Children.Add(Ui.Text(Strings.Format("DropRun_Steps", string.Join(", ", steps))));
        var list = Ui.Text(DroppedFiles.Describe(s, drop));
        list.Margin = new Thickness(0, steps.Count > 0 ? 10 : 0, 0, 0);
        body.Children.Add(list);
        var preview = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(preview);
        var dlg = new FlowDialog(Strings.Format("DropRun_Title", s.Name), body, Strings.Get("DropRun_Run"), Strings.Get("DropRun_Cancel"), width: 520);
        // As in the first-run check: the preview only reads, and what it picked is what Run then uses.
        PreviewPicks? previewPicks = null;
        dlg.AddLeftButton(Strings.Get("TemplateSheet_ShowWhatItWould"), async () =>
        {
            previewPicks = null;
            previewPicks = (await FilePlanView.ShowPreviewAsync(preview, _host.Runner, s, drop.Input))?.Picks;
        });
        _sheets.Attach(s.Id, dlg);
        if (!await dlg.ShowTopmostAsync(default, Main)) return;
        RunWithInput(s, drop.Input, previewPicks is { IsEmpty: false } picks ? picks : null);
    }

    private void RunWithInput(Shortcut s, ContentValue input, PreviewPicks? previewPicks)
    {
        if (_host.Runs.IsRunning(s.Id)) { ShowAlreadyRunning(s); return; }
        _ = _host.Runs.RunAsync(s, input, RunSource.Library, previewPicks: previewPicks);
    }

    private readonly SheetPerShortcut<Window> _sheets = new();

    /// <summary>Reserves the one sheet a shortcut may have open. False when it is running, or a sheet for it is open (brought forward).</summary>
    private bool CanOpenSheet(Shortcut s)
    {
        if (_host.Runs.IsRunning(s.Id)) { ShowAlreadyRunning(s); return false; }
        if (_sheets.TryReserve(s.Id, out var open)) return true;
        if (open is not null) WindowPlacement.BringToFront(open);
        return false;
    }

    private void ShowAlreadyRunning(Shortcut s) => ShowBar(BarLook.Problem, s.Name, Strings.Get("AppHost_ThisShortcutIsAlready"), null, null);

    private void OnTileSelect(object? sender, ShortcutTileViewModel tile)
    {
        foreach (var t in _tiles.Values) t.IsSelected = ReferenceEquals(t, tile);
        SelectionChanged?.Invoke(this, tile.Name);
    }

    private void OnTileEdit(object? sender, ShortcutTileViewModel tile) => _host.EditorLauncher.Open(tile.Shortcut.Id);

    /// <summary>Space on the selected tile: Peek, which lists what the shortcut would do right now. Only reads, changes nothing.</summary>
    private async void OnTilePreview(object? sender, ShortcutTileViewModel tile)
    {
        if (Hosted && Ui.FindAncestor<LaunchpadPage>(this) is { } launchpad) { launchpad.PeekShortcut(tile.Shortcut.Id); return; }
        var host = new StackPanel();
        var dlg = new FlowDialog(tile.Shortcut.Name, host, Strings.Get("Plan_Close"), null, width: 520);
        var shown = dlg.ShowTopmostAsync(default, Main);
        await FilePlanView.ShowPreviewAsync(host, _host.Runner, tile.Shortcut, ContentValue.Empty);
        await shown;
    }

    /// <summary>One-time sheet before the first run of a shortcut that changes files. Opening it first runs nothing.</summary>
    private async Task RunAfterCheckAsync(ShortcutTileViewModel tile, IReadOnlyList<string> steps)
    {
        var s = tile.Shortcut;
        if (!CanOpenSheet(s)) return;
        try { await RunAfterCheckCoreAsync(tile, steps); }
        finally { _sheets.Release(s.Id); }
    }

    private async Task RunAfterCheckCoreAsync(ShortcutTileViewModel tile, IReadOnlyList<string> steps)
    {
        var s = tile.Shortcut;
        var dontShow = new System.Windows.Controls.CheckBox { Content = Strings.Get("LibraryPage_DontShowThisAgain"), Margin = new Thickness(0, 14, 0, 0) };
        var body = new StackPanel();
        body.Children.Add(Ui.Text(FileChangeCheck.Message(s.Name, steps, FileChangeCheck.ControlsApps(s, _host.Actions),
            FileChangeCheck.FileChangingSteps(s, _host.Actions).Count > 0)));
        var preview = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(preview);
        body.Children.Add(dontShow);
        var dlg = new FlowDialog(Strings.Get("LibraryPage_BeforeTheFirstRun"), body, Strings.Get("DropRun_Run"), Strings.Get("DropRun_Cancel"), width: 520);
        var openFirst = false;
        dlg.AddLeftButton(Strings.Get("LibraryPage_OpenItFirst"), () => { openFirst = true; dlg.Close(); });
        // Lists what it would move, rename or delete right now; only reads, changes nothing.
        // The files and folders picked for the preview (the shortcut's own and each step's) are the ones Run then uses, so the run
        // does what the preview showed; anything picked that changed since is asked for again.
        PreviewPicks? previewPicks = null;
        dlg.AddLeftButton(Strings.Get("TemplateSheet_ShowWhatItWould"), async () =>
        {
            previewPicks = null;
            previewPicks = (await FilePlanView.ShowPreviewAsync(preview, _host.Runner, s, ContentValue.Empty))?.Picks;
        });
        _sheets.Attach(s.Id, dlg);
        var run = await dlg.ShowTopmostAsync(default, Main);
        if (openFirst) { _host.EditorLauncher.Open(s.Id); return; }
        if (!run) return;
        var off = dontShow.IsChecked == true;
        _host.Settings.Update(x =>
        {
            if (!x.FileChangeCheckedShortcutIds.Contains(s.Id)) x.FileChangeCheckedShortcutIds.Add(s.Id);
            if (off) x.AskBeforeFileChangingRuns = false;
        });
        if (previewPicks is { IsEmpty: false } picks) _ = _host.Runs.RunAsync(s, null, RunSource.Library, previewPicks: picks);
        else _host.Runs.Toggle(s, RunSource.Library);
    }

    private async void OnRunStateChanged(object? sender, RunStateChangedEventArgs e)
    {
        // A run that changed files reports here while the library is on screen, wherever it was started from (tile, tray,
        // hotkey); when the window is hidden the app shows the same sentence as a notification instead.
        var first = e.State == TileRunState.Succeeded && IsVisible && TakeFirstRunOffer(e);
        if (e.State == TileRunState.Succeeded && e.Result is { } done && IsVisible && RunResultText.Reports(e.Source)
            && await Task.Run(() => _host.DescribeRun(done)) is { } bar)
            ShowRunBar(bar, first ? _tiles[e.ShortcutId].Shortcut : null);
        else if (first)
            ShowBar(BarLook.Done, e.ShortcutName, Strings.Get("LibraryPage_ThatWasYourFirst"), null, null, offerHotkey: _tiles[e.ShortcutId].Shortcut);
        if (!_tiles.TryGetValue(e.ShortcutId, out var vm)) return;
        vm.State = e.State;
        if (e.State != TileRunState.Running) vm.ProgressText = "";
        switch (e.State)
        {
            case TileRunState.Succeeded:
                await Task.Delay(1800);
                if (vm.State == TileRunState.Succeeded) vm.State = TileRunState.Idle;
                break;
            case TileRunState.Failed:
                if (e.Source == RunSource.Library && e.Result is not null)
                {
                    // What it changed before it stopped can be undone from here too.
                    var failed = e.Result;
                    var partial = await Task.Run(() => _host.DescribeRun(failed));
                    ShowBar(BarLook.Problem, Strings.Format("LibraryPage_ShortcutDidntFinish", e.ShortcutName),
                        (failed.ErrorMessage ?? Strings.Get("UnattendedFailure_SomethingWentWrong")) + (partial is null ? "" : " " + Strings.Format("LibraryPage_BeforeItStoppedIt", partial.Summary)),
                        partial is { CanUndo: true } ? () => UndoRunAsync(failed.RunId) : null, failed.RunId, failedShortcut: vm.Shortcut, failedRun: failed.ToRecord());
                }
                await Task.Delay(3000);
                if (vm.State == TileRunState.Failed) vm.State = TileRunState.Idle;
                break;
        }
    }

    private void OnSeeDetails(object sender, RoutedEventArgs e) => _host.OpenRunHistory(_barRunId);

    private void OnDismissResult(object sender, RoutedEventArgs e)
    {
        _barToken++;
        _barUndo = null;
        HideBar();
    }

    private enum BarLook { Done, Problem, Deleted }

    /// <summary>
    /// Shows the bar above the tiles. <paramref name="undo"/> adds an Undo button that works once; <paramref name="runId"/> adds
    /// See details; <paramref name="hideAfter"/> hides it unless something else was shown meanwhile.
    /// </summary>
    private void ShowBar(BarLook look, string title, string? message, Func<Task>? undo, string? runId, TimeSpan? hideAfter = null, Shortcut? offerHotkey = null,
        Shortcut? failedShortcut = null, RunRecord? failedRun = null)
    {
        var token = ++_barToken;
        ResultExplain.Content = failedShortcut is not null && failedRun is not null ? ExplainFix.PanelFor(_host, failedShortcut, failedRun) : null;
        ResultExplain.Visibility = ResultExplain.Content is null ? Visibility.Collapsed : Visibility.Visible;
        ResultBar.SetResourceReference(Border.BackgroundProperty, look == BarLook.Problem ? "DsCriticalBackgroundBrush" : "DsCardBrush");
        ResultIcon.Symbol = look switch { BarLook.Problem => SymbolRegular.ErrorCircle24, BarLook.Deleted => SymbolRegular.Delete24, _ => SymbolRegular.CheckmarkCircle24 };
        ResultIcon.SetResourceReference(ForegroundProperty, look switch
        {
            BarLook.Problem => "DsCriticalBrush", BarLook.Deleted => "DsTextSecondaryBrush", _ => "DsSuccessBrush",
        });
        ResultTitle.Text = title;
        ResultMessage.Text = message ?? "";
        ResultMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        _barUndo = undo;
        ResultUndo.IsEnabled = true;
        ResultUndo.Visibility = undo is null ? Visibility.Collapsed : Visibility.Visible;
        _barHotkeyFor = offerHotkey;
        ResultHotkey.Visibility = offerHotkey is null ? Visibility.Collapsed : Visibility.Visible;
        _barRunId = runId;
        ResultDetails.Visibility = runId is null ? Visibility.Collapsed : Visibility.Visible;
        RevealBar();
        // A successful result closes itself; a problem stays until dismissed.
        hideAfter ??= look == BarLook.Done ? SuccessBarTime : null;
        if (hideAfter is { } wait) _ = HideBarLaterAsync(token, wait);
    }

    private async Task HideBarLaterAsync(int token, TimeSpan wait)
    {
        await Task.Delay(wait);
        // Stays while the pointer is over the bar or keyboard focus is inside it.
        while (token == _barToken && !_barHold.MayHide) await Task.Delay(250);
        if (token != _barToken) return;
        _barUndo = null;
        HideBar();
    }

    private readonly BarHidePolicy _barHold = new();
    private int _barShown;
    private const double BarSlideDistance = 8;
    private static readonly TimeSpan SuccessBarTime = TimeSpan.FromSeconds(4);

    private void WireBarHold()
    {
        ResultBar.MouseEnter += (_, _) => _barHold.PointerOver = true;
        ResultBar.MouseLeave += (_, _) => _barHold.PointerOver = false;
        ResultBar.IsKeyboardFocusWithinChanged += (_, _) => _barHold.FocusInside = ResultBar.IsKeyboardFocusWithin;
    }

    private void RevealBar()
    {
        _barShown++;
        if (ResultBar.Visibility == Visibility.Visible && ResultBar.Opacity > 0 && !Motion.Reduced)
        {
            // Already on screen (for example Undo turning into "Undone"): only the text changes, so make sure it is fully shown.
            Motion.Animate(ResultBar, OpacityProperty, null, 1, MotionRole.Fast);
            Motion.Animate(BarSlide, System.Windows.Media.TranslateTransform.YProperty, BarSlide.Y, 0, MotionRole.Fast);
            return;
        }
        ResultBar.Visibility = Visibility.Visible;
        Motion.Animate(ResultBar, OpacityProperty, 0, 1, MotionRole.EnterLong);
        Motion.Animate(BarSlide, System.Windows.Media.TranslateTransform.YProperty, -BarSlideDistance, 0, MotionRole.EnterLong);
    }

    private void HideBar(bool animate = true)
    {
        var shown = ++_barShown;
        if (ResultBar.Visibility != Visibility.Visible) return;
        if (!animate || Motion.Reduced)
        {
            ResultBar.BeginAnimation(OpacityProperty, null);
            ResultBar.Opacity = 0;
            ResultBar.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(Motion.Nominal(MotionRole.LeaveLong))) { EasingFunction = Motion.EaseIn };
        fade.Completed += (_, _) =>
        {
            if (shown != _barShown) return;
            ResultBar.BeginAnimation(OpacityProperty, null);
            ResultBar.Opacity = 0;
            ResultBar.Visibility = Visibility.Collapsed;
        };
        Motion.Begin(ResultBar, OpacityProperty, fade);
        Motion.Animate(BarSlide, System.Windows.Media.TranslateTransform.YProperty, BarSlide.Y, -BarSlideDistance, MotionRole.LeaveLong);
    }

    /// <summary>"Tidy Downloads" moved 14 files. Undo, See details. Undo only when this run's record has changes it can put back.</summary>
    private void ShowRunBar(RunResultBarModel bar, Shortcut? offerHotkey = null) =>
        ShowBar(BarLook.Done, bar.Title, offerHotkey is null ? bar.Message : string.Join("\n", new[] { bar.Message, Strings.Get("LibraryPage_ThatWasYourFirst") }.Where(x => !string.IsNullOrEmpty(x))),
            bar.CanUndo ? () => UndoRunAsync(bar.RunId) : null, bar.RunId, offerHotkey: offerHotkey);

    private Shortcut? _barHotkeyFor;

    /// <summary>Once ever: the first successful run of a shortcut that is in the library and has no hotkey yet. Welcome samples are not in the library.</summary>
    private bool TakeFirstRunOffer(RunStateChangedEventArgs e)
    {
        if (e.Source is not (RunSource.Library or RunSource.QuickRun or RunSource.SendTo) || !_tiles.TryGetValue(e.ShortcutId, out var vm)) return false;
        var taken = false;
        var hasHotkey = !string.IsNullOrWhiteSpace(vm.Shortcut.Hotkey);
        if (_host.UiSettings.Current.FirstRunOfferShown || hasHotkey) return false;
        _host.UiSettings.Update(d => taken = FirstRunOffer.TryTake(d, hasHotkey));
        return taken;
    }

    private async void OnResultHotkey(object sender, RoutedEventArgs e)
    {
        if (_barHotkeyFor is not { } s) return;
        HideBar();
        await SetHotkeyAsync(s);
    }

    private async Task UndoRunAsync(string runId)
    {
        var (title, message, done) = await RunUndo.UndoWithoutAskingAsync(_host.Paths, runId);
        ShowBar(done ? BarLook.Done : BarLook.Problem, title, message, null, runId);
    }

    private async void OnResultUndo(object sender, RoutedEventArgs e)
    {
        // One click, no question: the undo is taken off the bar first, so a second click can't run it twice.
        if (_barUndo is not { } undo) return;
        _barUndo = null;
        ResultUndo.IsEnabled = false;
        _barToken++;
        try { await undo(); }
        catch (Exception ex)
        {
            AppLog.Write("Undo from the result bar failed: " + ex.Message);
            ShowBar(BarLook.Problem, Strings.Get("LibraryPage_CouldntUndo"), Strings.Get("LibraryPage_CouldntUndoWhy"), null, _barRunId);
        }
    }

    private int GetRecentlyDeletedCount()
    {
        try { return _host.LibraryStore.RecentlyDeleted.List().Count; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException) { return 0; }
    }

    private void RefreshRecentlyDeletedButton()
    {
        var count = GetRecentlyDeletedCount();
        RecentlyDeletedButton.Content = Strings.Format("LibraryPage_RecentlyDeletedCount", count);
        RecentlyDeletedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- header buttons --------------------------------------------------------------------

    private void OnUpgradePlan(object sender, RoutedEventArgs e)
        => _ = UpgradeDialog.ShowAsync(_host, Main, UpgradeReason.Shortcuts);

    private void OnNewShortcut(object sender, RoutedEventArgs e)
    {
        var folder = _target.Page == AppPage.Folder ? _target.FolderId : null;
        if (sender is FrameworkElement anchor) Dialogs.NewShortcutMenu.Show(_host, anchor, folder);
        else _host.EditorLauncher.OpenNew(folder);
    }

    private void OnDescribeIt(object sender, RoutedEventArgs e)
    {
        var folder = _target.Page == AppPage.Folder ? _target.FolderId : null;
        if (sender is FrameworkElement anchor) Dialogs.NewShortcutMenu.Show(_host, anchor, folder, describeFirst: true);
        else _host.EditorLauncher.OpenNew(folder);
    }

    private void OnBrowseGallery(object sender, RoutedEventArgs e) => Main?.NavigateTo(new NavTarget(AppPage.Gallery));

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        Main?.ClearSearch();
        Main?.NavigateTo(_target with { Query = null });
    }

    // ---- context menu ----------------------------------------------------------------------

    private void OnTileMenu(object? sender, (ShortcutTileViewModel Tile, FrameworkElement Anchor, bool AtPointer) e)
    {
        var menu = BuildMenu(e.Tile);
        menu.PlacementTarget = e.Anchor;
        menu.Placement = e.AtPointer ? System.Windows.Controls.Primitives.PlacementMode.MousePoint : System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>For the keys and clicks that reach a shortcut without its menu: shows why it can't be changed or run here.</summary>
    private bool SaysReadOnly(Shortcut s, bool change = false)
    {
        var why = JsonShortcutLibrary.WhyReadOnly(s) ?? (change ? _host.Library.WhyReadOnly(LibraryChange.Shortcuts) : null);
        if (why is not null) ShowBar(BarLook.Problem, s.Name, why, null, null);
        return why is not null;
    }

    private ContextMenu BuildMenu(ShortcutTileViewModel tile)
    {
        var s = tile.Shortcut;
        var menu = AutomationPortal.Editor.RtlLayout.Apply(new ContextMenu());
        var newer = JsonShortcutLibrary.WhyReadOnly(s);
        var locked = newer ?? _host.Library.WhyReadOnly(LibraryChange.Shortcuts);
        Wpf.Ui.Controls.MenuItem Add(string header, SymbolRegular icon, Action action, string? gesture = null, string? off = null)
        {
            var mi = new Wpf.Ui.Controls.MenuItem { Header = header, Icon = new SymbolIcon(icon), InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            ReadOnlyUi.Disable(mi, off);
            menu.Items.Add(mi);
            return mi;
        }

        // Peek: what it would do, step by step, with nothing changed. Explained in the tooltip, not under the item.
        if (Hosted && Ui.FindAncestor<LaunchpadPage>(this) is { } peekHost)
        {
            var peek = Add(Strings.Get("Peek_Menu"), SymbolRegular.Eye24, () => peekHost.PeekShortcut(s.Id), "Space");
            peek.ToolTip = Strings.Get("Peek_Tip");
            System.Windows.Automation.AutomationProperties.SetHelpText(peek, Strings.Get("Peek_Tip"));
        }
        Add(Strings.Get("ShortcutTile_Edit"), SymbolRegular.Edit24, () => _host.EditorLauncher.Open(s.Id), "Ctrl+E", newer);
        Add(Strings.Get("LibraryPage_Duplicate"), SymbolRegular.Copy24, () => Duplicate(s), "Ctrl+D", locked);
        Add(Strings.Get("LibraryPage_Rename"), SymbolRegular.Rename24, () => _ = RenameAsync(s), "F2", locked);
        Add(Strings.Get("MainWindow_ChangeIcon"), SymbolRegular.Emoji24, () => _ = ChangeIconAsync(s), off: locked);
        menu.Items.Add(new Separator());
        Add(Strings.Get(s.Pinned ? "LibraryPage_Unpin" : "LibraryPage_Pin"), s.Pinned ? SymbolRegular.PinOff24 : SymbolRegular.Pin24, () => Mutate(s, c => c.Pinned = !c.Pinned), off: locked);

        var moveIcon = new SymbolIcon(SymbolRegular.FolderArrowRight24);
        AutomationPortal.Editor.RtlLayout.SetMirrorInRtl(moveIcon, true);
        var move = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("LibraryPage_MoveToFolder"), Icon = moveIcon };
        void AddFolder(string name, Guid? id)
        {
            var mi = new Wpf.Ui.Controls.MenuItem { Header = name, IsCheckable = false };
            if (s.FolderId == id) mi.Icon = new SymbolIcon(SymbolRegular.Checkmark20);
            mi.Click += (_, _) => Mutate(s, c => c.FolderId = id);
            move.Items.Add(mi);
        }
        AddFolder(Strings.Get("LibraryPage_NoFolder"), null);
        foreach (var f in _host.Library.Folders) AddFolder(f.Name, f.Id);
        ReadOnlyUi.Disable(move, locked);
        menu.Items.Add(move);

        Add(Strings.Get("LibraryPage_HotkeyEllipsis"), SymbolRegular.Keyboard24, () => _ = SetHotkeyAsync(s), off: locked);
        // The keyboard route to what dragging a tile onto the day stream does.
        if (Hosted && Ui.FindAncestor<LaunchpadPage>(this) is { } launchpad)
            Add(Strings.Get("Schedule_Menu"), SymbolRegular.CalendarClock24, () => launchpad.ScheduleShortcut(s.Id), off: newer ?? _host.Library.WhyReadOnly(LibraryChange.Automations));
        menu.Items.Add(new Separator());
        Add(Strings.Get("LibraryPage_AddToDesktop"), SymbolRegular.Desktop24, () => _ = AddToDesktopAsync(s), off: newer);
        Add(Strings.Get("LibraryPage_ExportEllipsis"), SymbolRegular.ArrowExport24, () => Export(s), off: newer);
        menu.Items.Add(new Separator());
        Add(Strings.Get("Common_Delete"), SymbolRegular.Delete24, () => _ = DeleteAsync(s), "Del", locked);
        return menu;
    }

    private void Mutate(Shortcut s, Action<Shortcut> change)
    {
        // Deleted while a question was open: it doesn't come back because of a new name or icon.
        if (_host.Library.GetById(s.Id) is not { } latest) { ShowBar(BarLook.Problem, s.Name, Strings.Get("LibraryPage_ShortcutGone"), null, null); return; }
        var copy = latest.Clone();
        change(copy);
        try { _host.Library.Save(copy); }
        catch (LibraryException ex) { _ = Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntSave"), ex.Message); }
    }

    private void Duplicate(Shortcut s)
    {
        if (SaysReadOnly(s, change: true)) return;
        if (!_host.AllowNewShortcut(Main)) return;
        var copy = s.Clone();
        copy.Id = Guid.NewGuid();
        copy.Pinned = false;
        copy.Hotkey = null;
        copy.Alias = null;
        copy.CreatedAt = DateTimeOffset.Now;
        var name = Strings.Format("LibraryPage_CopyName", s.Name);
        for (var n = 2; _host.Library.IsNameTaken(name); n++) name = Strings.Format("LibraryPage_CopyNameNumbered", s.Name, n);
        copy.Name = name;
        copy.SortOrder = _host.Library.All.Count == 0 ? 0 : _host.Library.All.Max(x => x.SortOrder) + 1;
        try { _host.Library.Save(copy); }
        catch (LibraryException ex) { _ = Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntDuplicate"), ex.Message); }
    }

    private async Task RenameAsync(Shortcut s)
    {
        if (SaysReadOnly(s, change: true)) return;
        var name = await Prompts.AskTextAsync(Main, Strings.Get("LibraryPage_RenameShortcut"), Strings.Get("LibraryPage_NameLabel"), s.Name, Strings.Get("LibraryPage_Rename"),
            n => _host.Library.IsNameTaken(n, s.Id) ? Strings.Format("LibraryPage_ShortcutNameExists", n) : null);
        if (name is not null) Mutate(s, c => c.Name = name);
    }

    private async Task ChangeIconAsync(Shortcut s)
    {
        var owner = Main ?? (Window)Window.GetWindow(this)!;
        var pick = await _host.EditorLauncher.PickIconAsync(owner, s.Icon, s.Color);
        if (pick is not null) Mutate(s, c => { c.Icon = pick.Icon; c.Color = pick.Color; });
    }

    private async Task SetHotkeyAsync(Shortcut s)
    {
        if (SaysReadOnly(s, change: true)) return;
        var recorder = new HotkeyRecorderBox { Value = s.Hotkey ?? "", HorizontalAlignment = HorizontalAlignment.Stretch };
        var body = new StackPanel();
        body.Children.Add(Ui.Text(Strings.Get("LibraryPage_PressTheKeysYou"), secondary: true, size: 13));
        recorder.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(recorder);
        var dlg = new FlowDialog(Strings.Get("LibraryPage_Hotkey"), body, Strings.Get("Common_Save"), Strings.Get("DropRun_Cancel"), width: 440);
        dlg.AddLeftButton(Strings.Get("LibraryPage_Clear"), () => recorder.Value = "");
        dlg.FocusWhenShown(recorder);
        if (await dlg.ShowTopmostAsync(default, Main))
            Mutate(s, c => c.Hotkey = string.IsNullOrWhiteSpace(recorder.Value) ? null : recorder.Value);
    }

    private async Task AddToDesktopAsync(Shortcut s)
    {
        try { await Task.Run(() => _host.Shell.AddToDesktop(s)); }   // the link is written off the UI thread
        catch (NotSupportedException ex) { await Prompts.MessageAsync(Main, Strings.Get("LibraryPage_NotAvailableYet"), ex.Message); }
        catch (Exception ex) { await Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntAddToDesktop"), ex.Message); }
    }

    private void Export(Shortcut s)
    {
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.SaveFile, Strings.Get("LibraryPage_ExportShortcut"), Strings.Get("LibraryPage_ExportFilter"), SuggestedName: Sanitize(s.Name) + ".autoportal", Owner: Main)) is not { } file) return;
        try { TestRootGuard.Check(file); File.WriteAllText(file, _host.Library.Export(s.Id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        { _ = Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntExport"), Strings.Format("LibraryPage_CouldntSaveFile", ex.Message)); }
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    private async Task DeleteAsync(Shortcut s)
    {
        if (SaysReadOnly(s, change: true)) return;
        // Deleting is recoverable, so it happens at once with an Undo; the question stays only when automations depend on it.
        var automations = _host.Library.Automations.Count(a => a.ShortcutId == s.Id);
        if (automations > 0)
        {
            var msg = Strings.Format("LibraryPage_MoveToRecentlyDeleted", s.Name, RecentlyDeleted.KeepFor.Days);
            msg += "\n\n" + (automations == 1
                ? Strings.Get("LibraryPage_OneAutomationUsesIt")
                : Strings.Format("LibraryPage_ManyAutomationsUseIt", automations));
            if (!await Prompts.ConfirmAsync(Main, Strings.Get("LibraryPage_DeleteShortcut"), msg, Strings.Get("Common_Delete"), danger: true)) return;
        }
        var since = DateTimeOffset.Now;
        try { _host.Library.Delete(s.Id); }
        catch (LibraryException ex) { await Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntDeleteShortcut"), ex.Message); return; }
        RefreshRecentlyDeletedButton();
        var id = s.Id;
        var name = s.Name;
        Func<Task> undoDelete = () =>
        {
            _undoDelete = null;
            var (ok, title, message) = DeleteUndo.Undo(_host.LibraryStore, id, name, since);
            ShowBar(ok ? BarLook.Done : BarLook.Problem, title, message, null, null, ok ? DeleteUndo.BarTime : null);
            RefreshRecentlyDeletedButton();
            return Task.CompletedTask;
        };
        _undoDelete = undoDelete;
        _undoDeleteAt = DateTimeOffset.Now;
        ShowBar(BarLook.Deleted, Strings.Format("LibraryPage_DeletedShortcutBarTitle", name), Strings.Format("LibraryPage_StaysInRecentlyDeleted", RecentlyDeleted.KeepFor.Days), undoDelete, null, DeleteUndo.BarTime);
    }

    private async void OnRecentlyDeleted(object sender, RoutedEventArgs e)
    {
        await RecentlyDeletedDialog.ShowAsync(Main, _host.LibraryStore);
        RefreshRecentlyDeletedButton();
    }

    private Func<Task>? _undoDelete;
    private DateTimeOffset _undoDeleteAt;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return;
        // Ctrl+Z puts back the shortcut deleted a moment ago (the same Undo as the bar), unless a text box wants the key.
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && focused is not System.Windows.Controls.Primitives.TextBoxBase
            && _undoDelete is { } undo && DateTimeOffset.Now - _undoDeleteAt < DeleteUndo.BarTime)
        {
            _undoDelete = null;
            _ = undo();
            e.Handled = true;
            return;
        }
        // Esc clears the selection (a text box or an open menu keeps its own Esc).
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && focused is not System.Windows.Controls.Primitives.TextBoxBase
            && Ui.FindAncestor<ShortcutTile>(focused) is not null && _tiles.Values.Any(t => t.IsSelected))
        {
            foreach (var t in _tiles.Values) t.IsSelected = false;
            SelectionChanged?.Invoke(this, null);
            e.Handled = true;
            return;
        }
        if (Ui.FindAncestor<ShortcutTile>(focused)?.Tile is not { } tile) return;
        if (e.Key == Key.Delete) { _ = DeleteAsync(tile.Shortcut); e.Handled = true; }
        else if (e.Key == Key.F2) { _ = RenameAsync(tile.Shortcut); e.Handled = true; }
        else if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.Control) { _host.EditorLauncher.Open(tile.Shortcut.Id); e.Handled = true; }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { Duplicate(tile.Shortcut); e.Handled = true; }
    }

    // ---- drag and drop ---------------------------------------------------------------------

    private void OnTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragTile = (sender as ShortcutTile)?.Tile;
    }

    private void OnTileMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragTile is null) return;
        var d = e.GetPosition(null) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var tile = _dragTile;
        _dragTile = null;
        var data = new DataObject(DragFormat, tile.Id.ToString());
        DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move | DragDropEffects.Copy);   // Copy: dropped on the day stream, it opens the schedule card
        ClearDropMarker();
    }

    private static bool IsOurDrag(DragEventArgs e) => e.Data.GetDataPresent(DragFormat);

    private void OnTileDragOver(object sender, DragEventArgs e)
    {
        if (!IsOurDrag(e)) { _fileDrop.DragOver(sender, e); return; }
        e.Effects = string.IsNullOrWhiteSpace(_target.Query) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        var tile = (sender as ShortcutTile)?.Tile;
        if (tile is null || tile == _dropTile) return;
        ClearDropMarker();
        _dropTile = tile;
        tile.IsDropTarget = true;
    }

    private void OnTileDragLeave(object sender, DragEventArgs e)
    {
        ClearDropMarker();
        _fileDrop.DragLeave();
    }

    private void ClearDropMarker()
    {
        if (_dropTile is not null) _dropTile.IsDropTarget = false;
        _dropTile = null;
    }

    private void OnTileDrop(object sender, DragEventArgs e)
    {
        if (!IsOurDrag(e)) { _fileDrop.Drop(sender, e); return; }
        var target = (sender as ShortcutTile)?.Tile;
        ClearDropMarker();
        if (target is null || !Guid.TryParse(e.Data.GetData(DragFormat) as string, out var movedId)) return;
        e.Handled = true;
        Reorder(movedId, target.Id);
    }

    private static List<string> DroppedShortcutFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths.Where(ShortcutPackage.HasPackageExtension).ToList()
            : new List<string>();

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        if (!IsOurDrag(e))
        {
            // A dropped .autoportal file is imported through the usual review; anything else is ignored. Never Move: a drag source
            // may take that as leave to delete its originals.
            e.Effects = DroppedShortcutFiles(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = string.IsNullOrWhiteSpace(_target.Query) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnListDrop(object sender, DragEventArgs e)
    {
        if (!IsOurDrag(e))
        {
            var files = DroppedShortcutFiles(e);
            e.Effects = files.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (files.Count == 0) return;
            foreach (var f in files) await _host.ImportFromFileAsync(f, fromLink: false);
            return;
        }
        if (!IsOurDrag(e) || !Guid.TryParse(e.Data.GetData(DragFormat) as string, out var movedId)) return;
        e.Handled = true;
        Reorder(movedId, null);
    }

    private void Reorder(Guid movedId, Guid? beforeId)
    {
        if (!string.IsNullOrWhiteSpace(_target.Query) || movedId == beforeId) return;
        var visible = _items.OfType<ShortcutTileViewModel>().Select(t => t.Id).ToList();
        var newVisible = ShortcutOrdering.MoveBefore(visible, movedId, beforeId);
        var global = ShortcutOrdering.ApplyToGlobal(_host.Library.All.Select(s => s.Id).ToList(), newVisible);
        var changed = new List<Shortcut>();
        for (var i = 0; i < global.Count; i++)
        {
            var current = _host.Library.GetById(global[i]);
            if (current is null || current.SortOrder == i) continue;
            var copy = current.Clone();
            copy.SortOrder = i;
            changed.Add(copy);
        }
        try { _host.Library.SaveMany(changed); } catch (LibraryException) { }
    }

    /// <summary>Called when a shortcut is dropped on a folder (or All Shortcuts, with null) in the navigation pane.</summary>
    public void MoveToFolder(Guid shortcutId, Guid? folderId)
    {
        var kind = folderId is null ? SidebarDropKind.AllShortcuts : SidebarDropKind.Folder;
        ApplySidebarDrop(shortcutId, kind, folderId);
    }

    /// <summary>Called when a shortcut is dropped on Pinned in the navigation pane.</summary>
    public void PinShortcut(Guid shortcutId) => ApplySidebarDrop(shortcutId, SidebarDropKind.Pinned, null);

    private void ApplySidebarDrop(Guid shortcutId, SidebarDropKind kind, Guid? folderId)
    {
        if (_host.Library.GetById(shortcutId) is not { } s) return;
        if (SidebarDrop.ApplyDrop(s, kind, folderId) is not { } copy) return;
        try { _host.Library.Save(copy); }
        catch (LibraryException ex) { _ = Prompts.MessageAsync(Main, Strings.Get("LibraryPage_CouldntSave"), ex.Message); }
    }
}
