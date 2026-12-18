using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class RecentlyDeletedStateModelTests
{
    [Fact]
    public void Empty_disables_empty_all_and_shows_empty_state()
    {
        var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 0,
            RestorableCount: 0,
            DamagedCount: 0,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.Empty, model.State);
        Assert.Equal(RecentlyDeletedPrimaryAction.Close, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowItemList);
        Assert.False(model.CanEmptyAll);
        Assert.False(model.CanActOnItems);
        Assert.Contains("30", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyAllTooltip));
    }

    [Fact]
    public void Busy_with_items_disables_all_actions_and_keeps_list_visible()
    {
        var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 3,
            RestorableCount: 3,
            DamagedCount: 0,
            RetentionDays: 30,
            IsBusy: true));

        Assert.Equal(RecentlyDeletedState.Busy, model.State);
        Assert.Equal(RecentlyDeletedPrimaryAction.Wait, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.True(model.ShowItemList);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.CanEmptyAll);
        Assert.False(model.CanActOnItems);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyAllTooltip));
    }

    [Fact]
    public void Busy_when_empty_shows_empty_state_and_disables_actions()
    {
        var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 0,
            RestorableCount: 0,
            DamagedCount: 0,
            RetentionDays: 30,
            IsBusy: true));

        Assert.Equal(RecentlyDeletedState.Busy, model.State);
        Assert.False(model.ShowItemList);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.CanEmptyAll);
        Assert.False(model.CanActOnItems);
    }

    [Fact]
    public void AllDamaged_single_and_plural_show_caution_and_empty_primary_action()
    {
        var single = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 1,
            RestorableCount: 0,
            DamagedCount: 1,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.AllDamaged, single.State);
        Assert.Equal(RecentlyDeletedPrimaryAction.EmptyAll, single.PrimaryAction);
        Assert.True(single.IsCautionStatus);
        Assert.True(single.ShowItemList);
        Assert.False(single.ShowEmptyState);
        Assert.True(single.CanEmptyAll);
        Assert.True(single.CanActOnItems);

        var plural = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 4,
            RestorableCount: 0,
            DamagedCount: 4,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.AllDamaged, plural.State);
        Assert.True(plural.IsCautionStatus);
        Assert.Contains("4", plural.StatusLine);
        Assert.NotEqual(single.StatusLine, plural.StatusLine);
    }

    [Fact]
    public void HasDamagedItems_reports_restorable_and_damaged_counts_with_caution()
    {
        var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 5,
            RestorableCount: 3,
            DamagedCount: 2,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.HasDamagedItems, model.State);
        Assert.Equal(RecentlyDeletedPrimaryAction.Restore, model.PrimaryAction);
        Assert.True(model.IsCautionStatus);
        Assert.True(model.ShowItemList);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.CanEmptyAll);
        Assert.True(model.CanActOnItems);
        Assert.Contains("3", model.StatusLine);
        Assert.Contains("5", model.StatusLine);
        Assert.Contains("2", model.StatusLine);
    }

    [Fact]
    public void Ready_single_and_plural_enable_all_controls_without_caution()
    {
        var single = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 1,
            RestorableCount: 1,
            DamagedCount: 0,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.Ready, single.State);
        Assert.Equal(RecentlyDeletedPrimaryAction.Restore, single.PrimaryAction);
        Assert.False(single.IsCautionStatus);
        Assert.True(single.ShowItemList);
        Assert.False(single.ShowEmptyState);
        Assert.True(single.CanEmptyAll);
        Assert.True(single.CanActOnItems);
        Assert.Contains("30", single.StatusLine);

        var plural = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: 6,
            RestorableCount: 6,
            DamagedCount: 0,
            RetentionDays: 30,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.Ready, plural.State);
        Assert.Contains("6", plural.StatusLine);
        Assert.Contains("30", plural.StatusLine);
        Assert.NotEqual(single.StatusLine, plural.StatusLine);
    }

    [Fact]
    public void Every_distinct_state_has_a_unique_honest_status_line()
    {
        var states = new[]
        {
            RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(0, 0, 0, 30, false)),
            RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(2, 2, 0, 30, true)),
            RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(2, 0, 2, 30, false)),
            RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(3, 2, 1, 30, false)),
            RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(2, 2, 0, 30, false)),
        };

        var lines = states.Select(s => s.StatusLine).ToList();
        Assert.All(lines, line => Assert.False(string.IsNullOrWhiteSpace(line)));
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    [Fact]
    public void Negative_or_out_of_range_inputs_are_clamped_safely()
    {
        var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
            TotalCount: -5,
            RestorableCount: 10,
            DamagedCount: 3,
            RetentionDays: 0,
            IsBusy: false));

        Assert.Equal(RecentlyDeletedState.Empty, model.State);
        Assert.Contains("1", model.StatusLine);
    }

    [Fact]
    public void EvaluateItem_enables_or_disables_controls_with_specific_tooltips()
    {
        var restorable = RecentlyDeletedStateModel.EvaluateItem(canRestore: true, isDamaged: false, isBusy: false);
        Assert.True(restorable.CanRestore);
        Assert.True(restorable.CanDeletePermanently);
        Assert.False(string.IsNullOrWhiteSpace(restorable.RestoreTooltip));
        Assert.False(string.IsNullOrWhiteSpace(restorable.DeletePermanentlyTooltip));

        var damaged = RecentlyDeletedStateModel.EvaluateItem(canRestore: false, isDamaged: true, isBusy: false);
        Assert.False(damaged.CanRestore);
        Assert.True(damaged.CanDeletePermanently);
        Assert.NotEqual(restorable.RestoreTooltip, damaged.RestoreTooltip);

        var unavailable = RecentlyDeletedStateModel.EvaluateItem(canRestore: false, isDamaged: false, isBusy: false);
        Assert.False(unavailable.CanRestore);
        Assert.True(unavailable.CanDeletePermanently);
        Assert.NotEqual(damaged.RestoreTooltip, unavailable.RestoreTooltip);

        var busy = RecentlyDeletedStateModel.EvaluateItem(canRestore: true, isDamaged: false, isBusy: true);
        Assert.False(busy.CanRestore);
        Assert.False(busy.CanDeletePermanently);
        Assert.NotEqual(damaged.RestoreTooltip, busy.RestoreTooltip);
    }
}
