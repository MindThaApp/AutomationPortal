using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class PickShortcutDialogStateModelTests
{
    [Fact]
    public void Evaluate_throws_when_input_is_null()
    {
        Assert.Throws<ArgumentNullException>(() => PickShortcutDialogStateModel.Evaluate(null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void NoItems_hides_list_and_primary_button_and_explains_missing_items(int itemCount)
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: itemCount,
            ItemsSummary: "0 items:",
            ShortcutCount: 3,
            SelectedShortcutName: "Resize Images"));

        Assert.Equal(PickShortcutDialogState.NoItems, state.State);
        Assert.Contains("No files or folders", state.StatusLine);
        Assert.False(state.ShowItemsSummary);
        Assert.Null(state.ItemsSummaryLine);
        Assert.False(state.ShowShortcutList);
        Assert.False(state.CanSelectShortcut);
        Assert.False(state.ShowEmptyShortcutsNotice);
        Assert.False(state.ShowPrimaryButton);
        Assert.Null(state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.NotNull(state.RunDisabledReason);
        Assert.Equal("Close", state.SecondaryButtonText);
        Assert.Equal(PickShortcutDialogPrimaryAction.Close, state.PrimaryAction);
    }

    [Fact]
    public void NoItems_takes_precedence_when_both_items_and_shortcuts_are_empty()
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: 0,
            ItemsSummary: "",
            ShortcutCount: 0));

        Assert.Equal(PickShortcutDialogState.NoItems, state.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NoShortcuts_shows_empty_notice_hides_run_button_and_keeps_items_summary(int shortcutCount)
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: 2,
            ItemsSummary: "2 items: a.pdf, b.pdf",
            ShortcutCount: shortcutCount,
            SelectedShortcutName: "Ignored"));

        Assert.Equal(PickShortcutDialogState.NoShortcuts, state.State);
        Assert.Contains("don't have any shortcuts", state.StatusLine);
        Assert.True(state.ShowItemsSummary);
        Assert.Equal("2 items: a.pdf, b.pdf", state.ItemsSummaryLine);
        Assert.False(state.ShowShortcutList);
        Assert.False(state.CanSelectShortcut);
        Assert.True(state.ShowEmptyShortcutsNotice);
        Assert.False(state.ShowPrimaryButton);
        Assert.Null(state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.NotNull(state.RunDisabledReason);
        Assert.Equal("Close", state.SecondaryButtonText);
        Assert.Equal(PickShortcutDialogPrimaryAction.Close, state.PrimaryAction);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoSelection_shows_list_and_disables_run_with_reason(string? selectedName)
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: 1,
            ItemsSummary: "1 item: photo.png",
            ShortcutCount: 4,
            SelectedShortcutName: selectedName));

        Assert.Equal(PickShortcutDialogState.NoSelection, state.State);
        Assert.Contains("Select a shortcut", state.StatusLine);
        Assert.True(state.ShowItemsSummary);
        Assert.Equal("1 item: photo.png", state.ItemsSummaryLine);
        Assert.True(state.ShowShortcutList);
        Assert.True(state.CanSelectShortcut);
        Assert.False(state.ShowEmptyShortcutsNotice);
        Assert.True(state.ShowPrimaryButton);
        Assert.Equal("Run", state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.NotNull(state.RunDisabledReason);
        Assert.Equal("Cancel", state.SecondaryButtonText);
        Assert.Equal(PickShortcutDialogPrimaryAction.None, state.PrimaryAction);
    }

    [Fact]
    public void Ready_with_single_item_enables_run_and_uses_singular_label()
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: 1,
            ItemsSummary: "  1 item: report.pdf  ",
            ShortcutCount: 2,
            SelectedShortcutName: "  Compress PDF  "));

        Assert.Equal(PickShortcutDialogState.Ready, state.State);
        Assert.Contains("Compress PDF", state.StatusLine);
        Assert.Contains("1 item", state.StatusLine);
        Assert.DoesNotContain("1 items", state.StatusLine);
        Assert.True(state.ShowItemsSummary);
        Assert.Equal("1 item: report.pdf", state.ItemsSummaryLine);
        Assert.True(state.ShowShortcutList);
        Assert.True(state.CanSelectShortcut);
        Assert.False(state.ShowEmptyShortcutsNotice);
        Assert.True(state.ShowPrimaryButton);
        Assert.Equal("Run", state.PrimaryButtonText);
        Assert.True(state.CanRunShortcut);
        Assert.Null(state.RunDisabledReason);
        Assert.Equal("Cancel", state.SecondaryButtonText);
        Assert.Equal(PickShortcutDialogPrimaryAction.RunShortcut, state.PrimaryAction);
    }

    [Fact]
    public void Ready_with_multiple_items_uses_plural_label_and_hides_blank_summary()
    {
        var state = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: 3,
            ItemsSummary: "   ",
            ShortcutCount: 5,
            SelectedShortcutName: "Archive"));

        Assert.Equal(PickShortcutDialogState.Ready, state.State);
        Assert.Contains("Archive", state.StatusLine);
        Assert.Contains("3 items", state.StatusLine);
        Assert.False(state.ShowItemsSummary);
        Assert.Null(state.ItemsSummaryLine);
        Assert.True(state.CanRunShortcut);
        Assert.Equal(PickShortcutDialogPrimaryAction.RunShortcut, state.PrimaryAction);
    }

    [Fact]
    public void Every_state_has_a_distinct_non_empty_status_line()
    {
        var states = new[]
        {
            PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(0, "", 2, "A")),
            PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(2, "2 items: a, b", 0)),
            PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(2, "2 items: a, b", 2, null)),
            PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(2, "2 items: a, b", 2, "A")),
        };

        Assert.Equal(4, states.Select(s => s.State).Distinct().Count());
        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.StatusLine)));
        Assert.Equal(states.Length, states.Select(s => s.StatusLine).Distinct(StringComparer.Ordinal).Count());
    }
}
