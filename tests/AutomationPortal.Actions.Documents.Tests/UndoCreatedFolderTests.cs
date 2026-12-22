using AutomationPortal.Core;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// "Create folder", then "Move files" into it. Undo sends the created folder away only when nothing that was moved is still in it:
/// what could not be moved back may be the only one there is.
/// </summary>
public class UndoCreatedFolderTests
{
    private sealed class Sorting : IDisposable
    {
        public readonly TempDir D = new();
        public readonly RunFileJournal Journal;
        public readonly string In, Sorted;
        public readonly List<string> Sent = new();

        public Sorting()
        {
            In = Path.GetFullPath(D.Folder("in"));
            Sorted = Path.Combine(Path.GetFullPath(D.Path), "Sorted");
            Journal = new RunFileJournal(new FileJournal(Path.Combine(D.Path, "journal")), "run1");
            Directory.CreateDirectory(Sorted);
            Journal.Created(Sorted);
        }

        public string File(string name, string text = "only one")
        {
            var path = Path.GetFullPath(Path.Combine(In, name));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, text);
            return path;
        }

        public void Move(string source, string subfolder = "") =>
            Transfer.Run(new[] { source }, Path.Combine(Sorted, subfolder), "", ConflictMode.KeepBoth, move: true, journal: Journal);

        public IReadOnlyList<UndoOutcome> Undo()
        {
            Journal.Seal();
            return FileUndo.Execute(Journal.Store.Read("run1")!, Journal.Store, p =>
            {
                Sent.Add(p);
                Directory.Move(p, Path.Combine(D.Folder("bin"), Guid.NewGuid().ToString("N")));
                return true;
            }, canRecycle: _ => true);
        }

        public void Dispose() => D.Dispose();
    }

    private static string MissingDrive()
    {
        var used = DriveInfo.GetDrives().Select(x => char.ToUpperInvariant(x.Name[0])).ToHashSet();
        return Enumerable.Range('G', 20).Select(c => (char)c).Reverse().First(c => !used.Contains(c)) + @":\";
    }

    [Theory]
    [InlineData("photo.jpg", false)]
    [InlineData(@"2026\December\photo.jpg", false)]
    [InlineData("photo.jpg", true)]   // written with other capitals
    public void WithTheSourceDriveMissingTheFolderStays(string inside, bool otherCapitals)
    {
        using var s = new Sorting();
        var now = Path.Combine(s.Sorted, inside);
        Directory.CreateDirectory(Path.GetDirectoryName(now)!);
        File.WriteAllText(now, "only one");
        s.Journal.Moved(MissingDrive() + @"DCIM\photo.jpg", otherCapitals ? Path.Combine(s.Sorted.ToUpperInvariant(), inside) : now);

        var results = s.Undo();
        Assert.Empty(s.Sent);
        Assert.All(results, o => Assert.False(o.Done));
        Assert.Contains("holds what was moved there", results[^1].Problem);
        Assert.Equal("only one", File.ReadAllText(now));
    }

    [Fact]
    public void WithTheOldNameTakenTheFolderStays()
    {
        using var s = new Sorting();
        var file = s.File("report.txt");
        s.Move(file);
        File.WriteAllText(file, "something new");

        var results = s.Undo();
        Assert.Empty(s.Sent);
        Assert.All(results, o => Assert.False(o.Done));
        Assert.Equal("only one", File.ReadAllText(Path.Combine(s.Sorted, "report.txt")));
        Assert.Equal("something new", File.ReadAllText(file));
    }

    [Fact]
    public void WithAFolderMovedInPartTheFolderStaysAndThePlanSaysSo()
    {
        using var s = new Sorting();
        s.File(@"Album\a.txt");
        var open = s.File(@"Album\open.txt");
        Transfer.TestOtherDrive.Value = true;
        try
        {
            using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read)) s.Move(Path.Combine(s.In, "Album"));
        }
        finally { Transfer.TestOtherDrive.Value = null; }

        s.Journal.Seal();
        var plan = FileUndo.Plan(s.Journal.Store.Read("run1")!, _ => true);
        Assert.All(plan, step => Assert.False(step.Automatic));
        Assert.Contains("holds what was moved there", plan[^1].Description);
        Assert.All(s.Undo(), o => Assert.False(o.Done));
        Assert.Empty(s.Sent);
        Assert.Equal("only one", File.ReadAllText(Path.Combine(s.Sorted, "Album", "a.txt")));
    }

    [Fact]
    public void AFileRenamedInTheFolderThatCantBeGivenItsNameBackKeepsTheFolder()
    {
        using var s = new Sorting();
        var file = s.File("report.txt");
        s.Move(file);
        var renamed = Path.Combine(s.Sorted, "2026 report.txt");
        File.Move(Path.Combine(s.Sorted, "report.txt"), renamed);
        s.Journal.Renamed(Path.Combine(s.Sorted, "report.txt"), renamed);

        using (new FileStream(renamed, FileMode.Open, FileAccess.Read, FileShare.Read))   // open, so it can't be renamed
            s.Undo();
        Assert.Empty(s.Sent);
        Assert.Equal("only one", File.ReadAllText(renamed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026")]
    public void WhenEverythingGoesBackTheEmptyFolderGoesToo(string subfolder)
    {
        using var s = new Sorting();
        var a = s.File("a.txt", "a");
        var b = s.File("b.txt", "b");
        s.Move(a, subfolder);
        s.Move(b, subfolder);

        Assert.All(s.Undo(), o => Assert.True(o.Done, o.Problem));
        Assert.Equal("a", File.ReadAllText(a));
        Assert.Equal("b", File.ReadAllText(b));
        Assert.Equal(new[] { s.Sorted }, s.Sent);
        Assert.False(Directory.Exists(s.Sorted));
    }

    [Fact]
    public void AFileAddedSinceKeepsTheFolderAlthoughEverythingWentBack()
    {
        using var s = new Sorting();
        var a = s.File("a.txt");
        s.Move(a);
        s.Journal.Seal();
        var mine = Path.Combine(s.Sorted, "mine.txt");
        File.WriteAllText(mine, "added later");
        FileUndo.Execute(s.Journal.Store.Read("run1")!, s.Journal.Store, p => throw new InvalidOperationException("nothing may be sent"), canRecycle: _ => true);
        Assert.True(File.Exists(a));
        Assert.Equal("added later", File.ReadAllText(mine));
    }

    [Fact]
    public void AFolderWhoseNameOnlyStartsTheSameIsNotTakenForIt()
    {
        using var s = new Sorting();
        var other = Path.Combine(Path.GetDirectoryName(s.Sorted)!, "Sorted2", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "only one");
        s.Journal.Moved(MissingDrive() + "photo.jpg", other);

        var results = s.Undo();
        Assert.Equal(new[] { s.Sorted }, s.Sent);
        Assert.True(results[^1].Done, results[^1].Problem);
        Assert.Equal("only one", File.ReadAllText(other));
    }
}
