using AutomationPortal.Editor.Logic;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class EditorStartChoicesTests
{
    [Fact]
    public void New_shortcut_with_ai_and_recorder_offers_blank_describe_and_record()
    {
        var choices = EditorStartChoices.GetChoices(isNew: true, startedBlank: false, canDescribeWithAi: true, canRecord: true);
        Assert.Equal(new[] { EmptyStartChoice.StartBlank, EmptyStartChoice.DescribeIt, EmptyStartChoice.RecordShortcut }, choices);
    }

    [Fact]
    public void New_shortcut_without_ai_offers_search_actions_and_record()
    {
        var choices = EditorStartChoices.GetChoices(isNew: true, startedBlank: false, canDescribeWithAi: false, canRecord: true);
        Assert.Equal(new[] { EmptyStartChoice.SearchActions, EmptyStartChoice.RecordShortcut }, choices);
    }

    [Fact]
    public void Started_blank_falls_back_to_search_actions_and_record()
    {
        var choices = EditorStartChoices.GetChoices(isNew: true, startedBlank: true, canDescribeWithAi: true, canRecord: true);
        Assert.Equal(new[] { EmptyStartChoice.SearchActions, EmptyStartChoice.RecordShortcut }, choices);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    public void Recorder_option_is_omitted_when_host_cannot_record(bool isNew, bool startedBlank, bool canDescribeWithAi)
    {
        var choices = EditorStartChoices.GetChoices(isNew, startedBlank, canDescribeWithAi, canRecord: false);
        Assert.DoesNotContain(EmptyStartChoice.RecordShortcut, choices);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Ai_hint_shows_only_for_new_shortcut_without_ai(bool isNew, bool canDescribeWithAi, bool expected)
        => Assert.Equal(expected, EditorStartChoices.ShouldShowAiHint(isNew, canDescribeWithAi));

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void Bottom_record_button_hides_while_empty_state_is_visible(bool isEmpty, bool canRecord, bool expected)
        => Assert.Equal(expected, EditorStartChoices.ShouldShowBottomRecordButton(isEmpty, canRecord));

    [Fact]
    public void Empty_state_record_strings_exist_in_english_resources()
    {
        Assert.Equal("Record a new shortcut", Strings.Get("ShortcutEditorWindow_RecordANewShortcut"));
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("ShortcutEditorWindow_RecordANewShortcut_Tip")));
    }
}
