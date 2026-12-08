namespace AutomationPortal.Editor.Logic;

/// <summary>Action buttons shown in the editor empty state when a shortcut has no steps yet.</summary>
public enum EmptyStartChoice
{
    StartBlank,
    SearchActions,
    DescribeIt,
    RecordShortcut,
}

/// <summary>Decides which empty-state start choices, AI hint, and bottom Record button appear for a shortcut.</summary>
public static class EditorStartChoices
{
    /// <summary>Returns the ordered empty-state action buttons for the given editor state.</summary>
    public static IReadOnlyList<EmptyStartChoice> GetChoices(bool isNew, bool startedBlank, bool canDescribeWithAi, bool canRecord)
    {
        var choices = new List<EmptyStartChoice>(3);
        if (isNew && !startedBlank && canDescribeWithAi)
        {
            choices.Add(EmptyStartChoice.StartBlank);
            choices.Add(EmptyStartChoice.DescribeIt);
            if (canRecord) choices.Add(EmptyStartChoice.RecordShortcut);
            return choices;
        }

        choices.Add(EmptyStartChoice.SearchActions);
        if (canRecord) choices.Add(EmptyStartChoice.RecordShortcut);
        return choices;
    }

    /// <summary>True when the inline "Set up AI in Settings" hint should appear below the empty-state buttons.</summary>
    public static bool ShouldShowAiHint(bool isNew, bool canDescribeWithAi) => isNew && !canDescribeWithAi;

    /// <summary>True when the bottom "Record what you do" button should appear below the step list.</summary>
    public static bool ShouldShowBottomRecordButton(bool isEmpty, bool canRecord) => !isEmpty && canRecord;
}
