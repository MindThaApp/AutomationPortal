using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

public sealed class RetrySafetyTests : IDisposable
{
    private readonly string _root;
    private readonly string _srcDir;
    private readonly string _dstDir;
    private readonly string _journalDir;

    public RetrySafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ap-retry-test-" + Guid.NewGuid().ToString("N"));
        _srcDir = Path.Combine(_root, "src");
        _dstDir = Path.Combine(_root, "dst");
        _journalDir = Path.Combine(_root, "journal");
        Directory.CreateDirectory(_srcDir);
        Directory.CreateDirectory(_dstDir);
        Directory.CreateDirectory(_journalDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private RunFileJournal NewJournal() => new(new FileJournal(_journalDir), "run-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void RetriedMove_WhenJournalRecordedMoveToDestination_ReturnsExactRecordedTarget()
    {
        var src = Path.Combine(_srcDir, "report.txt");
        var movedTarget = Path.Combine(_dstDir, "report (2).txt");
        File.WriteAllText(movedTarget, "final-content");

        var journal = NewJournal();
        journal.Moved(src, movedTarget);

        var result = Transfer.Run([src], _dstDir, "", ConflictMode.KeepBoth, move: true, journal: journal, isRetry: true);

        Assert.Single(result.Paths);
        Assert.Equal(movedTarget, result.Paths[0]);
        Assert.Equal("final-content", File.ReadAllText(movedTarget));
    }

    [Fact]
    public void RetriedMove_WithSubfolderTemplate_ReturnsRecordedSubfolderTarget()
    {
        var src = Path.Combine(_srcDir, "invoice.pdf");
        var subDir = Path.Combine(_dstDir, "2026");
        Directory.CreateDirectory(subDir);
        var movedTarget = Path.Combine(subDir, "invoice.pdf");
        File.WriteAllText(movedTarget, "pdf-bytes");

        var journal = NewJournal();
        journal.Moved(src, movedTarget);

        var result = Transfer.Run([src], _dstDir, "2026", ConflictMode.KeepBoth, move: true, journal: journal, isRetry: true);

        Assert.Single(result.Paths);
        Assert.Equal(movedTarget, result.Paths[0]);
    }

    [Fact]
    public void RetriedMove_WhenUnrelatedFileWithSameNameExistsAndNotInJournal_ThrowsMissing()
    {
        var missingSrc = Path.Combine(_srcDir, "report.txt");
        var unrelatedDst = Path.Combine(_dstDir, "report.txt");
        File.WriteAllText(unrelatedDst, "older-unrelated-file");

        var journal = NewJournal();

        Assert.Throws<ActionException>(() =>
            Transfer.Run([missingSrc], _dstDir, "", ConflictMode.KeepBoth, move: true, journal: journal, isRetry: true));
    }

    [Fact]
    public void RetriedMove_HonorsConflictModeSkip()
    {
        var src = Path.Combine(_srcDir, "note.txt");
        var existingDst = Path.Combine(_dstDir, "note.txt");
        File.WriteAllText(src, "new");
        File.WriteAllText(existingDst, "existing");

        var result = Transfer.Run([src], _dstDir, "", ConflictMode.Skip, move: true, journal: NewJournal(), isRetry: true);

        Assert.Empty(result.Paths);
        Assert.Equal(1, result.Skipped);
        Assert.True(File.Exists(src));
        Assert.Equal("existing", File.ReadAllText(existingDst));
    }

    [Fact]
    public void RetriedMove_HonorsConflictModeKeepBoth()
    {
        var src = Path.Combine(_srcDir, "note.txt");
        var existingDst = Path.Combine(_dstDir, "note.txt");
        File.WriteAllText(src, "new");
        File.WriteAllText(existingDst, "existing");

        var result = Transfer.Run([src], _dstDir, "", ConflictMode.KeepBoth, move: true, journal: NewJournal(), isRetry: true);

        Assert.Single(result.Paths);
        Assert.NotEqual(existingDst, result.Paths[0]);
        Assert.Equal("existing", File.ReadAllText(existingDst));
        Assert.Equal("new", File.ReadAllText(result.Paths[0]));
    }

    [Fact]
    public void RetriedMove_HonorsConflictModeReplace()
    {
        var src = Path.Combine(_srcDir, "note.txt");
        var existingDst = Path.Combine(_dstDir, "note.txt");
        File.WriteAllText(src, "replacement");
        File.WriteAllText(existingDst, "old-content");

        var result = Transfer.Run([src], _dstDir, "", ConflictMode.Replace, move: true, journal: NewJournal(), isRetry: true);

        Assert.Single(result.Paths);
        Assert.Equal(existingDst, result.Paths[0]);
        Assert.Equal("replacement", File.ReadAllText(existingDst));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public void RetriedMove_AfterCrossDriveCopyWhereSourceDeleteFailed_DoesNotDuplicateWithKeepBoth()
    {
        var src = Path.Combine(_srcDir, "archive.bin");
        var alreadyCopied = Path.Combine(_dstDir, "archive.bin");
        File.WriteAllText(src, "verified-payload");
        File.WriteAllText(alreadyCopied, "verified-payload");

        var journal = NewJournal();
        journal.Copied(src, alreadyCopied);

        var result = Transfer.Run([src], _dstDir, "", ConflictMode.KeepBoth, move: true, journal: journal, isRetry: true);

        Assert.Single(result.Paths);
        Assert.Equal(alreadyCopied, result.Paths[0]);
        Assert.Single(Directory.GetFiles(_dstDir));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public async Task RetriedDelete_WhenJournalRecordedDeletion_IsIdempotentAndTouchesNothingElse()
    {
        var goneFile = Path.Combine(_srcDir, "already-gone.txt");
        var survivor = Path.Combine(_srcDir, "keep-me.txt");
        File.WriteAllText(survivor, "safe");

        var action = new DeleteFilesAction();
        var step = ActionInstance.Create("file.delete", ("permanently", true));

        var scope = new RunScope(
            shortcutId: Guid.NewGuid(),
            shortcutName: "RetryTest",
            shortcutInput: ContentValue.Empty,
            services: new AutomationPortalServices(),
            options: new RunOptions());
        scope.Journal.Deleted(goneFile);
        var ctx = new ActionContext(scope, step, action.Descriptor, ContentValue.Files(new[] { goneFile }), attempt: 2);

        Assert.True(ctx.IsRetry);
        await action.RunAsync(ctx);

        Assert.True(File.Exists(survivor));
        Assert.Equal("safe", File.ReadAllText(survivor));
    }

    [Fact]
    public async Task RetriedDelete_WhenFileMissingAndNotInJournal_ThrowsMissing()
    {
        var neverDeleted = Path.Combine(_srcDir, "never-existed.txt");
        var action = new DeleteFilesAction();
        var step = ActionInstance.Create("file.delete", ("permanently", true));

        var scope = new RunScope(
            shortcutId: Guid.NewGuid(),
            shortcutName: "RetryTest",
            shortcutInput: ContentValue.Empty,
            services: new AutomationPortalServices(),
            options: new RunOptions());
        var ctx = new ActionContext(scope, step, action.Descriptor, ContentValue.Files(new[] { neverDeleted }), attempt: 2);

        await Assert.ThrowsAsync<ActionException>(() => action.RunAsync(ctx));
    }
}
