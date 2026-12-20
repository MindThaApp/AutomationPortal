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
    };
    private static readonly string[] Pinned = { "good-morning", "focus-mode", "copy-as-plain-text" };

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
            s.SortOrder = order++;
            lib.Save(s);
            byKey[key] = s;
        }

        lib.SaveAutomation(Daily(byKey["good-morning"], "08:00", new[] { "mon", "tue", "wed", "thu", "fri" }));
        lib.SaveAutomation(Daily(byKey["organize-downloads"], "18:30", new[] { "fri" }));
        lib.SaveAutomation(new Automation { ShortcutId = byKey["focus-mode"].Id, Trigger = new TriggerInstance { TriggerId = "time.interval", Parameters = { ["every"] = ParamValue.Text("90") } }, Enabled = false });

        lib.SaveSnippet(new Snippet { Abbreviation = ";sig", Text = "Best regards,\nAlex Morgan" });
        lib.SaveSnippet(new Snippet { Abbreviation = ";date", Text = "{date}" });
        lib.SaveSnippet(new Snippet { Abbreviation = ";addr", Text = "12 Example Street, Springfield" });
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
