using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class LaunchpadStateModelTests
{
    private static LaunchpadInput Input(LaunchpadShelf shelf = LaunchpadShelf.All, bool loaded = true, int total = 12, int pinned = 3, int snippets = 2,
        string? query = null, string? selected = null, bool ai = true) =>
        new(shelf, loaded, total, pinned, snippets, query, selected, ai);

    [Theory]
    [InlineData(LaunchpadShelf.Pinned, 12, 0, null, null, LaunchpadState.PinnedEmpty, LaunchpadAction.ShowAll)]
    [InlineData(LaunchpadShelf.All, 0, 0, null, null, LaunchpadState.NoShortcuts, LaunchpadAction.BrowseGallery)]
    [InlineData(LaunchpadShelf.Pinned, 0, 0, null, null, LaunchpadState.NoShortcuts, LaunchpadAction.BrowseGallery)]
    [InlineData(LaunchpadShelf.All, 12, 3, null, null, LaunchpadState.Ready, LaunchpadAction.None)]
    [InlineData(LaunchpadShelf.Pinned, 12, 3, null, null, LaunchpadState.Ready, LaunchpadAction.None)]
    [InlineData(LaunchpadShelf.All, 12, 3, null, "Tidy Downloads", LaunchpadState.Selected, LaunchpadAction.None)]
    [InlineData(LaunchpadShelf.All, 12, 3, "tidy", null, LaunchpadState.Searching, LaunchpadAction.ClearSearch)]
    [InlineData(LaunchpadShelf.Pinned, 12, 3, "tidy", "Tidy Downloads", LaunchpadState.Searching, LaunchpadAction.ClearSearch)]
    [InlineData(LaunchpadShelf.Snippets, 12, 3, null, null, LaunchpadState.SnippetsShelf, LaunchpadAction.None)]
    [InlineData(LaunchpadShelf.Gallery, 0, 0, null, null, LaunchpadState.GalleryShelf, LaunchpadAction.None)]
    public void Each_state_has_one_primary_action_that_fixes_it(LaunchpadShelf shelf, int total, int pinned, string? query, string? selected, LaunchpadState state, LaunchpadAction action)
    {
        var m = LaunchpadStateModel.Evaluate(Input(shelf, total: total, pinned: pinned, query: query, selected: selected));
        Assert.Equal(state, m.State);
        Assert.Equal(action, m.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(m.StatusLine));
    }

    [Fact]
    public void Loading_wins_over_everything_and_offers_no_action()
    {
        var m = LaunchpadStateModel.Evaluate(Input(loaded: false, total: 0, query: "x", selected: "A"));
        Assert.Equal(LaunchpadState.Loading, m.State);
        Assert.Equal(LaunchpadAction.None, m.PrimaryAction);
    }

    [Fact]
    public void No_two_causes_share_a_status_line()
    {
        var inputs = new[]
        {
            Input(loaded: false), Input(total: 0), Input(LaunchpadShelf.Pinned, pinned: 0), Input(query: "tidy"), Input(selected: "Tidy Downloads"),
            Input(), Input(LaunchpadShelf.Snippets), Input(LaunchpadShelf.Snippets, snippets: 0), Input(LaunchpadShelf.Gallery),
        };
        var lines = inputs.Select(i => LaunchpadStateModel.Evaluate(i).StatusLine).ToList();
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    [Fact]
    public void Status_line_names_the_selection_and_the_search()
    {
        Assert.Contains("Tidy Downloads", LaunchpadStateModel.Evaluate(Input(selected: "Tidy Downloads")).StatusLine);
        Assert.Contains("tidy", LaunchpadStateModel.Evaluate(Input(query: " tidy ")).StatusLine);
        Assert.DoesNotContain(" tidy ", LaunchpadStateModel.Evaluate(Input(query: " tidy ")).StatusLine);
    }

    [Fact]
    public void A_selection_on_the_snippets_or_gallery_shelf_is_ignored()
    {
        Assert.Equal(LaunchpadState.SnippetsShelf, LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.Snippets, selected: "Tidy Downloads")).State);
        Assert.Equal(LaunchpadState.GalleryShelf, LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.Gallery, query: "x")).State);
    }

    [Fact]
    public void Describe_is_available_only_when_ai_is_set_up_and_says_why_not()
    {
        var on = LaunchpadStateModel.Evaluate(Input(ai: true));
        Assert.True(on.DescribeAvailable);
        Assert.Null(on.DescribeDisabledReason);
        var off = LaunchpadStateModel.Evaluate(Input(ai: false));
        Assert.False(off.DescribeAvailable);
        Assert.False(string.IsNullOrWhiteSpace(off.DescribeDisabledReason));
        Assert.Equal(off.DescribeDisabledReason, LaunchpadStateModel.Describe(false).Reason);
    }

    [Fact]
    public void Only_the_pinned_and_all_shelves_hold_shortcuts()
    {
        Assert.True(LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.Pinned)).ShelfHoldsShortcuts);
        Assert.True(LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.All)).ShelfHoldsShortcuts);
        Assert.False(LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.Snippets)).ShelfHoldsShortcuts);
        Assert.False(LaunchpadStateModel.Evaluate(Input(LaunchpadShelf.Gallery)).ShelfHoldsShortcuts);
    }

    [Theory]
    [InlineData(1, LaunchpadShelf.Pinned)]
    [InlineData(2, LaunchpadShelf.All)]
    [InlineData(3, LaunchpadShelf.Snippets)]
    [InlineData(4, LaunchpadShelf.Gallery)]
    public void Ctrl_digits_pick_the_shelf_in_switcher_order(int digit, LaunchpadShelf shelf)
    {
        Assert.Equal(shelf, LaunchpadStateModel.ShelfForDigit(digit));
        Assert.Equal(digit, LaunchpadStateModel.DigitFor(shelf));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Other_digits_pick_no_shelf(int digit) => Assert.Null(LaunchpadStateModel.ShelfForDigit(digit));
}

public class ShortcutFamilyTests
{
    private static ShortcutFamily Of(params (StepEffect, string?)[] steps) => ShortcutFamilies.Of(steps);

    [Fact]
    public void A_step_that_changes_files_makes_the_shortcut_a_files_shortcut()
    {
        Assert.Equal(ShortcutFamily.Files, Of((StepEffect.ChangesFiles, ActionCategories.FilesAndFolders)));
        Assert.Equal(ShortcutFamily.Files, Of((StepEffect.Reads, ActionCategories.FilesAndFolders), (StepEffect.MakesCopies, ActionCategories.Images)));
        Assert.Equal(ShortcutFamily.Files, Of((StepEffect.ChangesFiles, ActionCategories.Pdf)));
        Assert.Equal(ShortcutFamily.Text, Of((StepEffect.ChangesFiles, ActionCategories.Clipboard)));
    }

    [Fact]
    public void An_unknown_action_counts_as_file_work_like_the_badge()
        => Assert.Equal(ShortcutFamily.Files, Of((StepEffect.ChangesFiles, null)));

    [Fact]
    public void Controlling_apps_is_a_pc_shortcut_not_a_files_one()
    {
        Assert.Equal(ShortcutFamily.Pc, Of((StepEffect.ControlsApps, ActionCategories.AppsAndWindows), (StepEffect.NoFileChanges, ActionCategories.DeviceAndSettings)));
        Assert.Equal(ShortcutFamily.Pc, Of((StepEffect.ChangesFiles, ActionCategories.KeyboardAndMouse)));
    }

    [Fact]
    public void Text_and_clipboard_only_is_a_text_shortcut()
    {
        Assert.Equal(ShortcutFamily.Text, Of((StepEffect.Reads, ActionCategories.Clipboard), (StepEffect.NoFileChanges, ActionCategories.Text), (StepEffect.NoFileChanges, ActionCategories.Clipboard)));
        Assert.Equal(ShortcutFamily.Text, Of((StepEffect.Flow, ActionCategories.Variables), (StepEffect.NoFileChanges, ActionCategories.Ai)));
    }

    [Fact]
    public void Text_work_plus_a_pc_step_is_a_pc_shortcut()
        => Assert.Equal(ShortcutFamily.Pc, Of((StepEffect.NoFileChanges, ActionCategories.Text), (StepEffect.ControlsApps, ActionCategories.AppsAndWindows)));

    [Fact]
    public void Nothing_to_go_on_is_a_pc_shortcut()
    {
        Assert.Equal(ShortcutFamily.Pc, Of());
        Assert.Equal(ShortcutFamily.Pc, Of((StepEffect.Flow, ActionCategories.Variables)));
    }

    [Fact]
    public void Every_family_has_token_and_string_keys()
    {
        foreach (var f in Enum.GetValues<ShortcutFamily>())
        {
            Assert.StartsWith("FlowFamily", ShortcutFamilies.BrushKey(f));
            Assert.StartsWith("FlowFamily", ShortcutFamilies.TintKey(f));
            Assert.NotEqual(ShortcutFamilies.NameKey(f), Strings.Get(ShortcutFamilies.NameKey(f)));
            Assert.NotEqual(ShortcutFamilies.TipKey(f), Strings.Get(ShortcutFamilies.TipKey(f)));
        }
    }

    [Fact]
    public void Text_and_PC_tiles_are_told_apart_without_colour_by_glyph_and_word()
    {
        Assert.NotEqual(ShortcutFamilies.GlyphOf(ShortcutFamily.Text), ShortcutFamilies.GlyphOf(ShortcutFamily.Pc));
        Assert.NotEqual(Strings.Get(ShortcutFamilies.NameKey(ShortcutFamily.Text)), Strings.Get(ShortcutFamilies.NameKey(ShortcutFamily.Pc)));
        var glyphs = Enum.GetValues<ShortcutFamily>().Select(ShortcutFamilies.GlyphOf).Distinct().Count();
        Assert.Equal(Enum.GetValues<ShortcutFamily>().Length, glyphs);
        Assert.Equal("DsTextSecondaryBrush", ShortcutFamilies.WordInkKey(ShortcutFamily.Text));
    }
}
