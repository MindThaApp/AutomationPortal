using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

public class RetrySafetyTests
{
    private sealed class OnLogHook : IRunObserver
    {
        private readonly Action<string> _onLog;
        public OnLogHook(Action<string> onLog) => _onLog = onLog;
        public void OnStepStarted(string uid) { }
        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error) { }
        public void OnVariableSet(string name, ContentValue value) { }
        public void OnLog(string message) => _onLog(message);
    }

    private static TestHost CreateHost() => new TestHost().With(typeof(MoveFilesAction).Assembly);

    private static Shortcut Build(string name, params ActionInstance[] steps)
    {
        var sb = new ShortcutBuilder(name);
        foreach (var step in steps) sb.Add(step);
        return sb.Build();
    }

    [Fact]
    public async Task MoveRetry_WhenSourceAlreadyGoneAndDestinationMatches_SkipsCleanlyAsIdempotent()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var a = d.File("in/a.txt", "alpha-content");
        var b = d.File("in/b.txt", "beta-content");
        var dest = d.Folder("out");

        var lockB = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
                lockB.Dispose();
        });

        try
        {
            var shortcut = Build("MoveRetryBatch",
                ActionInstance.Create("file.move",
                    ("folder", ParamValue.File(dest)),
                    ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { a, b }),
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.Equal("alpha-content", File.ReadAllText(Path.Combine(dest, "a.txt")));
            Assert.Equal("beta-content", File.ReadAllText(Path.Combine(dest, "b.txt")));
            Assert.False(File.Exists(Path.Combine(dest, "a (2).txt")));
            Assert.Equal(new[] { Path.Combine(dest, "a.txt"), Path.Combine(dest, "b.txt") }, T.Paths(result.Output));
        }
        finally
        {
            lockB.Dispose();
        }
    }

    [Fact]
    public async Task MoveRetry_CrossDrive_WithPartialCopyAtDestination_UsesUniqueNameAndNeverOverwrites()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var report = d.File("in/report.txt", "complete report payload 1234567890");
        var second = d.File("in/second.txt", "second payload");
        var dest = d.Folder("out");
        var partialAtDest = Path.Combine(dest, "report.txt");
        File.WriteAllText(partialAtDest, "complete");

        var lockSecond = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
                lockSecond.Dispose();
        });

        Transfer.TestSameDrive.Value = (_, _) => false;
        try
        {
            var shortcut = Build("MoveRetryPartialAtDest",
                ActionInstance.Create("file.move",
                    ("folder", ParamValue.File(dest)),
                    ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { report, second }),
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.Equal("complete", File.ReadAllText(partialAtDest));
            Assert.Equal("complete report payload 1234567890", File.ReadAllText(Path.Combine(dest, "report (2).txt")));
            Assert.Equal("second payload", File.ReadAllText(Path.Combine(dest, "second.txt")));
            Assert.False(File.Exists(report));
            Assert.False(File.Exists(second));
            Assert.Empty(Directory.GetFiles(dest, "*.autoportal-new-*"));
        }
        finally
        {
            Transfer.TestSameDrive.Value = null;
            lockSecond.Dispose();
        }
    }

    [Fact]
    public async Task MoveRetry_CrossDrive_WithIncompleteStepStagingArtifact_ReplacesOnlyOwnStagingAndCompletesMove()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var src = d.File("in/movie.bin", "full-verified-payload-contents");
        var dest = d.Folder("out");
        var unrelated = d.File("out/unrelated.txt", "keep-user-file");
        const string runId = "retry-staging-partial";
        var step = ActionInstance.Create("file.move",
            ("folder", ParamValue.File(dest)),
            ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0);
        var token = TransferRetryContext.TokenFor(runId, step.Uid);
        var staging = Path.Combine(dest, $"movie.bin.autoportal-new-{token}-0");

        var lockSrc = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
            {
                lockSrc.Dispose();
                File.WriteAllText(staging, "partial");
            }
        });

        Transfer.TestSameDrive.Value = (_, _) => false;
        try
        {
            var shortcut = Build("MoveRetryIncompleteStaging", step);

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { src }),
                new RunOptions { Source = RunSource.Editor, RunId = runId, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(File.Exists(src));
            Assert.False(File.Exists(staging));
            Assert.Equal("full-verified-payload-contents", File.ReadAllText(Path.Combine(dest, "movie.bin")));
            Assert.Equal("keep-user-file", File.ReadAllText(unrelated));
        }
        finally
        {
            Transfer.TestSameDrive.Value = null;
            lockSrc.Dispose();
        }
    }

    [Fact]
    public async Task MoveRetry_CrossDrive_WithCompleteStepStagingArtifact_PromotesVerifiedStagingAndDeletesSource()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var src = d.File("in/clip.bin", "verified-staging-payload");
        var dest = d.Folder("out");
        const string runId = "retry-staging-complete";
        var step = ActionInstance.Create("file.move",
            ("folder", ParamValue.File(dest)),
            ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0);
        var token = TransferRetryContext.TokenFor(runId, step.Uid);
        var staging = Path.Combine(dest, $"clip.bin.autoportal-new-{token}-0");

        var lockSrc = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
            {
                lockSrc.Dispose();
                File.Copy(src, staging, overwrite: false);
            }
        });

        Transfer.TestSameDrive.Value = (_, _) => false;
        try
        {
            var shortcut = Build("MoveRetryCompleteStaging", step);

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { src }),
                new RunOptions { Source = RunSource.Editor, RunId = runId, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(File.Exists(src));
            Assert.False(File.Exists(staging));
            Assert.Equal("verified-staging-payload", File.ReadAllText(Path.Combine(dest, "clip.bin")));
        }
        finally
        {
            Transfer.TestSameDrive.Value = null;
            lockSrc.Dispose();
        }
    }

    [Fact]
    public async Task MoveRetry_WhenSourceNeverExisted_StillFails()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var missing = Path.Combine(d.Path, "in", "missing.txt");
        var dest = d.Folder("out");
        File.WriteAllText(Path.Combine(dest, "missing.txt"), "unrelated-user-file");

        var shortcut = Build("MoveRetryMissing",
            ActionInstance.Create("file.move",
                ("folder", ParamValue.File(dest)),
                ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

        var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { missing }),
            new RunOptions { Source = RunSource.Editor });

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("unrelated-user-file", File.ReadAllText(Path.Combine(dest, "missing.txt")));
    }

    [Fact]
    public async Task MoveRetry_FolderAlreadyMovedBeforeBatchFailure_SkipsCleanly()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var box = d.Folder("in/box");
        d.File("in/box/sub/note.txt", "inside-box");
        var b = d.File("in/b.txt", "beta");
        var dest = d.Folder("out");

        var lockB = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
                lockB.Dispose();
        });

        try
        {
            var shortcut = Build("MoveFolderRetry",
                ActionInstance.Create("file.move",
                    ("folder", ParamValue.File(dest)),
                    ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

            var input = ContentValue.FromItems(new ContentItem[] { new FolderItem(box), new FileItem(b) });
            var result = await host.Runner.RunAsync(shortcut, input,
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(Directory.Exists(box));
            Assert.False(File.Exists(b));
            Assert.Equal("inside-box", File.ReadAllText(Path.Combine(dest, "box", "sub", "note.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(dest, "b.txt")));
            Assert.False(Directory.Exists(Path.Combine(dest, "box (2)")));
        }
        finally
        {
            lockB.Dispose();
        }
    }

    [Fact]
    public async Task DeleteRetry_WhenSourceAlreadyGone_SkipsCleanlyAndLeavesSiblingsIntact()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var a = d.File("work/a.txt", "delete-a");
        var b = d.File("work/b.txt", "delete-b");
        var sibling = d.File("work/keep.txt", "stay-here");
        var siblingNested = d.File("work/keepdir/inside.txt", "stay-nested");

        var lockB = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
                lockB.Dispose();
        });

        try
        {
            var shortcut = Build("DeleteRetryBatch",
                ActionInstance.Create("file.delete",
                    ("permanently", true)).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { a, b }),
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.Equal("stay-here", File.ReadAllText(sibling));
            Assert.Equal("stay-nested", File.ReadAllText(siblingNested));
        }
        finally
        {
            lockB.Dispose();
        }
    }

    [Fact]
    public async Task DeleteRetry_SingleFileAlreadyRemovedDuringFirstAttempt_SkipsCleanly()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var target = d.File("work/target.txt", "remove-me");
        var sibling = d.File("work/sibling.txt", "keep-me");
        var calls = 0;

        RecycleBin.TestDriveHasBin.Value = _ => true;
        RecycleBin.TestBinSettings.Value = _ => new RecycleBin.BinSettings(false, 1024 * 1024 * 100);
        RecycleBin.TestSendGuarded.Value = p =>
        {
            calls++;
            File.Delete(p);
            return ShellRecycle.Outcome.GoneUnconfirmed;
        };

        try
        {
            var shortcut = Build("DeleteRetryUnattendedGone",
                ActionInstance.Create("file.delete",
                    ("permanently", false)).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { target }),
                new RunOptions { Source = RunSource.Automation });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.Equal(1, calls);
            Assert.False(File.Exists(target));
            Assert.Equal("keep-me", File.ReadAllText(sibling));
        }
        finally
        {
            RecycleBin.TestDriveHasBin.Value = null;
            RecycleBin.TestBinSettings.Value = null;
            RecycleBin.TestSendGuarded.Value = null;
        }
    }

    [Fact]
    public async Task DeleteRetry_WhenTargetNeverExistedOnFirstAttempt_StillFails()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var missing = Path.Combine(d.Path, "work", "nope.txt");
        var sibling = d.File("work/keep.txt", "stay");

        var shortcut = Build("DeleteRetryMissing",
            ActionInstance.Create("file.delete",
                ("permanently", true)).OnErrorRetry(retries: 1, delaySeconds: 0));

        var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { missing }),
            new RunOptions { Source = RunSource.Editor });

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("stay", File.ReadAllText(sibling));
    }

    [Fact]
    public async Task DeleteRetry_JunctionFolderRemovesLinkOnlyWithoutDeletingTargetFiles()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var realTarget = d.Folder("elsewhere");
        var realFile = d.File("elsewhere/important.txt", "keep-real");
        var linkPath = Path.Combine(d.Path, "work", "link-dir");
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);

        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{realTarget}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using (var p = System.Diagnostics.Process.Start(psi)!) p.WaitForExit(10_000);
        if (!Directory.Exists(linkPath)) return;

        var shortcut = Build("DeleteJunctionSafe",
            ActionInstance.Create("file.delete", ("permanently", true)));

        var result = await host.Runner.RunAsync(shortcut, ContentValue.Folder(linkPath),
            new RunOptions { Source = RunSource.Editor });

        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.False(Directory.Exists(linkPath));
        Assert.Equal("keep-real", File.ReadAllText(realFile));
    }

    [Fact]
    public async Task MoveRetry_WithDateSubfolder_WhenSourceAlreadyGone_FindsSavedTargetAndSkipsCleanly()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var photo = d.File("in/photo.jpg", "photo-bytes");
        File.SetLastWriteTime(photo, new DateTime(2022, 5, 6));
        var second = d.File("in/second.txt", "second-bytes");
        File.SetLastWriteTime(second, new DateTime(2022, 5, 6));
        var dest = d.Folder("out");

        var lockSecond = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
                lockSecond.Dispose();
        });

        try
        {
            var shortcut = Build("MoveDateSubfolderRetry",
                ActionInstance.Create("file.move",
                    ("folder", ParamValue.File(dest)),
                    ("subfolder", "{year}/{month}"),
                    ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { photo, second }),
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            var expectedPhoto = Path.Combine(dest, "2022", "05", "photo.jpg");
            var expectedSecond = Path.Combine(dest, "2022", "05", "second.txt");
            Assert.True(File.Exists(expectedPhoto));
            Assert.True(File.Exists(expectedSecond));
            Assert.Equal(new[] { expectedPhoto, expectedSecond }, T.Paths(result.Output));
        }
        finally
        {
            lockSecond.Dispose();
        }
    }

    [Fact]
    public async Task MoveRetry_CrossDrive_WhenSourceRemainedLockedAfterCopyAndBatchFailed_DeletesSourceWithoutDuplicatingTarget()
    {
        using var d = new TempDir();
        using var host = CreateHost();
        var a = d.File("in/a.txt", "payload-a");
        var b = d.File("in/b.txt", "payload-b");
        var dest = d.Folder("out");

        // Hold a with FileShare.Read so MoveFileByCopy can read+copy+verify a.txt, fails File.Delete(a),
        // then fails on b (locked with FileShare.None), then both locks release before Attempt 2.
        var holdA = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read);
        var lockB = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None);
        var observer = new OnLogHook(msg =>
        {
            if (msg.Contains("Trying again", StringComparison.Ordinal))
            {
                holdA.Dispose();
                lockB.Dispose();
            }
        });

        Transfer.TestSameDrive.Value = (_, _) => false;
        try
        {
            var shortcut = Build("MovePlacedRetry",
                ActionInstance.Create("file.move",
                    ("folder", ParamValue.File(dest)),
                    ("ifExists", ParamValue.Choice("keep"))).OnErrorRetry(retries: 1, delaySeconds: 0));

            var result = await host.Runner.RunAsync(shortcut, ContentValue.Files(new[] { a, b }),
                new RunOptions { Source = RunSource.Editor, Observer = observer });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.Equal("payload-a", File.ReadAllText(Path.Combine(dest, "a.txt")));
            Assert.Equal("payload-b", File.ReadAllText(Path.Combine(dest, "b.txt")));
            Assert.False(File.Exists(Path.Combine(dest, "a (2).txt")));
        }
        finally
        {
            Transfer.TestSameDrive.Value = null;
            holdA.Dispose();
            lockB.Dispose();
        }
    }
}
