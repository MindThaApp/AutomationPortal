using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class GalleryPageStateModelTests
{
    private static GalleryPageInput Full => new(TotalItems: 12, AddedCount: 3, CanAddMoreShortcuts: true, LibraryCount: 3, ShortcutCap: 10);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_library_that_cannot_be_changed_names_the_reason_and_offers_no_adding(bool roomLeft)
    {
        var model = GalleryPageStateModel.Evaluate(Full with { CanAddMoreShortcuts = roomLeft, ReadOnlyReason = "The library folder is missing." });
        Assert.Equal(GalleryPageState.CantAdd, model.State);
        Assert.Equal("The library folder is missing.", model.StatusLine);
        Assert.Equal("The library folder is missing.", model.AddDisabledTooltip);
        Assert.False(model.CanAddFromGallery);
        Assert.False(model.ShowHeaderPrimaryAction);
        Assert.Equal(GalleryPrimaryAction.None, model.PrimaryAction);
        Assert.True(model.ShowSections);
    }

    [Fact]
    public void An_empty_gallery_still_says_why_an_opened_file_cannot_be_added()
    {
        Assert.Null(GalleryPageStateModel.Evaluate(Full with { TotalItems = 0 }).AddDisabledTooltip);
        Assert.Equal("Why", GalleryPageStateModel.Evaluate(Full with { TotalItems = 0, ReadOnlyReason = "Why" }).AddDisabledTooltip);
    }

    [Fact]
    public void Unreadable_files_are_not_called_an_empty_gallery()
    {
        var model = GalleryPageStateModel.Evaluate(Full with { TotalItems = 0, ReadProblems = ["a.autoportal: in use"] });
        Assert.Equal(GalleryPageState.Unreadable, model.State);
        Assert.Equal(GalleryPrimaryAction.TryAgain, model.PrimaryAction);
        Assert.Contains("Couldn't read", model.StatusLine);
        Assert.Equal("a.autoportal: in use", model.ReadProblemDetails);

        var some = GalleryPageStateModel.Evaluate(Full with { ReadProblems = ["a.autoportal: in use"] });
        Assert.Equal(GalleryPageState.Ready, some.State);
        Assert.True(some.CanAddFromGallery);
        Assert.EndsWith("Some couldn't be read.", some.StatusLine);
        Assert.Null(GalleryPageStateModel.Evaluate(Full).ReadProblemDetails);
    }

    [Fact]
    public void Empty_gallery_shows_empty_state_and_create_primary_action()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 0,
            AddedCount: 0,
            CanAddMoreShortcuts: true,
            LibraryCount: 0,
            ShortcutCap: 10));

        Assert.Equal(GalleryPageState.NoTemplatesAvailable, model.State);
        Assert.Equal(GalleryPrimaryAction.CreateShortcut, model.PrimaryAction);
        Assert.False(model.ShowHeaderPrimaryAction);
        Assert.False(model.ShowSections);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.CanAddFromGallery);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
        Assert.False(string.IsNullOrWhiteSpace(model.ComingSoonTooltip));
    }

    [Fact]
    public void Shortcut_cap_reached_shows_upgrade_primary_action_and_disables_adds_with_reason_tooltip()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 12,
            AddedCount: 3,
            CanAddMoreShortcuts: false,
            LibraryCount: 10,
            ShortcutCap: 10));

        Assert.Equal(GalleryPageState.ShortcutCapReached, model.State);
        Assert.Equal(GalleryPrimaryAction.UpgradePlan, model.PrimaryAction);
        Assert.True(model.ShowHeaderPrimaryAction);
        Assert.True(model.ShowSections);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.CanAddFromGallery);
        Assert.Contains("10", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
        Assert.False(string.IsNullOrWhiteSpace(model.AddDisabledTooltip));
    }

    [Fact]
    public void Shortcut_cap_reached_without_numeric_cap_uses_generic_status()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 5,
            AddedCount: 1,
            CanAddMoreShortcuts: false,
            LibraryCount: 5,
            ShortcutCap: null));

        Assert.Equal(GalleryPageState.ShortcutCapReached, model.State);
        Assert.Equal(GalleryPrimaryAction.UpgradePlan, model.PrimaryAction);
        Assert.False(model.CanAddFromGallery);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.False(string.IsNullOrWhiteSpace(model.AddDisabledTooltip));
    }

    [Fact]
    public void All_added_shows_open_shortcuts_primary_action()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 8,
            AddedCount: 8,
            CanAddMoreShortcuts: true,
            LibraryCount: 8,
            ShortcutCap: null));

        Assert.Equal(GalleryPageState.AllAdded, model.State);
        Assert.Equal(GalleryPrimaryAction.OpenShortcuts, model.PrimaryAction);
        Assert.True(model.ShowHeaderPrimaryAction);
        Assert.True(model.ShowSections);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.CanAddFromGallery);
        Assert.Null(model.AddDisabledTooltip);
        Assert.Contains("8", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
    }

    [Fact]
    public void All_added_single_item_uses_singular_status()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 1,
            AddedCount: 1,
            CanAddMoreShortcuts: true,
            LibraryCount: 1,
            ShortcutCap: null));

        Assert.Equal(GalleryPageState.AllAdded, model.State);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void Ready_with_some_added_reports_total_and_added_counts()
    {
        var model = GalleryPageStateModel.Evaluate(new GalleryPageInput(
            TotalItems: 10,
            AddedCount: 4,
            CanAddMoreShortcuts: true,
            LibraryCount: 4,
            ShortcutCap: null));

        Assert.Equal(GalleryPageState.Ready, model.State);
        Assert.Equal(GalleryPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ShowHeaderPrimaryAction);
        Assert.True(model.ShowSections);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.CanAddFromGallery);
        Assert.Null(model.AddDisabledTooltip);
        Assert.Contains("10", model.StatusLine);
        Assert.Contains("4", model.StatusLine);
    }

    [Fact]
    public void Ready_with_none_added_handles_singular_and_plural()
    {
        var single = GalleryPageStateModel.Evaluate(new GalleryPageInput(1, 0, true, 0, null));
        var many = GalleryPageStateModel.Evaluate(new GalleryPageInput(6, 0, true, 0, null));

        Assert.Equal(GalleryPageState.Ready, single.State);
        Assert.Equal(GalleryPageState.Ready, many.State);
        Assert.NotEqual(single.StatusLine, many.StatusLine);
        Assert.Contains("6", many.StatusLine);
    }

    [Fact]
    public void Negative_and_out_of_range_counts_are_clamped_safely()
    {
        var empty = GalleryPageStateModel.Evaluate(new GalleryPageInput(-3, -1, true, -2, null));
        Assert.Equal(GalleryPageState.NoTemplatesAvailable, empty.State);

        var clampedAdded = GalleryPageStateModel.Evaluate(new GalleryPageInput(3, 99, true, 3, null));
        Assert.Equal(GalleryPageState.AllAdded, clampedAdded.State);
    }

    [Fact]
    public void Every_state_has_a_distinct_honest_status_line()
    {
        var statuses = new[]
        {
            GalleryPageStateModel.Evaluate(new GalleryPageInput(0, 0, true, 0, 10)).StatusLine,
            GalleryPageStateModel.Evaluate(new GalleryPageInput(10, 2, false, 10, 10)).StatusLine,
            GalleryPageStateModel.Evaluate(new GalleryPageInput(10, 10, true, 10, null)).StatusLine,
            GalleryPageStateModel.Evaluate(new GalleryPageInput(10, 3, true, 3, null)).StatusLine,
            GalleryPageStateModel.Evaluate(new GalleryPageInput(10, 0, true, 0, null)).StatusLine,
        };

        Assert.Equal(statuses.Length, statuses.Distinct().Count());
    }
}
