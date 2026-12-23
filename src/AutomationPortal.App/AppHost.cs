using System.Windows;
using System.Windows.Threading;
using AutomationPortal.App.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Integration;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using AutomationPortal.App.Shell;
using AutomationPortal.Actions.Windows.Apps;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using AutomationPortal.Host.Wpf;
using AutomationPortal.Triggers;

namespace AutomationPortal.App;

/// <summary>
/// Composition root: the one place that creates the services, registries, runner, library, history and settings,
/// and the one place integration (phase E) plugs the other projects in. Search for INTEGRATION(E).
/// </summary>
public sealed partial class AppHost : IDisposable, Logic.IScheduleHost
{
    public static AppHost Current { get; private set; } = null!;

    // ---- core services ---------------------------------------------------------------------
    public AutomationPortalPaths Paths { get; private set; } = null!;
    public AutomationPortalServices Services { get; private set; } = null!;
    public ActionRegistry Actions { get; private set; } = null!;
    public TriggerRegistry Triggers { get; private set; } = null!;
    public ConditionRegistry Conditions { get; private set; } = null!;
    public ShortcutRunner Runner { get; private set; } = null!;
    public JsonShortcutLibrary LibraryStore { get; private set; } = null!;
    public IShortcutLibrary Library => LibraryStore;
    public IRunHistory History { get; private set; } = null!;
    public ISettingsStore Settings { get; private set; } = null!;
    /// <summary>The values the Appearance settings had before the first change this session, for the Revert button.</summary>
    public AppearanceRevert AppearanceRevert { get; private set; } = null!;
    public ISecretStore Secrets { get; private set; } = null!;
    public ReminderStore Reminders { get; private set; } = null!;
    public TriggerHost TriggerHost { get; private set; } = null!;
    public IUiThread UiThread { get; private set; } = null!;

    // ---- app services ----------------------------------------------------------------------
    public LocalUiSettings UiSettings { get; private set; } = null!;
    public ThemeService Theme { get; private set; } = null!;
    public ShortcutRunService Runs { get; private set; } = null!;
    public UserInteraction Interaction { get; private set; } = null!;
    public ToastNotificationService Notifications { get; private set; } = null!;
    public GalleryService Gallery { get; private set; } = null!;
    /// <summary>"Related by meaning" search; does nothing unless Portal AI Host is ready and can embed.</summary>
    public SemanticSearchService Semantic { get; private set; } = null!;

    // ---- pieces integration swaps ----------------------------------------------------------
    public IShortcutEditorLauncher EditorLauncher { get; set; } = null!;
    public IShellIntegration Shell { get; set; } = null!;
    public IParameterFormFactory ParameterForms { get; set; } = null!;
    /// <summary>Quick Run results sources. Index 0 is the built-in shortcut matcher.</summary>
    public List<IQuickRunProvider> QuickRunProviders { get; } = new();

    // ---- windows ---------------------------------------------------------------------------
    public MainWindow? MainWindow { get; private set; }
    public TrayService? Tray { get; private set; }
    private QuickRunWindow? _quickRun;
    private QuickPanelWindow? _quickPanel;
    private IReadOnlyList<GallerySection>? _gallerySections;

    private int _exiting;
    private int _disposed;
    public bool IsExiting => Volatile.Read(ref _exiting) == 1;
    public bool StartInBackground { get; private set; }
    public Dispatcher Dispatcher { get; private set; } = null!;

    private AppHost() { }

    public static AppHost Create(string[] args, Dispatcher dispatcher)
    {
        var host = new AppHost { Dispatcher = dispatcher };
        Current = host;
        host.Build(args);
        return host;
    }

    internal static string? ArgValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private string[] _args = Array.Empty<string>();

    private void Build(string[] args)
    {
        _args = args;
        SubscribeDiagnostics();
        StartInBackground = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        // A throwaway data root (tests, demos) keeps everything away from the user's real %APPDATA%.
        var dataRoot = ArgValue(args, "--data-root") ?? Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT");
        // Portable layout (marker file beside the exe): a real session whose data lives in <exe folder>\Data. It is NOT the test/developer
        // mode of a throwaway root: Welcome, What's new, crash reports and the plan behave as in a normal run.
        var location = PortableMode.Current(dataRoot);
        _customDataRoot = location.IsCustomDataRoot;
        var portableRoot = location.PortableRoot;
        IsPortable = location.IsPortable;
        // Test harnesses: no global hotkeys or low-level hooks, so a test run never touches the real keyboard.
        _noGlobalInput = args.Any(a => a.Equals("--no-global-input", StringComparison.OrdinalIgnoreCase))
            || Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_GLOBAL_INPUT") == "1";
        // Test harnesses: never take focus or come to the foreground while the owner uses the PC.
        WindowActivation.Set(WindowActivation.Decide(args, Environment.GetEnvironmentVariable(WindowActivation.EnvVar), _customDataRoot));
        if (WindowActivation.Suppressed) AppLog.Write("Windows will not be activated (--no-activate, or a throwaway data root): the app never takes focus or comes to the foreground.");
        UserFolders.UseRoot(dataRoot);
        var basePaths = !string.IsNullOrWhiteSpace(dataRoot) ? AutomationPortalPaths.ForRoot(dataRoot)
            : portableRoot is not null ? AutomationPortalPaths.ForPortableRoot(portableRoot)
            : AutomationPortalPaths.Default;
        if (Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LOG") is not { Length: > 0 })
            AppLog.FilePath = Path.Combine(basePaths.LogsFolder, "app.log");

        UiThread = new DispatcherUiThread(Dispatcher);
        var ranBefore = File.Exists(basePaths.SettingsFile);
        Settings = _settingsStore = new JsonSettingsStore(basePaths);
        _basePaths = basePaths;
        AppearanceRevert = new AppearanceRevert(basePaths);
        // A library that isn't where it was is looked for and asked about, never made again without a word. A throwaway root may hold only settings.
        Paths = basePaths.ForSettings(Settings.Current, ranBefore && !_customDataRoot);
        Secrets = new DpapiSecretStore(Paths);
        UiSettings = new LocalUiSettings(Paths);

        // Engine: Core's built-in actions plus the action libraries, the runner, and the WPF UI thread, clipboard and imaging.
        var engine = AutomationPortalEngine.CreateBuilder()
            .UsePaths(Paths)
            .AddActions(typeof(AutomationPortal.Actions.Content.Utilities.ExpressionEvaluator).Assembly)
            .AddActions(typeof(AutomationPortal.Actions.Windows.Apps.InstalledApps).Assembly)
            .AddActions(typeof(AutomationPortal.Actions.Documents.AiService).Assembly)
            .UseWpf(UiThread)
            .Build();
        Actions = engine.Actions;
        Services = engine.Services;
        Runner = engine.Runner;   // registered as Services.Runner
        Triggers = new TriggerRegistry();
        Conditions = new ConditionRegistry();
        AutomationPortal.Ai.Windows.WindowsAiProvider.Register();
        AutomationPortal.Ai.Windows.WindowsImaging.Register();
        TriggerHost.RegisterProviders(Triggers, Conditions);
        foreach (var d in Actions.Diagnostics.Concat(Triggers.Diagnostics).Concat(Conditions.Diagnostics)) AppLog.Write("Registry: " + d);
        UiSettings.MigrateHotkeys(Settings);

        LibraryStore = new JsonShortcutLibrary(Paths, Actions);
        // Locked by a backup or virus scan at sign-in, say: use the library as soon as the settings can say where it is.
        if (Paths.SettingsProblem == SettingsLoadProblem.CantRead)
            _settingsTimer = new Timer(_ => { try { LookForLibraryAgain(byPerson: false); } catch (Exception ex) { AppLog.Write("Settings: " + ex.Message); } }, null, 5000, 5000);
        foreach (var problem in LibraryStore.LoadErrors) AppLog.Write("Library: " + problem);
        History = new JsonlRunHistory(Paths);
        Reminders = new ReminderStore(Paths);

        Services.Library = Library;
        Services.History = History;
        Services.Settings = Settings;
        Services.Secrets = Secrets;
        Services.Reminders = Reminders;
        Services.KeyValues = new JsonKeyValueStore(Paths);
        Interaction = new UserInteraction(UiThread);
        Services.UserInteraction = Interaction;
        Notifications = new ToastNotificationService(UiThread, () => Services.UserInteraction, (t, b) => Tray?.ShowBalloon(t, b));
        Services.Notifications = Notifications;

        TriggerHost = new TriggerHost(Services, Triggers, Conditions, new TriggerHostOptions { ReminderStore = Reminders, GlobalInputDisabled = _noGlobalInput });
        Services.Reminders = TriggerHost.Reminders;
        var fakeRecorder = args.Any(a => a.Equals("--fake-recorder", StringComparison.OrdinalIgnoreCase));
        RecorderSourceFactory = target => fakeRecorder ? new FakeRecorderSource() : new AppRecorderSource(target, _noGlobalInput);

        Runs = new ShortcutRunService(Runner, Library, Settings, () => Services.Notifications, UiThread, id => Actions.Describe(id)?.Title);
        Runs.StateChanged += OnRunStateChanged;
        TriggerHost.Automations.AutomationRan += OnAutomationRan;
        Runs.ReportsOwnResult = r => DescribeRun(r) is not null;
        Gallery = new GalleryService();
        Theme = new ThemeService();

        MainWindowOwner = () => MainWindow is { IsVisible: true } w ? w : null;
        EditorLauncher = new EditorLauncher(this);
        ParameterForms = new EditorParameterFormFactory();
        AppPickerHooks.Provider = InstalledApps.ChoicesProvider;
        AppPickerHooks.IconLoader = id =>
        {
            var app = InstalledApps.FindAsync(id).GetAwaiter().GetResult();
            return app is null ? null : WpfAppIcons.Load(app, 40);
        };

        BuildIntegration(basePaths, !string.IsNullOrWhiteSpace(dataRoot) || IsPortable, args);   // a portable run registers nothing on the PC
        // Offered to AI Portal on a per-user pipe. A test instance with its own data root never serves it, so it cannot take the name from the real app.
        if (!_customDataRoot)
        {
            _portalTools = new Integration.PortalToolsHost(Settings, () => new AutomationPortal.PortalTools.CommandsToolBackend(Commands, Library, History, Actions),
                typeof(AppHost).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            _portalTools.Start();
        }

        Semantic = new SemanticSearchService(Library, Actions, () => GallerySections().SelectMany(sec => sec.Items).ToList(), AutomationPortal.Actions.Documents.PortalAiHostEmbedder.For(AutomationPortal.Actions.Documents.AiProviderStore.For(Services)));
        QuickRunProviders.Add(new ShortcutQuickRunProvider(Library, UiSettings));
        QuickRunProviders.Add(new CalculatorQuickRunProvider(this));
        QuickRunProviders.Add(new UnitQuickRunProvider(this));
        QuickRunProviders.Add(new CurrencyQuickRunProvider(this));
        QuickRunProviders.Add(new DateQuickRunProvider(this));
        QuickRunProviders.Add(new WebSearchQuickRunProvider());

        Settings.Changed += (_, s) =>
        {
            Dispatcher.BeginInvoke(() => Theme.Apply(s));
            if (_started) Task.Run(ApplyAppHotkeys);
        };
    }

    private bool _customDataRoot, _noGlobalInput;
    private JsonSettingsStore _settingsStore = null!;
    private AutomationPortalPaths _basePaths = null!;
    private Timer? _settingsTimer;
    internal bool IsCustomDataRoot => _customDataRoot;
    /// <summary>True when the marker file sits beside the exe: data in <c>Data</c> next to it. A real session, not a developer mode.</summary>
    internal bool IsPortable { get; private set; }
    bool Logic.IScheduleHost.CanAddAutomation => Plan.CanAddAutomation;

    /// <summary>
    /// Developer and test mode only: a throwaway data root together with <c>--show</c> (the way the screenshot harness starts the app).
    /// It switches on the UI Automation route that hands a shortcut to the day stream's drop; a normal session never has it.
    /// </summary>
    internal bool AutomationDropRouteEnabled => Logic.AutomationRoute.IsEnabled(_customDataRoot, ArgValue(_args, "--show"));
    private Integration.PortalToolsHost? _portalTools;

    /// <summary>Opens the welcome (first start, and Settings › Show welcome again).</summary>
    public void ShowWelcome() => _ = Dialogs.WelcomeDialog.ShowAsync(this, MainWindow);

    private Dialogs.WhatsNewWindow? _whatsNew;

    /// <summary>Opens the What's new window for this version (Settings, the command palette, and once after an update). One window at most.</summary>
    public void ShowWhatsNew()
    {
        if (_whatsNew is { IsLoaded: true }) { Infrastructure.WindowPlacement.BringToFront(_whatsNew); return; }
        var version = CurrentVersion();
        var content = Logic.WhatsNew.Load(version);
        if (content is null) { AppLog.Write("What's new: no content for version " + version); return; }
        _whatsNew = new Dialogs.WhatsNewWindow(this, content);
        _whatsNew.Closed += (_, _) => _whatsNew = null;
        _whatsNew.ShowFor(MainWindow);
    }

    private Dialogs.TourWindow? _tour;

    /// <summary>Opens the "Explore Automation Portal" tour (About, What's new, the command palette and the welcome). Only ever on request; one window at most.</summary>
    public void ShowTour(Window? owner = null)
    {
        if (_tour is { IsLoaded: true }) { Infrastructure.WindowPlacement.BringToFront(_tour); return; }
        var stops = Logic.Tour.Load();
        if (stops is null || stops.Count == 0) { AppLog.Write("Tour: no content"); return; }
        _tour = new Dialogs.TourWindow(this, stops);
        _tour.Closed += (_, _) => _tour = null;
        _tour.ShowFor(owner ?? MainWindow);
    }

    private static Version CurrentVersion() => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0, 0);

    /// <summary>After an update, opens What's new once. Runs after the main window and tray are up, at background priority.</summary>
    private void ScheduleWhatsNew(bool welcomeShowing)
    {
        var s = Settings.Current;
        var plan = Logic.WhatsNew.Plan(s.WhatsNewSeenVersion, CurrentVersion(), s.WelcomeShown, welcomeShowing, StartInBackground, _customDataRoot, Logic.WhatsNew.HasContent);
        if (plan.ContentMissing) AppLog.Write("What's new: no content for version " + CurrentVersion() + "; not shown");
        if (plan.RecordVersion is { } v) Settings.Update(x => x.WhatsNewSeenVersion = v);
        if (plan.Show) Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowWhatsNew);
    }

    public Func<Window?> MainWindowOwner { get; private set; } = () => null;

    /// <summary>
    /// Creates the recorder behind the recording bar for the app the user picked (Record and repeat: UI Automation steps).
    /// <c>--fake-recorder</c> swaps in one that records fixed steps and watches nothing.
    /// </summary>
    public Func<AutomationPortal.Triggers.RecordTarget, Logic.IMacroRecorderSource> RecorderSourceFactory { get; set; } = null!;

    /// <summary>When Portal AI Host was allowed before, checks whether it is ready so Describe it can use it. Only reads; never asks for access.</summary>
    private async Task ProbeAiHostAsync()
    {
        try
        {
            var store = AutomationPortal.Actions.Documents.AiProviderStore.For(Services);
            if (store.HasHostToken) await store.Host.GetStateAsync();
        }
        catch (Exception ex) { AppLog.Write("Portal AI Host check: " + ex.Message); }
    }

    public void OpenAiSettings() => ShowMainWindow(new NavTarget(AppPage.Settings, Item: "ai"));

    /// <summary>Tray / Quick Panel: a new shortcut opens in the editor and recording starts right away.</summary>
    public void RecordNewShortcut(Guid? folderId = null) =>
        Dispatcher.BeginInvoke(() => EditorLauncher.OpenNew(folderId, new EditorOpenOptions(Record: true)));

    // ---- start / stop ----------------------------------------------------------------------

    public void Start()
    {
        Theme.Apply(Settings.Current);
        Tray = new TrayService(this);
        Tray.Show();
        TriggerHost.Start();   // reminders, per-shortcut hotkeys, text expansion, automations
        _started = true;
        StartPlan();
        ApplyAppHotkeys();
        TriggerHost.ShortcutHotkeys.ConflictsChanged += (_, _) => HotkeyProblemsChanged?.Invoke(this, EventArgs.Empty);
        if (!StartInBackground) ShowMainWindow();
        ShowRequestedWindow();
        var welcomeShowing = Logic.FirstRun.ShouldShowWelcome(Settings.Current, StartInBackground, _customDataRoot, ArgValue(_args, "--show") is not null, Library.All.Count());
        if (welcomeShowing) Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowWelcome);
        ScheduleWhatsNew(welcomeShowing);
        StartIntegration();
    }

    // ---- global hotkeys -----------------------------------------------------------

    private bool _started;
    private readonly object _hotkeyGate = new();
    private readonly Dictionary<string, string> _hotkeyProblems = new();

    /// <summary>Raised (any thread) when a Quick Run / Run on selection / Quick Panel / shortcut hotkey starts or stops working.</summary>
    public event EventHandler? HotkeyProblemsChanged;

    /// <summary>Why an app-level hotkey ("quickrun", "selection", "panel") couldn't be registered, or null.</summary>
    public string? HotkeyProblem(string which) { lock (_hotkeyGate) return _hotkeyProblems.GetValueOrDefault(which); }

    private void ApplyAppHotkeys()
    {
        var s = Settings.Current;
        lock (_hotkeyGate)
        {
            var before = string.Join("|", _hotkeyProblems.OrderBy(p => p.Key).Select(p => p.Key + p.Value));
            Bind("quickrun", s.QuickRunHotkey, () => ShowQuickRun(), Strings.Get("AppHost_QuickRun"));
            Bind("selection", s.RunOnSelectionHotkey, () => _ = RunOnSelectionAsync(), Strings.Get("AppHost_RunOnSelectedText"));
            Bind("panel", s.QuickPanelHotkey, () => ShowQuickPanel(true), "the Quick Panel");
            if (before != string.Join("|", _hotkeyProblems.OrderBy(p => p.Key).Select(p => p.Key + p.Value)))
                HotkeyProblemsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Bind(string which, string? keys, Action callback, string label)
    {
        var owner = "app:" + which;
        var hk = TriggerHost.Hotkeys;
        if (string.IsNullOrWhiteSpace(keys)) { hk.Unregister(owner); _hotkeyProblems.Remove(which); return; }
        var wanted = HotkeyParser.Normalize(keys);
        var current = hk.Registrations.FirstOrDefault(r => r.OwnerId == owner);
        if (current is not null && string.Equals(current.Hotkey, wanted, StringComparison.OrdinalIgnoreCase)) { _hotkeyProblems.Remove(which); return; }
        var result = hk.Register(owner, keys, () => Dispatcher.BeginInvoke(callback), label);
        if (result.Success) _hotkeyProblems.Remove(which);
        else _hotkeyProblems[which] = result.Reason ?? Strings.Get("AppHost_ThisHotkeyCantBe");
    }

    /// <summary>Plain-English reason a hotkey can't work for this shortcut, or null.</summary>
    public string? HotkeyProblemFor(string hotkey, Guid shortcutId)
    {
        var chord = HotkeyParser.Normalize(hotkey);
        if (chord is null) return $"\"{hotkey}\" isn't a hotkey Automation Portal understands.";
        var s = Settings.Current;
        foreach (var (name, keys) in new[] { (Strings.Get("AppHost_QuickRun"), s.QuickRunHotkey), (Strings.Get("AppHost_RunOnSelectedText"), s.RunOnSelectionHotkey), ("the Quick Panel", s.QuickPanelHotkey) })
            if (HotkeyParser.Normalize(keys) == chord) return $"{chord} is already used by {name}. Choose a different hotkey.";
        var other = Library.All.FirstOrDefault(x => x.Id != shortcutId && HotkeyParser.Normalize(x.Hotkey) == chord);
        if (other is not null) return $"{chord} is already used by the shortcut \"{other.Name}\". Choose a different hotkey.";
        return TriggerHost.ShortcutHotkeys.ConflictFor(shortcutId);
    }

    private async Task RunOnSelectionAsync()
    {
        string? text = null;
        try
        {
            var probe = new ShortcutBuilder(Strings.Get("AppHost_SelectedText"));
            probe.Add("text.getSelected");
            var result = await Runner.RunAsync(probe.Build(), ContentValue.Empty, new RunOptions { Source = RunSource.QuickRun, RecordHistory = false });
            if (result.Status == RunStatus.Succeeded) text = result.Output.AsText();
            else if (result.Status == RunStatus.Failed) Notifications.Show("Couldn't read the selected text", result.ErrorMessage ?? "Select some text first.", null, null, silent: true);
        }
        catch (Exception ex) { AppLog.Write("Run on selection failed: " + ex.Message); }
        ShowQuickRun(text);
    }

    /// <summary>Quick Run's "Ask AI": asks the default AI provider and shows the answer.</summary>
    public async Task AskAiAsync(string question, string? input)
    {
        var b = new ShortcutBuilder(Strings.Get("AppHost_AskAI"));
        b.Add("ai.ask", ("prompt", question));
        b.Add("ui.showResult");
        var result = await Runner.RunAsync(b.Build(), string.IsNullOrEmpty(input) ? ContentValue.Empty : ContentValue.Text(input),
            new RunOptions { Source = RunSource.QuickRun, RecordHistory = false });
        if (result.Status == RunStatus.Failed) Notifications.Show("Ask AI didn't work", result.ErrorMessage ?? "Something went wrong.", null, null);
    }

    /// <summary>Saves a shortcut as an .autoportal file the user chooses.</summary>
    public void ExportShortcut(Shortcut s, Window? owner)
    {
        var name = Path.GetInvalidFileNameChars().Aggregate(s.Name, (n, c) => n.Replace(c, '_'));
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.SaveFile, Strings.Get("LibraryPage_ExportShortcut"), "Automation Portal shortcut (*.autoportal)|*.autoportal", SuggestedName: name + ".autoportal", Owner: owner)) is not { } file) return;
        try { TestRootGuard.Check(file); File.WriteAllText(file, Library.Export(s.Id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        { _ = Dialogs.Prompts.MessageAsync(owner, "Couldn't export", $"Automation Portal couldn't save the file. {ex.Message}"); }
    }

    /// <summary>
    /// Developer aid (throwaway data root only): the schedule card opened through the day stream's UI Automation route, the way an
    /// out-of-process test would, for the shortcut with that name (the first one when none is given).
    /// </summary>
    private void ShowScheduleDropForDemo(string? name) =>
        WithLaunchpad(Library.All.FirstOrDefault()?.Id, (page, _) => page.ScheduleThroughAutomation(name ?? Library.All.First().Name), delayMs: 900,
            new NavTarget(AppPage.Library, Item: Pages.LaunchpadPage.DayItem));

    /// <summary>Developer aid (throwaway data root only): the day stream with the schedule card open on the first shortcut.</summary>
    private void ShowScheduleCardForDemo() =>
        WithLaunchpad(Library.All.FirstOrDefault()?.Id, (page, id) => page.ScheduleShortcut(id), delayMs: 900, new NavTarget(AppPage.Library, Item: Pages.LaunchpadPage.DayItem));

    /// <summary>
    /// Peek from outside the launchpad (Quick Run): opens the main window on the launchpad with the Peek card for the shortcut.
    /// Peek only reads; it changes nothing.
    /// </summary>
    public void PeekShortcut(Guid shortcutId) => WithLaunchpad(shortcutId, (page, id) => page.PeekShortcut(id), delayMs: 300);

    /// <summary>Developer aid (throwaway data root only): the Peek card on the first shortcut that has steps.</summary>
    private void ShowPeekCardForDemo() =>
        WithLaunchpad(Library.All.FirstOrDefault(s => Logic.ShortcutPeek.HasSteps(s) && s.WhenNoInput != WhenNoInput.AskForFiles)?.Id ?? Library.All.FirstOrDefault()?.Id,
            (page, id) => page.PeekShortcut(id), delayMs: 900);

    private void WithLaunchpad(Guid? shortcutId, Action<Pages.LaunchpadPage, Guid> act, int delayMs, NavTarget? nav = null)
    {
        if (shortcutId is not { } id) return;
        ShowMainWindow(nav ?? new NavTarget(AppPage.Library));
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            await Task.Delay(delayMs);
            if (MainWindow is null) return;
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(MainWindow);
            while (queue.Count > 0)
            {
                var o = queue.Dequeue();
                if (o is Pages.LaunchpadPage page) { act(page, id); return; }
                for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) queue.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(o, i));
            }
        });
    }

    /// <summary>Developer aid: <c>--show pinned|folder|search:text|quickrun|quickrun-selection|panel|panel-pointer|wizard|history|library|settings|ai-settings|appearance-settings|automations|snippets|gallery|schedule|peek|welcome</c> opens that window at start (welcome only with a custom data root).</summary>
    private void ShowRequestedWindow(string? overrideWhat = null)
    {
        var what = overrideWhat ?? ArgValue(_args, "--show");
        if (what is null || IsExiting) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (IsExiting) return;
            switch (what.ToLowerInvariant())
            {
                case "quickrun": ShowQuickRun(); break;
                case "quickrun-selection": ShowQuickRun("Some selected text"); break;
                case "panel": ShowQuickPanel(false); break;
                case "panel-pointer": ShowQuickPanel(true); break;
                case "wizard": _ = Dialogs.AutomationWizardWindow.ShowAsync(this, MainWindow); break;
                case "history": OpenRunHistory(); break;
                case "library": ShowMainWindow(new NavTarget(AppPage.Library)); break;
                case "day": ShowMainWindow(new NavTarget(AppPage.Library, Item: Pages.LaunchpadPage.DayItem)); break;
                case "schedule" when _customDataRoot: ShowScheduleCardForDemo(); break;
                case var d when _customDataRoot && d.StartsWith("schedule-drop", StringComparison.Ordinal): ShowScheduleDropForDemo(what.Length > "schedule-drop:".Length ? what["schedule-drop:".Length..] : null); break;
                case "peek" when _customDataRoot: ShowPeekCardForDemo(); break;
                case "pinned": ShowMainWindow(new NavTarget(AppPage.Pinned)); break;
                case "folder" when _customDataRoot && Library.Folders.FirstOrDefault() is { } firstFolder: ShowMainWindow(new NavTarget(AppPage.Folder, firstFolder.Id)); break;
                case "settings": ShowMainWindow(new NavTarget(AppPage.Settings)); break;
                case "appearance-settings": ShowMainWindow(new NavTarget(AppPage.Settings, Item: "section:Appearance")); break;
                case "ai-settings": ShowMainWindow(new NavTarget(AppPage.Settings, Item: "ai")); break;
                case "automations": ShowMainWindow(new NavTarget(AppPage.Automations)); break;
                case "snippets": ShowMainWindow(new NavTarget(AppPage.Snippets)); break;
                case "gallery": ShowMainWindow(new NavTarget(AppPage.Gallery)); break;
                // Only with a throwaway data root, where the first-run welcome never shows by itself.
                case "whatsnew" when _customDataRoot: ShowMainWindow(); ShowWhatsNew(); break;
                case "tour" when _customDataRoot: ShowMainWindow(); ShowTour(); break;
                case "welcome" when _customDataRoot: ShowMainWindow(); ShowWelcome(); break;
                case "palette": ShowMainWindow(); Dispatcher.BeginInvoke(DispatcherPriority.Background, () => MainWindow?.OpenPalette()); break;
                case "editor" when _customDataRoot: ShowMainWindow(); Dispatcher.BeginInvoke(DispatcherPriority.Background, () => EditorLauncher.OpenNew(null)); break;
                case "tray-menu" when _customDataRoot: Tray?.ShowTestContextMenu(); break;
                // Only with a throwaway data root (screenshots): "editor:<shortcut name>" opens that shortcut, "history:<run id>" selects that run.
                case var e when _customDataRoot && e.StartsWith("editor:", StringComparison.Ordinal):
                    ShowMainWindow();
                    if (Library.All.FirstOrDefault(x => string.Equals(x.Name, what["editor:".Length..], StringComparison.OrdinalIgnoreCase)) is { } found)
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => EditorLauncher.Open(found.Id));
                    break;
                case var q when _customDataRoot && q.StartsWith("search:", StringComparison.Ordinal): ShowMainWindow(new NavTarget(AppPage.Library, Query: what["search:".Length..])); break;
                case var h when _customDataRoot && h.StartsWith("history:", StringComparison.Ordinal): OpenRunHistory(what["history:".Length..]); break;
            }
        });
    }

    private bool _exitPromptOpen;
    private System.Diagnostics.ProcessStartInfo? _pendingRestart;
    private Action? _pendingRestartCommit;
    private string? _pendingRestartErrorTitle;
    private string? _pendingRestartNote;
    private Action? _pendingRestartCancelled;
    private Func<string?>? _pendingRestartLeftoverCopy;
    private Action<string>? _pendingRestartOnLeftoverCopy;
    private Action? _pendingRestartSucceeded;
    private bool _restartStarted;

    internal Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?> StartRestartProcess { get; set; } = System.Diagnostics.Process.Start;

    public void Exit()
    {
        if (IsExiting) return;
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            ExitOnSystemShutdown();
            return;
        }
        if (Dispatcher.CheckAccess()) _ = RequestExitAsync();
        else Dispatcher.BeginInvoke(() => _ = RequestExitAsync());
    }

    internal void ExitOnSystemShutdown()
    {
        ClearPendingRestart();
        if (Interlocked.Exchange(ref _exiting, 1) == 1) return;
        if (Dispatcher.HasShutdownFinished)
        {
            Dispose();
            return;
        }
        if (Dispatcher.CheckAccess())
        {
            MainWindow?.GetPage<SnippetsPage>()?.FlushSaveSafe();
            ExecuteExit(isShuttingDown: true);
        }
        else
        {
            try
            {
                Dispatcher.Invoke(() =>
                {
                    MainWindow?.GetPage<SnippetsPage>()?.FlushSaveSafe();
                    ExecuteExit(isShuttingDown: true);
                }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
            }
            catch { Dispose(); }
        }
    }

    private void ClearPendingRestart()
    {
        _pendingRestart = null;
        _pendingRestartCommit = null;
        _pendingRestartErrorTitle = null;
        _pendingRestartNote = null;
        _pendingRestartCancelled = null;
        _pendingRestartLeftoverCopy = null;
        _pendingRestartOnLeftoverCopy = null;
        _pendingRestartSucceeded = null;
        _restartStarted = false;
    }

    private async Task RequestExitAsync()
    {
        if (_exitPromptOpen || IsExiting) return;
        _exitPromptOpen = true;
        try
        {
            var snippets = MainWindow?.GetPage<SnippetsPage>();
            var cancelled = false;
            var proceed = await AppExitCoordinator.ConfirmExitAsync(
                getUnsavedItems: () => CollectUnsavedItems(snippets),
                getRunningItems: CollectRunningItems,
                getRecordingItems: () => CollectRecordingItems(waitingForReview: false),
                getRecordingReviewItems: () => CollectRecordingItems(waitingForReview: true),
                promptAsync: async plan =>
                {
                    var owner = MainWindow is { IsVisible: true } mw ? mw : AutomationPortal.Editor.ShortcutEditor.FirstVisibleEditorWindow();
                    if (!plan.HasUnsavedWork) return await ConfirmStopAndQuitAsync(owner, plan);
                    return await Dialogs.Prompts.AskThreeAsync(owner, plan.Title, plan.Message, plan.PrimaryText, plan.SecondaryText!, plan.CancelText, secondaryDanger: true) switch
                    {
                        Dialogs.PromptChoice.Primary => ExitPromptChoice.Save,
                        Dialogs.PromptChoice.Secondary => ExitPromptChoice.CloseWithoutSaving,
                        _ => ExitPromptChoice.Cancel,
                    };
                },
                stopRecordingsAndInsert: () => AutomationPortal.Editor.ShortcutEditor.StopAndInsertAllRecordings(),
                trySaveAll: skipIds => TrySaveAllUnsaved(snippets, skipIds),
                discardAll: () =>
                {
                    AutomationPortal.Editor.ShortcutEditor.DiscardAllUnsavedEditors();
                    snippets?.DiscardUnsaved();
                },
                showSaveFailedAsync: msg =>
                {
                    var owner = MainWindow is { IsVisible: true } mw ? mw : AutomationPortal.Editor.ShortcutEditor.FirstVisibleEditorWindow();
                    return Dialogs.Prompts.MessageAsync(owner, Strings.Get("AppExit_CouldntSaveTitle"), msg);
                },
                commitConfirmedExitAsync: CommitConfirmedRestartAsync,
                restartNote: _pendingRestartNote,
                onCancelled: () => cancelled = true);

            if (!proceed)
            {
                var onCancelled = _pendingRestartCancelled;
                ClearPendingRestart();
                if (cancelled) onCancelled?.Invoke();
                return;
            }
            if (Interlocked.Exchange(ref _exiting, 1) == 1) return;
            ExecuteExit();
        }
        catch (Exception ex)
        {
            ClearPendingRestart();
            try
            {
                await Logic.PageActionGuards.ReportErrorAsync(
                    ex,
                    e => AppLog.Write("Exit failed: " + e),
                    msg =>
                    {
                        var owner = MainWindow is { IsVisible: true } mw ? mw : AutomationPortal.Editor.ShortcutEditor.FirstVisibleEditorWindow();
                        return Dialogs.Prompts.MessageAsync(owner, Strings.Get("AppExit_CouldntQuitTitle"), msg);
                    });
            }
            catch (Exception showEx) { AppLog.Write("Exit error dialog failed: " + showEx); }
        }
        finally
        {
            _exitPromptOpen = false;
        }
    }

    private async Task<bool> CommitConfirmedRestartAsync()
    {
        var (ok, started) = await Logic.RestartCommitHelper.CommitAndStartAsync(
            Settings,
            _pendingRestartCommit,
            _pendingRestartErrorTitle ?? Strings.Get("SettingsPage_CouldntChangeLibrary"),
            _pendingRestart,
            StartRestartProcess,
            ex => AppLog.Write("Commit/restart failed: " + ex),
            (title, msg) =>
            {
                var owner = MainWindow is { IsVisible: true } mw ? mw : AutomationPortal.Editor.ShortcutEditor.FirstVisibleEditorWindow();
                return Dialogs.Prompts.MessageAsync(owner, title, msg);
            },
            _pendingRestartLeftoverCopy,
            _pendingRestartOnLeftoverCopy,
            _pendingRestartSucceeded);

        if (!ok)
        {
            ClearPendingRestart();
            return false;
        }

        _restartStarted = started;
        _pendingRestartCommit = null;
        _pendingRestartErrorTitle = null;
        _pendingRestartNote = null;
        _pendingRestartCancelled = null;
        _pendingRestartLeftoverCopy = null;
        _pendingRestartOnLeftoverCopy = null;
        _pendingRestartSucceeded = null;
        return true;
    }

    private static async Task<ExitPromptChoice> ConfirmStopAndQuitAsync(Window? owner, ExitConfirmationPlan plan) =>
        await Dialogs.Prompts.ConfirmAsync(owner, plan.Title, plan.Message, plan.PrimaryText, danger: !plan.HasRecording, cancelText: plan.CancelText, cancelIsDefault: true)
            ? (plan.HasRecording ? ExitPromptChoice.Save : ExitPromptChoice.CloseWithoutSaving)
            : ExitPromptChoice.Cancel;

    private IReadOnlyList<ExitWorkItem> CollectUnsavedItems(SnippetsPage? snippets)
    {
        var list = AutomationPortal.Editor.ShortcutEditor.GetUnsavedEditors()
            .Select(e => new ExitWorkItem("editor:" + e.ShortcutId.ToString("N"), e.Name))
            .ToList();
        if (snippets?.UnsavedItem is { } snippetItem)
            list.Add(new ExitWorkItem("snippet:" + snippetItem.Id.ToString("N"), snippetItem.Name));
        return list;
    }

    private IReadOnlyList<ExitWorkItem> CollectRunningItems()
    {
        var list = new List<ExitWorkItem>();
        foreach (var (id, name) in Runs.RunningItems())
            list.Add(new ExitWorkItem("run:" + id.ToString("N"), name));
        foreach (var (id, name) in TriggerHost.Automations.RunningShortcutItems())
            list.Add(new ExitWorkItem("auto:" + id.ToString("N"), name));
        foreach (var r in AutomationPortal.Editor.ShortcutEditor.GetRunningEditorItems())
            list.Add(new ExitWorkItem("edrun:" + r.ShortcutId.ToString("N"), r.Name));
        return list;
    }

    private static IReadOnlyList<ExitWorkItem> CollectRecordingItems(bool waitingForReview) =>
        AutomationPortal.Editor.ShortcutEditor.GetRecordingEditors()
            .Where(e => e.WaitingForReview == waitingForReview)
            .Select(e => new ExitWorkItem("rec:" + e.ShortcutId.ToString("N"), e.Name))
            .ToList();

    private static (bool Success, IReadOnlyList<(string Name, string Error)> Failures) TrySaveAllUnsaved(SnippetsPage? snippets, IReadOnlySet<string> skipIds)
    {
        HashSet<Guid>? skipEditors = null;
        if (skipIds.Count > 0)
        {
            skipEditors = new HashSet<Guid>();
            foreach (var raw in skipIds)
                if (raw.StartsWith("editor:", StringComparison.Ordinal) && Guid.TryParse(raw["editor:".Length..], out var g))
                    skipEditors.Add(g);
        }
        AutomationPortal.Editor.ShortcutEditor.TrySaveAllEditors(out var editorFailures, skipEditors);
        var failures = editorFailures.ToList();
        if (snippets?.UnsavedItem is { } snippetItem
            && !skipIds.Contains("snippet:" + snippetItem.Id.ToString("N"))
            && !snippets.TrySaveUnsaved(out var snippetError))
            failures.Add((snippetItem.Name, snippetError ?? Strings.Get("AppExit_CouldntSaveTitle")));
        return (failures.Count == 0, failures);
    }

    private void ExecuteExit(bool isShuttingDown = false)
    {
        if (!_restartStarted && Interlocked.Exchange(ref _pendingRestart, null) is { } restartInfo)
        {
            try { StartRestartProcess(restartInfo); _restartStarted = true; }
            catch (Exception ex) { AppLog.Write("Restart: " + ex.Message); }
        }
        _pendingRestart = null;
        try { _trialTimer?.Stop(); } catch { }
        try { _syncTimer?.Dispose(); _syncTimer = null; } catch { }
        try { _settingsTimer?.Dispose(); _settingsTimer = null; } catch { }
        try { Runs.CancelAll(); } catch { }
        try { _portalTools?.Dispose(); } catch { }
        try { TriggerHost.Dispose(); } catch { }

        try { Portal.Shell.Flyouts.FlyoutInstanceRegistry.Shared.DismissAll(Portal.Shell.Flyouts.FlyoutDismissReason.ProgrammaticHide); } catch { }
        try { _quickRun?.QuitFlyout(); _quickPanel?.QuitFlyout(); } catch { }
        try
        {
            if (isShuttingDown) AutomationPortal.Editor.ShortcutEditor.CloseAllForExit(isShuttingDown: true);
            else AutomationPortal.Editor.ShortcutEditor.CloseAllForExit();
        }
        catch { }
        try { _whatsNew?.Close(); _whatsNew = null; } catch { }
        try { _tour?.Close(); _tour = null; } catch { }
        try
        {
            if (MainWindow is { } mw)
            {
                mw.Recycling = true;
                mw.Close();
            }
        }
        catch { }

        if (Application.Current is { } app)
        {
            foreach (var win in app.Windows.OfType<Window>().ToList())
            {
                try { win.Close(); } catch { }
            }
        }

        try { Tray?.Dispose(); } catch { }
        Dispose();
        try { Application.Current?.Shutdown(); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { _trialTimer?.Stop(); } catch { }
        try { Tray?.Dispose(); } catch { }
        try { _syncTimer?.Dispose(); _syncTimer = null; } catch { }
        try { _settingsTimer?.Dispose(); _settingsTimer = null; } catch { }
        try { Runs.CancelAll(); } catch { }
        try { Notifications.Dispose(); } catch { }
        try { _portalTools?.Dispose(); } catch { }
        try { TriggerHost.Dispose(); } catch { }
        try { LibraryStore.Dispose(); } catch { }
    }

    // ---- windows ---------------------------------------------------------------------------

    /// <summary>Restores and activates the main window from the tray or a single-instance relaunch.</summary>
    public void ShowFromTray(NavTarget? target = null)
    {
        if (IsExiting) return;
        ShowMainWindow(target);
    }

    public void ShowMainWindow(NavTarget? target = null)
    {
        if (IsExiting) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.BeginInvoke(() =>
        {
            if (IsExiting) return;
            if (MainWindow is null)
            {
                MainWindow = new MainWindow(this);
                RenderHealth.Watch(MainWindow, Paths, RecreateMainWindow);
                Theme.Refresh(MainWindow);
            }
            if (target is not null && MainWindow.IsLoaded) MainWindow.NavigateTo(target);
            else if (target is not null) MainWindow.Loaded += (_, _) => MainWindow.NavigateTo(target);
            MainWindow.ShowFromTray();
            WindowActivation.Run(() =>
            {
                MainWindow.Activate();
                MainWindow.Topmost = true;      // reliable way to get in front when another app is active
                MainWindow.Topmost = false;
                MainWindow.Focus();
            });
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,
                () =>
                {
                    Infrastructure.SpeedBudget.Log("main window shown", watch, Infrastructure.SpeedBudget.WindowShownMs);
                    Infrastructure.SpeedBudget.LogColdStart();
                    BeginUpdateCheck();
                });
        });
    }

    // ---- update notice (Store build only) ------------------------------------------------------

    private Logic.UpdateNudge? _nudge;
    private int _updateCheckStarted;

    /// <summary>The version the "update ready" notice shows for, or null when it is hidden.</summary>
    public string? UpdateNoticeVersion => _nudge?.Visible;

    /// <summary>Raised on the UI thread when the notice appears or is hidden.</summary>
    public event EventHandler? UpdateNoticeChanged;

    /// <summary>After the first window is up: a short wait, then one Store check off the UI thread. Packaged builds only, once per session.</summary>
    private void BeginUpdateCheck()
    {
        if (!PackageIdentity.IsPackaged || Interlocked.Exchange(ref _updateCheckStarted, 1) == 1) return;
        var nudge = new Logic.UpdateNudge(true, new Services.StoreUpdateProbe(),
            () => Settings.Current.DismissedUpdateVersion, v => Settings.Update(s => s.DismissedUpdateVersion = v));
        _nudge = nudge;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                if (await nudge.CheckAsync().ConfigureAwait(false) is not null)
                    await Dispatcher.BeginInvoke(() => UpdateNoticeChanged?.Invoke(this, EventArgs.Empty));
            }
            catch (Exception ex) { AppLog.Write("Update notice: " + ex.Message); }
        });
    }

    /// <summary>"Update": opens this app's Microsoft Store page.</summary>
    public void OpenStorePage()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-windows-store://pdp/?productid=9PB9C8FHG105") { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Write("Store page: " + ex.Message); }
    }

    /// <summary>"Later": hides the notice and remembers the version.</summary>
    public void DismissUpdateNotice()
    {
        _nudge?.Dismiss();
        UpdateNoticeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RecreateMainWindow()
    {
        var old = MainWindow;
        if (old is null) return;
        var target = old.Current;
        MainWindow = null;
        old.Recycling = true;
        old.Close();
        ShowMainWindow(target);
    }

    /// <summary>Opens Quick Run. <paramref name="presetInput"/> is the selected text for "Run on selection".</summary>
    public void ShowQuickRun(string? presetInput = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _quickRun ??= new QuickRunWindow(this);
            _quickRun.Open(presetInput);
        });
    }

    /// <summary>Opens the Quick Panel near the tray, or at the mouse pointer.</summary>
    public void ShowQuickPanel(bool atPointer)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _quickPanel ??= new QuickPanelWindow(this);
            if (!atPointer)
            {
                switch (_quickPanel.Flyout.HandleTrayClick())
                {
                    case Portal.Shell.Flyouts.TrayClickAction.Hide:
                        _quickPanel.HideFlyout(Portal.Shell.Flyouts.FlyoutDismissReason.SecondTrayClick);
                        return;
                    case Portal.Shell.Flyouts.TrayClickAction.SuppressReopen:
                        return;
                }
            }
            _quickPanel.Open(atPointer);
        });
    }

    public void ToggleAutomationsPaused() =>
        Settings.Update(s => { s.AutomationsPaused = !s.AutomationsPaused; s.AutomationsPausedUntil = null; });

    /// <summary>Pauses automations until the given time, or until resumed when null.</summary>
    public void PauseAutomations(DateTimeOffset? until) =>
        Settings.Update(s => { s.AutomationsPaused = true; s.AutomationsPausedUntil = until; });

    public void ResumeAutomations() =>
        Settings.Update(s => { s.AutomationsPaused = false; s.AutomationsPausedUntil = null; });

    public void OpenRunHistory(string? runId = null) => ShowMainWindow(new NavTarget(AppPage.History, Item: runId));

    public void Reload() => LibraryStore.Reload();

    // ---- gallery ---------------------------------------------------------------------------

    public IReadOnlyList<GallerySection> GallerySections(bool reload = false)
    {
        if (reload || _gallerySections is null) _gallerySections = Gallery.Load();
        return _gallerySections;
    }

    // ---- helpers integration can use -------------------------------------------------------

    /// <summary>For --run and automationportal://run: finds a shortcut by id or (case-insensitive) name and runs it.</summary>
    public Task<RunResult?> RunByNameOrId(string nameOrId, string? inputText = null, RunSource source = RunSource.Cli)
    {
        var s = Guid.TryParse(nameOrId, out var id) ? Library.GetById(id) : Library.FindByName(nameOrId);
        if (s is null) return Task.FromResult<RunResult?>(null);
        return Runs.RunAsync(s, string.IsNullOrEmpty(inputText) ? null : ContentValue.Text(inputText), source);
    }

    /// <summary>For --import and the .autoportal file association.</summary>
    public ImportResult ImportFile(string path) => Library.ImportJson(File.ReadAllText(path));

    // ---- reactions -------------------------------------------------------------------------

    /// <summary>What a finished run changed, from its own record of file changes, with Undo when that record can be undone; null when it changed no files.</summary>
    public RunResultBarModel? DescribeRun(RunResult r)
    {
        if (string.IsNullOrEmpty(r.RunId)) return null;
        try { return RunResultText.ForRun(r.ShortcutName, r.RunId, new FileJournal(Paths).Read(r.RunId)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The same sentence as the result bar, as a notification with Undo and See details, for when the library isn't on screen.</summary>
    private void ShowRunToast(RunResultBarModel bar)
    {
        var actions = new List<(string, Action)>();
        if (bar.CanUndo) actions.Add(("Undo", () => _ = UndoFromToastAsync(bar.RunId)));
        actions.Add((Strings.Get("AppHost_SeeDetails"), () => OpenRunHistory(bar.RunId)));
        var body = char.ToUpperInvariant(bar.Summary[0]) + bar.Summary[1..] + "." + (bar.Message is null ? "" : " " + bar.Message);
        Notifications.ShowWithActions($"\"{bar.ShortcutName}\" finished", body, actions, () => OpenRunHistory(bar.RunId));
    }

    private async Task UndoFromToastAsync(string runId)
    {
        // A toast can be clicked long after the run (records are kept a week): past a few minutes, show what would be undone and ask.
        if (RunUndo.AskFirst(RunUndo.Read(Paths, runId), DateTimeOffset.Now))
        {
            await Dispatcher.InvokeAsync(() => RunUndo.RunAsync(null, Paths, runId)).Task.Unwrap();
            return;
        }
        var (title, message, _) = await RunUndo.UndoWithoutAskingAsync(Paths, runId);
        Notifications.Show(title, message, null, () => OpenRunHistory(runId));
    }

    /// <summary>The first time an automation runs by itself (not a test): one notification saying what it did. The automation's own "tell me when it runs" toast already says it, so that counts as told.</summary>
    private void OnAutomationRan(object? sender, AutomationRanEventArgs e)
    {
        if (e.IsTest || e.Result is not { Status: RunStatus.Succeeded or RunStatus.Stopped } done || UiSettings.Current.FirstAutomationRunShown) return;
        var take = false;
        UiSettings.Update(d => take = FirstAutomationRun.TryTake(d));
        if (!take || Library.Automations.FirstOrDefault(a => a.Id == e.AutomationId)?.NotifyWhenRun == true) return;
        try
        {
            var bar = DescribeRun(done);
            var actions = new List<(string, Action)>();
            if (bar?.CanUndo == true) actions.Add(("Undo", () => _ = UndoFromToastAsync(bar.RunId)));
            actions.Add((Strings.Get("AppHost_SeeWhatItDid"), () => OpenRunHistory(done.RunId)));
            Notifications.ShowWithActions(FirstAutomationRun.Title(e.ShortcutName), FirstAutomationRun.Body(bar), actions, () => OpenRunHistory(done.RunId));
        }
        catch (Exception ex) { AppLog.Write("First automation notification failed: " + ex.Message); }
    }

    private void OnRunStateChanged(object? sender, RunStateChangedEventArgs e)
    {
        if (e.Result is not null && e.State != TileRunState.Running)
            RunSounds.Play(RunSounds.For(UiSettings.Current.PlayRunSounds, e.Source, e.State));
        var watching = MainWindow is { IsVisible: true } w && w.WindowState != WindowState.Minimized && w.Current.Page is AppPage.Library or AppPage.Pinned or AppPage.Folder;
        if (e.State == TileRunState.Succeeded && e.Result is { } done && !watching && RunResultText.Reports(e.Source))
        {
            if (DescribeRun(done) is { } bar) ShowRunToast(bar);
            return;
        }
        if (e.State != TileRunState.Failed || e.Result is null) return;
        if (e.Source == RunSource.Library && watching) return;   // the library page shows its own message
        var (failTitle, failBody) = UnattendedFailure.Describe(e.ShortcutName, Library.GetById(e.ShortcutId), e.Source, e.Result.ErrorMessage);
        Notifications.Show(failTitle, failBody, null, () => OpenRunHistory(e.Result.RunId));
    }
}
