namespace AutomationPortal.App.Logic;

public enum RecentlyDeletedState
{
    Empty,
    Busy,
    AllDamaged,
    HasDamagedItems,
    Ready
}

public enum RecentlyDeletedPrimaryAction
{
    Close,
    Wait,
    EmptyAll,
    Restore
}

public sealed record RecentlyDeletedInput(
    int TotalCount,
    int RestorableCount,
    int DamagedCount,
    int RetentionDays,
    bool IsBusy);

public sealed record RecentlyDeletedModel(
    RecentlyDeletedState State,
    string StatusLine,
    bool IsCautionStatus,
    RecentlyDeletedPrimaryAction PrimaryAction,
    bool ShowItemList,
    bool ShowEmptyState,
    bool CanEmptyAll,
    string EmptyAllTooltip,
    bool CanActOnItems);

public sealed record RecentlyDeletedItemModel(
    bool CanRestore,
    string RestoreTooltip,
    bool CanDeletePermanently,
    string DeletePermanentlyTooltip);

/// <summary>
/// Explicit state model for <see cref="Dialogs.RecentlyDeletedDialog"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class RecentlyDeletedStateModel
{
    public static RecentlyDeletedModel Evaluate(RecentlyDeletedInput input)
    {
        var total = Math.Max(0, input.TotalCount);
        var damaged = Math.Clamp(input.DamagedCount, 0, total);
        var restorable = Math.Clamp(input.RestorableCount, 0, total);
        var retentionDays = Math.Max(1, input.RetentionDays);

        if (input.IsBusy)
        {
            return new RecentlyDeletedModel(
                State: RecentlyDeletedState.Busy,
                StatusLine: Strings.Get("RecentlyDeletedDialog_State_Busy"),
                IsCautionStatus: false,
                PrimaryAction: RecentlyDeletedPrimaryAction.Wait,
                ShowItemList: total > 0,
                ShowEmptyState: total == 0,
                CanEmptyAll: false,
                EmptyAllTooltip: Strings.Get("RecentlyDeletedDialog_EmptyDisabledBusy_Tip"),
                CanActOnItems: false);
        }

        if (total == 0)
        {
            return new RecentlyDeletedModel(
                State: RecentlyDeletedState.Empty,
                StatusLine: string.Format(Strings.Get("RecentlyDeletedDialog_State_Empty"), retentionDays),
                IsCautionStatus: false,
                PrimaryAction: RecentlyDeletedPrimaryAction.Close,
                ShowItemList: false,
                ShowEmptyState: true,
                CanEmptyAll: false,
                EmptyAllTooltip: Strings.Get("RecentlyDeletedDialog_EmptyDisabledEmpty_Tip"),
                CanActOnItems: false);
        }

        var emptyTip = Strings.Get("RecentlyDeletedDialog_Empty_Tip");

        if (restorable == 0 && damaged > 0)
        {
            var status = damaged == 1
                ? Strings.Get("RecentlyDeletedDialog_State_AllDamagedOne")
                : string.Format(Strings.Get("RecentlyDeletedDialog_State_AllDamagedMany"), damaged);

            return new RecentlyDeletedModel(
                State: RecentlyDeletedState.AllDamaged,
                StatusLine: status,
                IsCautionStatus: true,
                PrimaryAction: RecentlyDeletedPrimaryAction.EmptyAll,
                ShowItemList: true,
                ShowEmptyState: false,
                CanEmptyAll: true,
                EmptyAllTooltip: emptyTip,
                CanActOnItems: true);
        }

        if (damaged > 0)
        {
            return new RecentlyDeletedModel(
                State: RecentlyDeletedState.HasDamagedItems,
                StatusLine: string.Format(Strings.Get("RecentlyDeletedDialog_State_HasDamaged"), restorable, total, damaged),
                IsCautionStatus: true,
                PrimaryAction: RecentlyDeletedPrimaryAction.Restore,
                ShowItemList: true,
                ShowEmptyState: false,
                CanEmptyAll: true,
                EmptyAllTooltip: emptyTip,
                CanActOnItems: true);
        }

        var readyStatus = total == 1
            ? string.Format(Strings.Get("RecentlyDeletedDialog_State_ReadyOne"), retentionDays)
            : string.Format(Strings.Get("RecentlyDeletedDialog_State_ReadyMany"), total, retentionDays);

        return new RecentlyDeletedModel(
            State: RecentlyDeletedState.Ready,
            StatusLine: readyStatus,
            IsCautionStatus: false,
            PrimaryAction: RecentlyDeletedPrimaryAction.Restore,
            ShowItemList: true,
            ShowEmptyState: false,
            CanEmptyAll: true,
            EmptyAllTooltip: emptyTip,
            CanActOnItems: true);
    }

    public static RecentlyDeletedItemModel EvaluateItem(bool canRestore, bool isDamaged, bool isBusy)
    {
        if (isBusy)
        {
            var busyTip = Strings.Get("RecentlyDeletedDialog_ActionDisabledBusy_Tip");
            return new RecentlyDeletedItemModel(
                CanRestore: false,
                RestoreTooltip: busyTip,
                CanDeletePermanently: false,
                DeletePermanentlyTooltip: busyTip);
        }

        var restoreTip = canRestore
            ? Strings.Get("RecentlyDeletedDialog_Restore_Tip")
            : isDamaged
                ? Strings.Get("RecentlyDeletedDialog_RestoreDisabledDamaged_Tip")
                : Strings.Get("RecentlyDeletedDialog_RestoreDisabledUnavailable_Tip");

        return new RecentlyDeletedItemModel(
            CanRestore: canRestore,
            RestoreTooltip: restoreTip,
            CanDeletePermanently: true,
            DeletePermanentlyTooltip: Strings.Get("RecentlyDeletedDialog_DeletePermanently_Tip"));
    }
}
