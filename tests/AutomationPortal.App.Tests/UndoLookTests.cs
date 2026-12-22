using System.Globalization;
using System.IO;
using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Whether an undo worked comes from what was put back, never from the title text: in every language a fully successful
/// undo shows the "done" look. Everything stays under %TEMP%.
/// </summary>
public class UndoLookTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "undolook-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public void Dispose()
    {
        // Only the folder this test made under %TEMP%.
        try { if (_root.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) Directory.Delete(_root, true); } catch { }
    }

    private static T InLanguage<T>(string culture, Func<T> f)
    {
        var old = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try { return f(); }
        finally { CultureInfo.CurrentUICulture = old; }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de")]
    [InlineData("ja")]
    public void A_report_says_it_worked_in_every_language(string culture)
    {
        var plan = FileUndo.Plan(new JournaledRun { RunId = "r1", Changes = new[] { new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\a.txt", Path = @"C:\out\a.txt" } } }, _ => true);
        var all = InLanguage(culture, () => RunResultText.UndoReport(new[] { new UndoOutcome(plan[0], true, null) }));
        var none = InLanguage(culture, () => RunResultText.UndoReport(new[] { new UndoOutcome(plan[0], false, "gone") }));
        Assert.True(all.Done);
        Assert.False(none.Done);
    }

    [Fact]
    public void Undo_success_never_shows_as_a_problem_in_any_shipped_language()
    {
        var one = FileUndo.Plan(new JournaledRun { RunId = "r1", Changes = new[] { new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\a.txt", Path = @"C:\out\a.txt" } } }, _ => true);
        var two = FileUndo.Plan(new JournaledRun
        {
            RunId = "r2",
            Changes = new[]
            {
                new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\a.txt", Path = @"C:\out\a.txt" },
                new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\b.txt", Path = @"C:\out\b.txt" },
            },
        }, _ => true);
        foreach (var culture in LocalizationParityTests.Languages.Prepend("en"))
        {
            var single = InLanguage(culture, () => RunResultText.UndoReport(new[] { new UndoOutcome(one[0], true, null) }));
            var multi = InLanguage(culture, () => RunResultText.UndoReport(new[] { new UndoOutcome(two[0], true, null), new UndoOutcome(two[1], true, null) }));
            Assert.True(single.Done, culture);
            Assert.True(multi.Done, culture);
            Assert.False(string.IsNullOrWhiteSpace(single.Title), culture);
            Assert.False(string.IsNullOrWhiteSpace(multi.Message), culture);
        }
    }

    [Fact]
    public async Task A_one_click_undo_in_German_that_puts_everything_back_is_done()
    {
        var inDir = Directory.CreateDirectory(Path.Combine(_root, "in")).FullName;
        var outDir = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;
        var moved = Path.Combine(outDir, "a.txt");
        File.WriteAllText(moved, "a");
        var store = new FileJournal(Paths);
        const string runId = "run-undo-look";
        store.Start(runId, DateTimeOffset.Now);
        store.Append(runId, new FileChange { Kind = FileChangeKind.Moved, From = Path.Combine(inDir, "a.txt"), Path = moved, At = DateTimeOffset.Now });
        store.Seal(runId, new[] { FileFingerprint.Of(moved)! });

        var old = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("de");
        try
        {
            var (title, _, done) = await RunUndo.UndoWithoutAskingAsync(Paths, runId);
            Assert.NotEqual("Undone", title);
            Assert.True(done);
        }
        finally { CultureInfo.CurrentUICulture = old; }
        Assert.True(File.Exists(Path.Combine(inDir, "a.txt")));
    }
}
