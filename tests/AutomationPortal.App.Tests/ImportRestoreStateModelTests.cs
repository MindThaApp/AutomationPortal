using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class ImportRestoreStateModelTests
{
    [Fact]
    public void Evaluate_NullInput_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => ImportRestoreStateModel.Evaluate(null!));
    }

    [Fact]
    public void Idle_WhenNoBackupChosen_PromptsToChooseBackup()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput());

        Assert.Equal(ImportRestoreState.Idle, view.State);
        Assert.Equal(ImportRestorePrimaryAction.ChooseBackup, view.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(view.PrimaryActionLabel));
        Assert.Contains("backup", view.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.False(view.CanAddSelected);
        Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        Assert.False(view.CanToggleSelection);
        Assert.False(view.CanSelectAll);
        Assert.False(view.CanSelectNone);
        Assert.True(view.CanChooseBackup);
        Assert.True(view.CanCancel);
        Assert.False(view.ShowShortcutList);
    }

    [Fact]
    public void Reading_DisablesSelectionAndAddWhileAllowingCancel()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, IsReading: true));

        Assert.Equal(ImportRestoreState.Reading, view.State);
        Assert.Equal(ImportRestorePrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryActionLabel);
        Assert.Contains("Reading", view.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.False(view.CanAddSelected);
        Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        Assert.False(view.CanToggleSelection);
        Assert.False(view.CanChooseBackup);
        Assert.True(view.CanCancel);
        Assert.False(view.ShowShortcutList);
    }

    [Fact]
    public void ReadFailed_IncludesErrorCauseAndOffersChooseAnotherBackup()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            ReadError: "Zip archive is corrupted"));

        Assert.Equal(ImportRestoreState.ReadFailed, view.State);
        Assert.Equal(ImportRestorePrimaryAction.ChooseBackup, view.PrimaryAction);
        Assert.Contains("Zip archive is corrupted", view.StatusLine);
        Assert.False(view.CanAddSelected);
        Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        Assert.True(view.CanChooseBackup);
        Assert.True(view.CanCancel);
        Assert.False(view.ShowShortcutList);
    }

    [Fact]
    public void EmptyBackup_WhenBackupHasZeroShortcuts_DisablesAdd()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 0));

        Assert.Equal(ImportRestoreState.EmptyBackup, view.State);
        Assert.Equal(ImportRestorePrimaryAction.ChooseBackup, view.PrimaryAction);
        Assert.Contains("no shortcuts", view.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.False(view.CanAddSelected);
        Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        Assert.False(view.CanToggleSelection);
        Assert.True(view.CanChooseBackup);
        Assert.False(view.ShowShortcutList);
    }

    [Fact]
    public void NoneSelected_ShowsListEnablesSelectAllAndDisablesAdd()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 3,
            SelectedCount: 0));

        Assert.Equal(ImportRestoreState.NoneSelected, view.State);
        Assert.Equal(ImportRestorePrimaryAction.SelectAll, view.PrimaryAction);
        Assert.Contains("0 of 3 shortcuts", view.StatusLine);
        Assert.False(view.CanAddSelected);
        Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        Assert.True(view.CanToggleSelection);
        Assert.True(view.CanSelectAll);
        Assert.False(view.CanSelectNone);
        Assert.True(view.ShowShortcutList);
    }

    [Fact]
    public void ReadyToRestore_PartialSelection_EnablesAddSelectAllAndSelectNone()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 4,
            SelectedCount: 2));

        Assert.Equal(ImportRestoreState.ReadyToRestore, view.State);
        Assert.Equal(ImportRestorePrimaryAction.AddSelected, view.PrimaryAction);
        Assert.Contains("2 of 4 shortcuts", view.StatusLine);
        Assert.True(view.CanAddSelected);
        Assert.Null(view.AddDisabledReason);
        Assert.True(view.CanToggleSelection);
        Assert.True(view.CanSelectAll);
        Assert.True(view.CanSelectNone);
        Assert.True(view.ShowShortcutList);
    }

    [Fact]
    public void ReadyToRestore_AllSelected_DisablesSelectAll()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 1,
            SelectedCount: 1));

        Assert.Equal(ImportRestoreState.ReadyToRestore, view.State);
        Assert.Contains("1 of 1 shortcut", view.StatusLine);
        Assert.True(view.CanAddSelected);
        Assert.Null(view.AddDisabledReason);
        Assert.False(view.CanSelectAll);
        Assert.True(view.CanSelectNone);
    }

    [Fact]
    public void Restoring_LocksControlsAndCancel()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 3,
            SelectedCount: 2,
            IsRestoring: true));

        Assert.Equal(ImportRestoreState.Restoring, view.State);
        Assert.Equal(ImportRestorePrimaryAction.None, view.PrimaryAction);
        Assert.Contains("2 shortcuts", view.StatusLine);
        Assert.False(view.CanAddSelected);
        Assert.False(view.CanToggleSelection);
        Assert.False(view.CanChooseBackup);
        Assert.False(view.CanCancel);
        Assert.True(view.ShowShortcutList);
    }

    [Theory]
    [InlineData(1, "1 shortcut was added")]
    [InlineData(3, "3 shortcuts were added")]
    public void Completed_FormatsSingularAndPluralCounts(int restored, string expectedFragment)
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: restored,
            RestoredCount: restored));

        Assert.Equal(ImportRestoreState.Completed, view.State);
        Assert.Equal(ImportRestorePrimaryAction.Close, view.PrimaryAction);
        Assert.Contains(expectedFragment, view.StatusLine);
        Assert.False(view.CanAddSelected);
        Assert.False(view.CanToggleSelection);
        Assert.True(view.CanCancel);
    }

    [Fact]
    public void CompletedWithErrors_PartialSuccess_ReportsBothCountsAndError()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 3,
            RestoredCount: 2,
            FailedCount: 1,
            LastError: "Shortcut limit reached"));

        Assert.Equal(ImportRestoreState.CompletedWithErrors, view.State);
        Assert.Equal(ImportRestorePrimaryAction.Close, view.PrimaryAction);
        Assert.Contains("2 shortcuts", view.StatusLine);
        Assert.Contains("1 couldn't be added", view.StatusLine);
        Assert.Contains("Shortcut limit reached", view.StatusLine);
        Assert.False(view.CanAddSelected);
    }

    [Fact]
    public void CompletedWithErrors_AllFailed_ReportsFailureCount()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 2,
            RestoredCount: 0,
            FailedCount: 2,
            LastError: "Invalid schema"));

        Assert.Equal(ImportRestoreState.CompletedWithErrors, view.State);
        Assert.Contains("Couldn't add 2 shortcuts", view.StatusLine);
        Assert.Contains("Invalid schema", view.StatusLine);
    }

    [Fact]
    public void Precedence_ReadingBeatsErrorAndRestoring()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            IsReading: true,
            ReadError: "Ignored while reading",
            IsRestoring: true,
            RestoredCount: 1));

        Assert.Equal(ImportRestoreState.Reading, view.State);
    }

    [Fact]
    public void Clamping_NegativeCountsAndOvershootSelectionAreHandledSafely()
    {
        var view = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
            HasBackup: true,
            TotalCount: 2,
            SelectedCount: 99,
            RestoredCount: -5,
            FailedCount: -2));

        Assert.Equal(ImportRestoreState.ReadyToRestore, view.State);
        Assert.Contains("2 of 2 shortcuts", view.StatusLine);
        Assert.False(view.CanSelectAll);
    }

    [Fact]
    public void EveryState_HasDistinctStatusLineAndConsistentDisabledReason()
    {
        var samples = new[]
        {
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput()),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, IsReading: true)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, ReadError: "Bad zip")),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 0)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 2, SelectedCount: 0)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 2, SelectedCount: 1)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 2, SelectedCount: 1, IsRestoring: true)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 2, RestoredCount: 2)),
            ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 2, RestoredCount: 1, FailedCount: 1)),
        };

        var states = samples.Select(s => s.State).ToHashSet();
        Assert.Equal(Enum.GetValues<ImportRestoreState>().Length, states.Count);

        var statuses = samples.Select(s => s.StatusLine).ToHashSet();
        Assert.Equal(samples.Length, statuses.Count);

        foreach (var view in samples)
        {
            Assert.False(string.IsNullOrWhiteSpace(view.StatusLine));
            if (view.CanAddSelected)
                Assert.Null(view.AddDisabledReason);
            else
                Assert.False(string.IsNullOrWhiteSpace(view.AddDisabledReason));
        }
    }
}
