namespace AutomationPortal.ShotHarness;

/// <summary>One screenshot: the command-line switch that opens the page, which window to take, and how long to let it settle.</summary>
/// <param name="Fresh">Seed shortcuts only: no automations and no runs yet (first-run states).</param>
/// <param name="ShippedOnly">In a set that asks for shipped features only (the Store pictures): the gallery's template cards, which bring a "Coming soon" card with them, are held back from this scene's copy of the app.</param>
internal sealed record Scene(string Name, string Args, int SettleMs = 1500, string? TitleContains = null, bool Overlay = false, bool Fresh = false, bool ShippedOnly = false);

/// <summary>A named group of scenes with the file name each is saved under and a window size.</summary>
/// <param name="ShippedOnly">Store pictures must never show a feature that is not in the app yet.</param>
internal sealed record ShotSet(string Name, int Width, int Height, (string Scene, string File)[] Items, bool ShippedOnly = false);

internal static class Scenes
{
    public static readonly IReadOnlyList<Scene> All = new Scene[]
    {
        new("library", "--show library"),
        new("pinned", "--show pinned"),
        new("folder", "--show folder"),
        new("home-fresh", "--show library", Fresh: true),
        new("home-day", "--show day"),
        new("schedule", "--show schedule", 2500),
        // The drop through the stream's UI Automation route (the same method a real drop uses): the card for a shortcut, and for one that is gone.
        new("schedule-drop", "--show schedule-drop", 2500),
        new("schedule-drop-missing", "--show \"schedule-drop:No such shortcut\"", 2500),
        new("peek", "--show peek", 3000),
        new("search", "--show search:tidy"),
        new("automations", "--show automations"),
        new("snippets", "--show snippets"),
        new("gallery", "--show gallery", ShippedOnly: true),
        new("history", "--show history"),
        new("history-run", "--show history:run-demo-1"),
        new("editor", "--show \"editor:Rename Photos by Date\"", 2500, TitleContains: "Rename Photos"),
        new("settings-ai", "--show ai-settings"),
        new("settings", "--show settings"),
        new("settings-appearance", "--show appearance-settings"),
        new("palette", "--show palette", 1800, Overlay: true),
        new("quickrun", "--show quickrun", 1200, Overlay: true),
        new("panel", "--show panel", 1200, Overlay: true),
    };

    /// <summary>The six Store screenshots (1920x1080) and the tour pictures (2:1, 1360x680), named as the app and the Store listing expect.</summary>
    public static readonly IReadOnlyList<ShotSet> Sets = new ShotSet[]
    {
        new("store", 1920, 1080, new[] { ("library", "01-shortcuts.png"), ("editor", "02-editor.png"), ("automations", "03-automations.png"), ("gallery", "04-gallery.png"), ("history-run", "05-history.png"), ("palette", "06-palette.png") }, ShippedOnly: true),
        new("tour", 1360, 680, new[] { ("library", "library.png"), ("editor", "editor.png"), ("quickrun", "quickrun.png"), ("panel", "tray.png"), ("automations", "automations.png"), ("snippets", "snippets.png"), ("gallery", "gallery.png"), ("history-run", "history.png"), ("settings-ai", "ai.png"), ("settings-appearance", "appearance.png") }),
    };
}
