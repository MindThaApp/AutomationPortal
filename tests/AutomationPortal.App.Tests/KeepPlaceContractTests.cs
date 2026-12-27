using System.IO;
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
    public void AiSettingsPanel_boxes_save_only_what_was_typed_and_a_failed_check_replaces_the_old_result()
    {
        var code = ReadAppFile("Pages", "AiSettingsPanel.cs");

        Assert.DoesNotContain("box.LostFocus += (_, _) => Store.Update(", code);
        Assert.DoesNotContain("void SaveModel() => Store.Update(", code);
        Assert.Equal(4, code.Split("SaveIfEdited(", StringSplitOptions.None).Length - 1);
        Assert.Contains("catch (Exception ex) { _status[id] = result.Text = \"Couldn't check. \" + ex.Message; }", code);
    }

    [Fact]
    public void Kept_controls_follow_the_library()
    {
        var wizard = ReadAppFile("Dialogs", "AutomationWizardWindow.cs");
        Assert.Contains("_shortcutPicker.DropDownOpened += (_, _) => SyncRunSection();", wizard);
        Assert.Contains("_shortcutPicker.ItemsSource = shortcuts;", wizard);
        Assert.Contains("if (selected is null && _state.ExistingShortcutId is not null)", wizard);
        Assert.Contains("_state.ExistingShortcutId = null;", wizard);
        Assert.Contains("_host.Library.GetById(existing) is not null", wizard);

        var stream = ReadAppFile("Controls", "DayStream.xaml.cs");
        Assert.Contains("e.When, e.ShortcutName, e.Family, readOnly)", stream);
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
