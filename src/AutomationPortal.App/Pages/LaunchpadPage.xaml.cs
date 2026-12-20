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
        Loaded += (_, _) => { Subscribe(); Refresh(); };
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

    public void Navigated(NavTarget target)
    {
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
        var all = _host.Library.All;
        var pinned = all.Count(s => s.Pinned);
        var snippets = _host.Library.Snippets.Count;
        PinnedCount.Text = pinned.ToString();
        AllCount.Text = all.Count.ToString();
        PinnedShelf.IsChecked = shelf == LaunchpadShelf.Pinned;
        AllShelf.IsChecked = shelf == LaunchpadShelf.All;
        SnippetsShelf.IsChecked = shelf == LaunchpadShelf.Snippets;
        GalleryShelf.IsChecked = shelf == LaunchpadShelf.Gallery;

        var model = LaunchpadStateModel.Evaluate(new LaunchpadInput(shelf, LibraryLoaded: true, all.Count, pinned, snippets, _target.Query, _selected, AiReady()));
        StatusText.Text = model.StatusLine;
    }

    private bool AiReady()
    {
        try { return ShortcutAiService.IsReady(_host.Services); }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return false; }
    }

    private void OnShelfClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<LaunchpadShelf>(tag, out var shelf))
            Main?.NavigateTo(TargetOf(shelf));
    }
}
