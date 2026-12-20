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

    public static void Create(string root, bool dark, bool fresh = false)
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
        if (fresh) return;

        // Two user folders with a few shortcuts in them, so the folder chips and an open folder have something to show.
        var work = new ShortcutFolder { Name = "Work", Icon = "Briefcase24", SortOrder = 0 };
        var photos = new ShortcutFolder { Name = "Photos", Icon = "Image24", SortOrder = 1 };
        lib.SaveFolder(work);
        lib.SaveFolder(photos);
        foreach (var (key, folder) in new[] { ("start-my-workday", work), ("zip-and-email-a-folder", work), ("combine-pdfs", work), ("rename-photos-by-date", photos), ("resize-images", photos) })
        {
            byKey[key].FolderId = folder.Id;
            lib.Save(byKey[key]);
        }

        lib.SaveAutomation(Daily(byKey["good-morning"], "08:00", new[] { "mon", "tue", "wed", "thu", "fri" }));
        lib.SaveAutomation(Daily(byKey["organize-downloads"], "18:30", new[] { "fri" }));
        lib.SaveAutomation(new Automation { ShortcutId = byKey["focus-mode"].Id, Trigger = new TriggerInstance { TriggerId = "time.interval", Parameters = { ["every"] = ParamValue.Text("90") } }, Enabled = false });
        // The day stream: two schedules still to come today (one asks first), and things that start when something happens.
        var later = DateTime.Now.AddMinutes(95);
        var evening = DateTime.Now.AddMinutes(215);
        if (later.Date == DateTime.Today)
            lib.SaveAutomation(Daily(byKey["start-my-workday"], later.ToString("HH:mm"), Array.Empty<string>(), RunMode.AskFirst));
        if (evening.Date == DateTime.Today)
            lib.SaveAutomation(Daily(byKey["toggle-dark-mode"], evening.ToString("HH:mm"), new[] { "mon", "tue", "wed", "thu", "fri", "sat", "sun" }));
        lib.SaveAutomation(new Automation { ShortcutId = byKey["focus-mode"].Id, Trigger = new TriggerInstance { TriggerId = "app.opened", Parameters = { ["app"] = ParamValue.Text("Teams") } } });
        lib.SaveAutomation(new Automation { ShortcutId = byKey["clean-link"].Id, Trigger = new TriggerInstance { TriggerId = "app.closed", Parameters = { ["app"] = ParamValue.Text("Outlook") } }, Enabled = false });

        var history = new JsonlRunHistory(paths);
        var now = DateTimeOffset.Now;
        AddRun(history, byKey["good-morning"], "run-demo-1", RunSource.Automation, now.AddHours(-2), 4200, RunStatus.Succeeded, null);
        AddRun(history, byKey["rename-photos-by-date"], "run-demo-2", RunSource.Library, now.AddHours(-5), 1850, RunStatus.Succeeded, null);
        AddRun(history, byKey["organize-downloads"], "run-demo-3", RunSource.Automation, now.AddDays(-1), 2300, RunStatus.Succeeded, null);
        AddRun(history, byKey["resize-images"], "run-demo-4", RunSource.QuickRun, now.AddDays(-1).AddHours(-3), 3100, RunStatus.Succeeded, null);
        AddRun(history, byKey["weather-now"], "run-demo-5", RunSource.Hotkey, now.AddDays(-2), 900, RunStatus.Succeeded, null);
        AddRun(history, byKey["zip-and-email-a-folder"], "run-demo-6", RunSource.Library, now.AddDays(-3), 600, RunStatus.Failed, "The folder couldn't be found.");
        // Today, spread between midnight and now: a run that moved files (with its own record, so Undo is offered) and one that didn't finish.
        var today = new DateTimeOffset(DateTime.Today);
        DateTimeOffset Earlier(double f) => today + (now - today) * f;
        AddRun(history, byKey["organize-downloads"], "run-demo-7", RunSource.Automation, Earlier(0.55), 2100, RunStatus.Succeeded, null);
        MovedFiles(paths, root, "run-demo-7", Earlier(0.55), 14);
        AddRun(history, byKey["combine-pdfs"], "run-demo-8", RunSource.Hotkey, Earlier(0.8), 700, RunStatus.Failed, "The PDF 'Quarterly report.pdf' is password-protected, so it couldn't be combined.");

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

    private static Automation Daily(Shortcut s, string time, string[] days, RunMode mode = RunMode.Immediately)
    {
        var a = new Automation { ShortcutId = s.Id, RunMode = mode, Trigger = new TriggerInstance { TriggerId = "time.daily", Parameters = { ["time"] = ParamValue.Time(time) } } };
        if (days.Length > 0) a.Trigger.Parameters["days"] = ParamValue.List(days);
        return a;
    }

    /// <summary>
    /// A run's record of moving files, as a real run writes it, with the moved files created inside the throwaway data folder so the
    /// record's Undo is live. Only new files in a new folder under that root are written.
    /// </summary>
    private static void MovedFiles(AutomationPortalPaths paths, string root, string runId, DateTimeOffset at, int count)
    {
        var from = Path.Combine(root, "demo-files", "Downloads");
        var to = Path.Combine(root, "demo-files", "Sorted");
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        var journal = new FileJournal(paths);
        journal.Start(runId, at);
        var finals = new List<FileFingerprint>();
        for (var i = 1; i <= count; i++)
        {
            var name = $"invoice-{i:00}.pdf";
            var target = Path.Combine(to, name);
            File.WriteAllText(target, "demo " + i);
            journal.Append(runId, new FileChange { Kind = FileChangeKind.Moved, From = Path.Combine(from, name), Path = target, At = at });
            if (FileFingerprint.Of(target) is { } fp) finals.Add(fp);
        }
        journal.Seal(runId, finals);
    }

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
