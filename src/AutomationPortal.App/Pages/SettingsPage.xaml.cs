using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Microsoft.Win32;

namespace AutomationPortal.App.Pages;

public partial class SettingsPage : UserControl, IAppPage
{
    private readonly AppHost _host;
    private readonly EventHandler<AppSettings> _onSettingsChanged;
    private readonly EventHandler _onHotkeyProblemsChanged;
    private readonly EventHandler _onPlanChanged;
    private readonly VisualFirstCommand _startToggleCommand = new();
    private bool _loading = true;
    private bool _subscribed;
    private bool _locating;
    private bool _showCoordinates;
    private string? _locationProblem;
    private bool _searchActive;
    private int _matchingSectionCount;
    private SettingsPageState? _pageState;

    public SettingsPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        foreach (var step in AppearanceMath.TextScaleSteps)
            TextSizeBox.Items.Add(new ComboBoxItem { Content = step + "%", Tag = step.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        _onSettingsChanged = (_, _) => Dispatcher.BeginInvoke(Load);
        _onHotkeyProblemsChanged = (_, _) => Dispatcher.BeginInvoke(ShowHotkeyProblems);
        _onPlanChanged = (_, _) => Dispatcher.BeginInvoke(ShowTrialLine);
        Loaded += (_, _) => { Subscribe(); UpdateResponsiveLayout(); };
        Unloaded += (_, _) => { SaveTopicOnLeave(); Unsubscribe(); };
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        AiHost.Children.Add(new AiSettingsPanel(host));
        ConnectedHost.Children.Add(new ConnectedAppsPanel());
        PlanHost.Children.Add(new PlanSettingsPanel(host));
        BuildSectionJump();
        Load();
    }

    private void UpdateResponsiveLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 560;
        var boxWidth = narrow ? 150.0 : 220.0;
        foreach (var c in new FrameworkElement[] { ThemeBox, AccentBox, MaterialBox, CornerBox, DensityBox, TextSizeBox, MotionBox, TileLookBox, TileSizeBox, TileColourBox, QuickRunKey, SelectionKey, PanelKey })
            c.Width = boxWidth;
        LinksModeBox.MinWidth = narrow ? 130.0 : 170.0;
        SettingsStack.Margin = narrow ? new Thickness(16, 16, 16, 24) : new Thickness(32, 20, 32, 32);
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _host.Settings.Changed += _onSettingsChanged;
        _host.HotkeyProblemsChanged += _onHotkeyProblemsChanged;
        _host.Plan.Changed += _onPlanChanged;
        _window = Window.GetWindow(this);
        if (_window is null) return;
        _window.Closing += OnWindowLeft;
        _window.Deactivated += OnWindowLeft;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _host.Settings.Changed -= _onSettingsChanged;
        _host.HotkeyProblemsChanged -= _onHotkeyProblemsChanged;
        _host.Plan.Changed -= _onPlanChanged;
        if (_window is null) return;
        _window.Closing -= OnWindowLeft;
        _window.Deactivated -= OnWindowLeft;
        _window = null;
    }

    public void FocusSearch()
    {
        SettingsSearchBox.Focus();
        SettingsSearchBox.SelectAll();
    }

    /// <summary>The row of section names under the title; each scrolls the page to its section.</summary>
    private void BuildSectionJump()
    {
        foreach (var info in SettingsLayout.Sections)
        {
            var tip = Strings.Format("SettingsPage_GoToSection", info.Title);
            var b = new Wpf.Ui.Controls.Button { Content = info.Title, Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent, Margin = new Thickness(0, 0, 4, 4), Tag = info.Anchor, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => JumpTo(info.Anchor);
            SectionJump.Items.Add(b);
        }
    }

    private void OnSettingsSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) FilterSettings(SettingsSearchBox.Text);
    }

    private void OnClearSettingsSearch(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Text = "";
        SettingsSearchBox.Focus();
    }

    private void FilterSettings(string? rawQuery)
    {
        var words = (rawQuery ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var filtering = words.Length > 0;
        SectionJump.Visibility = filtering ? Visibility.Collapsed : Visibility.Visible;

        var sectionTitleStyle = TryFindResource("SectionTitle") as Style;
        var anchors = new HashSet<string>(SettingsLayout.Sections.Select(s => s.Anchor));
        TextBlock? currentHeader = null;
        string currentSectionTitle = "";
        var sectionItems = new List<FrameworkElement>();
        var totalVisible = 0;

        void FlushSection()
        {
            if (currentHeader is null) return;
            var any = false;
            foreach (var el in sectionItems)
            {
                if (el == SubLinks || el == SubConnected || el == SubAllowedCallers) continue;
                var eligible = IsSearchEligible(el);
                var show = eligible && (!filtering || MatchesSectionOrElement(currentSectionTitle, el, words));
                el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) any = true;
            }
            SubLinks.Visibility = LinksCard.Visibility;
            SubConnected.Visibility = ConnectedHost.Visibility;
            SubAllowedCallers.Visibility = AllowedCallersHost.Visibility;
            currentHeader.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (any) totalVisible++;
            sectionItems.Clear();
        }

        foreach (var child in SettingsStack.Children.OfType<FrameworkElement>())
        {
            if (child is TextBlock tb && (tb.Style == sectionTitleStyle || anchors.Contains(tb.Name)))
            {
                FlushSection();
                currentHeader = tb;
                currentSectionTitle = tb.Text;
                continue;
            }
            if (currentHeader is not null) sectionItems.Add(child);
        }
        FlushSection();

        _searchActive = filtering;
        _matchingSectionCount = totalVisible;
        ApplyState();
    }

    private bool IsSearchEligible(FrameworkElement el)
    {
        if (el == CopilotKeyCard) return PackageIdentity.IsPackaged;
        if (el == PlanHost) return _host.Plan.SellsAddOns;
        return true;
    }

    private static bool MatchesSectionOrElement(string sectionTitle, FrameworkElement el, string[] words)
    {
        var text = sectionTitle + "\n" + ExtractSearchText(el);
        return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    private static string ExtractSearchText(DependencyObject root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(DependencyObject node)
        {
            switch (node)
            {
                case TextBlock tb when !string.IsNullOrWhiteSpace(tb.Text):
                    sb.Append(tb.Text).Append(' ');
                    break;
                case ContentControl cc:
                    if (cc is Wpf.Ui.Controls.CardControl card)
                    {
                        if (card.Header is DependencyObject h) Walk(h);
                        else if (card.Header is string hs) sb.Append(hs).Append(' ');
                    }
                    if (cc.Content is DependencyObject cd) Walk(cd);
                    else if (cc.Content is string cs) sb.Append(cs).Append(' ');
                    return;
            }
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
            if (count > 0)
            {
                for (var i = 0; i < count; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
                return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
        }
        Walk(root);
        return sb.ToString();
    }

    private void JumpTo(string anchor)
    {
        if (FindName(anchor) is not FrameworkElement target) return;
        UpdateLayout();
        var y = target.TransformToAncestor(SettingsStack).Transform(new Point(0, 0)).Y;
        SettingsScroll.ScrollToVerticalOffset(Math.Max(0, y - 8));
    }

    private void OnEnterCoordinates(object sender, RoutedEventArgs e)
    {
        ShowCoordinates();
        HomeLatBox.Focus();
    }

    private void ShowCoordinates()
    {
        _showCoordinates = true;
        ApplyState();
    }

    public void Navigated(NavTarget target)
    {
        if (!string.IsNullOrEmpty(SettingsSearchBox.Text)) SettingsSearchBox.Text = "";
        Load();
        if (target.Item == "ai") AiSection.BringIntoView();
        if (target.Item is { } item && item.StartsWith("section:", StringComparison.Ordinal)
            && SettingsLayout.Sections.FirstOrDefault(i => i.Section.ToString() == item["section:".Length..]) is { } sec)
            Dispatcher.BeginInvoke(new Action(() => JumpTo(sec.Anchor)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ShowHotkeyProblems()
    {
        void Show(System.Windows.Controls.TextBox box, string which)
        {
            var p = _host.HotkeyProblem(which);
            box.Text = p ?? "";
            box.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        }
        Show(QuickRunKeyProblem, "quickrun"); Show(SelectionKeyProblem, "selection"); Show(PanelKeyProblem, "panel");
        ApplyState();
    }

    private void OnHomeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var (lat, lon, problem) = HomeLocationInput.Check(HomeLatBox.Text, HomeLonBox.Text);
        ShowHomeProblem(problem);
        var city = HomeCityBox.Text.Trim();
        if (problem is not null) return;   // keep the saved location until the boxes are valid
        var now = _host.Settings.Current;
        if (city == (now.HomeCity ?? "") && lat == now.HomeLatitude && lon == now.HomeLongitude) return;   // only looked at: the boxes may be empty because the settings file can't be opened
        _host.Settings.Update(x => { x.HomeCity = city.Length == 0 ? null : city; x.HomeLatitude = lat; x.HomeLongitude = lon; });
    }

    private void ShowHomeProblem(string? problem)
    {
        _locationProblem = problem;
        HomeProblem.Text = problem ?? "";
        HomeProblem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyState();
    }

    private async void OnUseLocation(object sender, RoutedEventArgs e)
    {
        _locating = true;
        ApplyState();
        try
        {
            var access = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
            if (access != Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed)
            {
                ShowHomeProblem(Strings.Get("SettingsPage_WindowsIsntLettingAutomation"));
                return;
            }
            var locator = new Windows.Devices.Geolocation.Geolocator { DesiredAccuracyInMeters = 5000 };
            var pos = (await locator.GetGeopositionAsync(TimeSpan.FromHours(1), TimeSpan.FromSeconds(10))).Coordinate.Point.Position;
            ShowHomeProblem(null);
            HomeLatBox.Text = pos.Latitude.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            HomeLonBox.Text = pos.Longitude.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            OnHomeChanged(sender, e);
        }
        catch (Exception ex)
        {
            AppLog.Write("Use my location: " + ex.Message);
            ShowHomeProblem("Couldn't find your location just now. Try again, or type the numbers here.");
        }
        finally
        {
            _locating = false;
            ApplyState();
        }
    }

    private Window? Owner => Window.GetWindow(this);

    private void Load()
    {
        _loading = true;
        var s = _host.Settings.Current;
        StartToggle.IsChecked = s.StartWithWindows;
        CopilotKeyToggle.IsChecked = s.CopilotKeyOpensQuickRun;
        CopilotKeyCard.Visibility = PackageIdentity.IsPackaged ? Visibility.Visible : Visibility.Collapsed;   // Windows only offers the key to packaged apps
        TrayToggle.IsChecked = s.KeepRunningInTray;
        AskFileToggle.IsChecked = s.AskBeforeFileChangingRuns;
        ThemeBox.SelectedIndex = s.Theme switch { ThemeSetting.Light => 1, ThemeSetting.Dark => 2, _ => 0 };
        ShowAppearance(s);
        ShowRevertState(s);
        QuickRunKey.Value = s.QuickRunHotkey;
        SelectionKey.Value = s.RunOnSelectionHotkey;
        PanelKey.Value = s.QuickPanelHotkey;
        LibraryPathText.Text = _host.Paths.LibraryFolder;
        AdvancedToggle.IsChecked = s.ShowAdvancedActions;
        SettingsFileText.Text = SettingsFileLine.For(s.FileNotice) ?? "";
        SettingsFileText.Visibility = SettingsFileText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowCrashReports(s);
        PortalToolsToggle.IsChecked = s.ShareWithPortalApps;
        if (!_topicTyped && TopicBox.Text.Trim() != (s.NtfyTopic ?? "")) TopicBox.Text = s.NtfyTopic ?? "";
        NotifyToggle.IsChecked = s.NotifyOnHotkeyRuns;
        SoundDescription.Text = Strings.Get("SettingsPage_PlaySoundDescription");
        SoundToggle.IsChecked = _host.UiSettings.Current.PlayRunSounds;
        LinksModeBox.SelectedIndex = (int)s.LinksMode;
        ModelFast.IsChecked = s.AiModel == AiModelTier.Fast;
        ModelSmart.IsChecked = s.AiModel == AiModelTier.Smart;
        ModelBest.IsChecked = s.AiModel == AiModelTier.Best;
        ModelDescription.Text = ModelText(s.AiModel);
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        var versionLine = Strings.Format("SettingsPage_VersionFormat", version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}");
        string? stampCommit = null, stampDate = null;
        if (BuildFlavor.IsPersonalBuild)
        {
            foreach (var meta in System.Reflection.CustomAttributeExtensions.GetCustomAttributes<AssemblyMetadataAttribute>(typeof(SettingsPage).Assembly))
            {
                if (meta.Key == BuildStamp.CommitKey) stampCommit = meta.Value;
                else if (meta.Key == BuildStamp.DateKey) stampDate = meta.Value;
            }
        }
        VersionText.Text = BuildStamp.AboutLine(versionLine, BuildFlavor.IsPersonalBuild, Strings.Get("SettingsPage_PersonalBuildNotice"), stampCommit, stampDate);
        ShowTrialLine();
        ShowHotkeyProblems();
        ShowAllowedCallers(s.AllowedCallers ?? new List<string>(), s.AllowedCallerShortcuts ?? new List<string>());
        if (HomeCityBox.Text != (s.HomeCity ?? "")) HomeCityBox.Text = s.HomeCity ?? "";
        HomeLatBox.Text = s.HomeLatitude?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        HomeLonBox.Text = s.HomeLongitude?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        if (s.HomeLatitude is not null || s.HomeLongitude is not null) _showCoordinates = true;
        _loading = false;
        if (!string.IsNullOrWhiteSpace(SettingsSearchBox.Text)) FilterSettings(SettingsSearchBox.Text);
        else
        {
            _searchActive = false;
            ApplyState();
        }
    }

    private static (bool Available, bool LibraryInside) ProbeOneDrive(string libraryFolder)
    {
        var oneDrive = UserFolders.Map("onedrive") ?? Environment.GetEnvironmentVariable("OneDrive") ?? Environment.GetEnvironmentVariable("OneDriveConsumer");
        if (string.IsNullOrWhiteSpace(oneDrive) || !Directory.Exists(oneDrive)) return (false, false);
        try
        {
            var odFull = Path.GetFullPath(oneDrive).TrimEnd('\\') + "\\";
            var libFull = Path.GetFullPath(libraryFolder).TrimEnd('\\') + "\\";
            return (true, libFull.StartsWith(odFull, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return (true, false);
        }
    }

    private void ApplyState()
    {
        var (oneDriveAvailable, libraryInOneDrive) = ProbeOneDrive(_host.Paths.LibraryFolder);
        var state = SettingsPageStateModel.Evaluate(new SettingsPageStateInput(
            IsPackaged: PackageIdentity.IsPackaged,
            SellsAddOns: _host.Plan.SellsAddOns,
            LinksAreOff: _host.LinksAreOff,
            IsOneDriveAvailable: oneDriveAvailable,
            IsLibraryInOneDrive: libraryInOneDrive,
            IsLocating: _locating,
            IsRemovingData: _removing,
            QuickRunHotkeyProblem: _host.HotkeyProblem("quickrun"),
            SelectionHotkeyProblem: _host.HotkeyProblem("selection"),
            PanelHotkeyProblem: _host.HotkeyProblem("panel"),
            LocationProblem: _locationProblem,
            HasCoordinates: _showCoordinates,
            IsSearchActive: _searchActive,
            MatchingSectionCount: _matchingSectionCount,
            LoadProblem: _host.Settings.Current.FileNotice == SettingsFileNotice.None ? _host.Settings.LoadProblem : SettingsLoadProblem.None));   // the settings file line names the others
        _pageState = state;

        SettingsStatusBanner.Visibility = state.ShowStatusBanner ? Visibility.Visible : Visibility.Collapsed;
        SettingsStatusText.Text = state.StatusText;
        var hasAction = state.PrimaryAction != SettingsPagePrimaryAction.None && !string.IsNullOrEmpty(state.PrimaryActionLabel);
        SettingsStatusActionButton.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        if (hasAction)
        {
            SettingsStatusActionButton.Content = state.PrimaryActionLabel;
            SettingsStatusActionButton.ToolTip = state.PrimaryActionTooltip;
            System.Windows.Automation.AutomationProperties.SetName(SettingsStatusActionButton, state.PrimaryActionLabel!);
            System.Windows.Automation.AutomationProperties.SetHelpText(SettingsStatusActionButton, state.PrimaryActionTooltip ?? "");
        }

        SectionJump.Visibility = state.ShowSectionJump ? Visibility.Visible : Visibility.Collapsed;
        Infrastructure.EmptyReveal.Set(EmptySettingsState, state.ShowEmptySearchState);

        CoordinatesPanel.Visibility = state.ShowCoordinatesPanel ? Visibility.Visible : Visibility.Collapsed;
        EnterCoordinatesButton.Visibility = state.ShowEnterCoordinatesButton ? Visibility.Visible : Visibility.Collapsed;

        ApplyControlState(UseLocationButton, state.UseLocationEnabled, state.UseLocationDisabledReason, null);
        ApplyControlState(MoveToOneDriveButton, state.MoveToOneDriveEnabled, state.MoveToOneDriveDisabledReason, null);
        ApplyControlState(LinksModeBox, state.LinksModeEnabled, state.LinksModeDisabledReason, null);
        RestoreLinksButton.Visibility = state.ShowRestoreLinksButton ? Visibility.Visible : Visibility.Collapsed;
        RestoreLinksButton.IsEnabled = state.RestoreLinksEnabled;
        ApplyControlState(RemoveLinksButton, state.RemoveLinksEnabled, state.RemoveLinksDisabledReason, Strings.Get("SettingsPage_RemoveLinks_Tip"));
        ApplyControlState(RemoveLinksAndDataButton, state.RemoveLinksAndDataEnabled, state.RemoveLinksAndDataDisabledReason, Strings.Get("SettingsPage_RemoveLinksAndData_Tip"));
        ApplyControlState(BackUpLibraryButton, state.BackupAndRestoreEnabled, state.BackupAndRestoreDisabledReason, Strings.Get("SettingsPage_BackUpLibraryNow_Tip"));
        ApplyControlState(RestoreBackupButton, state.BackupAndRestoreEnabled, state.BackupAndRestoreDisabledReason, Strings.Get("SettingsPage_AddsTheShortcutsIn_Tip"));
        ApplyControlState(ChangeLibraryButton, state.ChangeLibraryEnabled, state.ChangeLibraryDisabledReason, null);
    }

    private static void ApplyControlState(FrameworkElement control, bool enabled, string? disabledReason, string? enabledTooltip)
    {
        control.IsEnabled = enabled;
        ToolTipService.SetShowOnDisabled(control, !enabled && !string.IsNullOrEmpty(disabledReason));
        var tip = enabled ? enabledTooltip : disabledReason;
        control.ToolTip = string.IsNullOrEmpty(tip) ? null : tip;
        System.Windows.Automation.AutomationProperties.SetHelpText(control, tip ?? "");
    }

    private void OnSettingsStatusAction(object sender, RoutedEventArgs e)
    {
        switch (_pageState?.PrimaryAction)
        {
            case SettingsPagePrimaryAction.ClearSearch:
                OnClearSettingsSearch(sender, e);
                break;
            case SettingsPagePrimaryAction.JumpToKeyboard:
                JumpTo("SecKeyboard");
                break;
            case SettingsPagePrimaryAction.RestoreLinks:
                OnRestoreLinks(sender, e);
                break;
            case SettingsPagePrimaryAction.JumpToGeneral:
                JumpTo("SecGeneral");
                break;
            case SettingsPagePrimaryAction.CopyDetails:
                try { Clipboard.SetText(_host.Settings.LoadError ?? SettingsStatusText.Text); } catch (System.Runtime.InteropServices.ExternalException) { /* clipboard busy: the line stays selectable */ }
                break;
        }
    }

    /// <summary>About: "Pro trial: N days left" while a trial runs and Pro was not bought.</summary>
    private void ShowTrialLine()
    {
        var left = _host.Plan.TrialDaysLeft;
        TrialText.Text = left is { } d ? PlanText.TrialLine(d) : "";
        TrialText.Visibility = left is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Apps that run shortcuts without asking (all of them, or one each after "Don't ask again"), each with a Remove button.</summary>
    private void ShowAllowedCallers(IReadOnlyList<string> callers, IReadOnlyList<string> pairs)
    {
        AllowedCallersHost.Children.Clear();
        AllowedCallersHost.Children.Add(Infrastructure.Ui.Text(
            "When another app asks to run one of your shortcuts, Automation Portal asks you first. When you tick \"Don't ask again\", that app runs that shortcut without asking.",
            secondary: true, size: 12));
        if (callers.Count == 0 && pairs.Count == 0)
        {
            var none = Infrastructure.Ui.Text(Strings.Get("SettingsPage_NoAppsYet"), secondary: true, size: 12);
            none.Margin = new Thickness(0, 6, 0, 0);
            AllowedCallersHost.Children.Add(none);
            return;
        }
        foreach (var id in callers)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Callers.FriendlyName(id);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Infrastructure.Ui.Text(name, size: 14));
            if (name != id) text.Children.Add(Infrastructure.Ui.Text(id, secondary: true, size: 12));
            grid.Children.Add(text);
            var remove = new Wpf.Ui.Controls.Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Remove " + name + " from the apps allowed to run shortcuts");
            remove.Click += (_, _) => CallerConsent.Forget(_host.Settings, id);   // Settings.Changed reloads this list
            AddAllowedRow(grid, remove);
        }
        // "Don't ask again when Files Portal runs this shortcut": one app with one shortcut.
        foreach (var key in pairs)
        {
            if (!CallerConsent.TryParsePair(key, out var callerId, out var shortcutId)) continue;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var app = Callers.FriendlyName(callerId);
            var shortcut = _host.Library.GetById(shortcutId)?.Name ?? "a deleted shortcut";
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Infrastructure.Ui.Text($"{app} runs \"{shortcut}\"", size: 14));
            text.Children.Add(Infrastructure.Ui.Text(Strings.Get("SettingsPage_OnlyThisShortcutWithout"), secondary: true, size: 12));
            grid.Children.Add(text);
            var remove = new Wpf.Ui.Controls.Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Ask again when {app} runs {shortcut}");
            var k = key;
            remove.Click += (_, _) => CallerConsent.ForgetPair(_host.Settings, k);
            AddAllowedRow(grid, remove);
        }
    }

    private void AddAllowedRow(Grid grid, FrameworkElement remove)
    {
        Grid.SetColumn(remove, 1);
        grid.Children.Add(remove);
        var card = new Border { Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 6, 0, 0), CornerRadius = AutomationPortal.Editor.Radius.Card, BorderThickness = new Thickness(1), Child = grid };
        card.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        AllowedCallersHost.Children.Add(card);
    }

    private static string ModelText(AiModelTier t) => t switch
    {
        AiModelTier.Fast => "Fast: quick answers at the lowest cost.",
        AiModelTier.Best => "Best: the most capable answers, but slower and more costly.",
        _ => "Smart: a good balance of quality and speed. Recommended.",
    };

    // ---- general ---------------------------------------------------------------------------

    private void OnCopilotKeyToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = CopilotKeyToggle.IsChecked == true;
        _host.Settings.Update(s => s.CopilotKeyOpensQuickRun = on);
    }

    private async void OnStartToggle(object sender, RoutedEventArgs e)
    {
        if (_loading || _startToggleCommand.IsRollingBack) return;
        var on = StartToggle.IsChecked == true;
        // Visual first: the switch already shows the new position; the registry / startup-task write runs off the UI thread and rolls back honestly if it fails.
        await _startToggleCommand.RunToggleAsync(
            on,
            setVisual: value => StartToggle.IsChecked = value,
            workAsync: async (value, _) =>
            {
                await Task.Run(() => _host.Shell.SetStartWithWindows(value));
                WaitingSettings.Note(_host.Settings, s => s.StartWithWindows = value);   // Windows does it already, so a failed save is no failure
            },
            onError: ex => _ = Prompts.MessageAsync(Owner, "Couldn't change that", ex.Message));
    }

    private void OnAskFileToggle(object sender, RoutedEventArgs e) { if (_loading) return; var on = AskFileToggle.IsChecked == true; _host.Settings.Update(s => s.AskBeforeFileChangingRuns = on); }
    private void OnShowKeys(object sender, RoutedEventArgs e) => AutomationPortal.Editor.UI.KeySheet.Show(Owner);

    private void OnTrayToggle(object sender, RoutedEventArgs e) { if (_loading) return; var on = TrayToggle.IsChecked == true; _host.Settings.Update(s => s.KeepRunningInTray = on); }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var theme = Enum.Parse<ThemeSetting>(tag);
        _host.Settings.Update(s => { _host.AppearanceRevert.BeforeChange(s); s.Theme = theme; });   // Settings.Changed re-applies the theme live
    }

    // ---- appearance ------------------------------------------------------------------------

    /// <summary>Selects the choice with this tag by index (the first choice when none matches), so the box shows it.</summary>
    internal static void Select(ComboBox box, string tag)
    {
        var index = box.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => (string?)i.Tag == tag);
        box.SelectedIndex = index < 0 ? 0 : index;
    }

    /// <summary>The tag each Appearance box must show for these settings.</summary>
    internal static (string Accent, string Material, string Corners, string Density, string TextSize, string Motion, string Tiles) AppearanceTags(AppSettings s) =>
        (s.AccentMode == AccentMode.Preset ? (AutomationPortal.Editor.Palette.CategoryNameOrNull(s.AccentPreset) ?? "Windows") : "Windows",
         s.Material.ToString(), s.CornerStyle.ToString(), s.Density.ToString(),
         NearestTextStep(s.TextScale).ToString(System.Globalization.CultureInfo.InvariantCulture), s.MotionMode.ToString(), s.TileLook.ToString());

    private void ShowAppearance(AppSettings s)
    {
        var tags = AppearanceTags(s);
        Select(AccentBox, tags.Accent); Select(MaterialBox, tags.Material); Select(CornerBox, tags.Corners); Select(DensityBox, tags.Density);
        Select(TextSizeBox, tags.TextSize); Select(MotionBox, tags.Motion); Select(TileLookBox, tags.Tiles);
        var tile = TileTags(s);
        Select(TileSizeBox, tile.Size); Select(TileColourBox, tile.Colouring);
    }

    /// <summary>The tags the tile size and tile colouring boxes must show for these settings.</summary>
    internal static (string Size, string Colouring) TileTags(AppSettings s) => (s.TileSize.ToString(), s.TileColouring.ToString());

    private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static int NearestTextStep(int percent) => AppearanceMath.TextScaleSteps.OrderBy(x => Math.Abs(x - percent)).First();

    private static T Pick<T>(ComboBox box, T fallback) where T : struct, Enum => Enum.TryParse<T>(TagOf(box), out var v) ? v : fallback;

    private void OnAppearanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.OriginalSource != sender) return;
        var accent = TagOf(AccentBox);
        var preset = accent is not null && accent != "Windows";
        var material = Pick(MaterialBox, MaterialSetting.Mica);
        var corners = Pick(CornerBox, CornerStyle.Rounded);
        var density = Pick(DensityBox, Density.Standard);
        var motion = Pick(MotionBox, MotionSetting.FollowWindows);
        var tiles = Pick(TileLookBox, TileLook.Cards);
        var tileSize = Pick(TileSizeBox, TileSize.Medium);
        var tileColouring = Pick(TileColourBox, TileColouring.Family);
        var text = int.TryParse(TagOf(TextSizeBox), out var pct) ? AppearanceMath.ClampTextScale(pct) : AppearanceMath.DefaultTextScale;
        // Only what was changed: the other boxes may show defaults because the settings file can't be opened.
        var was = AppearanceTags(_host.Settings.Current);
        bool newAccent = accent != was.Accent, newMaterial = TagOf(MaterialBox) != was.Material, newCorners = TagOf(CornerBox) != was.Corners, newDensity = TagOf(DensityBox) != was.Density,
            newText = TagOf(TextSizeBox) != was.TextSize, newMotion = TagOf(MotionBox) != was.Motion, newTiles = TagOf(TileLookBox) != was.Tiles;
        var wasTile = TileTags(_host.Settings.Current);
        bool newTileSize = TagOf(TileSizeBox) != wasTile.Size, newTileColouring = TagOf(TileColourBox) != wasTile.Colouring;
        _host.Settings.Update(s =>
        {
            _host.AppearanceRevert.BeforeChange(s);
            if (newAccent) s.AccentMode = preset ? AccentMode.Preset : AccentMode.Windows;
            if (newAccent && preset) s.AccentPreset = accent!;
            if (newMaterial) s.Material = material;
            if (newCorners) s.CornerStyle = corners;
            if (newDensity) s.Density = density;
            if (newText) s.TextScale = text;
            if (newMotion) s.MotionMode = motion;
            if (newTiles) s.TileLook = tiles;
            if (newTileSize) s.TileSize = tileSize;
            if (newTileColouring) s.TileColouring = tileColouring;
        });   // Settings.Changed applies it live
    }

    private void OnResetAppearance(object sender, RoutedEventArgs e) => _host.Settings.Update(s => { _host.AppearanceRevert.BeforeChange(s); s.ResetAppearance(); });

    /// <summary>Puts the appearance back to how it was before the first change this session (or the last session, right after a restart).</summary>
    private void OnRevertAppearance(object sender, RoutedEventArgs e) => _host.Settings.Update(s => _host.AppearanceRevert.Revert(s));

    private void ShowRevertState(AppSettings s)
    {
        var state = AppearanceRevertStateModel.Evaluate(_host.AppearanceRevert.CanRevert(s));
        RevertStatusText.Text = state.StatusText;
        ApplyControlState(RevertButton, state.RevertEnabled, state.RevertTooltip, state.RevertTooltip);
    }
    // ---- keyboard --------------------------------------------------------------------------

    private void OnQuickRunKey(object? sender, EventArgs e) { if (_loading) return; var key = QuickRunKey.Value; _host.Settings.Update(s => s.QuickRunHotkey = key); }
    private void OnSelectionKey(object? sender, EventArgs e) { if (_loading) return; var key = SelectionKey.Value; _host.Settings.Update(x => x.RunOnSelectionHotkey = key); }
    private void OnPanelKey(object? sender, EventArgs e) { if (_loading) return; var key = PanelKey.Value; _host.Settings.Update(x => x.QuickPanelHotkey = key); }

    // ---- library ---------------------------------------------------------------------------

    private async void OnOpenLibrary(object sender, RoutedEventArgs e)
    {
        // Opening it must not make an empty library where the real one should be.
        if (_host.LibraryStore.IsLibraryMissing) await Prompts.MessageAsync(Owner, LibraryPageStateModel.MissingTitle(_host.LibraryStore.FolderState), _host.Library.WhyReadOnly(LibraryChange.Shortcuts)
            + (_host.LibraryStore.FolderState == LibraryFolderState.SettingsUnreadable ? "" : "\n\n" + _host.Paths.LibraryFolder));
        else OpenFolder(_host.Paths.LibraryFolder);
    }

    internal static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception) { }
    }

    private async void OnBackUpLibrary(object sender, RoutedEventArgs e)
    {
        // The picker can only show a folder that exists; the default one isn't made here, so cancelling leaves nothing behind.
        var initial = LibraryBackup.DefaultFolder;
        if (!Directory.Exists(initial)) initial = Path.GetDirectoryName(initial)!;
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.Folder, Strings.Get("SettingsPage_ChooseWhereToSave"), InitialDirectory: initial, Owner: Owner)) is not { } backupFolder) return;
        try
        {
            TestRootGuard.Check(backupFolder);
            var zip = LibraryBackup.Create(_host.Paths, backupFolder, DateTime.Now);
            await Prompts.MessageAsync(Owner, Strings.Get("SettingsPage_LibraryBackedUp"), $"Your library was saved to:\n{zip}\n\nTo bring shortcuts back later, use \"Restore from a backup\" in Settings.");
        }
        catch (LibraryException ex) { await Prompts.MessageAsync(Owner, "Couldn't back up your library", ex.Message); }
    }

    private async void OnRestoreBackup(object sender, RoutedEventArgs e) => await ImportRestore.RestoreAsync(_host, Owner);

    private async void OnChangeLibrary(object sender, RoutedEventArgs e)
    {
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.Folder, Strings.Get("SettingsPage_ChooseWhereToKeep"), Owner: Owner)) is not { } folder) return;
        await ChangeLibraryAsync(folder);
    }

    private async void OnMoveToOneDrive(object sender, RoutedEventArgs e)
    {
        var oneDrive = UserFolders.Map("onedrive") ?? Environment.GetEnvironmentVariable("OneDrive") ?? Environment.GetEnvironmentVariable("OneDriveConsumer");
        if (string.IsNullOrWhiteSpace(oneDrive) || !Directory.Exists(oneDrive))
        {
            await Prompts.MessageAsync(Owner, "OneDrive wasn't found", Strings.Get("SettingsPage_AutomationPortalCouldntFind"));
            return;
        }
        await ChangeLibraryAsync(Path.Combine(oneDrive, "Automation Portal Library"));
    }

    private async Task ChangeLibraryAsync(string target)
    {
        if (!UserFolders.IsInsideRoot(target))
        {
            await Prompts.MessageAsync(Owner, "Not allowed in a test run", "This run uses a test data root, so the library can only be moved to a folder inside it.");
            return;
        }
        // There is nothing to copy from while the library is missing: only a folder that holds one can take its place.
        if (_host.LibraryStore.IsLibraryMissing) { await Services.LibraryRecovery.UseFolderAsync(_host, Owner, target); return; }
        var current = Path.GetFullPath(_host.Paths.LibraryFolder).TrimEnd('\\');
        var next = Path.GetFullPath(target).TrimEnd('\\');
        var kind = ClassifyLibraryTarget(current, next);
        switch (kind)
        {
            case LibraryTarget.Same: return;
            case LibraryTarget.InsideCurrent:
                await Prompts.MessageAsync(Owner, Strings.Get("SettingsPage_ChooseAnotherFolder"), Strings.Get("SettingsPage_ThatFolderIsInside"));
                return;
            case LibraryTarget.NotEmpty:
                // Copying into a folder that already holds other files could replace them. Only empty folders or existing libraries.
                await Prompts.MessageAsync(Owner, Strings.Get("SettingsPage_ChooseAnEmptyFolder"),
                    $"{next}\n\nalready has files in it. Choose an empty folder, or a folder that already holds an Automation Portal library.");
                return;
        }
        var targetHasLibrary = kind == LibraryTarget.ExistingLibrary;
        var message = targetHasLibrary
            ? $"Automation Portal will use the shortcuts already in\n{next}\n\nYour current shortcuts stay where they are. Automations are paused until you turn them back on in Automations, so you can check that library's automations first."
            : $"Automation Portal will copy your shortcuts to\n{next}\n\nand use that folder from now on. Your current copy stays where it is as a backup.";
        if (!await Prompts.ConfirmAsync(Owner, Strings.Get("SettingsPage_ChangeLibraryLocation"), message, "Continue")) return;
        var copied = !targetHasLibrary && Directory.Exists(current);
        try
        {
            if (copied) CopyDirectory(current, next);
            else Directory.CreateDirectory(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Prompts.MessageAsync(Owner, "Couldn't copy your shortcuts", $"{ex.Message}\n\nAutomation Portal keeps using your current library.");
            return;
        }
        var notSaved = WaitingSettings.OnlyIfSaved(_host.Settings, s =>
        {
            s.LibraryFolder = next;
            // An adopted library's automations never start on their own: the user turns them on after looking at them.
            if (targetHasLibrary) { s.AutomationsPaused = true; s.AutomationsPausedUntil = null; }   // an earlier "pause for an hour" must not end this one
        });
        if (notSaved is not null)
        {
            await Prompts.FailedAsync(Owner, Strings.Get("SettingsPage_ChangeLibraryLocation"), LibraryNotMoved(notSaved, current, copied ? next : null));
            return;
        }
        await Prompts.MessageAsync(Owner, Strings.Get("SettingsPage_AutomationPortalWillRestart"), Strings.Get("SettingsPage_YourShortcutsAreReady"));
        _host.Restart();
    }

    /// <summary>What the user reads when the new location couldn't be saved. <paramref name="copy"/> is null when nothing was copied.</summary>
    internal static string LibraryNotMoved(string reason, string current, string? copy) =>
        Strings.Format("SettingsPage_LibraryNotMoved", reason) + "\n" + current
        + (copy is null ? "" : "\n\n" + Strings.Get("SettingsPage_LibraryNotMoved_CopyStays") + "\n" + copy);

    internal enum LibraryTarget { Same, InsideCurrent, ExistingLibrary, NotEmpty, EmptyOrNew }

    /// <summary>What a chosen library folder is: an existing library is adopted, an empty or new one gets a copy, anything else is refused.</summary>
    internal static LibraryTarget ClassifyLibraryTarget(string current, string next)
    {
        current = Path.GetFullPath(current).TrimEnd('\\');
        next = Path.GetFullPath(next).TrimEnd('\\');
        if (string.Equals(current, next, StringComparison.OrdinalIgnoreCase)) return LibraryTarget.Same;
        if (next.StartsWith(current + "\\", StringComparison.OrdinalIgnoreCase)) return LibraryTarget.InsideCurrent;
        if (Directory.Exists(Path.Combine(next, "shortcuts"))) return LibraryTarget.ExistingLibrary;
        if (Directory.Exists(next) && Directory.EnumerateFileSystemEntries(next).Any()) return LibraryTarget.NotEmpty;
        return LibraryTarget.EmptyOrNew;
    }

    /// <summary>
    /// Copies a library into an empty or new folder. Never replaces a file: a name that already exists stops the copy.
    /// If the copy fails, the files and folders it made are removed again (only those, never recursively), so a retry
    /// doesn't take a half copy for an existing library.
    /// </summary>
    internal static void CopyDirectory(string from, string to)
    {
        var madeFolders = new List<string>();
        var madeFiles = new List<string>();
        void MakeFolder(string path)
        {
            if (Directory.Exists(path)) return;
            Directory.CreateDirectory(path);
            madeFolders.Add(path);
        }
        try
        {
            MakeFolder(to);
            foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories).ToList())
                MakeFolder(Path.Combine(to, Path.GetRelativePath(from, dir)));
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList())
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                // A name that was already there makes File.Copy fail without touching it: that file isn't ours. A copy that failed
                // part-way for another reason and left a file that wasn't there before is ours, and is removed with the rest.
                var existed = File.Exists(dest);
                try { File.Copy(file, dest, overwrite: false); }
                catch (IOException ex) when (!existed && (ex.HResult & 0xFFFF) is not (80 or 183))   // ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS
                {
                    if (File.Exists(dest)) madeFiles.Add(dest);
                    throw;
                }
                madeFiles.Add(dest);
            }
        }
        catch
        {
            foreach (var f in madeFiles)
                try { if (File.Exists(f)) File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            for (var i = madeFolders.Count - 1; i >= 0; i--)
                try { Directory.Delete(madeFolders[i]); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // ---- actions / AI ----------------------------------------------------------------------

    private void OnAdvancedToggle(object sender, RoutedEventArgs e) { if (_loading) return; var on = AdvancedToggle.IsChecked == true; _host.Settings.Update(s => s.ShowAdvancedActions = on); }

    private void OnModelChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        var tier = Enum.Parse<AiModelTier>(tag);
        _host.Settings.Update(s => s.AiModel = tier);
    }

    private void OnTopicChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) _topicTyped = true;
    }

    /// <summary>The box holds text that isn't in the settings yet: saved when it loses the focus, or when the page or the window is left.</summary>
    private bool _topicTyped;
    private Window? _window;

    private void OnTopicLostFocus(object sender, RoutedEventArgs e) => SaveTopic();

    private void SaveTopic()
    {
        if (!_topicTyped) return;
        _topicTyped = false;   // even a failed save leaves it in memory, and the next save takes it along
        var text = TopicBox.Text.Trim();
        _host.Settings.Update(s => s.NtfyTopic = text.Length == 0 ? null : text);
    }

    private void OnWindowLeft(object? sender, EventArgs e) => SaveTopicOnLeave();

    /// <summary>Leaving always goes on, also when the topic can't be saved.</summary>
    private void SaveTopicOnLeave()
    {
        try { SaveTopic(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("The phone notifications topic couldn't be saved: " + ex.Message); }
    }

    // ---- notifications / links / about ----------------------------------------------------

    private void OnSoundToggle(object sender, RoutedEventArgs e) { if (!_loading) _host.UiSettings.Update(d => d.PlayRunSounds = SoundToggle.IsChecked == true); }
    private async void OnRemoveLinks(object sender, RoutedEventArgs e)
    {
        var owner = Owner;
        if (!await Prompts.ConfirmAsync(owner, Strings.Get("SettingsPage_RemoveLinks"), Strings.Get("SettingsPage_RemoveLinksConfirm"), Strings.Get("SettingsPage_RemoveOk"), danger: true)) return;
        try { await Task.Run(() => _host.RemoveLinks()); }
        catch (Exception ex) { await Prompts.FailedAsync(owner, Strings.Get("SettingsPage_RemoveTitle"), ex.Message); return; }
        ApplyState();
        await Prompts.MessageAsync(owner, Strings.Get("SettingsPage_RemoveTitle"), Strings.Get("SettingsPage_RemoveLinksDone"));
    }

    private async void OnRestoreLinks(object sender, RoutedEventArgs e)
    {
        try { await Task.Run(() => _host.RestoreLinks()); }
        catch (Exception ex) { await Prompts.FailedAsync(Owner, Strings.Get("SettingsPage_RemoveTitle"), ex.Message); return; }
        ApplyState();
        await Prompts.MessageAsync(Owner, Strings.Get("SettingsPage_RemoveTitle"), Strings.Get("SettingsPage_RestoreLinksDone"));
    }

    private bool _removing;

    private async void OnRemoveLinksAndData(object sender, RoutedEventArgs e)
    {
        if (_removing) return;
        var owner = Owner;
        if (!await Prompts.ConfirmAsync(owner, Strings.Get("SettingsPage_RemoveLinksAndData"), Strings.Get("SettingsPage_RemoveDataConfirm"), Strings.Get("SettingsPage_RemoveOk"), danger: true)) return;
        _removing = true;
        ApplyState();
        DataRemovalResult r;
        try { r = await Task.Run(() => _host.RemoveLinksAndData()); }
        catch (Exception ex)
        {
            await Prompts.MessageAsync(owner, Strings.Get("SettingsPage_RemoveTitle"), string.Format(Strings.Get("SettingsPage_RemoveDataProblem"), ex.Message));
            return;
        }
        finally
        {
            _removing = false;
            ApplyState();
        }
        var text = r.Completed
            ? (r.BackupFolder is null ? Strings.Get("SettingsPage_RemoveDataNothing") : string.Format(Strings.Get("SettingsPage_RemoveDataDone"), r.BackupFolder))
            : string.Format(Strings.Get("SettingsPage_RemoveDataProblem"), string.Join(Environment.NewLine, r.Problems));
        if (r.Kept.Count > 0) text += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, r.Kept);
        await Prompts.MessageAsync(owner, Strings.Get("SettingsPage_RemoveTitle"), text);
        if (r.Completed) _host.ExitWithoutSaving();
    }

    private void ShowCrashReports(AppSettings s)
    {
        var state = CrashReportsState.For(s);
        CrashReportsToggle.IsChecked = state.IsOn;
        ApplyControlState(CrashReportsToggle, state.IsEnabled, state.DisabledReason, null);
        CrashReportsReasonText.Text = state.Reason ?? "";
        CrashReportsReasonText.Visibility = state.Reason is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPortalToolsToggle(object sender, RoutedEventArgs e) { if (_loading) return; var on = PortalToolsToggle.IsChecked == true; _host.Settings.Update(s => s.ShareWithPortalApps = on); }
    private void OnCrashReportsToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = CrashReportsToggle.IsChecked == true;
        WelcomeFlow.SaveCrashChoice(_host.Settings, on, v => Startup.CrashReporting.Current?.Update(v), ex => _ = Prompts.CrashChoiceNotSavedAsync(Owner, ex));
        ShowCrashReports(_host.Settings.Current);   // also when nothing was changed, because the file can't be opened
    }

    private void OnNotifyToggle(object sender, RoutedEventArgs e) { if (_loading) return; var on = NotifyToggle.IsChecked == true; _host.Settings.Update(s => s.NotifyOnHotkeyRuns = on); }
    private void OnLinksModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LinksModeBox.SelectedIndex < 0) return;
        var mode = (LinkMode)LinksModeBox.SelectedIndex;
        _host.Settings.Update(s => s.LinksMode = mode);
    }
    private void OnOpenData(object sender, RoutedEventArgs e) => OpenFolder(_host.Paths.RoamingRoot);
    private void OnOpenLogs(object sender, RoutedEventArgs e) => OpenFolder(_host.Paths.LogsFolder);
    private void OnShowWelcome(object sender, RoutedEventArgs e) => _host.ShowWelcome();
    private void OnShowWhatsNew(object sender, RoutedEventArgs e) => _host.ShowWhatsNew();
    private void OnSendFeedback(object sender, RoutedEventArgs e)
    {
        var uri = FeedbackLink.BuildMailtoUri(Assembly.GetEntryAssembly()?.GetName().Version);
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception) { }
    }
    private void OnShowTour(object sender, RoutedEventArgs e) => _host.ShowTour();
}

