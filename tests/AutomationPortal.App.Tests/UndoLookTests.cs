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

    [Fact]
    public async Task A_record_that_cannot_be_read_is_not_called_a_run_without_changes()
    {
        const string runId = "0123456789abcdef0123456789abcdef";
        var none = await RunUndo.UndoWithoutAskingAsync(Paths, runId);
        new FileJournal(Paths).Append(runId, new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(Paths.TempRoot, "a.txt") });
        var file = Directory.EnumerateFiles(Paths.LocalRoot, "*" + runId + "*", SearchOption.AllDirectories).Single();
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var (_, message, done) = await RunUndo.UndoWithoutAskingAsync(Paths, runId);
            Assert.False(done);
            Assert.Equal(Strings.Get("RunUndo_CantRead"), message);
            Assert.NotEqual(none.Item2, message);
        }
    }
}
