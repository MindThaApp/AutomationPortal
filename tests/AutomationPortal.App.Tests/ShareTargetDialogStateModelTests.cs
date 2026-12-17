using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class ShareTargetDialogStateModelTests
{
    private static ShareItems EmptyItems() => new(Array.Empty<string>(), null, false);
    private static ShareItems FileItems(params string[] paths) => new(paths, null, false);
    private static ShareItems TextItems(string text) => new(Array.Empty<string>(), text, false);
    private static ShareItems LinkItems(string url) => new(Array.Empty<string>(), url, true);

    private static Shortcut FileShortcut(string name) => new() { Name = name, AcceptsInput = { ContentKind.File } };
    private static Shortcut TextShortcut(string name) => new() { Name = name, AcceptsInput = { ContentKind.Text } };
    private static Shortcut AnyShortcut(string name) => new() { Name = name, AcceptsInput = { ContentKind.Any } };
    private static Shortcut PlainShortcut(string name) => new() { Name = name };

    [Fact]
    public void Evaluate_ThrowsOnNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => ShareTargetDialogStateModel.Evaluate(null!));
        Assert.Throws<ArgumentNullException>(() => ShareTargetDialogStateModel.Evaluate(
            new ShareTargetDialogInput(null!, Array.Empty<Shortcut>())));
        Assert.Throws<ArgumentNullException>(() => ShareTargetDialogStateModel.Evaluate(
            new ShareTargetDialogInput(EmptyItems(), null!)));
        Assert.Throws<ArgumentNullException>(() => ShareTargetDialogStateModel.Describe(null!));
    }

    [Fact]
    public void Describe_ReturnsEmptyForEmptyItems()
    {
        Assert.Equal(string.Empty, ShareTargetDialogStateModel.Describe(EmptyItems()));
    }

    [Fact]
    public void Describe_FormatsFilesAndMoreCount()
    {
        var two = ShareTargetDialogStateModel.Describe(FileItems(@"C:\Docs\a.pdf", @"C:\Docs\b.pdf"));
        Assert.Contains("a.pdf, b.pdf", two);

        var six = ShareTargetDialogStateModel.Describe(FileItems(
            @"C:\Docs\1.txt", @"C:\Docs\2.txt", @"C:\Docs\3.txt", @"C:\Docs\4.txt", @"C:\Docs\5.txt", @"C:\Docs\6.txt"));
        Assert.Contains("1.txt, 2.txt, 3.txt, 4.txt", six);
        Assert.Contains("2", six);
        Assert.DoesNotContain("5.txt", six);
    }

    [Fact]
    public void Describe_FormatsTextAndTruncatesLongContent()
    {
        var multiline = ShareTargetDialogStateModel.Describe(TextItems("hello\r\nworld"));
        Assert.Contains("hello  world", multiline);

        var longText = new string('x', 100);
        var truncated = ShareTargetDialogStateModel.Describe(TextItems(longText));
        Assert.Contains(new string('x', 80) + "…", truncated);
    }

    [Fact]
    public void Describe_FormatsLinkDistinctlyFromText()
    {
        var link = ShareTargetDialogStateModel.Describe(LinkItems("https://example.com"));
        var text = ShareTargetDialogStateModel.Describe(TextItems("https://example.com"));
        Assert.Contains("https://example.com", link);
        Assert.NotEqual(text, link);
    }

    [Fact]
    public void NoSharedContent_HidesListAndPrimaryButton()
    {
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            EmptyItems(),
            new[] { AnyShortcut("Quick Note") },
            SelectedShortcut: null));

        Assert.Equal(ShareTargetDialogState.NoSharedContent, state.State);
        Assert.Equal(ShareTargetPrimaryAction.Close, state.PrimaryAction);
        Assert.False(state.ShowShortcutList);
        Assert.True(state.ShowEmptyMessage);
        Assert.False(string.IsNullOrWhiteSpace(state.EmptyMessage));
        Assert.False(state.ShowPrimaryButton);
        Assert.Null(state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.Null(state.SharedSummaryText);
        Assert.Empty(state.Rows);
    }

    [Fact]
    public void NoShortcuts_ShowsEmptyMessageAndHidesPrimaryButton()
    {
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            FileItems(@"C:\Docs\report.pdf"),
            Array.Empty<Shortcut>()));

        Assert.Equal(ShareTargetDialogState.NoShortcuts, state.State);
        Assert.Equal(ShareTargetPrimaryAction.Close, state.PrimaryAction);
        Assert.False(state.ShowShortcutList);
        Assert.True(state.ShowEmptyMessage);
        Assert.Equal(Strings.Get("Share_NoShortcuts"), state.EmptyMessage);
        Assert.Equal(Strings.Get("Share_NoShortcuts"), state.StatusLine);
        Assert.False(state.ShowPrimaryButton);
        Assert.Null(state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.Contains("report.pdf", state.SharedSummaryText);
        Assert.Empty(state.Rows);
    }

    [Fact]
    public void NoSelection_ShowsListWithPrimaryButtonDisabled()
    {
        var shortcuts = new[] { FileShortcut("Archive"), PlainShortcut("Other") };
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            FileItems(@"C:\Docs\report.pdf"),
            shortcuts,
            SelectedShortcut: null));

        Assert.Equal(ShareTargetDialogState.NoSelection, state.State);
        Assert.Equal(ShareTargetPrimaryAction.None, state.PrimaryAction);
        Assert.True(state.ShowShortcutList);
        Assert.False(state.ShowEmptyMessage);
        Assert.True(state.ShowPrimaryButton);
        Assert.Equal(Strings.Get("Share_Run"), state.PrimaryButtonText);
        Assert.False(state.CanRunShortcut);
        Assert.Null(state.SelectedShortcut);
        Assert.Equal(2, state.Rows.Count);
        Assert.Equal(1, state.GoodFitCount);
    }

    [Fact]
    public void UnknownSelectedShortcut_TreatedAsNoSelection()
    {
        var listed = FileShortcut("Listed");
        var unlisted = FileShortcut("Unlisted");
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            FileItems(@"C:\Docs\report.pdf"),
            new[] { listed },
            SelectedShortcut: unlisted));

        Assert.Equal(ShareTargetDialogState.NoSelection, state.State);
        Assert.Null(state.SelectedShortcut);
        Assert.False(state.CanRunShortcut);
    }

    [Fact]
    public void ReadyToRunGoodFit_EnablesRunAndMarksGoodFitBadge()
    {
        var fit = FileShortcut("Resize Image");
        var plain = PlainShortcut("Unrelated");
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            FileItems(@"C:\Photos\pic.png"),
            new[] { plain, fit },
            SelectedShortcut: fit));

        Assert.Equal(ShareTargetDialogState.ReadyToRunGoodFit, state.State);
        Assert.Equal(ShareTargetPrimaryAction.RunShortcut, state.PrimaryAction);
        Assert.True(state.ShowShortcutList);
        Assert.True(state.ShowPrimaryButton);
        Assert.True(state.CanRunShortcut);
        Assert.Same(fit, state.SelectedShortcut);
        Assert.Equal(1, state.GoodFitCount);
        Assert.Equal("Resize Image", state.Rows[0].Name);
        Assert.True(state.Rows[0].IsGoodFit);
        Assert.NotNull(state.Rows[0].BadgeText);
        Assert.Equal("Unrelated", state.Rows[1].Name);
        Assert.False(state.Rows[1].IsGoodFit);
        Assert.Null(state.Rows[1].BadgeText);
    }

    [Fact]
    public void ReadyToRun_NonFitShortcutIsStillRunnable()
    {
        var fit = TextShortcut("Save Note");
        var plain = PlainShortcut("Manual Tool");
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            TextItems("hello"),
            new[] { fit, plain },
            SelectedShortcut: plain));

        Assert.Equal(ShareTargetDialogState.ReadyToRun, state.State);
        Assert.Equal(ShareTargetPrimaryAction.RunShortcut, state.PrimaryAction);
        Assert.True(state.ShowPrimaryButton);
        Assert.True(state.CanRunShortcut);
        Assert.Same(plain, state.SelectedShortcut);
        Assert.Contains("Manual Tool", state.StatusLine);
    }

    [Fact]
    public void EveryState_HasDistinctNonEmptyStatusLine()
    {
        var fit = FileShortcut("Archive");
        var plain = PlainShortcut("Other");
        var items = FileItems(@"C:\Docs\a.pdf");

        var states = new[]
        {
            ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(EmptyItems(), new[] { fit })),
            ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, Array.Empty<Shortcut>())),
            ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, new[] { fit, plain }, null)),
            ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, new[] { fit, plain }, fit)),
            ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, new[] { fit, plain }, plain)),
        };

        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.StatusLine)));
        Assert.Equal(states.Length, states.Select(s => s.State).Distinct().Count());
        Assert.Equal(states.Length, states.Select(s => s.StatusLine).Distinct().Count());
    }
}
