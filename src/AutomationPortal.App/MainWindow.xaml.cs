using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App;

public partial class MainWindow : FluentWindow
{
    private readonly AppHost _host;
    private readonly Dictionary<AppPage, FrameworkElement> _pages = new();
    private readonly NavigationViewItem _all, _pinned, _newFolder, _automations, _snippets, _gallery, _history, _settings;
    private readonly List<(NavigationViewItem Item, Guid FolderId)> _folderItems = new();
    private readonly NavigationViewItem _trialChip;
    private NavigationViewItem? _active;
    private NavTarget _current = new(AppPage.Library);
    private bool _rebuildQueued;
    private bool _sentHideHint;

    /// <summary>Set when the host replaces this window, so closing it neither hides to the tray nor exits.</summary>
    internal bool Recycling { get; set; }

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        FitToWorkArea();
        RestoreSavedPlace();

        _all = Item(Strings.Get("MainWindow_AllShortcuts"), "Apps24", new NavTarget(AppPage.Library));
        WireShortcutDrop(_all, $"{Strings.Get("MainWindow_AllShortcuts_Tip")} (Ctrl+2)", sid => GetPage<LibraryPage>()?.MoveToFolder(sid, null));
        AutomationProperties.SetAcceleratorKey(_all, "Ctrl+2");
        _pinned = Item(Strings.Get("QuickPanelWindow_Pinned"), "Pin24", new NavTarget(AppPage.Pinned));
        WireShortcutDrop(_pinned, $"{Strings.Get("MainWindow_Pinned_Tip")} (Ctrl+1)", sid => GetPage<LibraryPage>()?.PinShortcut(sid));
        AutomationProperties.SetAcceleratorKey(_pinned, "Ctrl+1");
        _newFolder = Item(Strings.Get("MainWindow_NewFolder"), "FolderAdd24", null);
        _newFolder.ToolTip = Strings.Get("MainWindow_NewFolder_Tip");
        AutomationProperties.SetHelpText(_newFolder, Strings.Get("MainWindow_NewFolder_Tip"));
        _newFolder.Click += async (_, _) => await CreateFolderAsync();
        _automations = Item(Strings.Get("AutomationsPage_Automations"), "FlashAuto24", new NavTarget(AppPage.Automations), Strings.Get("MainWindow_Automations_Tip"), "Ctrl+5");
        _snippets = Item(Strings.Get("SnippetsPage_Snippets"), "TextT24", new NavTarget(AppPage.Snippets), Strings.Get("MainWindow_Snippets_Tip"), "Ctrl+3");
        _gallery = Item(Strings.Get("GalleryPage_Gallery"), "Library24", new NavTarget(AppPage.Gallery), Strings.Get("MainWindow_Gallery_Tip"), "Ctrl+4");
        _history = Item(Strings.Get("MainWindow_RunHistory"), "History24", new NavTarget(AppPage.History), Strings.Get("MainWindow_RunHistory_Tip"), "Ctrl+6");
        _settings = Item(Strings.Get("SettingsPage_Settings"), "Settings24", new NavTarget(AppPage.Settings), Strings.Get("MainWindow_Settings_Tip"), "Ctrl+,");
        _trialChip = Item("", "Premium24", new NavTarget(AppPage.Settings));
        _trialChip.ToolTip = Strings.Get("Trial_ChipTip");
        Nav.FooterMenuItems.Add(_settings);
        EventHandler onTrialPlan = (_, _) => Dispatcher.BeginInvoke(UpdateTrialChip);
        _host.Plan.Changed += onTrialPlan;
        Closed += (_, _) => _host.Plan.Changed -= onTrialPlan;
        UpdateTrialChip();
        EventHandler onUpdateNotice = (_, _) => ShowUpdateBanner();
        _host.UpdateNoticeChanged += onUpdateNotice;
        Closed += (_, _) => _host.UpdateNoticeChanged -= onUpdateNotice;
        ShowUpdateBanner();

        RebuildNav();
        _host.Library.Changed += OnLibraryChanged;
        WatchLongRuns();
        Closed += (_, _) =>
        {
            _host.Library.Changed -= OnLibraryChanged;
            _relatedSuggestCts?.Cancel();
            _relatedSuggestCts?.Dispose();
            _relatedSuggestCts = null;
        };
        Nav.Loaded += (_, _) => EnsureNavTemplateButtonNames();
        Loaded += (_, _) => { UpdateResponsiveLayout(); EnsureNavTemplateButtonNames(); NavigateTo(_current); };
        PreviewKeyDown += OnWindowKeyDown;
        StateChanged += (_, _) => RememberNormalRect();
        LocationChanged += (_, _) => RememberNormalRect();
        SizeChanged += (_, _) => { RememberNormalRect(); UpdateResponsiveLayout(); };
    }

    private void UpdateResponsiveLayout()
    {
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var narrow = w < 820;
        var targetMode = narrow ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.Left;
        if (Nav.PaneDisplayMode != targetMode)
        {
            Nav.PaneDisplayMode = targetMode;
            Nav.IsPaneOpen = !narrow;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, EnsureNavTemplateButtonNames);
        }
        if (w < 520)
        {
            SearchBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            SearchBox.Visibility = Visibility.Visible;
            SearchBox.Width = Math.Clamp(w - 420, 120, 380);
        }
    }

    private void ShowUpdateBanner()
    {
        EnsureNavTemplateButtonNames();
        UpdateBanner.Visibility = _host.UpdateNoticeVersion is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EnsureNavTemplateButtonNames()
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(Nav);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur is System.Windows.Controls.Primitives.ButtonBase btn && string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(btn)))
            {
                var aid = System.Windows.Automation.AutomationProperties.GetAutomationId(btn);
                var id = !string.IsNullOrEmpty(aid) ? aid : btn.Name;
                var label = id switch
                {
                    "NavigationToggleButton" or "PART_TogglePaneButton" or "TogglePaneButton" => "Navigation",
                    "PART_BackButton" or "BackButton" => Strings.Get("Tour_Back"),
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(label))
                    System.Windows.Automation.AutomationProperties.SetName(btn, label);
            }
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(cur);
            for (var i = 0; i < count; i++)
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(cur, i));
        }
    }
    private void OnUpdateNow(object sender, RoutedEventArgs e) => _host.OpenStorePage();
    private void OnUpdateLater(object sender, RoutedEventArgs e) => _host.DismissUpdateNotice();

    // ---- remembered place and page ---------------------------------------------------------

    private PixelRect? _normalRect;
    private SavedWindow? _restore;

    /// <summary>Opens no larger than the work area of the monitor the user is on (in DIPs, so it holds at 150 % scaling too).</summary>
    private void FitToWorkArea()
    {
        try
        {
            var m = Monitors.FromCursor();
            var work = WindowSizeFit.WorkAreaDips(m.WorkWidth, m.WorkHeight, m.Scale);
            var (size, min) = WindowSizeFit.Clamp(new DipSize(Width, Height), new DipSize(MinWidth, MinHeight), work);
            MinWidth = min.Width; MinHeight = min.Height;
            Width = size.Width; Height = size.Height;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException) { }
    }

    private void RestoreSavedPlace()
    {
        var ui = _host.UiSettings.Current;
        var s = ui.MainWindow;
        if (s is not null)
        {
            var areas = Monitors.All().Select(m => new PixelRect(m.WorkX, m.WorkY, m.WorkWidth, m.WorkHeight)).ToList();
            if (SavedWindowBounds.Fit(new PixelRect(s.X, s.Y, s.Width, s.Height), areas) is { } fit)
            {
                _restore = new SavedWindow { X = fit.X, Y = fit.Y, Width = fit.Width, Height = fit.Height, Maximized = s.Maximized };
                WindowStartupLocation = WindowStartupLocation.Manual;
            }
        }

        if (Enum.TryParse<AppPage>(ui.LastPage, out var page) && Enum.IsDefined(page))
        {
            if (page != AppPage.Folder) _current = new NavTarget(page);
            else if (ui.LastFolderId is { } id && _host.Library.Folders.Any(f => f.Id == id)) _current = new NavTarget(AppPage.Folder, id);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_restore is not { } r) { KeepOnScreen(); return; }
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        if (r.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>With no remembered place, makes sure the centred window lies fully inside a work area.</summary>
    private void KeepOnScreen()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var r) || r.Width <= 0 || r.Height <= 0) return;
        var areas = Monitors.All().Select(m => new PixelRect(m.WorkX, m.WorkY, m.WorkWidth, m.WorkHeight)).ToList();
        if (SavedWindowBounds.Fit(new PixelRect(r.Left, r.Top, r.Width, r.Height), areas) is { } fit
            && (fit.X != r.Left || fit.Y != r.Top || fit.Width != r.Width || fit.Height != r.Height))
            Native.SetWindowPos(hwnd, IntPtr.Zero, fit.X, fit.Y, fit.Width, fit.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void RememberNormalRect()
    {
        if (!IsLoaded || WindowState != WindowState.Normal) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out var r) && r.Width > 0 && r.Height > 0)
            _normalRect = new PixelRect(r.Left, r.Top, r.Width, r.Height);
    }

    private void SavePlace()
    {
        var maximized = WindowState == WindowState.Maximized;
        RememberNormalRect();
        var rect = _normalRect;
        var page = _current.Page.ToString();
        var folder = _current.Page == AppPage.Folder ? _current.FolderId : null;
        _host.UiSettings.Update(d =>
        {
            if (rect is { } n && WindowState != WindowState.Minimized)
                d.MainWindow = new SavedWindow { X = n.X, Y = n.Y, Width = n.Width, Height = n.Height, Maximized = maximized };
            else if (d.MainWindow is not null) d.MainWindow.Maximized = maximized;
            d.LastPage = page;
            d.LastFolderId = folder;
        });
    }

    /// <summary>A divider in the navigation list, named so a screen reader doesn't read out the class name.</summary>
    /// <summary>The "Folders" heading with a small + button that starts a new folder.</summary>
    private NavigationViewItemHeader BuildFoldersHeader()
    {
        var title = new System.Windows.Controls.TextBlock { Text = "Folders", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
        var add = new Wpf.Ui.Controls.Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Add16),
            Width = 28, Height = 28, Padding = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0), ToolTip = Strings.Get("MainWindow_NewFolder2"), HorizontalAlignment = HorizontalAlignment.Right,
        };
        System.Windows.Automation.AutomationProperties.SetName(add, Strings.Get("MainWindow_NewFolder"));
        add.Click += async (_, _) => await CreateFolderAsync();
        var row = new System.Windows.Controls.Grid { Margin = new Thickness(14, 4, 6, 0) };
        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(title);
        System.Windows.Controls.Grid.SetColumn(add, 1);
        row.Children.Add(add);
        var header = new NavigationViewItemHeader { Text = "Folders", Tag = row };
        header.Template = (System.Windows.Controls.ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Control\"><ContentPresenter Content=\"{TemplateBinding Tag}\" /></ControlTemplate>");
        System.Windows.Automation.AutomationProperties.SetName(header, "Folders");
        return header;
    }

    private static NavigationViewItemSeparator Separator()
    {
        var s = new NavigationViewItemSeparator();
        System.Windows.Automation.AutomationProperties.SetName(s, "Separator");
        return s;
    }

    /// <summary>"Pro trial: N days left" above Settings, only in the last 7 days of a trial (and never once Pro was bought).</summary>
    private void UpdateTrialChip()
    {
        var days = _host.Plan.TrialChipDays;
        var shown = Nav.FooterMenuItems.Contains(_trialChip);
        if (days is null) { if (shown) Nav.FooterMenuItems.Remove(_trialChip); return; }
        var text = PlanText.TrialLine(days.Value);
        _trialChip.Content = text;
        AutomationProperties.SetName(_trialChip, text);
        if (!shown) Nav.FooterMenuItems.Insert(0, _trialChip);
    }

    private NavigationViewItem Item(string text, string icon, NavTarget? target, string? tip = null, string? acceleratorKey = null)
    {
        var item = new NavigationViewItem { Content = text, Icon = new SymbolIcon(Icons.Parse(icon)) };
        AutomationProperties.SetName(item, text);
        if (!string.IsNullOrEmpty(tip))
        {
            item.ToolTip = tip;
            AutomationProperties.SetHelpText(item, tip);
        }
        if (!string.IsNullOrEmpty(acceleratorKey)) AutomationProperties.SetAcceleratorKey(item, acceleratorKey);
        if (target is not null) item.Click += (_, _) => NavigateTo(target);
        return item;
    }

    private void WireShortcutDrop(NavigationViewItem item, string toolTip, Action<Guid> onDrop)
    {
        item.AllowDrop = true;
        item.ToolTip = toolTip;
        AutomationProperties.SetHelpText(item, toolTip);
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

    // ---- navigation ------------------------------------------------------------------------

    public NavTarget Current => _current;

    public void NavigateTo(NavTarget target)
    {
        _current = target;
        var onLaunchpad = target.Page is AppPage.Library or AppPage.Pinned or AppPage.Folder or AppPage.Snippets or AppPage.Gallery;
        var inner = target.Page switch
        {
            AppPage.Library or AppPage.Pinned or AppPage.Folder => Page(AppPage.Library, () => new LibraryPage(_host)),
            AppPage.Automations => Page(AppPage.Automations, () => new AutomationsPage(_host)),
            AppPage.Snippets => Page(AppPage.Snippets, () => new SnippetsPage(_host)),
            AppPage.Gallery => Page(AppPage.Gallery, () => new GalleryPage(_host)),
            AppPage.History => Page(AppPage.History, () => new RunHistoryPage(_host)),
            _ => Page(AppPage.Settings, () => new SettingsPage(_host)),
        };
        // Library, Snippets and Gallery are the shelves of the launchpad, which hosts the page of the shelf in view.
        var launchpad = onLaunchpad ? (LaunchpadPage)Page(AppPage.Launchpad, () => new LaunchpadPage(_host)) : null;
        launchpad?.Attach(inner);
        var page = launchpad ?? inner;

        var item = target.Page switch
        {
            AppPage.Library => _all,
            AppPage.Pinned => _pinned,
            AppPage.Folder => _folderItems.FirstOrDefault(f => f.FolderId == target.FolderId).Item ?? _all,
            AppPage.Automations => _automations,
            AppPage.Snippets => _snippets,
            AppPage.Gallery => _gallery,
            AppPage.History => _history,
            _ => _settings,
        };
        SetActive(item);
        Nav.ReplaceContent(page);
        (page as IAppPage)?.Navigated(target);
    }

    private FrameworkElement Page(AppPage key, Func<FrameworkElement> create)
    {
        if (!_pages.TryGetValue(key, out var p)) _pages[key] = p = create();
        return p;
    }

    private void SetActive(NavigationViewItem item)
    {
        if (_active is not null && _active != item) _active.IsActive = false;
        item.IsActive = true;
        _active = item;
    }

    public T? GetPage<T>() where T : class => _pages.Values.OfType<T>().FirstOrDefault();

    // ---- folders ---------------------------------------------------------------------------

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        _paletteCache?.Invalidate();
        if (!e.What.HasFlag(LibraryChange.Folders)) return;
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(() => { _rebuildQueued = false; RebuildNav(); });
    }

    private void RebuildNav()
    {
        var wasActive = _active;
        Nav.MenuItems.Clear();
        _folderItems.Clear();
        Nav.MenuItems.Add(_all);
        Nav.MenuItems.Add(_pinned);
        Nav.MenuItems.Add(Separator());
        var foldersHeader = BuildFoldersHeader();
        Nav.MenuItems.Add(foldersHeader);
        foreach (var f in _host.Library.Folders)
        {
            var item = Item(f.Name, f.Icon, new NavTarget(AppPage.Folder, f.Id));
            var folderId = f.Id;
            WireShortcutDrop(item, Strings.Get("MainWindow_Folder_Tip"), sid => GetPage<LibraryPage>()?.MoveToFolder(sid, folderId));
            item.ContextMenu = BuildFolderMenu(f);
            _folderItems.Add((item, f.Id));
            Nav.MenuItems.Add(item);
        }
        Nav.MenuItems.Add(_newFolder);
        Nav.MenuItems.Add(Separator());
        Nav.MenuItems.Add(_automations);
        Nav.MenuItems.Add(_snippets);
        Nav.MenuItems.Add(_gallery);
        Nav.MenuItems.Add(_history);

        // The folder that was open may have been deleted or renamed.
        if (_current.Page == AppPage.Folder && _folderItems.All(f => f.FolderId != _current.FolderId))
            NavigateTo(new NavTarget(AppPage.Library));
        else if (IsLoaded)
            SetActive(_current.Page == AppPage.Folder ? _folderItems.First(f => f.FolderId == _current.FolderId).Item : wasActive ?? _all);
    }

    private ContextMenu BuildFolderMenu(ShortcutFolder f)
    {
        var menu = AutomationPortal.Editor.RtlLayout.Apply(new ContextMenu());
        var rename = new Wpf.Ui.Controls.MenuItem { Header = "Rename", Icon = new SymbolIcon(SymbolRegular.Rename24) };
        rename.Click += async (_, _) => await RenameFolderAsync(f.Id);
        var icon = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("MainWindow_ChangeIcon"), Icon = new SymbolIcon(SymbolRegular.Emoji24) };
        icon.Click += async (_, _) => await ChangeFolderIconAsync(f.Id);
        var delete = new Wpf.Ui.Controls.MenuItem { Header = Strings.Get("MainWindow_DeleteFolder"), Icon = new SymbolIcon(SymbolRegular.Delete24) };
        delete.Click += async (_, _) => await DeleteFolderAsync(f.Id);
        menu.Items.Add(rename);
        menu.Items.Add(icon);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        return menu;
    }

    public async Task CreateFolderAsync()
    {
        var previous = _current;
        var name = await Prompts.AskTextAsync(this, Strings.Get("MainWindow_NewFolder2"), Strings.Get("MainWindow_FolderName"), "", "Create", n =>
            _host.Library.Folders.Any(f => f.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)) ? "You already have a folder with that name." : null, "For example: Work");
        if (name is null) { NavigateTo(previous); return; }
        var folder = new ShortcutFolder { Name = name, SortOrder = _host.Library.Folders.Count == 0 ? 0 : _host.Library.Folders.Max(f => f.SortOrder) + 1 };
        _host.Library.SaveFolder(folder);
        RebuildNav();
        NavigateTo(new NavTarget(AppPage.Folder, folder.Id));
    }

    private async Task RenameFolderAsync(Guid id)
    {
        if (_host.Library.Folders.FirstOrDefault(f => f.Id == id) is not { } folder) return;
        var name = await Prompts.AskTextAsync(this, Strings.Get("MainWindow_RenameFolder"), Strings.Get("MainWindow_FolderName"), folder.Name, "Rename", n =>
            _host.Library.Folders.Any(f => f.Id != id && f.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)) ? "You already have a folder with that name." : null);
        if (name is null) return;
        folder = AutomationPortalJson.Clone(folder);
        folder.Name = name;
        _host.Library.SaveFolder(folder);
    }

    private async Task ChangeFolderIconAsync(Guid id)
    {
        if (_host.Library.Folders.FirstOrDefault(f => f.Id == id) is not { } folder) return;
        var pick = await _host.EditorLauncher.PickIconAsync(this, folder.Icon, "blue");
        if (pick is null) return;
        folder = AutomationPortalJson.Clone(folder);
        folder.Icon = pick.Icon;
        _host.Library.SaveFolder(folder);
    }

    private async Task DeleteFolderAsync(Guid id)
    {
        if (_host.Library.Folders.FirstOrDefault(f => f.Id == id) is not { } folder) return;
        var count = _host.Library.All.Count(s => s.FolderId == id);
        var msg = count == 0
            ? $"Delete the folder \"{folder.Name}\"?"
            : $"Delete the folder \"{folder.Name}\"? Its {count} shortcut{(count == 1 ? "" : "s")} won't be deleted. They move back to All Shortcuts.";
        if (await Prompts.ConfirmAsync(this, Strings.Get("MainWindow_DeleteFolder"), msg, "Delete", danger: true))
            _host.Library.DeleteFolder(id);
    }

    // ---- search ----------------------------------------------------------------------------

    private sealed record Suggestion(string Text, Shortcut? Shortcut, Services.GalleryItem? Gallery, string? Describe = null)
    {
        public override string ToString() => Text;
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var q = sender.Text.Trim();
        if (q.Length == 0)
        {
            sender.ItemsSource = null;
            if (_current.Query is not null) NavigateTo(_current with { Query = null });
            return;
        }
        var list = new List<Suggestion>();
        foreach (var (s, _) in _host.Library.All
                     .Select(s => (s, score: FuzzyMatcher.ScoreNameAndAlias(q, s.Name, s.Alias)))
                     .Where(x => x.score is not null).OrderByDescending(x => x.score).Take(5))
            list.Add(new Suggestion(s.Name, s, null));
        foreach (var g in _host.GallerySections().SelectMany(sec => sec.Items)
                     .Where(g => FuzzyMatcher.Score(q, g.Shortcut.Name) is not null).Take(4))
            list.Add(new Suggestion("Gallery: " + g.Shortcut.Name, null, g));
        AddDescribeSuggestion(list, q);
        sender.ItemsSource = list;
        sender.IsSuggestionListOpen = list.Count > 0;
        _ = AddRelatedSuggestionsAsync(sender, q, list);
    }

    private CancellationTokenSource? _relatedSuggestCts;

    /// <summary>Adds shortcuts and Gallery templates that are close in meaning below the text matches, when Portal AI Host answers in time.</summary>
    private async Task AddRelatedSuggestionsAsync(AutoSuggestBox sender, string q, List<Suggestion> textMatches)
    {
        _relatedSuggestCts?.Cancel();
        var cts = _relatedSuggestCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(250, cts.Token);
            var shortcuts = await _host.Semantic.RelatedShortcutsAsync(q, cts.Token);
            var templates = await _host.Semantic.RelatedGalleryAsync(q, cts.Token);
            if (cts.IsCancellationRequested || sender.Text.Trim() != q) return;
            var haveShortcuts = new HashSet<Guid>(textMatches.Where(s => s.Shortcut is not null).Select(s => s.Shortcut!.Id));
            var haveTemplates = new HashSet<string>(textMatches.Where(s => s.Gallery is not null).Select(s => s.Gallery!.FilePath));
            var extra = shortcuts.Where(r => haveShortcuts.Add(r.Shortcut.Id)).Take(3)
                .Select(r => new Suggestion(string.Format(Strings.Get("MainWindow_RelatedHint"), r.Shortcut.Name), r.Shortcut, null)).ToList();
            extra.AddRange(templates.Where(r => haveTemplates.Add(r.Item.FilePath)).Take(3)
                .Select(r => new Suggestion(string.Format(Strings.Get("MainWindow_RelatedHint"), "Gallery: " + r.Item.Shortcut.Name), null, r.Item)));
            if (extra.Count == 0) return;
            var all = textMatches.Where(x => x.Describe is null).Concat(extra).ToList();
            AddDescribeSuggestion(all, q);
            sender.ItemsSource = all;
            sender.IsSuggestionListOpen = true;
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The last suggestion turns what was typed into a new shortcut with the existing Describe-it builder. Without AI set up it says so and opens the set-up sheet.</summary>
    private void AddDescribeSuggestion(List<Suggestion> list, string q)
    {
        if (q.Length < 3) return;
        var (available, _) = LaunchpadStateModel.Describe(ShortcutAiReady());
        list.Add(new Suggestion(Strings.Format(available ? "Launchpad_DescribeSuggestion" : "Launchpad_DescribeSuggestion_NoAi", q), null, null, Describe: q));
    }

    private bool ShortcutAiReady()
    {
        try { return AutomationPortal.Actions.Documents.ShortcutAiService.IsReady(_host.Services); }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return false; }
    }

    private void OnSearchChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not Suggestion s) return;
        if (s.Describe is not null)
        {
            if (LaunchpadStateModel.Describe(ShortcutAiReady()).Available)
                _host.EditorLauncher.OpenNew(_current.Page == AppPage.Folder ? _current.FolderId : null, new AutomationPortal.Editor.EditorOpenOptions(Describe: s.Describe));
            else Dialogs.GetAiReadySheet.Show(_host);
            sender.Text = "";
            return;
        }
        if (s.Shortcut is not null) NavigateTo(new NavTarget(AppPage.Library, Query: s.Shortcut.Name));
        else if (s.Gallery is not null) NavigateTo(new NavTarget(AppPage.Gallery, Item: Path.GetFileName(s.Gallery.FilePath)));
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var q = args.QueryText?.Trim();
        NavigateTo(new NavTarget(AppPage.Library, Query: string.IsNullOrEmpty(q) ? null : q));
    }

    public void ClearSearch() => SearchBox.Text = "";

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (AutomationPortal.Editor.UI.KeySheet.IsOpenKey(e.Key, Keyboard.Modifiers))
        {
            AutomationPortal.Editor.UI.KeySheet.Show(this);
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.K)
        {
            OpenPalette();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.OemComma)
        {
            NavigateTo(new NavTarget(AppPage.Settings));
            e.Handled = true;
        }
        else if (ctrl && TargetForDigit(e.Key) is { } digitTarget)
        {
            NavigateTo(digitTarget);
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_current.Page == AppPage.Settings && !SearchBox.IsKeyboardFocusWithin && GetPage<SettingsPage>() is { } settings)
                settings.FocusSearch();
            else
                if (SearchBox.IsVisible) SearchBox.Focus(); else OpenPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _host.EditorLauncher.OpenNew(_current.Page == AppPage.Folder ? _current.FolderId : null);
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+1 to Ctrl+4 switch the launchpad shelf (Pinned, All, Snippets, Gallery); Ctrl+5 and Ctrl+6 open Automations and Run History.</summary>
    private static NavTarget? TargetForDigit(Key key)
    {
        var n = key is >= Key.D1 and <= Key.D6 ? key - Key.D1 + 1 : key is >= Key.NumPad1 and <= Key.NumPad6 ? key - Key.NumPad1 + 1 : 0;
        if (n == 0) return null;
        if (LaunchpadStateModel.ShelfForDigit(n) is { } shelf) return LaunchpadPage.TargetOf(shelf);
        return new NavTarget(n == 5 ? AppPage.Automations : AppPage.History);
    }

    // ---- taskbar progress ------------------------------------------------------------------

    private readonly Logic.LongRunTaskbar _longRuns = new();

    /// <summary>While a run the person started is long-running, the taskbar button shows its progress; it clears when the run ends.</summary>
    private void WatchLongRuns()
    {
        TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
        EventHandler<RunStateChangedEventArgs> onState = (_, e) => { _longRuns.OnState(e.ShortcutId, e.Source, e.State); ApplyTaskbar(); };
        EventHandler<RunProgressEventArgs> onProgress = (_, e) => { _longRuns.OnProgress(e.ShortcutId, e.Count); ApplyTaskbar(); };
        _host.Runs.StateChanged += onState;
        _host.Runs.ProgressChanged += onProgress;
        Closed += (_, _) =>
        {
            _host.Runs.StateChanged -= onState;
            _host.Runs.ProgressChanged -= onProgress;
        };
    }

    private void ApplyTaskbar()
    {
        var state = _longRuns.Current;
        if (TaskbarItemInfo is not { } info) return;
        info.ProgressState = state.Kind switch
        {
            Logic.TaskbarProgressKind.Normal => System.Windows.Shell.TaskbarItemProgressState.Normal,
            Logic.TaskbarProgressKind.Indeterminate => System.Windows.Shell.TaskbarItemProgressState.Indeterminate,
            _ => System.Windows.Shell.TaskbarItemProgressState.None,
        };
        info.ProgressValue = state.Value;
    }

    // ---- command palette (Ctrl+K) ----------------------------------------------------------

    private PaletteCache? _paletteCache;

    private void OnActionsClick(object sender, RoutedEventArgs e) => OpenPalette();

    public void OpenPalette()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _paletteCache ??= new PaletteCache(BuildPaletteEntries);
        Dialogs.CommandPaletteWindow.Open(this, _paletteCache.Get(), (entry, edit) => RunPaletteEntry(entry, edit), watch,
            name => _host.EditorLauncher.OpenNew(_current.Page == AppPage.Folder ? _current.FolderId : null, null, name));
    }

    private IReadOnlyList<Logic.PaletteEntry> BuildPaletteEntries()
    {
        var entries = new List<Logic.PaletteEntry>();
        void Command(string key, string title, string detail, params string[] words) =>
            entries.Add(new Logic.PaletteEntry(Logic.PaletteKind.Command, title, detail, key, null, words));
        Command("new", Strings.Get("MainWindow_NewShortcut"), "Command · Ctrl+N", "create", "add");
        Command("record", Strings.Get("NewShortcutMenu_RecordANewShortcut"), Strings.Get("MainWindow_Palette_Record_Detail"), "record", "macro", "clicks", "typing");
        Command("new-folder", Strings.Get("MainWindow_NewFolder2"), Strings.Get("MainWindow_Palette_NewFolder_Detail"), "folder", "group", "organize");
        Command("automation", Strings.Get("AutomationWizardWindow_NewAutomation"), "Command · run a shortcut by itself", "trigger", "schedule", "when");
        Command("page:library", Strings.Get("MainWindow_AllShortcuts"), "Page · Ctrl+2", "library", "home");
        Command("page:pinned", Strings.Get("QuickPanelWindow_Pinned"), "Page · Ctrl+1", "favourites");
        Command("page:automations", Strings.Get("AutomationsPage_Automations"), "Page · Ctrl+5");
        Command("page:snippets", Strings.Get("SnippetsPage_Snippets"), "Page · Ctrl+3", "text");
        Command("page:gallery", Strings.Get("GalleryPage_Gallery"), "Page · Ctrl+4", "ready-made", "starter");
        Command("page:history", Strings.Get("MainWindow_RunHistory"), "Page · Ctrl+6", "past", "log", "results");
        Command("settings", Strings.Get("SettingsPage_Settings"), "Page · Ctrl+,", "options", "preferences", "links", "hotkeys");
        Command("ai", "Settings: AI", "Page", "model", "describe", "provider");
        Command("backup", Strings.Get("MainWindow_BackUpLibraryNow"), "Command · in Settings", "export", "save", "zip");
        Command("restore", Strings.Get("MainWindow_RestoreFromABackup"), "Command · adds the shortcuts, replaces nothing", "backup", "import");
        Command("import", Strings.Get("MainWindow_ImportAShortcutFile"), "Command · .autoportal", "open", "add");
        Command("deleted", Strings.Get("RecentlyDeletedDialog_RecentlyDeleted"), "Command · bring a shortcut back", "trash", "undo", "restore");
        Command("keys", Strings.Get("MainWindow_KeyboardShortcuts"), "Command · Ctrl+/ or F1", "keys", "help", "cheat sheet");
        Command("whatsnew", Strings.Get("MainWindow_WhatsNew"), "Command · what changed in this version", "release", "update", "changes", "new");
        foreach (var sec in Logic.SettingsLayout.Sections)
            Command("settings:" + sec.Section, string.Format(Strings.Get("MainWindow_SettingsSection"), sec.Title), "Page · Settings", "options", "preferences");
        Command("settings:Privacy#remove", Strings.Get("SettingsPage_RemoveLinks"), "Command · Settings, Privacy", "privacy", "unlink", "uninstall", "remove");
        Command("settings:Privacy#restore", Strings.Get("SettingsPage_RestoreLinks"), "Command · Settings, Privacy", "privacy", "links", "undo", "put back");
        foreach (var f in _host.Library.Folders)
            Command("folder:" + f.Id, f.Name, "Folder", "folder", "group");
        Command("tour", Strings.Get("MainWindow_Tour"), "Command · a short look at the app", "explore", "tour", "intro", "help", "learn", "welcome");
        foreach (var opt in Logic.SettingsLayout.SearchEntries())
        {
            var secTitle = Logic.SettingsLayout.Info(opt.Section).Title;
            if (string.Equals(opt.Title, secTitle, StringComparison.OrdinalIgnoreCase)) continue;
            Command("settings:" + opt.Section + "#" + opt.Title, string.Format(Strings.Get("MainWindow_SettingsSection"), opt.Title),
                $"{Strings.Get("SettingsPage_Settings")} · {secTitle}", opt.Keywords);
        }
        foreach (var s in _host.Library.All.OrderBy(s => s.SortOrder))
            entries.Add(new Logic.PaletteEntry(Logic.PaletteKind.Shortcut, s.Name, "Shortcut · Enter runs, Ctrl+Enter edits", s.Id.ToString(), s.Alias));
        try
        {
            foreach (var section in _host.GallerySections())
                foreach (var g in section.Items)
                    entries.Add(new Logic.PaletteEntry(Logic.PaletteKind.Gallery, g.Shortcut.Name, "Gallery · ready-made shortcut", Path.GetFileName(g.FilePath)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return entries;
    }

    private void RunPaletteEntry(Logic.PaletteEntry entry, bool edit)
    {
        switch (entry.Kind)
        {
            case Logic.PaletteKind.Shortcut when Guid.TryParse(entry.Key, out var id) && _host.Library.GetById(id) is { } s:
                if (edit) _host.EditorLauncher.Open(id); else _host.Runs.Toggle(s, RunSource.QuickRun);
                break;
            case Logic.PaletteKind.Gallery:
                NavigateTo(new NavTarget(AppPage.Gallery, Item: entry.Key));
                break;
            case Logic.PaletteKind.Command:
                switch (entry.Key)
                {
                    case "new": _host.EditorLauncher.OpenNew(_current.Page == AppPage.Folder ? _current.FolderId : null); break;
                    case "record": _host.RecordNewShortcut(); break;
                    case "new-folder": _ = CreateFolderAsync(); break;
                    case "automation": _ = Dialogs.AutomationWizardWindow.ShowAsync(_host, this); break;
                    case "page:library": NavigateTo(new NavTarget(AppPage.Library)); break;
                    case "page:pinned": NavigateTo(new NavTarget(AppPage.Pinned)); break;
                    case "page:automations": NavigateTo(new NavTarget(AppPage.Automations)); break;
                    case "page:snippets": NavigateTo(new NavTarget(AppPage.Snippets)); break;
                    case "page:gallery": NavigateTo(new NavTarget(AppPage.Gallery)); break;
                    case "page:history": NavigateTo(new NavTarget(AppPage.History)); break;
                    case "settings": NavigateTo(new NavTarget(AppPage.Settings)); break;
                    case "backup": NavigateTo(new NavTarget(AppPage.Settings, Item: "section:LibraryAndBackup")); break;
                    case "ai": NavigateTo(new NavTarget(AppPage.Settings, Item: "ai")); break;
                    case "restore": _ = Dialogs.ImportRestore.RestoreAsync(_host, this); break;
                    case "import": _ = Dialogs.ImportRestore.ImportFileAsync(_host, this); break;
                    case "deleted": _ = Dialogs.RecentlyDeletedDialog.ShowAsync(this, _host.LibraryStore); break;
                    case "keys": AutomationPortal.Editor.UI.KeySheet.Show(this); break;
                    case "whatsnew": _host.ShowWhatsNew(); break;
                    case "tour": _host.ShowTour(this); break;
                    case var k when k.StartsWith("settings:", StringComparison.Ordinal):
                        NavigateTo(new NavTarget(AppPage.Settings, Item: "section:" + k["settings:".Length..].Split('#')[0]));
                        break;
                    case var k when k.StartsWith("folder:", StringComparison.Ordinal) && Guid.TryParse(k["folder:".Length..], out var folderId):
                        NavigateTo(new NavTarget(AppPage.Folder, folderId));
                        break;
                }
                break;
        }
    }

    // ---- closing ---------------------------------------------------------------------------

    /// <summary>Restores the main window when opened from the tray icon or a second-instance launch.</summary>
    public void ShowFromTray()
    {
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        SavePlace();
        switch (Logic.AppClosePolicy.DecideMainWindowClose(Recycling, _host.IsExiting, _host.Settings.Current.KeepRunningInTray))
        {
            case Logic.AppCloseAction.AllowClose:
                return;
            case Logic.AppCloseAction.HideToTray:
                e.Cancel = true;
                Hide();
                if (!_sentHideHint)
                {
                    _sentHideHint = true;
                    _host.Tray?.ShowBalloon(Strings.Get("MainWindow_AutomationPortalIsStill"), Strings.Get("MainWindow_FindItInThe"));
                }
                return;
            case Logic.AppCloseAction.ExitApplication:
                _host.Exit();
                return;
        }
    }
}
