using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;

namespace AutomationPortal.App.Pages;

public sealed partial class SnippetRow : ObservableObject
{
    public SnippetRow(Snippet s) { Snippet = s; Refresh(s); }

    public Snippet Snippet { get; private set; }
    public Guid Id => Snippet.Id;
    [ObservableProperty] private string _abbreviation = "";
    [ObservableProperty] private string _preview = "";
    [ObservableProperty] private string? _folder;
    [ObservableProperty] private bool _enabled;

    /// <summary>What a screen reader announces for the list entry ("gm, expands to Good morning, on").</summary>
    public override string ToString() => $"{Abbreviation}, expands to {Preview}{(Enabled ? "" : ", turned off")}";

    public Visibility FolderVisibility => string.IsNullOrWhiteSpace(Folder) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Why it can't be switched right now, or null.</summary>
    public string? ReadOnlyReason { get; init; }
    public bool CanChange => ReadOnlyReason is null;
    public string ToggleTip => ReadOnlyReason ?? Strings.Get("SnippetsPage_TurnThisSnippetOn_Tip");

    public Action<SnippetRow>? EnabledChangedByUser { get; set; }
    private bool _refreshing;

    public void Refresh(Snippet s)
    {
        _refreshing = true;
        Snippet = s;
        Abbreviation = s.Abbreviation.Length == 0 ? "(no short code yet)" : s.Abbreviation;
        var oneLine = s.Text.Replace("\r", " ").Replace("\n", " ");
        Preview = oneLine.Length == 0 ? "(empty)" : oneLine.Length > 70 ? oneLine[..70] + "…" : oneLine;
        Folder = s.Folder;
        Enabled = s.Enabled;
        OnPropertyChanged(nameof(FolderVisibility));
        _refreshing = false;
    }

    partial void OnEnabledChanged(bool value)
    {
        if (!_refreshing && value != Snippet.Enabled) EnabledChangedByUser?.Invoke(this);
    }
}

public partial class SnippetsPage : UserControl, IAppPage
{
    private const string AllFolders = "All snippets";
    private const string NoFolder = "No folder";

    private readonly AppHost _host;
    private readonly ObservableCollection<SnippetRow> _rows = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly EventHandler<LibraryChangedEventArgs> _onLibraryChanged;
    private Snippet? _editing;
    private SnippetsPageModel? _stateModel;
    private bool _loading;
    private bool _reloadQueued;
    private bool _subscribed;
    private Guid? _selectAfterReload;
    private bool _selfSaving;

    public SnippetsPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        SnippetList.ItemsSource = _rows;
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveEditing(); };
        _onLibraryChanged = (_, e) =>
        {
            if (_selfSaving || !e.What.HasFlag(LibraryChange.Snippets) || _reloadQueued) return;
            _reloadQueued = true;
            Dispatcher.BeginInvoke(() => { _reloadQueued = false; if (!_saveTimer.IsEnabled) Reload(); });
        };
        Loaded += (_, _) => { Subscribe(); UpdateResponsiveLayout(); };
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        Unloaded += (_, _) => Unsubscribe();
    }

    private void UpdateResponsiveLayout()
    {
        var w = ActualWidth;
        var narrowHeader = w > 0 && w < 560;
        Grid.SetRow(NewSnippetButton, narrowHeader ? 1 : 0);
        Grid.SetColumn(NewSnippetButton, narrowHeader ? 0 : 1);
        Grid.SetColumnSpan(NewSnippetButton, narrowHeader ? 2 : 1);
        NewSnippetButton.HorizontalAlignment = narrowHeader ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        NewSnippetButton.Margin = narrowHeader ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);

        var narrow = w > 0 && w < 740;
        if (narrow)
        {
            ListCol.Width = new GridLength(1, GridUnitType.Star);
            ListCol.MinWidth = 0;
            GapCol.Width = new GridLength(0);
            EditorCol.Width = new GridLength(0);
            ListRow.Height = GridLength.Auto;
            GapRow.Height = new GridLength(12);
            EditorRow.Height = new GridLength(1, GridUnitType.Star);
            ListPane.MaxHeight = 220;
            Grid.SetRow(EditorCard, 2);
            Grid.SetColumn(EditorCard, 0);
        }
        else
        {
            ListCol.Width = new GridLength(360);
            ListCol.MinWidth = 260;
            GapCol.Width = new GridLength(14);
            EditorCol.Width = new GridLength(1, GridUnitType.Star);
            ListRow.Height = new GridLength(1, GridUnitType.Star);
            GapRow.Height = new GridLength(0);
            EditorRow.Height = new GridLength(0);
            ListPane.MaxHeight = double.PositiveInfinity;
            Grid.SetRow(EditorCard, 0);
            Grid.SetColumn(EditorCard, 2);
        }

        var stackFields = w > 0 && w < 620;
        AbbrFolderGap.Width = new GridLength(stackFields ? 0 : 12);
        FolderCol.Width = stackFields ? new GridLength(0) : new GridLength(200);
        Grid.SetRow(FolderPanel, stackFields ? 1 : 0);
        Grid.SetColumn(FolderPanel, stackFields ? 0 : 2);
        FolderPanel.Margin = stackFields ? new Thickness(0, 10, 0, 0) : new Thickness(0);
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Library.Changed += _onLibraryChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Library.Changed -= _onLibraryChanged;
        FlushSave();
    }

    public void Navigated(NavTarget target) => Reload();

    // ---- list ------------------------------------------------------------------------------

    private void Reload()
    {
        var all = _host.Library.Snippets;
        var folders = all.Select(s => s.Folder).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(f => f).ToList();

        _loading = true;
        var chosen = FolderFilter.SelectedItem as string ?? AllFolders;
        var filterItems = new List<string> { AllFolders };
        if (folders.Count > 0) { filterItems.AddRange(folders!); filterItems.Add(NoFolder); }
        FolderFilter.ItemsSource = filterItems;
        FolderFilter.SelectedItem = filterItems.Contains(chosen) ? chosen : AllFolders;
        FolderBox.ItemsSource = folders;

        var query = SearchBox.Text.Trim();
        var folderFilter = FolderFilter.SelectedItem as string ?? AllFolders;
        IEnumerable<Snippet> list = all;
        if (folderFilter == NoFolder) list = list.Where(s => string.IsNullOrWhiteSpace(s.Folder));
        else if (folderFilter != AllFolders) list = list.Where(s => string.Equals(s.Folder, folderFilter, StringComparison.CurrentCultureIgnoreCase));
        if (query.Length > 0)
            list = list.Where(s => s.Abbreviation.Contains(query, StringComparison.CurrentCultureIgnoreCase) || s.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var ordered = list.OrderBy(s => s.Abbreviation, StringComparer.CurrentCultureIgnoreCase).ToList();

        var keep = _selectAfterReload ?? (SnippetList.SelectedItem as SnippetRow)?.Id;
        _selectAfterReload = null;
        _rows.Clear();
        var why = _host.Library.WhyReadOnly(LibraryChange.Snippets);
        foreach (var s in ordered)
        {
            var row = new SnippetRow(s) { ReadOnlyReason = why, EnabledChangedByUser = OnRowEnabledChanged };
            _rows.Add(row);
        }
        _loading = false;

        SnippetList.SelectedItem = _rows.FirstOrDefault(r => r.Id == keep) ?? _rows.FirstOrDefault();
        if (SnippetList.SelectedItem is null) ShowEditor(null);
        ApplyStateModel(all, folders.Count > 0);
    }

    private void ApplyStateModel(IReadOnlyList<Snippet> all, bool hasFolders)
    {
        var enabledCount = all.Count(s => s.Enabled);
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: all.Count,
            EnabledCount: enabledCount,
            VisibleCount: _rows.Count,
            HasFolders: hasFolders,
            HasSelection: SnippetList.SelectedItem is not null,
            ReadOnlyReason: _host.Library.WhyReadOnly(LibraryChange.Snippets)));
        _stateModel = model;

        SubtitleText.Text = model.StatusLine;
        AutomationPortal.App.Infrastructure.EmptyReveal.Set(EmptyState, model.ShowEmptyState);
        AutomationPortal.App.Infrastructure.EmptyReveal.Set(FilteredEmptyState, model.ShowFilteredEmptyState);
        MainGrid.Visibility = model.ShowMainGrid ? Visibility.Visible : Visibility.Collapsed;
        SnippetList.Visibility = model.ShowList ? Visibility.Visible : Visibility.Collapsed;
        FolderFilter.Visibility = model.ShowFolderFilter ? Visibility.Visible : Visibility.Collapsed;

        NewSnippetButton.Appearance = model.NewSnippetIsPrimary
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
        var why = model.CanChange ? null : model.StatusLine;
        AutomationPortal.App.Infrastructure.ReadOnlyUi.Set(NewSnippetButton, why, Strings.Get("SnippetsPage_NewSnippet_Tip"));
        AutomationPortal.App.Infrastructure.ReadOnlyUi.Set(FilteredNewButton, why, Strings.Get("SnippetsPage_NewSnippet_Tip"));
        // The banner has the reason then; the line under the title stays the page's own.
        if (!model.CanChange) SubtitleText.Text = Strings.Get("SnippetsPage_TypeAShortCode");
        StatusBannerActionButton.Visibility = model.PrimaryAction == SnippetsPrimaryAction.None ? Visibility.Collapsed : Visibility.Visible;

        StatusBanner.Visibility = model.ShowStatusBanner ? Visibility.Visible : Visibility.Collapsed;
        if (model.ShowStatusBanner)
        {
            StatusBannerText.Text = model.StatusLine;
            StatusBannerActionButton.Content = model.PrimaryActionLabel;
            StatusBannerActionButton.ToolTip = model.PrimaryActionTooltip;
            System.Windows.Automation.AutomationProperties.SetName(StatusBannerActionButton, model.PrimaryActionLabel);
            System.Windows.Automation.AutomationProperties.SetHelpText(StatusBannerActionButton, model.PrimaryActionTooltip);
        }

        EditorPanel.IsEnabled = model.EditorEnabled;
        EditorPanel.Opacity = model.EditorEnabled ? 1 : 0.4;
        EditorCard.ToolTip = model.EditorTooltip;
        ToolTipService.SetShowOnDisabled(EditorCard, true);

        DeleteSnippetButton.IsEnabled = model.DeleteEnabled;
        DeleteSnippetButton.ToolTip = model.DeleteTooltip;
        System.Windows.Automation.AutomationProperties.SetHelpText(DeleteSnippetButton, model.DeleteTooltip);
        ToolTipService.SetShowOnDisabled(DeleteSnippetButton, true);
    }

    private void OnStatusBannerAction(object sender, RoutedEventArgs e)
    {
        switch (_stateModel?.PrimaryAction)
        {
            case SnippetsPrimaryAction.EnableAll:
                FlushSave();
                _selfSaving = true;
                try
                {
                    foreach (var s in _host.Library.Snippets.Where(s => !s.Enabled).ToList())
                    {
                        var copy = s.Clone();
                        copy.Enabled = true;
                        _host.Library.SaveSnippet(copy);
                    }
                }
                finally { _selfSaving = false; }
                Reload();
                break;
            case SnippetsPrimaryAction.ClearFilter:
                OnClearFilter(sender, e);
                break;
            case SnippetsPrimaryAction.AddStarters:
                OnAddStarters(sender, e);
                break;
            case SnippetsPrimaryAction.CreateNew:
                OnNewSnippet(sender, e);
                break;
        }
    }

    private void OnClearFilter(object sender, RoutedEventArgs e)
    {
        FlushSave();
        _loading = true;
        SearchBox.Text = "";
        FolderFilter.SelectedItem = AllFolders;
        _loading = false;
        Reload();
        SearchBox.Focus();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) { if (!_loading) { FlushSave(); Reload(); } }
    private void OnFolderFilterChanged(object sender, SelectionChangedEventArgs e) { if (!_loading) { FlushSave(); Reload(); } }

    private void OnRowEnabledChanged(SnippetRow row)
    {
        var copy = row.Snippet.Clone();
        copy.Enabled = row.Enabled;
        _selfSaving = true;
        try { _host.Library.SaveSnippet(copy); } finally { _selfSaving = false; }
        if (_editing?.Id == copy.Id) _editing = copy;
        var all = _host.Library.Snippets;
        ApplyStateModel(all, all.Any(s => !string.IsNullOrWhiteSpace(s.Folder)));
    }

    private void OnSnippetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        FlushSave();
        ShowEditor((SnippetList.SelectedItem as SnippetRow)?.Snippet);
        var all = _host.Library.Snippets;
        ApplyStateModel(all, all.Any(s => !string.IsNullOrWhiteSpace(s.Folder)));
    }

    // ---- new / delete ----------------------------------------------------------------------

    private void OnAddStarters(object sender, RoutedEventArgs e)
    {
        FlushSave();
        var added = StarterSnippets.Missing(_host.Library.Snippets);
        if (added.Count == 0) { OnNewSnippet(sender, e); return; }
        _selectAfterReload = added[0].Id;
        foreach (var s in added) _host.Library.SaveSnippet(s);
        Reload();
    }

    private void OnNewSnippet(object sender, RoutedEventArgs e)
    {
        FlushSave();
        var n = 1;
        var abbr = ";snip";
        while (_host.Library.Snippets.Any(s => s.Abbreviation.Equals(abbr, StringComparison.CurrentCultureIgnoreCase))) abbr = ";snip" + ++n;
        var snippet = new Snippet { Abbreviation = abbr, Text = "", Enabled = true };
        _selectAfterReload = snippet.Id;
        SearchBox.Text = "";
        _host.Library.SaveSnippet(snippet);
        Reload();
        AbbrBox.Focus();
        AbbrBox.SelectAll();
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } s) return;
        if (!await Prompts.ConfirmAsync(Window.GetWindow(this), Strings.Get("SnippetsPage_DeleteSnippet"), $"Delete the snippet \"{s.Abbreviation}\"?", "Delete", danger: true)) return;
        _saveTimer.Stop();
        _editing = null;
        _host.Library.DeleteSnippet(s.Id);
        Reload();
    }

    // ---- editor ----------------------------------------------------------------------------

    private void ShowEditor(Snippet? s)
    {
        _loading = true;
        _editing = s?.Clone();
        EditorPanel.IsEnabled = s is not null;
        EditorPanel.Opacity = s is null ? 0.4 : 1;
        AbbrBox.Text = s?.Abbreviation ?? "";
        BodyBox.Text = s?.Text ?? "";
        FolderBox.Text = s?.Folder ?? "";
        MatchCaseToggle.IsChecked = s?.MatchCase == true;
        AbbrError.Visibility = Visibility.Collapsed;
        _loading = false;
        UpdatePreview();
    }

    private void OnEditorChanged(object sender, RoutedEventArgs e) => EditorEdited();
    private void OnEditorChangedSel(object sender, SelectionChangedEventArgs e) => EditorEdited();
    private void OnEditorToggle(object sender, RoutedEventArgs e) => EditorEdited();

    private void EditorEdited()
    {
        if (_loading || _editing is null) return;
        UpdatePreview();
        var abbr = AbbrBox.Text.Trim();
        string? problem = null;
        if (abbr.Length == 0) problem = "Type the short code you want to use, like ;sig.";
        else if (abbr.Any(char.IsWhiteSpace)) problem = "A short code can't contain spaces.";
        else if (_host.Library.Snippets.Any(x => x.Id != _editing.Id && x.Abbreviation.Equals(abbr, StringComparison.CurrentCultureIgnoreCase)))
            problem = $"You already have a snippet with the short code {abbr}. Pick a different one.";
        AbbrError.Text = problem ?? "";
        AbbrError.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        if (problem is not null) { _saveTimer.Stop(); return; }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushSave()
    {
        if (_saveTimer.IsEnabled) { _saveTimer.Stop(); SaveEditing(); }
    }

    private void SaveEditing()
    {
        if (_editing is not { } s || AbbrError.Visibility == Visibility.Visible) return;
        s.Abbreviation = AbbrBox.Text.Trim();
        s.Text = BodyBox.Text;
        s.MatchCase = MatchCaseToggle.IsChecked == true;
        s.Folder = string.IsNullOrWhiteSpace(FolderBox.Text) ? null : FolderBox.Text.Trim();
        _selfSaving = true;
        try { _host.Library.SaveSnippet(s); } finally { _selfSaving = false; }
        var row = _rows.FirstOrDefault(r => r.Id == s.Id);
        row?.Refresh(s.Clone());
    }

    private void UpdatePreview()
    {
        var text = BodyBox.Text;
        if (text.Length == 0) { PreviewText.Text = Strings.Get("SnippetsPage_YourTextWillShow"); return; }
        var fillIns = SnippetExpander.FillInLabels(text).ToDictionary(l => l, l => $"‹{l}›");
        var (result, cursor) = SnippetExpander.Expand(text, DateTimeOffset.Now, "(whatever you copied last)", fillIns);
        if (cursor is { } fromEnd) result = result.Insert(result.Length - fromEnd, "▌");
        PreviewText.Text = result;
    }

    // ---- placeholders ----------------------------------------------------------------------

    private void InsertAtCaret(string text)
    {
        var start = BodyBox.SelectionStart;
        BodyBox.SelectedText = text;
        BodyBox.SelectionStart = start + text.Length;
        BodyBox.SelectionLength = 0;
        BodyBox.Focus();
    }

    private void OnPlaceholder(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string token }) InsertAtCaret(token);
    }

    private async void OnDateFormat(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var format = await Prompts.AskTextAsync(owner, Strings.Get("SnippetsPage_DateFormat"), Strings.Get("SnippetsPage_FormatForExampleYyyy"), "yyyy-MM-dd", "Insert");
        if (format is not null) InsertAtCaret("{date:" + format + "}");
    }

    private async void OnFillIn(object sender, RoutedEventArgs e)
    {
        var label = await Prompts.AskTextAsync(Window.GetWindow(this), Strings.Get("SnippetsPage_AskMe"), "What should Automation Portal ask you? (for example: Name)", "", "Insert");
        if (label is not null) InsertAtCaret("{input:" + label + "}");
    }
}
