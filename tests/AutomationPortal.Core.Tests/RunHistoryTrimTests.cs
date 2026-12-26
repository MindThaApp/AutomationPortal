using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class RunHistoryTrimTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private JsonlRunHistory Fill(int count)
    {
        var h = new JsonlRunHistory(Paths);
        // From the 10th, so the oldest runs share their month with newer ones on whatever day the tests run.
        var now = DateTimeOffset.Now;
        var t0 = new DateTimeOffset(now.Year, now.Month, 10, 12, 0, 0, now.Offset).AddMonths(-2);
        // Spread over several months so more than one history file exists.
        for (var i = 0; i < count; i++)
            h.Add(new RunRecord { RunId = i.ToString(), ShortcutName = "S" + i, Started = t0.AddHours(i * 2), Status = RunStatus.Succeeded });
        return h;
    }

    private Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(Paths.HistoryFolder).ToDictionary(f => f, File.ReadAllBytes);

    [Fact]
    public void Read_counts_damaged_lines_and_changes_nothing()
    {
        var h = Fill(300);
        var file = Directory.EnumerateFiles(Paths.HistoryFolder).Order().First();
        File.AppendAllText(file, "{half a line\n");
        var before = Snapshot();

        var read = h.Read(new RunHistoryFilter { Limit = 5000 });

        Assert.Equal(300, read.Runs.Count);
        Assert.Equal(1, read.DamagedLines);
        Assert.Null(read.FileProblem);
        Assert.False(read.Complete);
        foreach (var (f, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(f));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"shape\":2,\"what\":\"newer\"}")]
    public void A_line_without_a_start_time_is_not_shown_as_a_run(string line)
    {
        var h = Fill(3);
        File.AppendAllText(Directory.EnumerateFiles(Paths.HistoryFolder).Order().Last(), line + "\n");

        var read = h.Read(new RunHistoryFilter { Limit = 5000 });

        Assert.Equal(3, read.Runs.Count);
        Assert.Equal(1, read.DamagedLines);
        Assert.Equal(3, h.Query(new RunHistoryFilter { Limit = 5000 }).Count);
    }

    [Fact]
    public void Read_keeps_what_it_can_when_one_file_is_locked()
    {
        var h = Fill(300);
        var file = Directory.EnumerateFiles(Paths.HistoryFolder).Order().First();
        var inFile = File.ReadAllLines(file).Length;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var read = h.Read(new RunHistoryFilter { Limit = 5000 });
            Assert.Equal(300 - inFile, read.Runs.Count);
            Assert.False(string.IsNullOrWhiteSpace(read.FileProblem));
            Assert.Equal(0, read.DamagedLines);
        }
        Assert.True(h.Read(new RunHistoryFilter { Limit = 5000 }).Complete);
    }

    [Fact]
    public void Trim_FailureWhileWritingTemp_LeavesOriginalHistoryUntouched()
    {
        var h = Fill(1050); // below the automatic trim threshold
        var before = Snapshot();
        Assert.True(before.Count > 1);
        h.WriteBytes = (path, bytes) => { File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]); throw new IOException("disk full"); };

        Assert.Throws<IOException>(() => h.Trim());

        var after = Snapshot();
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (file, bytes) in before) Assert.Equal(bytes, after[file]);
    }

    [Fact]
    public void Trim_Success_KeepsExactlyNewestRecordsAndLeavesNoTempFiles()
    {
        var h = Fill(1050);
        h.Trim();

        var all = h.Query(new RunHistoryFilter { Limit = 5000 });
        Assert.Equal(JsonlRunHistory.MaxRecords, all.Count);
        Assert.Equal("1049", all[0].RunId);
        Assert.Equal("50", all[^1].RunId);
        Assert.All(Directory.EnumerateFiles(Paths.HistoryFolder), f => Assert.Matches(@"^runs-[^~]*\.jsonl$", Path.GetFileName(f)));
        Assert.Equal(1000, Directory.EnumerateFiles(Paths.HistoryFolder).Sum(f => File.ReadLines(f).Count(l => l.Length > 0)));
    }

    [Fact]
    public void A_half_written_line_doesnt_spoil_the_next_run()
    {
        var h = Fill(1);
        var now = DateTimeOffset.Now;
        File.WriteAllText(Paths.HistoryFile(now), "{\"runId\":\"ha");
        h.Add(new RunRecord { RunId = "next", ShortcutName = "Next", Started = now, Status = RunStatus.Succeeded });

        var read = h.Read(new RunHistoryFilter { Limit = 10 });
        Assert.Contains(read.Runs, r => r.RunId == "next");
        Assert.Equal(1, read.DamagedLines);
    }

    [Fact]
    public void A_run_is_saved_also_when_an_old_file_cant_be_opened()
    {
        Fill(1);
        var old = Paths.HistoryFile(DateTimeOffset.Now.AddYears(-3));
        File.WriteAllText(old, "old\n");
        using (new FileStream(old, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { new JsonlRunHistory(Paths).Add(new RunRecord { RunId = "new", ShortcutName = "New", Started = DateTimeOffset.Now, Status = RunStatus.Succeeded }); }
            catch (IOException) { }   // a run ignores this; what counts is that it was saved
        }
        Assert.Contains(new JsonlRunHistory(Paths).Query(), r => r.RunId == "new");
    }

    [Fact]
    public async Task While_another_copy_has_its_turn_a_run_is_added_but_nothing_is_taken_out()
    {
        var h = Fill(1100);
        using var taken = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var other = Task.Factory.StartNew(() =>
        {
            using var turn = JsonlRunHistory.Turn.Take(Paths.HistoryFolder);
            taken.Set();
            done.Wait(TimeSpan.FromSeconds(60));
        }, TaskCreationOptions.LongRunning);
        try
        {
            Assert.True(taken.Wait(TimeSpan.FromSeconds(30)));
            h.Add(new RunRecord { RunId = "waited", ShortcutName = "W", Started = DateTimeOffset.Now, Status = RunStatus.Succeeded });
            Assert.Throws<IOException>(() => h.Clear());
        }
        finally { done.Set(); await other; }

        Assert.Contains(h.Query(new RunHistoryFilter { Limit = 5000 }), r => r.RunId == "waited");
        Assert.Equal(1101, Directory.EnumerateFiles(Paths.HistoryFolder).Sum(f => File.ReadLines(f).Count(l => l.Length > 0)));
    }

    [Fact]
    public async Task Two_copies_that_add_and_trim_together_lose_no_new_run()
    {
        Fill(1090);
        var start = DateTimeOffset.Now;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(c => Task.Factory.StartNew(() =>
        {
            var h = new JsonlRunHistory(Paths);
            for (var i = 0; i < 40; i++) h.Add(new RunRecord { RunId = $"new-{c}-{i}", ShortcutName = "N", Started = start.AddSeconds(i), Status = RunStatus.Succeeded });
        }, TaskCreationOptions.LongRunning)));

        Assert.Equal(160, new JsonlRunHistory(Paths).Query(new RunHistoryFilter { Limit = 5000 }).Count(r => r.RunId.StartsWith("new-", StringComparison.Ordinal)));
    }

    private static bool Holds(string folder, byte[] line) =>
        Directory.EnumerateFiles(folder).Any(f => File.ReadAllBytes(f).AsSpan().IndexOf(line) >= 0);

    [Fact]
    public void Trim_keeps_every_line_it_cant_read_byte_for_byte()
    {
        var h = Fill(1050);
        var files = Directory.EnumerateFiles(Paths.HistoryFolder).Order().ToList();
        var half = "{\"runId\":\"half a li"u8.ToArray();
        var newer = "{\"when\":\"2031-01-01\",\"kind\":\"later\"}"u8.ToArray();
        byte[] notText = [0xFF, 0xFE, 0x01, 0xC3];
        foreach (var (file, line) in new[] { (files[0], half), (files[0], notText), (files[^1], newer) })
            File.WriteAllBytes(file, [.. File.ReadAllBytes(file), .. line, (byte)'\n']);

        h.Trim();
        h.Trim();

        Assert.Equal(JsonlRunHistory.MaxRecords, h.Query(new RunHistoryFilter { Limit = 5000 }).Count(r => r.Started != default));
        Assert.All(new[] { half, newer, notText }, line => Assert.True(Holds(Paths.HistoryFolder, line)));
    }

    [Fact]
    public void Trim_keeps_a_file_that_only_has_lines_it_cant_read()
    {
        var h = Fill(1050);
        var old = Paths.HistoryFile(DateTimeOffset.Now.AddYears(-3));
        File.WriteAllText(old, "not a run\n");

        h.Trim();

        Assert.Equal("not a run\n", File.ReadAllText(old));
    }

    [Fact]
    public void Trim_keeps_what_a_kept_run_says_that_this_version_doesnt_know()
    {
        var h = Fill(1050);
        var file = Directory.EnumerateFiles(Paths.HistoryFolder).Order().Last();
        var lines = File.ReadAllLines(file);
        lines[^1] = lines[^1][..^1] + ",\"addedLater\":\"keep me\"}";
        File.WriteAllLines(file, lines);

        h.Trim();

        Assert.Contains("\"addedLater\":\"keep me\"", File.ReadAllText(file));
    }

    [Fact]
    public void Trim_leaves_a_file_alone_that_got_a_new_line_meanwhile()
    {
        var h = Fill(1050);
        var first = Directory.EnumerateFiles(Paths.HistoryFolder).Order().First();
        JsonlRunHistory? other = new JsonlRunHistory(Paths);
        var late = new RunRecord { RunId = "late", ShortcutName = "Late", Started = File.ReadLines(first).Select(l => AutomationPortalJson.Deserialize<RunRecord>(l)!.Started).First(), Status = RunStatus.Succeeded };
        h.BeforeSwap = () => { if (other is { } o) { other = null; o.Add(late); } };

        h.Trim();

        Assert.Contains(File.ReadLines(first), l => l.Contains("\"late\"", StringComparison.Ordinal));
    }
}
