using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// Runs started by hand delete, replace and undo through the same guarded Recycle Bin path as runs with nobody watching: an item
/// that can't certainly go to the bin is left alone, and the record says "recycled" only when Windows confirmed it.
/// </summary>
public class RecycleSafetyTests
{
    private const long MB = 1024 * 1024;

    /// <summary>Stands in for the bin's drive, its settings and the shell while <paramref name="body"/> runs.</summary>
    internal static async Task WithBin(bool hasBin, RecycleBin.BinSettings settings, Func<string, ShellRecycle.Outcome> shell, Func<Task> body)
    {
        RecycleBin.TestDriveHasBin.Value = _ => hasBin;
        RecycleBin.TestBinSettings.Value = _ => settings;
        RecycleBin.TestSendGuarded.Value = shell;
        try { await body(); }
        finally
        {
            RecycleBin.TestDriveHasBin.Value = null;
            RecycleBin.TestBinSettings.Value = null;
            RecycleBin.TestSendGuarded.Value = null;
        }
    }

    private static readonly RecycleBin.BinSettings Roomy = new(false, 100 * MB);

    private static Func<string, ShellRecycle.Outcome> Never => _ => throw new InvalidOperationException("the shell must not be asked");

    private static IReadOnlyList<FileChange> Changes(ActionContext ctx)
    {
        ctx.Journal.Seal();
        return ctx.Journal.Store.Read(ctx.Journal.RunId)?.Changes ?? Array.Empty<FileChange>();
    }

    private static void Remove(string path) { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); }

    // ---- Delete Files -----------------------------------------------------------------------

    [Theory]
    [InlineData(false, false, 100L * MB, "its drive has no Recycle Bin")]
    [InlineData(true, true, 100L * MB, "set to remove files right away")]
    [InlineData(true, false, 4096L, "too big for the Recycle Bin")]
    [InlineData(true, null, null, "couldn't check that it fits")]
    public async Task ADeleteThatCantGoToTheBinTouchesNothingAndRecordsNothing(bool hasBin, bool? rightAway, long? capacity, string expected)
    {
        using var d = new TempDir();
        using var host = T.Host();
        var file = d.File("report.txt", new string('x', 9_000));
        d.File("photos/2024/a.jpg", new string('x', 9_000));
        var folder = Path.Combine(d.Path, "photos");
        await WithBin(hasBin, new(rightAway, capacity), Never, async () =>
        {
            foreach (ContentItem item in new ContentItem[] { new FileItem(file), new FolderItem(folder) })
            {
                var action = new DeleteFilesAction();
                var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.FromItems(new[] { item }));
                Assert.False(ctx.Unattended);
                var ex = await Assert.ThrowsAsync<ActionException>(() => action.RunAsync(ctx));
                Assert.Contains(expected, ex.Message);
                Assert.Empty(Changes(ctx));
            }
        });
        Assert.Equal(9_000, new FileInfo(file).Length);
        Assert.Equal(9_000, new FileInfo(Path.Combine(folder, "2024", "a.jpg")).Length);
    }

    [Theory]
    [InlineData("WouldBePermanent", false, "can't go to the Recycle Bin, so it would be deleted for good", null)]
    [InlineData("Failed", false, "may be open in another program", null)]
    [InlineData("Unfinished", false, "may still be moving to the Recycle Bin", FileChangeKind.RecycleUnfinished)]
    [InlineData("Unfinished", true, "may still be moving to the Recycle Bin", FileChangeKind.RecycleUnfinished)]
    [InlineData("GoneUnconfirmed", true, "didn't confirm that it went to the Recycle Bin", FileChangeKind.GoneUnconfirmed)]
    public async Task OnlyAConfirmedDeleteIsRecordedAsRecycled(string outcome, bool gone, string expected, FileChangeKind? recorded)
    {
        using var d = new TempDir();
        using var host = T.Host();
        var file = d.File("report.txt", "keep");
        await WithBin(true, Roomy, p => { if (gone) Remove(p); return Enum.Parse<ShellRecycle.Outcome>(outcome); }, async () =>
        {
            var action = new DeleteFilesAction();
            var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.Files(new[] { file }));
            var ex = await Assert.ThrowsAsync<ActionException>(() => action.RunAsync(ctx));
            Assert.Contains(expected, ex.Message);
            Assert.Equal(recorded is { } kind ? new[] { (kind, file) } : [], Changes(ctx).Select(c => (c.Kind, c.Path)));
            Assert.Equal(recorded is not null, ctx.Journal.WasDeleted(file));   // so a retry doesn't say that the file can't be found
        });
        Assert.Equal(!gone, File.Exists(file));
    }

    [Fact]
    public async Task AConfirmedDeleteIsRecordedAsRecycled()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var file = d.File("report.txt", "x");
        await WithBin(true, Roomy, p => { Remove(p); return ShellRecycle.Outcome.Recycled; }, async () =>
        {
            var action = new DeleteFilesAction();
            var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.Files(new[] { file }));
            await action.RunAsync(ctx);
            Assert.Equal(FileChangeKind.Recycled, Assert.Single(Changes(ctx)).Kind);
        });
    }

    [Fact]
    public async Task ThePreviewSaysWhatADeleteWouldLeaveAlone()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var file = d.File("big.bin", new string('x', 9_000));
        await WithBin(true, new(false, 4096), Never, async () =>
        {
            var action = new DeleteFilesAction();
            var plan = new FileChangePlan();
            await action.PlanAsync(ActionTestHarness.CreateContext(host, action, ContentValue.Files(new[] { file })), plan);
            var change = Assert.Single(plan.Changes);
            Assert.Equal(PlannedChangeKind.Skip, change.Kind);
            Assert.Contains("too big for the Recycle Bin", change.Describe());
        });
    }

    [Fact]
    public async Task AFileStoredOnlyOnlineIsLeftAlone()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var online = d.File("cloud/album/photo.jpg", "x");
        File.SetAttributes(online, FileAttributes.Offline);
        await WithBin(true, Roomy, Never, async () =>
        {
            foreach (ContentItem item in new ContentItem[] { new FileItem(online), new FolderItem(Path.Combine(d.Path, "cloud")) })
            {
                var ex = await Assert.ThrowsAsync<ActionException>(() => T.Run(host, new DeleteFilesAction(), ContentValue.FromItems(new[] { item })));
                Assert.Contains("stored only online", ex.Message);
            }
        });
        Assert.True(File.Exists(online));
    }

    [Fact]
    public async Task APathTooLongForTheShellIsLeftAlone()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var file = d.File(Path.Combine(new string('a', 120), new string('b', 120), "report.txt"), "keep");
        Assert.True(file.Length > 259);
        await WithBin(true, Roomy, Never, async () =>
        {
            var ex = await Assert.ThrowsAsync<ActionException>(() => T.Run(host, new DeleteFilesAction(), ContentValue.Files(new[] { file })));
            Assert.Contains("path is too long", ex.Message);
        });
        Assert.Equal("keep", File.ReadAllText(file));
    }

    private const long GB = 1024 * MB;

    // policy off, policy percent, key exists, NukeOnDelete, MaxCapacity (MB), volume size -> deletes right away, capacity
    [Theory]
    [InlineData(null, null, false, null, null, 200 * GB, false, 10 * GB)]        // nothing saved yet: on, with a twentieth of the volume
    [InlineData(0, null, false, null, null, 200 * GB, false, 10 * GB)]
    [InlineData(null, null, true, 0, 3000, 200 * GB, false, 3000 * MB)]         // saved: on
    [InlineData(null, null, true, 0, null, 200 * GB, false, null)]
    [InlineData(null, null, true, 1, 3000, 200 * GB, true, null)]               // saved: "Don't move files to the Recycle Bin"
    [InlineData(null, null, true, null, 3000, 200 * GB, null, null)]            // saved, but not in a way that can be read
    [InlineData(null, null, false, null, null, null, false, null)]              // nothing saved and the size isn't known
    [InlineData(1, null, false, null, null, 200 * GB, true, null)]              // the policy wins over both
    [InlineData(1, null, true, 0, 3000, 200 * GB, true, null)]
    [InlineData(null, 1, false, null, null, 200 * GB, false, 2 * GB)]
    [InlineData(null, 1, true, 0, 3000, 200 * GB, false, 2 * GB)]
    [InlineData(null, 50, false, null, null, 200 * GB, false, 10 * GB)]         // a policy never makes it bigger
    [InlineData(null, 1, true, 0, 3000, null, false, null)]                     // a share of an unknown size
    [InlineData(null, 101, true, 0, 3000, 200 * GB, null, null)]                // a policy that makes no sense is no policy to go on
    [InlineData(null, -1, false, null, null, 200 * GB, null, null)]
    [InlineData(1, 101, true, 0, 3000, 200 * GB, true, null)]
    public void TheBinSettingsFollowThePolicyThenWhatIsSavedThenTheWindowsDefault(int? policyOff, int? policyPercent, bool exists, int? nuke, int? maxMb,
        long? volumeBytes, bool? rightAway, long? capacity)
    {
        var settings = RecycleBin.Decide(policyOff, policyPercent, new RecycleBin.SavedBin(exists, nuke, maxMb), volumeBytes);
        Assert.Equal(rightAway, settings.DeletesRightAway);
        // The percentages are rounded down to whole hundredths of the volume.
        if (capacity is { } bytes) Assert.InRange(settings.CapacityBytes!.Value, bytes - 100, bytes); else Assert.Null(settings.CapacityBytes);
    }

    [Fact]
    public void APolicyThatIsThereButIsNoNumberIsNeverTakenForNoPolicy()
    {
        Assert.Null(RecycleBin.PolicyValue(null));
        Assert.Equal(0, RecycleBin.PolicyValue(0));
        Assert.Equal(1, RecycleBin.PolicyValue(1));
        foreach (var odd in new object[] { "1", "0", "", 1L, new byte[] { 1 }, new[] { "1" } })
            Assert.Throws<IOException>(() => RecycleBin.PolicyValue(odd));
    }

    [Fact]
    public void AVolumeWithoutSavedSettingsTakesASmallFileAndRefusesABigOne()
    {
        var settings = RecycleBin.Decide(null, null, RecycleBin.ReadSaved(() => null), 200 * GB);
        Assert.Equal(RecycleBin.BinCheck.Fits, RecycleBin.Check(true, settings, 1 * GB));
        Assert.Equal(RecycleBin.BinCheck.TooBig, RecycleBin.Check(true, settings, 11 * GB));
    }

    [Fact]
    public void SettingsThatCantBeReadAndAnUnknownVolumeStayUnknown()
    {
        foreach (var error in new Exception[] { new System.Security.SecurityException(), new UnauthorizedAccessException(), new IOException() })
        {
            var saved = RecycleBin.ReadSaved(() => throw error);
            Assert.Null(saved);
            Assert.Equal(RecycleBin.BinCheck.Unknown, RecycleBin.Check(true, RecycleBin.Decide(null, 10, saved, 200 * GB), 1));
        }
        // no volume: nothing is known about it but the policy
        Assert.Equal(RecycleBin.BinCheck.Unknown, RecycleBin.Check(true, RecycleBin.Decide(null, null, null, null), 1));
        Assert.Equal(RecycleBin.BinCheck.DeletesRightAway, RecycleBin.Check(true, RecycleBin.Decide(1, null, null, null), 1));
    }

    [Fact]
    public void OnlyAKeyThatIsNotThereCountsAsNothingSaved()
    {
        const Microsoft.Win32.RegistryHive user = Microsoft.Win32.RegistryHive.CurrentUser;
        using (var machine = RecycleBin.OpenKey(Microsoft.Win32.RegistryHive.LocalMachine, "Software")) Assert.NotEmpty(machine!.GetSubKeyNames());
        using (var there = RecycleBin.OpenKey(user, "Software")) Assert.NotEmpty(there!.GetSubKeyNames());
        Assert.Null(RecycleBin.OpenKey(user, @"Software\not-there-" + Guid.NewGuid().ToString("N") + @"\inner"));

        // Windows answers this name with an error of its own (161), for which OpenSubKey gives null as well.
        const string broken = @"\Software";
        Assert.Null(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(broken));
        Assert.Throws<IOException>(() => RecycleBin.OpenKey(user, broken));
        var saved = RecycleBin.ReadSaved(() => RecycleBin.OpenKey(user, broken));
        Assert.Null(saved);
        Assert.Equal(RecycleBin.BinCheck.Unknown, RecycleBin.Check(true, RecycleBin.Decide(null, null, saved, 200 * GB), 1));
    }

    [Theory]
    [InlineData(259, false, true)]
    [InlineData(260, false, false)]
    [InlineData(257, true, true)]    // a folder is listed as "folder\*"
    [InlineData(258, true, false)]
    public async Task AFolderHoldingAPathTooLongForTheShellIsLeftAlone(int length, bool innerIsFolder, bool goes)
    {
        using var d = new TempDir();
        using var host = T.Host();
        var folder = Path.Combine(d.Path, "photos");
        var parent = Path.Combine(folder, new string('a', 60));
        Directory.CreateDirectory(parent);
        while (parent.Length < 180) Directory.CreateDirectory(parent = Path.Combine(parent, "b"));
        var inner = Path.Combine(parent, new string('c', length - parent.Length - 1));
        Assert.Equal(length, inner.Length);
        if (innerIsFolder) Directory.CreateDirectory(inner); else File.WriteAllText(inner, "keep");

        var asked = 0;
        await WithBin(true, Roomy, p => { asked++; Remove(p); return ShellRecycle.Outcome.Recycled; }, async () =>
        {
            var run = () => T.Run(host, new DeleteFilesAction(), ContentValue.FromItems(new ContentItem[] { new FolderItem(folder) }));
            if (goes) await run();
            else Assert.Contains("something in it has a path that is too long for the Recycle Bin", (await Assert.ThrowsAsync<ActionException>(run)).Message);
        });
        Assert.Equal(goes ? 1 : 0, asked);
        Assert.Equal(!goes, File.Exists(inner) || Directory.Exists(inner));
    }

    [Theory]
    [InlineData(@"C:\a\b.txt", false, 10)]
    [InlineData(@"\\?\C:\a\b.txt", false, 10)]
    [InlineData(@"\\?\UNC\pc\share\b.txt", false, 16)]   // \\pc\share\b.txt
    [InlineData(@"C:\a\b\", true, 8)]                      // C:\a\b\*
    [InlineData(@"\\?\C:\a\b", true, 8)]
    public void APathIsMeasuredAsTheShellSeesIt(string path, bool folder, int expected) =>
        Assert.Equal(expected, RecycleBin.ShellLength(path, folder));

    public static TheoryData<Exception?> ShellErrors() => new()
    {
        null,
        new System.Runtime.InteropServices.COMException("failed", unchecked((int)0x80270000)),
        new System.Runtime.InteropServices.SEHException(),
        new System.ComponentModel.Win32Exception(5),
        new UnauthorizedAccessException(),
        new FileNotFoundException(),
        new PathTooLongException(),
        new IOException(),
        new ArgumentException(),
        new InvalidOperationException(),
        new InvalidCastException(),
        new NotImplementedException(),
        new OutOfMemoryException(),
    };

    [Theory]
    [MemberData(nameof(ShellErrors), DisableDiscoveryEnumeration = true)]
    public void AShellErrorNeverDecidesWhatBecameOfTheItem(Exception? error)
    {
        using var d = new TempDir();
        ShellRecycle.Outcome Outcome(bool gone, bool refused, bool inBin)
        {
            var file = d.File(Guid.NewGuid().ToString("N") + ".txt", "x");
            return ShellRecycle.Perform(() => { if (gone) File.Delete(file); if (error is not null) throw error; }, file, () => refused, () => inBin);
        }
        Assert.Equal(ShellRecycle.Outcome.Failed, Outcome(gone: false, refused: false, inBin: false));
        Assert.Equal(ShellRecycle.Outcome.WouldBePermanent, Outcome(gone: false, refused: true, inBin: false));
        Assert.Equal(ShellRecycle.Outcome.Recycled, Outcome(gone: true, refused: false, inBin: true));
        Assert.Equal(ShellRecycle.Outcome.GoneUnconfirmed, Outcome(gone: true, refused: false, inBin: false));
    }

    [Theory]
    [MemberData(nameof(ShellErrors), DisableDiscoveryEnumeration = true)]
    public void AFileInTheBinIsRecycledAlsoWhenAnotherOneTookItsNameAtOnce(Exception? error)
    {
        using var d = new TempDir();
        var file = d.File("report.txt", "old");
        var outcome = ShellRecycle.Perform(() => { File.Delete(file); File.WriteAllText(file, "new"); if (error is not null) throw error; }, file, () => false, () => true);
        Assert.Equal(ShellRecycle.Outcome.Recycled, outcome);
        Assert.Equal("new", File.ReadAllText(file));
    }

    [Fact]
    public void AFolderThatIsStillThereIsNotCalledRecycledForWhatWasInIt()
    {
        using var d = new TempDir();
        var folder = Path.GetDirectoryName(d.File("photos/a.jpg", "x"))!;
        Assert.Equal(ShellRecycle.Outcome.Failed, ShellRecycle.Perform(() => File.Delete(Path.Combine(folder, "a.jpg")), folder, () => false, () => true));
    }

    [Fact]
    public void AnItemThatWasAlreadyGoneIsNotCalledStillThere()
    {
        using var d = new TempDir();
        Assert.Equal(ShellRecycle.Outcome.GoneUnconfirmed, ShellRecycle.Send(Path.Combine(d.Path, "not-there.txt")));
    }

    // ---- Replacing --------------------------------------------------------------------------

    [Theory]
    [InlineData("NoBin", false)]
    [InlineData("WouldBePermanent", false)]
    [InlineData("Failed", false)]
    [InlineData("NoBin", true)]
    public async Task AReplacedFileThatCantGoToTheBinIsKeptAndUndoPutsItBack(string outcome, bool save)
    {
        using var d = new TempDir();
        using var host = T.Host();
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        var kept = Path.Combine(d.Path, "out", "a.txt (replaced)");
        ShortcutAction action = save ? new SaveFileAction() : new CopyFilesAction();
        var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.Files(new[] { src }),
            ("folder", ParamValue.File(Path.Combine(d.Path, "out"))), ("ifExists", T.Choice("replace")));
        await WithBin(outcome != "NoBin", Roomy, _ => Enum.Parse<ShellRecycle.Outcome>(outcome), () => action.RunAsync(ctx));

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal("old", File.ReadAllText(kept));
        Assert.Equal(new[] { FileChangeKind.Renamed, FileChangeKind.Created }, Changes(ctx).Select(c => c.Kind));

        // Undo takes the new one away and gives the old one its name back.
        var run = ctx.Journal.Store.Read(ctx.Journal.RunId)!;
        await WithBin(true, Roomy, p => { Remove(p); return ShellRecycle.Outcome.Recycled; }, () =>
        {
            Assert.All(FileUndo.Execute(run, ctx.Journal.Store), o => Assert.True(o.Done, o.Problem));
            return Task.CompletedTask;
        });
        Assert.Equal("old", File.ReadAllText(target));
        Assert.False(File.Exists(kept));
        Assert.Equal("new", File.ReadAllText(src));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AReplacedFileThatMayStillBeMovingToTheBinIsNeverCalledKept(bool save, bool reachesTheBin)
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        var last = target + " (replaced)";
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        string? note = null;
        await WithBin(true, Roomy, _ => ShellRecycle.Outcome.Unfinished, () =>
        {
            note = save ? SaveFileAction.CopyTo(src, target, replace: true, j)
                : Assert.Single(Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: false, journal: j).Notes);
            return Task.CompletedTask;
        });
        if (reachesTheBin) File.Move(last, d.File("bin/a.txt"));   // Windows finishes after the run stopped waiting
        j.Seal();

        Assert.Contains("'a.txt (replaced)'", note);
        Assert.Contains("when the run stopped waiting. Look for it in both places", note);
        Assert.DoesNotContain("kept as", note);
        var run = store.Read("run1")!;
        Assert.Equal(new[] { FileChangeKind.RecycleUnfinished, FileChangeKind.Created }, run.Changes.Select(c => c.Kind));

        // Undo puts it back when it is still there, and otherwise says where to look.
        await WithBin(true, Roomy, p => { Remove(p); return ShellRecycle.Outcome.Recycled; }, () =>
        {
            var old = FileUndo.Execute(run, store)[1];
            Assert.Equal(!reachesTheBin, old.Step.Automatic);
            Assert.Equal(!reachesTheBin, old.Done);
            if (reachesTheBin)
            {
                Assert.Contains("Look for it in both places", old.Step.Description);
                var copy = Assert.Single(Directory.GetFiles(store.BackupFolderFor("run1")));
                Assert.Equal("old", File.ReadAllText(copy));
                Assert.Contains(copy, old.Step.Description);
            }
            return Task.CompletedTask;
        });
        Assert.Equal(!reachesTheBin, File.Exists(target));
        if (!reachesTheBin) Assert.Equal("old", File.ReadAllText(target));
        Assert.False(File.Exists(last));
    }

    [Fact]
    public async Task AReplacedFolderThatCantGoToTheBinIsKept()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var src = Path.GetDirectoryName(d.File("in/Album/new.jpg", "new"))!;
        d.File("out/Album/old.jpg", "old");
        var action = new MoveFilesAction();
        var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.FromItems(new ContentItem[] { new FolderItem(src) }),
            ("folder", ParamValue.File(Path.Combine(d.Path, "out"))), ("ifExists", T.Choice("replace")));
        await WithBin(false, Roomy, Never, () => action.RunAsync(ctx));
        Assert.Equal("new", File.ReadAllText(Path.Combine(d.Path, "out", "Album", "new.jpg")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(d.Path, "out", "Album (replaced)", "old.jpg")));
        Assert.Equal(new[] { FileChangeKind.Renamed, FileChangeKind.Moved }, Changes(ctx).Select(c => c.Kind));
    }

    [Fact]
    public async Task AReplacedFolderThatIsGoneUnconfirmedIsNotCalledDeletedForGood()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var src = Path.GetDirectoryName(d.File("in/Album/new.jpg", "new"))!;
        d.File("out/Album/old.jpg", "old");
        var action = new MoveFilesAction();
        var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.FromItems(new ContentItem[] { new FolderItem(src) }),
            ("folder", ParamValue.File(Path.Combine(d.Path, "out"))), ("ifExists", T.Choice("replace")));
        await WithBin(true, Roomy, p => { Remove(p); return ShellRecycle.Outcome.GoneUnconfirmed; }, () => action.RunAsync(ctx));

        Assert.Equal(new[] { FileChangeKind.GoneUnconfirmed, FileChangeKind.Moved }, Changes(ctx).Select(c => c.Kind));
        var steps = FileUndo.Plan(ctx.Journal.Store.Read(ctx.Journal.RunId)!, _ => true);
        var old = Assert.Single(steps, s => s.Change.Kind == FileChangeKind.GoneUnconfirmed);
        Assert.False(old.Automatic);
        Assert.Contains("didn't confirm that it went to the Recycle Bin. Look for it there", old.Description);
        Assert.DoesNotContain("deleted permanently", old.Description);
    }

    [Fact]
    public async Task ARunCancelledWhileTheOldFileIsOnItsWayKeepsOneOfEach()
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        using var cts = new CancellationTokenSource();
        await WithBin(true, Roomy, _ => { cts.Cancel(); return ShellRecycle.Outcome.Unfinished; }, () =>
        {
            Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: true, ct: cts.Token);
            return Task.CompletedTask;
        });
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal("old", File.ReadAllText(target + " (replaced)"));
    }

    // ---- Undo -------------------------------------------------------------------------------

    private static (JournaledRun Run, FileJournal Store, string Target, string Made) ReplacedRun(TempDir d)
    {
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var made = d.File("out/made.txt", "made");
        j.Created(made);
        var target = d.File("out/a.txt", "old");
        var backup = j.BackUp(target);
        File.WriteAllText(target, "new");
        File.SetAttributes(target, FileAttributes.ReadOnly);
        j.Replaced(target, backup);
        j.Seal();
        return (store.Read("run1")!, store, target, made);
    }

    private static void ClearReadOnly(string path) { if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal); }

    [Theory]
    [InlineData(false, false, 100L * MB, "without a Recycle Bin")]
    [InlineData(true, true, 100L * MB, "set to remove files right away")]
    [InlineData(true, false, 100L, "too big for the Recycle Bin")]
    [InlineData(true, null, null, "couldn't check that it fits")]
    public async Task UndoDoesNotOfferWhatCantGoToTheBin(bool hasBin, bool? rightAway, long? capacity, string expected)
    {
        using var d = new TempDir();
        var (run, store, target, made) = ReplacedRun(d);
        await WithBin(hasBin, new(rightAway, capacity), Never, () =>
        {
            Assert.All(FileUndo.Plan(run), s => { Assert.False(s.Automatic); Assert.Contains(expected, s.Description); });
            Assert.All(FileUndo.Execute(run, store), o => Assert.False(o.Done));
            return Task.CompletedTask;
        });
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal("made", File.ReadAllText(made));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(d.Path, "out")).Length);
        ClearReadOnly(target);
    }

    [Theory]
    [InlineData("WouldBePermanent")]
    [InlineData("Failed")]
    public async Task WhenTheNewerFileCantGoUndoLeavesItInPlace(string outcome)
    {
        using var d = new TempDir();
        var (run, store, target, made) = ReplacedRun(d);
        await WithBin(true, Roomy, _ => Enum.Parse<ShellRecycle.Outcome>(outcome), () =>
        {
            Assert.All(FileUndo.Execute(run, store), o => Assert.False(o.Done));
            return Task.CompletedTask;
        });
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal("made", File.ReadAllText(made));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(d.Path, "out")).Length);   // no half-finished copy left behind
        ClearReadOnly(target);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("GoneUnconfirmed")]
    public async Task WhenSomethingElseTookThePlaceOfTheNewerFileTheEarlierVersionStaysNextToIt(string outcome)
    {
        using var d = new TempDir();
        var (run, store, target, _) = ReplacedRun(d);
        await WithBin(true, Roomy, p =>
        {
            ClearReadOnly(p); Remove(p);
            File.WriteAllText(p, "made by another program");
            return Enum.Parse<ShellRecycle.Outcome>(outcome);
        }, () =>
        {
            var old = FileUndo.Execute(run, store)[0];
            Assert.False(old.Done);
            var staged = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(target)!, "a.txt.autoportal-new-*"));
            Assert.Equal("old", File.ReadAllText(staged));
            Assert.Contains(staged, old.Problem);
            return Task.CompletedTask;
        });
        Assert.Equal("made by another program", File.ReadAllText(target));
    }

    [Fact]
    public async Task AReplacedFileThatReachesTheBinDuringTheUndoLeavesWordOfItsCopy()
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        var last = target + " (replaced)";
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        await WithBin(true, Roomy, _ => ShellRecycle.Outcome.Unfinished, () => { SaveFileAction.CopyTo(src, target, replace: true, j); return Task.CompletedTask; });
        j.Seal();
        await WithBin(true, Roomy, p => { Remove(p); Remove(last); return ShellRecycle.Outcome.Recycled; }, () =>
        {
            var old = FileUndo.Execute(store.Read("run1")!, store)[1];
            Assert.True(old.Step.Automatic);
            Assert.False(old.Done);
            Assert.Contains(Assert.Single(Directory.GetFiles(store.BackupFolderFor("run1"))), old.Problem);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task WhenTheNewerFileIsGoneUnconfirmedTheEarlierOneStillTakesItsPlace()
    {
        using var d = new TempDir();
        var (run, store, target, _) = ReplacedRun(d);
        await WithBin(true, Roomy, p => { ClearReadOnly(p); Remove(p); return ShellRecycle.Outcome.GoneUnconfirmed; }, () =>
        {
            var results = FileUndo.Execute(run, store);
            Assert.All(results, o => Assert.False(o.Done));
            Assert.Contains("The earlier version is back", results[0].Problem);
            Assert.Contains("didn't confirm", results[1].Problem);
            return Task.CompletedTask;
        });
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public async Task WhenTheNewerFileMayStillBeMovingTheEarlierOneIsKeptNextToIt()
    {
        using var d = new TempDir();
        var (run, store, target, _) = ReplacedRun(d);
        string? problem = null;
        await WithBin(true, Roomy, _ => ShellRecycle.Outcome.Unfinished, () =>
        {
            problem = FileUndo.Execute(run, store)[0].Problem;
            return Task.CompletedTask;
        });
        var staged = Assert.Single(Directory.GetFiles(Path.Combine(d.Path, "out"), "*.autoportal-new-*"));
        Assert.Contains(staged, problem);
        Assert.Equal("old", File.ReadAllText(staged));
        Assert.Equal("new", File.ReadAllText(target));
        ClearReadOnly(target);
    }
}
