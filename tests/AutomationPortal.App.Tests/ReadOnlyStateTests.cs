using System.IO;
using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.App.ViewModels;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Files that can't be saved right now: each screen shows the reason and turns off exactly what couldn't work.</summary>
public sealed class ReadOnlyStateTests
{
    private const string Why = "the reason";

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(5, 3, 0)]
    [InlineData(5, 0, 5)]
    [InlineData(5, 5, 5)]
    public void Snippets_page_shows_the_reason_and_changes_nothing(int total, int enabled, int visible)
    {
        var m = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(total, enabled, visible, HasFolders: true, HasSelection: true, ReadOnlyReason: Why));
        Assert.Equal(SnippetsPageState.ReadOnly, m.State);
        Assert.Equal(Why, m.StatusLine);
        Assert.True(m.ShowStatusBanner);
        Assert.Equal(SnippetsPrimaryAction.None, m.PrimaryAction);
        Assert.False(m.CanChange);
        Assert.False(m.EditorEnabled); Assert.Equal(Why, m.EditorTooltip);
        Assert.False(m.DeleteEnabled); Assert.Equal(Why, m.DeleteTooltip);
        Assert.False(m.ShowEmptyState);   // its buttons add snippets
        Assert.Equal(visible > 0, m.ShowList);
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(4, 0, 0, false)]
    [InlineData(4, 4, 2, false)]
    [InlineData(4, 4, 0, true)]
    public void Automations_page_shows_the_reason_and_offers_no_new_one(int total, int enabled, int problems, bool paused)
    {
        var m = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(total, enabled, problems, paused, null, DateTimeOffset.Now, Guid.NewGuid(), Why));
        Assert.Equal(AutomationsPageState.ReadOnly, m.State);
        Assert.Equal(Why, m.StatusLine);
        Assert.Equal(AutomationsPrimaryAction.None, m.PrimaryAction);
        Assert.False(m.CanChange);
        Assert.False(m.ShowEmptyState);
        Assert.False(m.NewAutomationIsPrimary);
        Assert.Equal(total > 0, m.ShowList);
    }

    [Fact]
    public void Schedule_card_shows_the_reason_and_only_closes()
    {
        var now = new DateTime(2026, 12, 16, 14, 6, 0);
        var m = ScheduleDropStateModel.Evaluate(new ScheduleDropInput("End of day", now.Date, "17:30", false, now, Paused: true, "Paused", PlanFull: true, AlreadyScheduled: true, ReadOnlyReason: Why));
        Assert.Equal(ScheduleDropState.ReadOnly, m.State);
        Assert.Equal(Why, m.StatusLine);
        Assert.Equal(ScheduleDropAction.Close, m.Primary);
        Assert.False(m.ShowTimeField); Assert.False(m.ShowRepeat); Assert.False(m.ShowMoreOptions);
    }

    [Fact]
    public void Tile_of_a_newer_shortcut_cant_be_run_or_edited_and_says_why()
    {
        var s = new Shortcut { Name = "Newer", SchemaVersion = Shortcut.CurrentSchemaVersion + 1 };
        var tile = new ShortcutTileViewModel(s, explicitActions: true);
        Assert.False(tile.CanUse);
        Assert.Contains("newer version", tile.RunTip);
        Assert.Contains("newer version", tile.EditTip);
        Assert.Contains("newer version", tile.Tooltip);
        tile.Update(new Shortcut { Name = "Mine" });
        Assert.True(tile.CanUse);
        Assert.DoesNotContain("newer version", tile.RunTip + tile.EditTip + tile.Tooltip);
    }

    // ---- saved keys ------------------------------------------------------------------------------

    [Fact]
    public void Start_again_shows_only_when_it_is_the_way_on()
    {
        Assert.Null(AiSettingsState.EvaluateKeys(null, canStartAgain: false));
        Assert.Equal(new KeysNoticeModel(Why, false), AiSettingsState.EvaluateKeys(Why, canStartAgain: false));
        Assert.Equal(new KeysNoticeModel(Why, true), AiSettingsState.EvaluateKeys(Why, canStartAgain: true));
    }

    [Theory]
    [InlineData(PortalAiHostPhase.NeedsAccess, true)]
    [InlineData(PortalAiHostPhase.NeedsAccess, false)]
    [InlineData(PortalAiHostPhase.AccessRemoved, true)]
    [InlineData(PortalAiHostPhase.KeysUnreadable, false)]
    public void Host_card_doesnt_ask_for_access_that_couldnt_be_saved(PortalAiHostPhase phase, bool hasToken)
    {
        var m = AiSettingsState.EvaluateHost(new PortalAiHostState(phase, Why), isDefault: false, hasHostToken: hasToken, busy: false, note: null, keysReadOnlyReason: Why);
        Assert.Equal(HostCardPhase.KeysUnreadable, m.Phase);
        Assert.Contains(Why, m.StatusLine);
        Assert.Equal(HostPrimaryAction.None, m.PrimaryAction);
        Assert.Equal(hasToken, m.ShowForget);   // a file from a newer version can be read: the host can still drop the access
        Assert.False(m.ShowHint);
    }

    [Fact]
    public void Provider_card_says_the_keys_cant_be_read_not_add_your_key()
    {
        var info = AiProviderRegistry.All.First(p => p.Id == AiProviderIds.Claude);
        var m = AiSettingsState.EvaluateProvider(info, new AiProviderSettings(), hasKey: false, "", ready: false, isDefault: true, keyProblem: Why);
        Assert.Equal(ProviderCardPhase.KeysUnreadable, m.Phase);
        Assert.Equal(Why, m.StatusLine);
        Assert.False(m.CanTest);
    }

    // ---- editing keeps what a newer version added -------------------------------------------------

    [Fact]
    public void Wizard_keeps_unknown_fields_of_the_automation_its_trigger_and_its_conditions()
    {
        const string json = """
            { "id": "6f0b3a54-1111-4c4c-9a9a-000000000001", "enabled": false, "future": 1, "pausedReason": "ran too often", "lastRun": "2026-01-02T03:04:05+00:00",
              "trigger": { "triggerId": "time.daily", "futureTrigger": 2 },
              "conditions": [ { "conditionId": "a", "futureCondition": 3 }, { "conditionId": "b", "futureCondition": 4 } ] }
            """;
        var old = AutomationPortalJson.Deserialize<Automation>(json)!;
        var state = AutomationWizardState.FromAutomation(old);
        state.Conditions.RemoveAt(0);
        state.AddCondition("c");
        state.CooldownMinutes = 5;
        var shortcut = Guid.NewGuid();
        var saved = state.Build(shortcut, old);
        var text = AutomationPortalJson.Serialize(saved);
        Assert.Equal(old.Id, saved.Id);
        Assert.False(saved.Enabled);
        Assert.Equal(old.LastRun, saved.LastRun);
        Assert.Equal(old.CreatedAt, saved.CreatedAt);
        Assert.Equal(300, saved.CooldownSeconds);
        Assert.Equal(shortcut, saved.ShortcutId);
        Assert.Contains("\"future\":1", text);
        Assert.Contains("\"futureTrigger\":2", text);
        Assert.Contains("\"futureCondition\":4", text);
        Assert.DoesNotContain("\"futureCondition\":3", text);
        Assert.Equal(new[] { "b", "c" }, saved.Conditions.Select(c => c.ConditionId));

        state.ChooseTrigger("time.once");
        Assert.DoesNotContain("futureTrigger", AutomationPortalJson.Serialize(state.Build(shortcut, old)));   // it belonged to the other trigger
        Assert.True(state.Build(shortcut).Enabled);
    }

    // ---- app-ui.json -------------------------------------------------------------------------------

    [Fact]
    public void App_ui_file_that_is_locked_or_newer_is_left_alone_and_unknown_fields_are_kept()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "ui-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.RoamingRoot);
            var file = Path.Combine(paths.RoamingRoot, "app-ui.json");
            File.WriteAllText(file, "{ \"lastPage\": \"Library\", \"playRunSounds\": true, \"future\": 5 }");
            var original = File.ReadAllBytes(file);
            LocalUiSettings ui;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ui = new LocalUiSettings(paths);
                ui.Update(d => d.LastPage = "Settings");
                Assert.Equal("Settings", ui.Current.LastPage);   // for this session
            }
            Assert.Equal(original, File.ReadAllBytes(file));
            ui.Update(d => d.LastPage = "Snippets");
            Assert.True(ui.Current.PlayRunSounds);
            Assert.Contains("\"future\": 5", File.ReadAllText(file));

            File.WriteAllText(file, "{ \"schemaVersion\": 2 }");
            original = File.ReadAllBytes(file);
            new LocalUiSettings(paths).Update(d => d.LastPage = "Settings");
            Assert.Equal(original, File.ReadAllBytes(file));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
