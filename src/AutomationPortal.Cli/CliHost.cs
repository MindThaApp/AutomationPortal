using System.Windows.Threading;
using AutomationPortal.Core;
using AutomationPortal.Host.Wpf;

namespace AutomationPortal.Cli;

/// <summary>What ap.exe builds when the app isn't running: the library, the actions and a runner, with console prompts.</summary>
internal sealed class CliHost : IDisposable
{
    private readonly JsonShortcutLibrary _library;
    private readonly ShortcutRunner _runner;
    private readonly Dispatcher _dispatcher;

    public ShortcutCommands Commands { get; }
    /// <summary>Where the app keeps its settings (the plan cache lives beside them).</summary>
    public AutomationPortalPaths BasePaths { get; }
    public int ShortcutCount => _library.All.Count;
    public ConsoleInteraction Interaction { get; } = new();

    public CliHost(string? dataRoot)
    {
        UserFolders.UseRoot(dataRoot);
        var basePaths = ResolveBasePaths(dataRoot, PortableMode.MarkerOnly);
        BasePaths = basePaths;
        var ranBefore = File.Exists(basePaths.SettingsFile);
        var settings = new JsonSettingsStore(basePaths);
        var paths = basePaths.ForSettings(settings.Current, ranBefore && string.IsNullOrWhiteSpace(dataRoot));

        // The clipboard and imaging actions need a single STA thread with a message loop, like the app's UI thread.
        _dispatcher = WpfHost.StartStaDispatcher();
        var engine = AutomationPortalEngine.CreateBuilder()
            .UsePaths(paths)
            .AddActions(typeof(AutomationPortal.Actions.Content.Utilities.ExpressionEvaluator).Assembly)
            .AddActions(typeof(AutomationPortal.Actions.Windows.Apps.InstalledApps).Assembly)
            .AddActions(typeof(AutomationPortal.Actions.Documents.AiService).Assembly)
            .UseWpf(_dispatcher)
            .Build();

        _library = new JsonShortcutLibrary(paths, engine.Actions, watch: false);
        // Otherwise every command would only say that it doesn't know the shortcut.
        if (_library.IsLibraryMissing) Console.Error.WriteLine(_library.WhyReadOnly(LibraryChange.Shortcuts) + (_library.FolderState == LibraryFolderState.SettingsUnreadable ? "" : $" ({paths.LibraryFolder})"));
        var services = engine.Services;
        services.Library = _library;
        services.History = new JsonlRunHistory(paths);
        services.Settings = settings;
        services.Secrets = new DpapiSecretStore(paths);
        services.KeyValues = new JsonKeyValueStore(paths);
        services.UserInteraction = Interaction;
        services.Notifications = new ConsoleNotifications();
        _runner = engine.Runner;
        Commands = new ShortcutCommands(_library, async (shortcut, input, source, ct) =>
            await _runner.RunAsync(shortcut, input, new RunOptions { Source = source, CancellationToken = ct }).ConfigureAwait(false))
        {
            Actions = engine.Actions,
            RunChanges = id => new FileJournal(paths).Read(id)?.Changes,
        };
    }

    /// <summary>An explicit root wins; else the Data folder beside the exe when the portable marker is there; else the real folders.</summary>
    internal static AutomationPortalPaths ResolveBasePaths(string? dataRoot, DataLocation markerOnly) =>
        !string.IsNullOrWhiteSpace(dataRoot) ? AutomationPortalPaths.ForRoot(dataRoot)
        : markerOnly.PortableRoot is { } portable ? AutomationPortalPaths.ForPortableRoot(portable)
        : AutomationPortalPaths.Default;

    public void Dispose()
    {
        try { _library.Dispose(); } catch { }
        try { _dispatcher.InvokeShutdown(); } catch { }
    }
}
