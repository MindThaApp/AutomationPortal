using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class CommandPaletteStateModelTests
{
    private static readonly PaletteEntry SampleShortcut = new(PaletteKind.Shortcut, "Rename photos", "Shortcut", "sc-1");
    private static readonly PaletteEntry SampleCommand = new(PaletteKind.Command, "Open Settings", "Command", "cmd-settings");
    private static readonly PaletteEntry SampleGallery = new(PaletteKind.Gallery, "Clean Downloads", "Gallery", "clean.json");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyCatalog_WhenNoMatchesAndBlankQuery(string? query)
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 0,
            MatchCount: 0,
            Query: query,
            SelectedEntry: null,
            CanCreate: true));

        Assert.Equal(CommandPaletteState.EmptyCatalog, model.State);
        Assert.Equal(CommandPalettePrimaryAction.Close, model.PrimaryAction);
        Assert.Equal("", model.PrimaryActionLabel);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.False(model.ShowList);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowEmptyActionButton);
        Assert.False(model.CanChooseSelected);
        Assert.False(model.CanEditSelected);
        Assert.False(model.CanNavigateList);
        Assert.False(model.CanClearSearch);
        Assert.Null(model.CreateShortcutName);
    }

    [Fact]
    public void NoMatchesCanCreate_TrimsQueryAndOffersCreatePrimaryAction()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 5,
            MatchCount: 0,
            Query: "  Daily backup  ",
            SelectedEntry: null,
            CanCreate: true));

        Assert.Equal(CommandPaletteState.NoMatchesCanCreate, model.State);
        Assert.Equal(CommandPalettePrimaryAction.CreateShortcut, model.PrimaryAction);
        Assert.Contains("Daily backup", model.StatusLine);
        Assert.Contains("Daily backup", model.PrimaryActionLabel);
        Assert.Equal("Daily backup", model.CreateShortcutName);
        Assert.False(model.ShowList);
        Assert.True(model.ShowEmptyState);
        Assert.True(model.ShowEmptyActionButton);
        Assert.False(model.CanChooseSelected);
        Assert.False(model.CanEditSelected);
        Assert.False(model.CanNavigateList);
        Assert.True(model.CanClearSearch);
    }

    [Fact]
    public void NoMatches_WhenCreateUnavailable_OffersClearSearch()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 5,
            MatchCount: 0,
            Query: "nonexistent",
            SelectedEntry: null,
            CanCreate: false));

        Assert.Equal(CommandPaletteState.NoMatches, model.State);
        Assert.Equal(CommandPalettePrimaryAction.ClearSearch, model.PrimaryAction);
        Assert.Contains("nonexistent", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.Null(model.CreateShortcutName);
        Assert.False(model.ShowList);
        Assert.True(model.ShowEmptyState);
        Assert.True(model.ShowEmptyActionButton);
        Assert.False(model.CanChooseSelected);
        Assert.False(model.CanEditSelected);
        Assert.False(model.CanNavigateList);
        Assert.True(model.CanClearSearch);
    }

    [Fact]
    public void Ready_WithShortcutSelected_EnablesChooseEditAndNavigation()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 10,
            MatchCount: 3,
            Query: "rename",
            SelectedEntry: SampleShortcut,
            CanCreate: true));

        Assert.Equal(CommandPaletteState.Ready, model.State);
        Assert.Equal(CommandPalettePrimaryAction.ChooseSelected, model.PrimaryAction);
        Assert.Equal(SampleShortcut.Title, model.PrimaryActionLabel);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.True(model.ShowList);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.ShowEmptyActionButton);
        Assert.True(model.CanChooseSelected);
        Assert.True(model.CanEditSelected);
        Assert.True(model.CanNavigateList);
        Assert.True(model.CanClearSearch);
        Assert.Null(model.CreateShortcutName);
    }

    [Fact]
    public void Ready_WithSingleMatchAndBlankQuery_DisablesNavigationAndClearSearch()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 1,
            MatchCount: 1,
            Query: "",
            SelectedEntry: SampleShortcut,
            CanCreate: false));

        Assert.Equal(CommandPaletteState.Ready, model.State);
        Assert.True(model.CanChooseSelected);
        Assert.True(model.CanEditSelected);
        Assert.False(model.CanNavigateList);
        Assert.False(model.CanClearSearch);
    }

    [Theory]
    [InlineData(PaletteKind.Command)]
    [InlineData(PaletteKind.Gallery)]
    public void Ready_WithNonShortcutSelected_DisablesEdit(PaletteKind kind)
    {
        var entry = kind == PaletteKind.Command ? SampleCommand : SampleGallery;
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 4,
            MatchCount: 2,
            Query: "open",
            SelectedEntry: entry,
            CanCreate: true));

        Assert.Equal(CommandPaletteState.Ready, model.State);
        Assert.True(model.CanChooseSelected);
        Assert.False(model.CanEditSelected);
    }

    [Fact]
    public void Ready_WithNullSelection_DisablesChooseAndEdit()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: 4,
            MatchCount: 2,
            Query: "open",
            SelectedEntry: null,
            CanCreate: true));

        Assert.Equal(CommandPaletteState.Ready, model.State);
        Assert.Equal("", model.PrimaryActionLabel);
        Assert.False(model.CanChooseSelected);
        Assert.False(model.CanEditSelected);
    }

    [Fact]
    public void NegativeCounts_AreClampedSafely()
    {
        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: -5,
            MatchCount: -2,
            Query: "",
            SelectedEntry: null,
            CanCreate: false));

        Assert.Equal(CommandPaletteState.EmptyCatalog, model.State);
        Assert.False(model.ShowList);
    }

    [Fact]
    public void AllStates_HaveDistinctStatusLines()
    {
        var emptyCatalog = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(0, 0, "", null, false)).StatusLine;
        var noMatchesCreate = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(3, 0, "xyz", null, true)).StatusLine;
        var noMatches = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(3, 0, "xyz", null, false)).StatusLine;
        var ready = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(3, 2, "re", SampleShortcut, true)).StatusLine;

        var unique = new HashSet<string>(StringComparer.Ordinal) { emptyCatalog, noMatchesCreate, noMatches, ready };
        Assert.Equal(4, unique.Count);
    }
}
