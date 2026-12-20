namespace AutomationPortal.ShotHarness;

/// <summary>One screenshot: the command-line switch that opens the page, which window to take, and how long to let it settle.</summary>
internal sealed record Scene(string Name, string Args, int SettleMs = 1500, string? TitleContains = null, bool Overlay = false);

internal static class Scenes
{
    public static readonly IReadOnlyList<Scene> All = new Scene[]
    {
        new("library", "--show library"),
        new("automations", "--show automations"),
        new("snippets", "--show snippets"),
        new("gallery", "--show gallery"),
        new("history", "--show history"),
        new("settings-ai", "--show ai-settings"),
        new("settings", "--show settings"),
        new("quickrun", "--show quickrun", 1200, Overlay: true),
        new("panel", "--show panel", 1200, Overlay: true),
    };
}
