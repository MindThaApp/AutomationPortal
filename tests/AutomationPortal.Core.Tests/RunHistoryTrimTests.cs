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
        var t0 = DateTimeOffset.Now.AddDays(-60);
        // Spread over several months so more than one history file exists.
        for (var i = 0; i < count; i++)
            h.Add(new RunRecord { RunId = i.ToString(), ShortcutName = "S" + i, Started = t0.AddHours(i * 2), Status = RunStatus.Succeeded });
        return h;
    }

    private Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(Paths.HistoryFolder).ToDictionary(f => f, File.ReadAllBytes);

    [Fact]
    public void Trim_FailureWhileWritingTemp_LeavesOriginalHistoryUntouched()
    {
        var h = Fill(1050); // below the automatic trim threshold
        var before = Snapshot();
        Assert.True(before.Count > 1);
        h.WriteText = (path, text) => { File.WriteAllText(path, text[..(text.Length / 2)]); throw new IOException("disk full"); };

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
}
