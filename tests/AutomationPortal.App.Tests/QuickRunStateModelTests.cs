using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class QuickRunStateModelTests
{
    private static QuickRunInput BaseInput() => new(
        TotalLibraryCount: 5,
        ResultCount: 3,
        Query: "",
        LockedShortcutTitle: null,
        PresetText: null,
        IsAskingAi: false,
        HasAnswer: false,
        AnswerSucceeded: false,
        AnswerErrorMessage: null,
        AiProviderName: null);

    [Fact]
    public void A_failed_search_is_not_called_no_match()
    {
        var none = QuickRunStateModel.Evaluate(BaseInput() with { ResultCount = 0, Query = "tidy", SearchFailed = true });
        Assert.Equal(QuickRunState.SearchFailed, none.State);
        Assert.Equal(QuickRunPrimaryAction.TryAgain, none.PrimaryAction);
        Assert.True(none.ShowEmptyState);
        Assert.True(none.IsCautionStatus);

        var some = QuickRunStateModel.Evaluate(BaseInput() with { Query = "tidy", SearchFailed = true });
        Assert.True(some.ShowResults);
        Assert.Equal(none.StatusLine, some.StatusLine);
        Assert.NotEqual(none.StatusLine, QuickRunStateModel.Evaluate(BaseInput() with { ResultCount = 0, Query = "tidy" }).StatusLine);
    }

    [Fact]
    public void InputLocked_ShowsChipAndLockedHints()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            LockedShortcutTitle = "Translate text",
            ResultCount = 1
        });

        Assert.Equal(QuickRunState.InputLocked, model.State);
        Assert.Equal(QuickRunPrimaryAction.Run, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.True(model.ShowChip);
        Assert.Equal("Translate text", model.ChipText);
        Assert.True(model.ShowResults);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.ShowAnswerPanel);
        Assert.False(model.CanCopyAnswer);
        Assert.Contains("Translate text", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.HintsText));
    }

    [Fact]
    public void AskingAi_ShowsAnswerPanelAndDisablesCopyWithReasonTooltip()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            IsAskingAi = true,
            AiProviderName = "Local Model"
        });

        Assert.Equal(QuickRunState.AskingAi, model.State);
        Assert.Equal(QuickRunPrimaryAction.Run, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.True(model.ShowAnswerPanel);
        Assert.False(model.CanCopyAnswer);
        Assert.False(string.IsNullOrWhiteSpace(model.CopyAnswerTooltip));
        Assert.Contains("Local Model", model.StatusLine);
    }

    [Fact]
    public void AnswerError_ShowsCautionStatusAndDisablesCopy()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            HasAnswer = true,
            AnswerSucceeded = false,
            AnswerErrorMessage = "The provider timed out."
        });

        Assert.Equal(QuickRunState.AnswerError, model.State);
        Assert.Equal(QuickRunPrimaryAction.ClearSearch, model.PrimaryAction);
        Assert.True(model.IsCautionStatus);
        Assert.True(model.ShowAnswerPanel);
        Assert.False(model.CanCopyAnswer);
        Assert.Equal("The provider timed out.", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.CopyAnswerTooltip));
    }

    [Fact]
    public void AnswerError_WithoutMessage_UsesFallbackStatus()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            HasAnswer = true,
            AnswerSucceeded = false,
            AnswerErrorMessage = "   "
        });

        Assert.Equal(QuickRunState.AnswerError, model.State);
        Assert.True(model.IsCautionStatus);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void AnswerReady_EnablesCopyAsPrimaryAction()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            HasAnswer = true,
            AnswerSucceeded = true
        });

        Assert.Equal(QuickRunState.AnswerReady, model.State);
        Assert.Equal(QuickRunPrimaryAction.CopyAnswer, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.True(model.ShowAnswerPanel);
        Assert.True(model.CanCopyAnswer);
        Assert.False(string.IsNullOrWhiteSpace(model.CopyAnswerTooltip));
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void LibraryEmpty_ShowsEmptyStateAndCreateShortcutAction()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            TotalLibraryCount = 0,
            ResultCount = 0,
            Query = ""
        });

        Assert.Equal(QuickRunState.LibraryEmpty, model.State);
        Assert.Equal(QuickRunPrimaryAction.CreateShortcut, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.False(model.ShowResults);
        Assert.True(model.ShowEmptyState);
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyStateActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyStateActionTooltip));
        Assert.False(model.CanCopyAnswer);
    }

    [Fact]
    public void NoMatches_WithQuery_NamesQueryAndOffersClearSearch()
    {
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            TotalLibraryCount = 5,
            ResultCount = 0,
            Query = "nonexistent"
        });

        Assert.Equal(QuickRunState.NoMatches, model.State);
        Assert.Equal(QuickRunPrimaryAction.ClearSearch, model.PrimaryAction);
        Assert.False(model.ShowResults);
        Assert.True(model.ShowEmptyState);
        Assert.Contains("nonexistent", model.StatusLine);
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyStateActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyStateActionTooltip));
    }

    [Fact]
    public void PresetReady_ShowsTruncatedChipAndPresetHints()
    {
        var longPreset = "This is a very long selected text snippet\nwith a newline";
        var model = QuickRunStateModel.Evaluate(BaseInput() with
        {
            PresetText = longPreset,
            ResultCount = 4
        });

        Assert.Equal(QuickRunState.PresetReady, model.State);
        Assert.Equal(QuickRunPrimaryAction.Run, model.PrimaryAction);
        Assert.True(model.ShowChip);
        Assert.Contains("…", model.ChipText);
        Assert.DoesNotContain("\n", model.ChipText);
        Assert.True(model.ShowResults);
        Assert.False(model.ShowEmptyState);
        Assert.Contains("4", model.StatusLine);
    }

    [Fact]
    public void Ready_SingularAndPluralCountsProduceDistinctStatusLines()
    {
        var single = QuickRunStateModel.Evaluate(BaseInput() with { ResultCount = 1 });
        var plural = QuickRunStateModel.Evaluate(BaseInput() with { ResultCount = 6 });

        Assert.Equal(QuickRunState.Ready, single.State);
        Assert.Equal(QuickRunState.Ready, plural.State);
        Assert.Equal(QuickRunPrimaryAction.Run, single.PrimaryAction);
        Assert.False(single.ShowChip);
        Assert.True(single.ShowResults);
        Assert.False(single.ShowEmptyState);
        Assert.NotEqual(single.StatusLine, plural.StatusLine);
        Assert.Contains("6", plural.StatusLine);
    }

    [Fact]
    public void EveryState_HasDistinctNonEmptyStatusLine()
    {
        var states = new[]
        {
            QuickRunStateModel.Evaluate(BaseInput() with { LockedShortcutTitle = "Resize" }),
            QuickRunStateModel.Evaluate(BaseInput() with { IsAskingAi = true, AiProviderName = "Host" }),
            QuickRunStateModel.Evaluate(BaseInput() with { HasAnswer = true, AnswerSucceeded = false }),
            QuickRunStateModel.Evaluate(BaseInput() with { HasAnswer = true, AnswerSucceeded = true }),
            QuickRunStateModel.Evaluate(BaseInput() with { TotalLibraryCount = 0, ResultCount = 0 }),
            QuickRunStateModel.Evaluate(BaseInput() with { TotalLibraryCount = 4, ResultCount = 0, Query = "zzz" }),
            QuickRunStateModel.Evaluate(BaseInput() with { PresetText = "hello", ResultCount = 2 }),
            QuickRunStateModel.Evaluate(BaseInput() with { ResultCount = 3 })
        };

        Assert.Equal(states.Length, states.Select(m => m.State).Distinct().Count());
        Assert.Equal(states.Length, states.Select(m => m.StatusLine).Distinct().Count());
        Assert.All(states, m => Assert.False(string.IsNullOrWhiteSpace(m.StatusLine)));
    }
}
