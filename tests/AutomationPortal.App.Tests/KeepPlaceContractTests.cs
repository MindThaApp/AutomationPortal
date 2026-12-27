using System.IO;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Source-contract checks ensuring Settings › AI, the automation wizard, and the Get AI ready sheet
/// update controls in place instead of clearing and recreating their child trees.
/// </summary>
public sealed class KeepPlaceContractTests
{
    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string ReadAppFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot(), "src", "AutomationPortal.App" }.Concat(parts).ToArray()));

    [Fact]
    public void AiSettingsPanel_updates_cards_in_place_without_clearing_root()
    {
        var code = ReadAppFile("Pages", "AiSettingsPanel.cs");

        Assert.DoesNotContain("_root.Children.Clear()", code);
        Assert.DoesNotContain(".Children.Clear()", code);
        Assert.Contains("private void EnsureBuilt()", code);
        Assert.Contains("private readonly Dictionary<string, ProviderCardHandle> _providerCards = new();", code);
        Assert.Contains("handle.Form.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("handle.KeyRow.Visibility = store.KeysReadOnlyReason is null ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("UpdateWindowsAiCard(Store, Store.DefaultProviderId);", code);
        Assert.Contains("UpdateHostCard(store, defaultId);", code);
        // Only a card's own successful Save clears its PasswordBox input.
        Assert.Equal(1, code.Split("key.Password = string.Empty;", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public async Task AiSettingsPanel_boxes_save_only_what_was_typed_and_a_failed_check_replaces_the_old_result()
    {
        var baseline = new EditBaseline("https://api.example.com");
        var writes = new List<string>();
        var refreshes = 0;

        // Focus loss without edits: 0 writes, refreshes from store instead.
        var saved = AiSettingsState.SaveIfEdited(baseline, "https://api.example.com", () => writes.Add("old"), () => refreshes++);
        Assert.False(saved);
        Assert.Empty(writes);
        Assert.Equal(1, refreshes);

        // Edited focus loss: 1 write with the new value, and baseline advances so a second focus loss does not write again.
        saved = AiSettingsState.SaveIfEdited(baseline, "https://new.example.com", () => writes.Add("https://new.example.com"), () => refreshes++);
        Assert.True(saved);
        Assert.Equal(["https://new.example.com"], writes);
        saved = AiSettingsState.SaveIfEdited(baseline, "https://new.example.com", () => writes.Add("duplicate"), () => refreshes++);
        Assert.False(saved);
        Assert.Single(writes);
        Assert.Equal(2, refreshes);

        // Connection check: a failure after a previous success replaces both stored and displayed status.
        var status = new Dictionary<string, string>();
        var first = await AiSettingsState.RunConnectionCheckAsync(() => Task.FromResult("It works. Connected."), text => status["claude"] = text);
        Assert.Equal("It works. Connected.", first);
        Assert.Equal("It works. Connected.", status["claude"]);

        var second = await AiSettingsState.RunConnectionCheckAsync(() => Task.FromException<string>(new InvalidOperationException("network down")), text => status["claude"] = text);
        Assert.Equal("Couldn't check. network down", second);
        Assert.Equal("Couldn't check. network down", status["claude"]);
    }

    [Fact]
    public void AiSettingsPanel_uses_those_rules_for_every_box_and_the_check()
    {
        var code = ReadAppFile("Pages", "AiSettingsPanel.cs");

        Assert.DoesNotContain("box.LostFocus += (_, _) => Store.Update(", code);
        Assert.DoesNotContain("void SaveModel() => Store.Update(", code);
        // Three boxes, the method they call and the shared rule behind it.
        Assert.Equal(5, code.Split("SaveIfEdited(", StringSplitOptions.None).Length - 1);
        Assert.Contains("text => _status[id] = text);", code);
    }

    [Fact]
    public void The_wizard_and_the_day_stream_use_the_tested_rules()
    {
        var wizard = ReadAppFile("Dialogs", "AutomationWizardWindow.cs");
        Assert.Contains("_shortcutPicker.DropDownOpened += (_, _) => SyncRunSection();", wizard);
        Assert.Contains("_shortcutPicker.ItemsSource = shortcuts;", wizard);
        Assert.Contains("if (_state.SyncExistingShortcut(shortcuts))", wizard);
        Assert.Contains("_state.ResolveExistingShortcutId(_host.Library.GetById) is { } existing", wizard);

        var stream = ReadAppFile("Controls", "DayStream.xaml.cs");
        Assert.Contains("DayStreamStateModel.EventRowSignature(e.When, e.ShortcutName, e.Family, readOnly)", stream);
    }

    [Fact]
    public void Kept_controls_follow_the_library()
    {
        var kept = new AutomationPortal.Core.Shortcut { Name = "Morning" };
        var other = new AutomationPortal.Core.Shortcut { Name = "Evening" };
        var byId = new Dictionary<Guid, AutomationPortal.Core.Shortcut> { [kept.Id] = kept, [other.Id] = other };

        var state = new AutomationWizardState { ExistingShortcutId = kept.Id };
        // While the shortcut is in the library, it stays selected and resolves.
        Assert.False(state.SyncExistingShortcut([kept, other]));
        Assert.Equal(kept.Id, state.ExistingShortcutId);
        Assert.Equal(kept.Id, state.ResolveExistingShortcutId(id => byId.GetValueOrDefault(id)));

        // Once deleted from the library, resolve rejects it and sync clears the stale id.
        byId.Remove(kept.Id);
        Assert.Null(state.ResolveExistingShortcutId(id => byId.GetValueOrDefault(id)));
        Assert.True(state.SyncExistingShortcut([other]));
        Assert.Null(state.ExistingShortcutId);
        // Syncing again when already cleared is a no-op.
        Assert.False(state.SyncExistingShortcut([other]));

        // Day stream event row signature changes whenever schedule text, shortcut name, family, or read-only reason changes.
        var baseSig = DayStreamStateModel.EventRowSignature("Every day", "Morning", AutomationPortal.App.Logic.ShortcutFamily.Files, null);
        Assert.Equal(baseSig, DayStreamStateModel.EventRowSignature("Every day", "Morning", AutomationPortal.App.Logic.ShortcutFamily.Files, null));
        Assert.NotEqual(baseSig, DayStreamStateModel.EventRowSignature("Weekdays", "Morning", AutomationPortal.App.Logic.ShortcutFamily.Files, null));
        Assert.NotEqual(baseSig, DayStreamStateModel.EventRowSignature("Every day", "Renamed", AutomationPortal.App.Logic.ShortcutFamily.Files, null));
        Assert.NotEqual(baseSig, DayStreamStateModel.EventRowSignature("Every day", "Morning", AutomationPortal.App.Logic.ShortcutFamily.Pc, null));
        Assert.NotEqual(baseSig, DayStreamStateModel.EventRowSignature("Every day", "Morning", AutomationPortal.App.Logic.ShortcutFamily.Files, "Read-only"));
    }

    [Fact]
    public void AutomationWizardWindow_keeps_step_containers_and_syncs_children_in_place()
    {
        var code = ReadAppFile("Dialogs", "AutomationWizardWindow.cs");

        Assert.DoesNotContain(".Children.Clear()", code);
        Assert.Contains("private void EnsureBuilt()", code);
        Assert.Contains("private static void SyncChildren(Panel panel, IReadOnlyList<UIElement> desired)", code);
        Assert.Contains("private readonly Dictionary<string, Wpf.Ui.Controls.Button> _categoryPills = new();", code);
        Assert.Contains("private readonly Dictionary<string, FrameworkElement> _triggerCards = new();", code);
        Assert.Contains("private readonly Dictionary<ConditionDraft, (Border Card, IParameterForm? Form)> _conditionCards = new();", code);
        Assert.Contains("_newShortcutNameBox.Visibility = createNew ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("_shortcutPicker.Visibility = createNew ? Visibility.Collapsed : Visibility.Visible;", code);
    }

    [Fact]
    public void GetAiReadySheet_keeps_rows_and_buttons_alive_on_updates()
    {
        var code = ReadAppFile("Dialogs", "GetAiReadySheet.cs");

        Assert.DoesNotContain("_body.Children.Clear()", code);
        Assert.DoesNotContain(".Children.Clear()", code);
        Assert.Contains("private void EnsureBuilt()", code);
        Assert.Contains("private RowHandle _hostRow = null!;", code);
        Assert.Contains("private RowHandle _windowsRow = null!;", code);
        Assert.Contains("private RowHandle _apiKeyRow = null!;", code);
        Assert.Contains("else if (isBusy && row.ActionButton.Visibility == Visibility.Visible)", code);
        Assert.Contains("row.ActionButton.IsEnabled = false;", code);
    }
}
