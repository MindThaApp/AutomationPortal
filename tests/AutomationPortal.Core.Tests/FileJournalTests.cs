using System.Security.Cryptography;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class FileJournalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private readonly string _journalDir;
    private readonly string _workDir;
    private readonly FileJournal _journal;

    public FileJournalTests()
    {
        _journalDir = Path.Combine(_root, "journal");
        _workDir = Path.Combine(_root, "work");
        Directory.CreateDirectory(_workDir);
        _journal = new FileJournal(_journalDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private string WriteFile(string relativePath, string content, DateTime? lastWriteUtc = null)
    {
        var full = Path.Combine(_workDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        if (lastWriteUtc is { } dt) File.SetLastWriteTimeUtc(full, dt);
        return full;
    }

    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("run.1")]
    [InlineData("run 1")]
    [InlineData("a/b")]
    public void InvalidRunId_IsRejected(string runId)
    {
        Assert.False(_journal.Has(runId));
        Assert.False(_journal.IsUndoing(runId));
        Assert.Throws<ArgumentException>(() => _journal.Append(runId, new FileChange { Kind = FileChangeKind.Created, Path = "x" }));
    }

    [Fact]
    public void RunIdLongerThan64Chars_IsRejected()
    {
        var tooLong = new string('a', 65);
        Assert.False(_journal.Has(tooLong));
        Assert.Throws<ArgumentException>(() => _journal.Start(tooLong, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Start_CreatesJournalOnceWithoutOverwriting()
    {
        var file = Path.Combine(_journalDir, "run-1.jsonl");
        _journal.Start("run-1", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        Assert.True(_journal.Has("run-1"));
        var original = File.ReadAllText(file);

        _journal.Start("run-1", new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void AppendSealMarkUndoneAndRead_RoundTripChangesAndSkipCorruptLines()
    {
        var target = WriteFile("doc.txt", "hello");
        var moved = Path.Combine(_workDir, "moved.txt");
        var fp1 = FileFingerprint.Of(target)!;
        var fp2 = fp1 with { Length = 99 };
        var when = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        _journal.Append("run-rt", new FileChange { Kind = FileChangeKind.Created, Path = target, At = when });
        _journal.Append("run-rt", new FileChange { Kind = FileChangeKind.Moved, Path = moved, From = target, At = when });
        // Simulate a truncated line without a trailing newline.
        var file = Path.Combine(_journalDir, "run-rt.jsonl");
        File.AppendAllText(file, "{\"change\":{\"kind\":\"Created\",\"path\":\"cut");

        _journal.Seal("run-rt", new[] { fp1, fp2 });
        _journal.MarkUndone("run-rt", when.AddMinutes(5));

        var read = _journal.Read("run-rt");
        Assert.NotNull(read);
        Assert.Equal("run-rt", read!.RunId);
        Assert.Equal(2, read.Changes.Count);
        Assert.Equal(FileChangeKind.Created, read.Changes[0].Kind);
        Assert.Equal(FileChangeKind.Moved, read.Changes[1].Kind);
        Assert.NotNull(read.Final);
        Assert.Equal(99, read.Final![target].Length);
        Assert.Equal(when.AddMinutes(5), read.UndoneAt);
    }

    [Fact]
    public void Read_ReturnsNullWhenMissing()
    {
        Assert.Null(_journal.Read("missing-run"));
    }

    [Fact]
    public void KeepBackupWithHash_CreatesJournalPreservesTimestampAndVerifiesSha256()
    {
        var stamp = new DateTime(2026, 5, 10, 8, 30, 0, DateTimeKind.Utc);
        var source = WriteFile("source.txt", "important data", stamp);
        var expectedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));

        var kept = _journal.KeepBackupWithHash("run-bak", source);
        Assert.NotNull(kept);
        Assert.True(_journal.Has("run-bak"));
        Assert.True(File.Exists(kept!.Value.Path));
        Assert.Equal("important data", File.ReadAllText(kept.Value.Path));
        Assert.Equal(expectedHash, kept.Value.Sha256, ignoreCase: true);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(kept.Value.Path));

        // Second backup of the same file creates a distinct copy without overwriting the first.
        var kept2 = _journal.KeepBackupWithHash("run-bak", source);
        Assert.NotNull(kept2);
        Assert.NotEqual(kept.Value.Path, kept2!.Value.Path);
        Assert.True(File.Exists(kept.Value.Path));
        Assert.True(File.Exists(kept2.Value.Path));
    }

    [Fact]
    public void KeepBackup_ReturnsNullForMissingFile()
    {
        Assert.Null(_journal.KeepBackup("run-nobak", Path.Combine(_workDir, "nope.txt")));
    }

    [Fact]
    public void BeginUndoAndEndUndo_EnforceExclusiveClaimAndCompletion()
    {
        _journal.Append("run-undo", new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(_workDir, "a.txt") });

        Assert.NotNull(_journal.BeginUndo("no-such-run"));

        Assert.Null(_journal.BeginUndo("run-undo"));
        Assert.True(_journal.IsUndoing("run-undo"));
        Assert.NotNull(_journal.BeginUndo("run-undo"));

        // Releasing without finishing allows another attempt.
        _journal.EndUndo("run-undo", finished: false);
        Assert.False(_journal.IsUndoing("run-undo"));

        Assert.Null(_journal.BeginUndo("run-undo"));
        _journal.EndUndo("run-undo", finished: true);
        Assert.False(_journal.IsUndoing("run-undo"));

        // Once finished, the run cannot be undone again.
        Assert.NotNull(_journal.BeginUndo("run-undo"));
        Assert.NotNull(_journal.Read("run-undo")!.UndoneAt);
    }

    [Fact]
    public void NoteNewPlace_UpdatesUnfinishedInactiveJournalAndPreservesWriteTime()
    {
        var original = Path.Combine(_workDir, "file.txt");
        var temp = Path.Combine(_workDir, "file.tmp");
        var renamed = Path.Combine(_workDir, "file-moved.txt");
        var otherFolder = Path.Combine(_workDir, "other", "file.txt");
        var written = new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);

        _journal.Append("run-np", new FileChange { Kind = FileChangeKind.RecycleUnfinished, Path = temp, From = original });
        var file = Path.Combine(_journalDir, "run-np.jsonl");
        File.SetLastWriteTimeUtc(file, written);

        // Moving to another folder is ignored.
        _journal.NoteNewPlace(temp, otherFolder);
        Assert.Equal(temp, _journal.Read("run-np")!.Changes.Single().Path);

        // Moving within the same folder updates the path and keeps the journal timestamp.
        _journal.NoteNewPlace(temp, renamed);
        Assert.Equal(renamed, _journal.Read("run-np")!.Changes.Single().Path);
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));

        // Moving back to its original From name removes the change (nothing left to undo).
        _journal.NoteNewPlace(renamed, original);
        Assert.Empty(_journal.Read("run-np")!.Changes);
    }

    [Fact]
    public void NoteNewPlace_IgnoresFinishedJournalAndActiveRun()
    {
        var original = Path.Combine(_workDir, "a.txt");
        var temp = Path.Combine(_workDir, "a.tmp");
        var renamed = Path.Combine(_workDir, "a-new.txt");

        _journal.Append("run-done", new FileChange { Kind = FileChangeKind.Renamed, Path = temp, From = original });
        _journal.Seal("run-done", new[] { new FileFingerprint { Path = temp, Length = 1 } });
        _journal.NoteNewPlace(temp, renamed);
        Assert.Equal(temp, _journal.Read("run-done")!.Changes.Single().Path);

        _journal.RunStarted("run-active");
        try
        {
            _journal.Append("run-active", new FileChange { Kind = FileChangeKind.Renamed, Path = temp, From = original });
            _journal.NoteNewPlace(temp, renamed);
            Assert.Equal(temp, _journal.Read("run-active")!.Changes.Single().Path);
        }
        finally
        {
            _journal.RunEnded("run-active");
        }
    }

    [Fact]
    public void Purge_RemovesExpiredJournalAndBackupOnlyAfterConfirmation()
    {
        var now = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        var oldTime = now.UtcDateTime.AddDays(-10);
        var recentTime = now.UtcDateTime.AddHours(-2);

        _journal.Append("old-run", new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(_workDir, "old.txt") });
        var oldFile = Path.Combine(_journalDir, "old-run.jsonl");
        var oldBackup = Directory.CreateDirectory(_journal.BackupFolderFor("old-run"));
        File.WriteAllText(Path.Combine(oldBackup.FullName, "copy.txt"), "data");
        File.SetLastWriteTimeUtc(oldFile, oldTime);
        Directory.SetLastWriteTimeUtc(oldBackup.FullName, oldTime);

        _journal.Append("recent-run", new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(_workDir, "new.txt") });
        File.SetLastWriteTimeUtc(Path.Combine(_journalDir, "recent-run.jsonl"), recentTime);

        // First purge marks old-run as expired without deleting it.
        Assert.Equal(0, _journal.Purge(now));
        Assert.True(File.Exists(oldFile));
        Assert.True(Directory.Exists(oldBackup.FullName));

        // Too soon: still kept.
        Assert.Equal(0, _journal.Purge(now.AddHours(23)));
        Assert.True(File.Exists(oldFile));

        // After confirmation window: expired journal and its backup folder are deleted; recent run stays.
        Assert.Equal(1, _journal.Purge(now.AddHours(24)));
        Assert.False(File.Exists(oldFile));
        Assert.False(Directory.Exists(oldBackup.FullName));
        Assert.True(_journal.Has("recent-run"));
    }

    [Fact]
    public void Purge_NeverRemovesActiveExpiredRun()
    {
        var now = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        var oldTime = now.UtcDateTime.AddDays(-10);

        _journal.RunStarted("active-old");
        try
        {
            _journal.Append("active-old", new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(_workDir, "x.txt") });
            File.SetLastWriteTimeUtc(Path.Combine(_journalDir, "active-old.jsonl"), oldTime);

            Assert.Equal(0, _journal.Purge(now));
            Assert.Equal(0, _journal.Purge(now.AddDays(2)));
            Assert.True(_journal.Has("active-old"));
        }
        finally
        {
            _journal.RunEnded("active-old");
        }
    }

    [Fact]
    public void Purge_RemovesJournalsBeyondKeepRunsAfterConfirmation()
    {
        var now = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < FileJournal.KeepRuns + 2; i++)
        {
            var id = $"run-{i:D2}";
            _journal.Append(id, new FileChange { Kind = FileChangeKind.Created, Path = Path.Combine(_workDir, $"{id}.txt") });
            // All younger than KeepFor (7 days), older than PurgeConfirmAfter (24h).
            File.SetLastWriteTimeUtc(Path.Combine(_journalDir, $"{id}.jsonl"), now.UtcDateTime.AddDays(-2).AddMinutes(i));
        }

        Assert.Equal(0, _journal.Purge(now));
        Assert.Equal(2, _journal.Purge(now.AddHours(25)));
        Assert.False(_journal.Has("run-00"));
        Assert.False(_journal.Has("run-01"));
        Assert.True(_journal.Has("run-02"));
    }

    [Fact]
    public void RunFileJournal_TracksOperationsReusesBackupIgnoresRootAndSeals()
    {
        var ignoreRoot = Path.Combine(_root, "temp");
        var recorded = new List<FileChange>();
        var now = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
        var run = new RunFileJournal(_journal, "rj-1", ignoreRoot, () => now, c => recorded.Add(c));

        var ignored = Path.Combine(ignoreRoot, "scratch.txt");
        run.Created(ignored);
        Assert.False(run.HasChanges);
        Assert.Empty(recorded);

        var fileA = WriteFile("a.txt", "before");
        var fileB = Path.Combine(_workDir, "b.txt");
        var fileC = Path.Combine(_workDir, "c.txt");
        var movedNow = WriteFile("c-final.txt", "final");

        var backup1 = run.BackUp(fileA);
        Assert.NotNull(backup1);
        File.WriteAllText(fileA, "after");
        var backup2 = run.BackUp(fileA);
        Assert.Equal(backup1, backup2);

        run.Replaced(fileA, backup1);
        Assert.True(run.Recorded(fileA));
        Assert.False(run.Recorded(fileB));
        Assert.NotNull(recorded.Last().BackupSha256);

        run.Moved(fileA, fileB);
        Assert.Equal(fileB, run.FindMovedTarget(fileA));

        run.MoveLeftSource(fileA, fileB, "   ");
        Assert.Null(run.FindMoveLeftSource(fileA));
        run.MoveLeftSource(fileA, fileB, "ABCD1234");
        Assert.Equal((fileB, "ABCD1234"), run.FindMoveLeftSource(fileA));

        run.Deleted(fileB);
        Assert.True(run.WasDeleted(fileB));

        run.Renamed(fileA, fileC);
        run.NowAt(fileC, movedNow);
        run.Seal();

        var stored = _journal.Read("rj-1");
        Assert.NotNull(stored);
        Assert.NotNull(stored!.Final);
        Assert.True(stored.Final!.ContainsKey(fileC));
        Assert.Equal(new FileInfo(movedNow).Length, stored.Final[fileC].Length);
    }

    [Fact]
    public void RunFileJournal_SealWithNoChangesWritesNoFile()
    {
        var run = new RunFileJournal(_journal, "rj-empty", now: () => DateTimeOffset.UtcNow);
        run.Seal();
        Assert.False(_journal.Has("rj-empty"));
    }

    [Fact]
    public void FileFingerprint_DetectsFileAndFolderChanges()
    {
        Assert.Null(FileFingerprint.Of(Path.Combine(_workDir, "missing.bin")));

        var file = WriteFile("fp.txt", "abc");
        var fp = FileFingerprint.Of(file)!;
        Assert.False(fp.IsFolder);
        Assert.Equal(1, fp.Files);
        Assert.True(fp.Matches(file));

        File.WriteAllText(file, "xyz");
        Assert.False(fp.Matches(file));

        var folder = Path.Combine(_workDir, "dir");
        WriteFile(Path.Combine("dir", "one.txt"), "1");
        WriteFile(Path.Combine("dir", "sub", "two.txt"), "22");
        var dirFp = FileFingerprint.Of(folder)!;
        Assert.True(dirFp.IsFolder);
        Assert.Equal(2, dirFp.Files);
        Assert.Equal(3, dirFp.Length);
        Assert.True(dirFp.Matches(folder));

        WriteFile(Path.Combine("dir", "three.txt"), "333");
        Assert.False(dirFp.Matches(folder));
    }
}
