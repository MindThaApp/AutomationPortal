using Shortcut = AutomationPortal.Core.Shortcut;
using System.Text.Json;
using AutomationPortal.Core;

namespace AutomationPortal.ShotHarness;

/// <summary>A throwaway data folder holding demo content: real gallery shortcuts, three pinned, three automations, three snippets.</summary>
internal static class Seed
{
    private static readonly string[] Demo =
    {
        "good-morning", "rename-photos-by-date", "resize-images", "organize-downloads", "weather-now",
        "translate-clipboard", "start-my-workday", "zip-and-email-a-folder", "copy-as-plain-text", "focus-mode",
        "clean-link", "fix-my-writing", "combine-pdfs", "toggle-dark-mode",
    };
    private static readonly string[] Pinned = { "good-morning", "focus-mode", "copy-as-plain-text", "organize-downloads", "fix-my-writing", "clean-link", "combine-pdfs" };

    public static void Create(string root, bool dark)
    {
        var paths = AutomationPortalPaths.ForRoot(root);
        Directory.CreateDirectory(paths.RoamingRoot);
        Directory.CreateDirectory(paths.LocalRoot);
        // Software rendering is what a hidden desktop has, so say so up front rather than waiting for the blank-window check.
        File.WriteAllText(Path.Combine(paths.LocalRoot, "software-render"), "screenshots");
        var theme = dark ? 2 : 1;
        File.WriteAllText(paths.SettingsFile,
            $$"""{"SendCrashReports":false,"CrashReportsChoice":false,"WelcomeShown":true,"WhatsNewSeenVersion":"9.9.9.0","KeepRunningInTray":false,"Theme":{{theme}}}""");

        var gallery = FindGallery();
        using var lib = new JsonShortcutLibrary(paths, null, watch: false);
        var byKey = new Dictionary<string, Shortcut>();
        var order = 0;
        foreach (var key in Demo)
        {
            var s = ShortcutPackage.Parse(File.ReadAllText(Path.Combine(gallery, key + ".autoportal")));
            s.Id = Guid.NewGuid();
            s.Pinned = Pinned.Contains(key);
            s.Hotkey = key switch { "good-morning" => "Ctrl+Alt+G", "fix-my-writing" => "Ctrl+Alt+W", "copy-as-plain-text" => "Ctrl+Shift+V", "focus-mode" => "Ctrl+Alt+F", _ => null };
            s.SortOrder = order++;
            lib.Save(s);
            byKey[key] = s;
        }

        lib.SaveAutomation(Daily(byKey["good-morning"], "08:00", new[] { "mon", "tue", "wed", "thu", "fri" }));
        lib.SaveAutomation(Daily(byKey["organize-downloads"], "18:30", new[] { "fri" }));
        lib.SaveAutomation(new Automation { ShortcutId = byKey["focus-mode"].Id, Trigger = new TriggerInstance { TriggerId = "time.interval", Parameters = { ["every"] = ParamValue.Text("90") } }, Enabled = false });

        var history = new JsonlRunHistory(paths);
        var now = DateTimeOffset.Now;
        AddRun(history, byKey["good-morning"], "run-demo-1", RunSource.Automation, now.AddHours(-2), 4200, RunStatus.Succeeded, null);
        AddRun(history, byKey["rename-photos-by-date"], "run-demo-2", RunSource.Library, now.AddHours(-5), 1850, RunStatus.Succeeded, null);
        AddRun(history, byKey["organize-downloads"], "run-demo-3", RunSource.Automation, now.AddDays(-1), 2300, RunStatus.Succeeded, null);
        AddRun(history, byKey["resize-images"], "run-demo-4", RunSource.QuickRun, now.AddDays(-1).AddHours(-3), 3100, RunStatus.Succeeded, null);
        AddRun(history, byKey["weather-now"], "run-demo-5", RunSource.Hotkey, now.AddDays(-2), 900, RunStatus.Succeeded, null);
        AddRun(history, byKey["zip-and-email-a-folder"], "run-demo-6", RunSource.Library, now.AddDays(-3), 600, RunStatus.Failed, "The folder couldn't be found.");

        lib.SaveSnippet(new Snippet { Abbreviation = ";sig", Text = "Best regards,\nAlex Morgan" });
        lib.SaveSnippet(new Snippet { Abbreviation = ";date", Text = "{date}" });
        lib.SaveSnippet(new Snippet { Abbreviation = ";addr", Text = "12 Example Street, Springfield" });
    }

    private static void AddRun(JsonlRunHistory history, Shortcut s, string id, RunSource source, DateTimeOffset started, double ms, RunStatus status, string? error)
    {
        // Title is left empty: the page then shows the action's own title from the registry, the same one the editor shows (a real run stores that title itself).
        var steps = new List<StepLog>();
        var each = ms / Math.Max(1, s.Actions.Count);
        for (var i = 0; i < s.Actions.Count; i++)
        {
            var a = s.Actions[i];
            var failed = status == RunStatus.Failed && i == s.Actions.Count - 1;
            steps.Add(new StepLog { Uid = a.Uid, ActionId = a.ActionId, Title = "", DurationMs = each, OutputPreview = failed ? "" : "Done", Error = failed ? error : null });
        }
        history.Add(new RunRecord { RunId = id, ShortcutId = s.Id, ShortcutName = s.Name, Source = source, Started = started, DurationMs = ms, Status = status, ErrorMessage = error, FailedStepUid = status == RunStatus.Failed ? steps[^1].Uid : null, OutputPreview = status == RunStatus.Succeeded ? "Done" : "", Steps = steps });
    }

    private static Automation Daily(Shortcut s, string time, string[] days) => new()
    {
        ShortcutId = s.Id,
        Trigger = new TriggerInstance { TriggerId = "time.daily", Parameters = { ["time"] = ParamValue.Time(time), ["days"] = ParamValue.List(days) } },
    };

    private static string FindGallery()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var g = Path.Combine(dir.FullName, "gallery");
            if (Directory.Exists(g) && File.Exists(Path.Combine(g, "index.json"))) return g;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("The gallery folder was not found above " + AppContext.BaseDirectory);
    }
}
