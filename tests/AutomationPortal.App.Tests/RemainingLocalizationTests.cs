using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.Triggers;
using Xunit;

namespace AutomationPortal.App.Tests;

public class RemainingLocalizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "l10n-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { if (_root.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) Directory.Delete(_root, true); } catch { }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static readonly Regex ResourceKey = new(@"^[A-Za-z0-9]+_[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> InternalTokens = new(StringComparer.Ordinal)
    {
        // Technical identifiers, keys, icon/resource names, formats, schemes, CLI/pipe tokens, stored names.
        "autoportal.shortcut.id", ".autoportal", "start:", "time.", "time.daily", "ai", "section:",
        "quickrun", "selection", "panel", "onedrive", "OneDrive", "OneDriveConsumer",
        "SecKeyboard", "SecGeneral", "Windows", "shortcuts", "Automation Portal Library",
        "SectionTitle", "ApplicationBackgroundBrush", "FlowFont", "FlowTileButton", "Checkmark24", "Question24", "gray", "template", "tile",
        "Person24", "WeatherMoon24", "LockClosed24", "LockOpen24", "PersonClock24", "PersonArrowRight24",
        "Apps24", "AppsListDetail24", "WindowArrowUp24", "system.signIn", "system.wake", "system.lock", "system.unlock",
        "system.idle", "system.back", "app.opened", "app.closed", "app.focused", "minutes", "app",
        "key.shortcut", "file.changed", "net.wifiJoined", "device.usb", "time", "days",
        "mon", "tue", "wed", "thu", "fri", "sat", "sun", "HH':'mm", "HH:mm", "yyyy-MM-dd", ";snip", "{date:", "{input:",
        "weather-now", "quick-note", "good-morning", "unit-converter", "end-of-day", "copy-as-plain-text",
        "file.getFolder", "chosen", "folder", "https://", "Space", "Ctrl+E", "Ctrl+D", "F2", "Del",
        "--shell-sandbox", "AUTOMATIONPORTAL_SHELL_SANDBOX", @"Software\AutomationPortalSandbox-", "AutomationPortal.exe",
        "library-load", "launch", "--show", "blocked", "allowed", "declined", "ran", "cli", "cmd.exe", "Exiting.",
        "Only Automation Portal and ap.exe can send a launch request.",
        "filesportal", "powerplanmanager", "powerplanmanager-lite", "deskpal", "deskpal://open?page=home",
        "9N0SH8H0TH2D", "9NC994G4LCQG", "34458MindtheApp.FilesPortal_24e29cj9741rt!App", "explorer.exe",
        "Idle trigger", "Welcome-back trigger",
    };

    [Theory]
    [InlineData("src/AutomationPortal.App/Pages/LibraryPage.xaml.cs")]
    [InlineData("src/AutomationPortal.App/Services/RunUndo.cs")]
    [InlineData("src/AutomationPortal.App/Pages/SnippetsPage.xaml.cs")]
    [InlineData("src/AutomationPortal.App/Logic/FirstRun.cs")]
    [InlineData("src/AutomationPortal.App/Pages/ConnectedAppsPanel.cs")]
    [InlineData("src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs")]
    [InlineData("src/AutomationPortal.App/Logic/WhenSummary.cs")]
    [InlineData("src/AutomationPortal.App/Pages/SettingsPage.xaml.cs")]
    [InlineData("src/AutomationPortal.Triggers/Reminders/ReminderService.cs")]
    [InlineData("src/AutomationPortal.App/Logic/FileChangeCheck.cs")]
    [InlineData("src/AutomationPortal.App/Dialogs/FlowDialog.cs")]
    [InlineData("src/AutomationPortal.App/Dialogs/Prompts.cs")]
    [InlineData("src/AutomationPortal.App/Pages/GalleryPage.xaml.cs")]
    [InlineData("src/AutomationPortal.App/Dialogs/TemplateSheet.cs")]
    [InlineData("src/AutomationPortal.App/AppHost.Launch.cs")]
    [InlineData("src/AutomationPortal.App/Logic/DayStreamItems.cs")]
    [InlineData("src/AutomationPortal.App/Services/UserInteraction.cs")]
    public void No_user_visible_English_literal_remains(string relativePath)
    {
        var full = Path.Combine(RepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        var lines = File.ReadAllLines(full);
        var found = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var code = Regex.Replace(lines[i], @"^\s*//.*$", "");
            var idx = code.IndexOf("//", StringComparison.Ordinal);
            if (idx >= 0 && !code[..idx].Contains("https://", StringComparison.Ordinal))
                code = code[..idx];
            if (code.Contains("AppLog.Write(", StringComparison.Ordinal)
                || (i > 0 && lines[i - 1].Contains("AppLog.Write(", StringComparison.Ordinal))
                || code.Contains("TriggerLog.", StringComparison.Ordinal))
                continue;
            foreach (Match m in Regex.Matches(code, "\\$?\"((?:[^\"\\\\]|\\\\.)*)\""))
            {
                var raw = m.Groups[1].Value;
                if (InternalTokens.Contains(raw) || raw.StartsWith("Ds", StringComparison.Ordinal))
                    continue;
                if (raw.StartsWith("/c ping", StringComparison.Ordinal))
                    continue;
                var plain = Regex.Replace(raw, @"\{[^}]*\}", "");
                if (ResourceKey.IsMatch(plain)) continue;
                if (Regex.IsMatch(plain, @"\p{L}{2,}"))
                    found.Add($"L{i + 1}: {m.Value}");
            }
        }
        Assert.True(found.Count == 0, $"{relativePath} still has English text: {string.Join(" | ", found)}");
    }

    private static T InGerman<T>(Func<T> func)
    {
        var oldUi = CultureInfo.CurrentUICulture;
        var oldCulture = CultureInfo.CurrentCulture;
        var de = CultureInfo.GetCultureInfo("de-DE");
        CultureInfo.CurrentUICulture = de;
        CultureInfo.CurrentCulture = de;
        try { return func(); }
        finally
        {
            CultureInfo.CurrentUICulture = oldUi;
            CultureInfo.CurrentCulture = oldCulture;
        }
    }

    private static void InGerman(Action action) => InGerman(() => { action(); return 0; });

    [Fact]
    public void German_run_produces_localized_German_text_across_all_areas()
    {
        InGerman(() =>
        {
            // FirstRun / ConnectedApps
            Assert.Equal("Nicht installiert", ConnectedApps.StatusText(SiblingStatus.NotInstalled));
            Assert.Equal("Installiert", ConnectedApps.StatusText(SiblingStatus.Installed));
            Assert.Equal("Wird ausgeführt", ConnectedApps.StatusText(SiblingStatus.Running));
            Assert.Equal("Steuerung aus", ConnectedApps.StatusText(SiblingStatus.ControlOff));
            Assert.Equal("Demnächst verfügbar", ConnectedApps.StatusText(SiblingStatus.ComingSoon));
            Assert.Contains("Desk Pal", ConnectedApps.FixText(SiblingStatus.ControlOff, "Desk Pal"));
            Assert.Contains("Aktivieren Sie", ConnectedApps.FixText(SiblingStatus.ControlOff, "Desk Pal"));
            Assert.Contains("Power Plan Manager", ConnectedApps.FixText(SiblingStatus.ControlOff));
            Assert.Contains("Aktivieren Sie", ConnectedApps.FixText(SiblingStatus.ControlOff));

            // WhenSummary
            Assert.Equal("Jeden Tag um 07:30", WhenSummary.DailyText(new TimeOnly(7, 30), Array.Empty<string>()));
            Assert.Equal("An jedem Wochentag um 07:30", WhenSummary.DailyText(new TimeOnly(7, 30), new[] { "mon", "tue", "wed", "thu", "fri" }));
            Assert.Equal("An jedem Wochenendtag um 07:30", WhenSummary.DailyText(new TimeOnly(7, 30), new[] { "sat", "sun" }));
            var monWed = WhenSummary.DailyText(new TimeOnly(7, 30), new[] { "mon", "wed" });
            Assert.StartsWith("Jeden ", monWed);
            Assert.DoesNotContain("Mon", monWed);
            var popularWifi = WhenSummary.Popular.Single(p => p.TriggerId == "net.wifiJoined");
            Assert.Equal("Wenn ich einem WLAN beitrete", popularWifi.Title);
            Assert.DoesNotContain("Starts at", WhenSummary.Popular[0].Hint);

            // FileChangeCheck
            var fc = FileChangeCheck.Message("Aufräumen", new[] { "Verschieben" }, controlsApps: true, changesFiles: true);
            Assert.Contains("Prüfen Sie", fc);
            Assert.DoesNotContain("changes files", fc);

            // DayStreamItems (German "Fertig" counts as bare)
            var runWithDone = new RunRecord { RunId = "r1", Status = RunStatus.Succeeded, OutputPreview = "Fertig." };
            runWithDone.Steps.Add(new StepLog { Title = "Ordner aufräumen" });
            Assert.Equal("Ordner aufräumen", DayStreamItems.Past(runWithDone, null, null).What);

            // SystemAppTriggers descriptors
            TriggerProvider[] triggers =
            {
                new SignInTrigger(), new WakeTrigger(), new LockTrigger(), new UnlockTrigger(),
                new IdleTrigger(), new BackTrigger(), new AppOpenedTrigger(), new AppClosedTrigger(), new AppFocusedTrigger(),
            };
            foreach (var tp in triggers)
            {
                var d = tp.Descriptor;
                Assert.False(d.Title.StartsWith("SystemTrigger_", StringComparison.Ordinal));
                Assert.NotEqual(InEnglish(() => tp.Descriptor.Title), d.Title);
                Assert.NotEqual(InEnglish(() => tp.Descriptor.Description), d.Description);
                Assert.NotEqual(InEnglish(() => tp.Descriptor.OutputDescription), d.OutputDescription);
            }
            Assert.Equal("Abwesende Minuten", new IdleTrigger().Descriptor.Parameters[0].Label);

            // All newly added App keys resolve to non-English German text (except intentional unchanged words like "Name"/"OK")
            string[] mustDifferFromEnglish =
            {
                "LibraryPage_SearchResults", "LibraryPage_Duplicate", "LibraryPage_Rename", "LibraryPage_Pin", "LibraryPage_Unpin",
                "LibraryPage_HotkeyEllipsis", "LibraryPage_ExportEllipsis", "LibraryPage_CouldntSave", "LibraryPage_CouldntDuplicate",
                "LibraryPage_ShortcutNameExists", "LibraryPage_CouldntAddToDesktop", "LibraryPage_CouldntDeleteShortcut",
                "RunUndo_SomethingWentWrong", "RunUndo_SomethingWentWrongSeeDetails",
                "SnippetsPage_AllSnippets", "SnippetsPage_NoShortCodeYet", "SnippetsPage_Empty", "SnippetsPage_TypeShortCode",
                "SnippetsPage_ShortCodeNoSpaces", "SnippetsPage_ShortCodeExists", "SnippetsPage_WhateverCopiedLast", "SnippetsPage_AskMePrompt",
                "SettingsPage_CouldntFindLocation", "SettingsPage_AllowedCallersIntro", "SettingsPage_RemoveAllowedAppName",
                "SettingsPage_ADeletedShortcut", "SettingsPage_AppRunsShortcut", "SettingsPage_AskAgainWhenAppRuns",
                "SettingsPage_ModelFast", "SettingsPage_ModelBest", "SettingsPage_ModelSmart", "SettingsPage_CouldntChangeThat",
                "SettingsPage_LibraryBackedUpBody", "SettingsPage_CouldntBackUpLibrary", "SettingsPage_OneDriveWasntFound",
                "SettingsPage_NotAllowedInTestRunTitle", "SettingsPage_NotAllowedInTestRunBody", "SettingsPage_FolderNotEmptyBody",
                "SettingsPage_AdoptLibraryConfirm", "SettingsPage_MoveLibraryConfirm", "SettingsPage_CouldntCopyShortcuts",
                "Prompts_TypeANameFirst", "Prompts_ItWouldGetThisItem", "Prompts_ItWouldGetTheseItems",
                "Prompts_ItWouldGetThisText", "Prompts_WhatItWouldDo", "Prompts_DontRun",
                "GalleryPage_NeedsApp", "GalleryPage_AddedBadge", "GalleryPage_AddedToShortcuts", "GalleryPage_NotAvailableOnThisPc",
                "GalleryPage_HeadsUpIncludes", "GalleryPage_NoStepsYet", "GalleryPage_QuickQuestionsIntro", "GalleryPage_CouldntOpenThatFile",
                "TemplateSheet_SetUpTitle", "TemplateSheet_AddDontScheduleYet", "TemplateSheet_PicturesHint", "TemplateSheet_AddAndTurnOn",
                "TemplateSheet_ChooseEllipsis", "TemplateSheet_ChooseTheFolder", "TemplateSheet_ChooseAFolderLower",
                "TemplateSheet_AtWhatTime", "TemplateSheet_AtWord", "TemplateSheet_TypeTimeLike", "TemplateSheet_PreviewRightNow",
                "TemplateSheet_AddedCouldntTurnOnSchedule",
                "AppHost_UnreadFileOne", "AppHost_UnreadFilesMany", "AppHost_CouldntRunShortcut", "AppHost_CouldntFindShortcutTitle",
                "AppHost_CouldntFindShortcutBody", "AppHost_LinksOffRanBody", "AppHost_LinkWantsToRun", "AppHost_LinkRateLimitedAsk",
                "AppHost_LinkPathInputNote", "AppHost_LinkControlsAppsNote", "AppHost_ShortcutDidntRunTitle", "AppHost_ShortcutDidntStart",
                "AppHost_CouldntAddShortcut", "AppHost_OpenShortcutFileBody", "AppHost_CouldntOpenFileBody",
                "AppHost_ShortcutHasOneStep", "AppHost_ShortcutHasManySteps", "AppHost_ShortcutNowInLibrary",
                "AppHost_KeepThisShortcutBody", "AppHost_TurnOnExtrasTitle", "AppHost_LeaveOff", "AppHost_SomeExtrasStayedOff",
                "UserInteraction_AllFilesFilter", "UserInteraction_TypeANumber",
            };
            foreach (var key in mustDifferFromEnglish)
            {
                var deText = Strings.Get(key);
                var enText = Strings.English(key);
                Assert.NotEqual(key, deText);
                Assert.NotEqual(enText, deText);
                Assert.DoesNotMatch(@"\b(du|dich|dir|dein|deine|deinem|deinen|deiner|wähle|gib|öffne|schau)\b", deText.ToLowerInvariant());
            }
        });
    }

    [Fact]
    public void German_reminder_service_formats_missed_title_and_long_date()
    {
        InGerman(() =>
        {
            using var host = new TestHost();
            var due = new DateTimeOffset(2026, 5, 10, 14, 30, 0, TimeSpan.FromHours(2));
            var now = due.AddMinutes(10);
            var store = new FakeReminderService();
            using var service = new ReminderService(host.Services, store, () => now);
            service.Start();

            store.RaiseDue(new Reminder { When = due, ShortcutIdToRun = Guid.NewGuid() });
            var shown = Assert.Single(host.Notifications.Shown);
            Assert.Equal("Erinnerung (verpasst)", shown.Title);
            Assert.Contains(due.LocalDateTime.ToString("f", CultureInfo.GetCultureInfo("de-DE")), shown.Body);
            Assert.Contains("Verknüpfung", shown.Body);
        });
    }

    [Fact]
    public void German_app_triggers_emit_German_messages_when_missing_app_or_fired()
    {
        InGerman(() =>
        {
            using var host = new TestHost();
            var s = new Shortcut { Name = "S" };
            host.Library.Save(s);
            var a = new Automation
            {
                ShortcutId = s.Id,
                Enabled = true,
                Trigger = new TriggerInstance { TriggerId = "app.opened" },
            };
            host.Library.SaveAutomation(a);

            using var th = new TriggerHost(host.Services, new TriggerRegistry(), new ConditionRegistry(),
                new TriggerHostOptions { ReminderStore = new FakeReminderService() });
            th.Start();
            var status = th.Automations.GetStatus(a.Id);
            Assert.NotNull(status);
            Assert.Contains("Wählen Sie eine App", status!.Error);
        });
    }

    [Fact]
    public async Task Day_stream_entry_shows_undone_and_drops_undo_after_undo()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var inDir = Directory.CreateDirectory(Path.Combine(_root, "in")).FullName;
        var outDir = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;
        var moved = Path.Combine(outDir, "a.txt");
        File.WriteAllText(moved, "hello");
        var store = new FileJournal(paths);
        const string runId = "daystream-undo-run";
        store.Start(runId, DateTimeOffset.Now);
        store.Append(runId, new FileChange { Kind = FileChangeKind.Moved, From = Path.Combine(inDir, "a.txt"), Path = moved, At = DateTimeOffset.Now });
        store.Seal(runId, new[] { FileFingerprint.Of(moved)! });

        var runRecord = new RunRecord
        {
            RunId = runId,
            ShortcutId = Guid.NewGuid(),
            ShortcutName = "Tidy",
            Status = RunStatus.Succeeded,
            Started = DateTimeOffset.Now,
        };

        var beforeBar = RunResultText.ForRun("Tidy", runId, store.Read(runId), _ => true);
        var beforeItem = DayStreamItems.Past(runRecord, beforeBar, ShortcutFamily.Files);
        Assert.True(beforeItem.CanUndo);
        Assert.Null(beforeItem.Note);

        var firedForRun = 0;
        void OnUndone(object? _, string id) { if (id == runId) firedForRun++; }
        RunUndo.Undone += OnUndone;
        try
        {
            var (_, _, done) = await RunUndo.UndoWithoutAskingAsync(paths, runId);
            Assert.True(done);
            Assert.Equal(1, firedForRun);

            // Second call when already undone does not fire Undone again.
            var (_, _, secondDone) = await RunUndo.UndoWithoutAskingAsync(paths, runId);
            Assert.False(secondDone);
            Assert.Equal(1, firedForRun);
        }
        finally { RunUndo.Undone -= OnUndone; }

        InGerman(() =>
        {
            var afterBar = RunResultText.ForRun("Tidy", runId, store.Read(runId), _ => true);
            var afterItem = DayStreamItems.Past(runRecord, afterBar, ShortcutFamily.Files);
            Assert.False(afterItem.CanUndo);
            Assert.Equal(Strings.Get("RunResultText_TheseChangesWereAlready"), afterItem.Note);
            Assert.Contains("rückgängig gemacht", afterItem.Note);
        });
    }

    private static T InEnglish<T>(Func<T> func)
    {
        var oldUi = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try { return func(); }
        finally { CultureInfo.CurrentUICulture = oldUi; }
    }

    private sealed class FakeReminderService : IReminderService
    {
        public event EventHandler<Reminder>? Due;
        public Reminder Schedule(Reminder reminder) => reminder;
        public bool Cancel(Guid id) => false;
        public IReadOnlyList<Reminder> List() => Array.Empty<Reminder>();
        public void RaiseDue(Reminder r) => Due?.Invoke(this, r);
    }
}
