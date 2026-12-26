using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class BackupKeeperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private readonly Clock _clock = new();
    private readonly List<string> _recycleCalls = new();
    private bool _binTakesFiles = true;
    private readonly BackupKeeper _keeper;

    public BackupKeeperTests()
    {
        Directory.CreateDirectory(_root);
        _keeper = new BackupKeeper(p => { _recycleCalls.Add(p); if (!_binTakesFiles) return false; File.Delete(p); return true; }, _clock);
    }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void AddDays(int d) => _now = _now.AddDays(d);
    }

    private string Book => Path.Combine(_root, "book.xlsx");
    private string Folder => Path.Combine(_root, BackupKeeper.FolderName);
    private string[] Names => Directory.Exists(Folder) ? Directory.GetFiles(Folder).Select(Path.GetFileName).Order().ToArray()! : Array.Empty<string>();

    /// <summary>One change of the workbook: back it up, then write the new content.</summary>
    private void Change(string content)
    {
        var t = _keeper.Begin(Book);
        File.WriteAllText(Book, content);
        t.Commit();
    }

    [Fact]
    public void The_first_backup_is_the_original_and_survives_far_more_than_14_days()
    {
        File.WriteAllText(Book, "original");
        for (var i = 0; i < 40; i++) { Change("v" + i); _clock.AddDays(1); }
        Assert.Equal("original", File.ReadAllText(Path.Combine(Folder, "book.first.bak.xlsx")));
        Assert.Equal(15, Names.Length);   // first + the last 14 dailies
    }

    [Fact]
    public void A_second_change_the_same_day_makes_no_new_backup_and_a_new_day_makes_one()
    {
        File.WriteAllText(Book, "original");
        Change("a");
        Change("b");
        Assert.Equal(new[] { "book.2026-01-01.bak.xlsx", "book.first.bak.xlsx" }, Names);
        _clock.AddDays(1);
        Change("c");
        Change("d");
        Assert.Equal(new[] { "book.2026-01-01.bak.xlsx", "book.2026-01-02.bak.xlsx", "book.first.bak.xlsx" }, Names);
        Assert.Equal("b", File.ReadAllText(Path.Combine(Folder, "book.2026-01-02.bak.xlsx")));   // the state before that day's first change
        Assert.Empty(_recycleCalls);
    }

    [Fact]
    public void The_15th_daily_backup_sends_the_oldest_daily_to_the_bin_and_never_the_first()
    {
        File.WriteAllText(Book, "original");
        Change("x");                                    // first backup + the daily for Jan 1
        for (var i = 0; i < 13; i++) { _clock.AddDays(1); Change("d" + i); }    // dailies for Jan 2 .. Jan 14: 14 in all
        Assert.Empty(_recycleCalls);
        _clock.AddDays(1); Change("last");               // the 15th daily (Jan 15)
        Assert.Equal(new[] { Path.Combine(Folder, "book.2026-01-01.bak.xlsx") }, _recycleCalls);
        Assert.True(File.Exists(Path.Combine(Folder, "book.first.bak.xlsx")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(Folder, "book.first.bak.xlsx")));
        Assert.False(File.Exists(Path.Combine(Folder, "book.2026-01-01.bak.xlsx")));
        Assert.True(File.Exists(Path.Combine(Folder, "book.2026-01-15.bak.xlsx")));
    }

    [Fact]
    public void When_the_bin_cannot_take_a_file_it_stays()
    {
        _binTakesFiles = false;
        File.WriteAllText(Book, "original");
        Change("x");
        for (var i = 0; i < 15; i++) { _clock.AddDays(1); Change("d" + i); }
        Assert.NotEmpty(_recycleCalls);                 // it asked
        Assert.True(File.Exists(Path.Combine(Folder, "book.2026-01-01.bak.xlsx")));    // and nothing was deleted any other way
        Assert.Equal(17, Names.Length);
    }

    [Fact]
    public void Only_exactly_named_backups_of_this_file_are_ever_pruned()
    {
        File.WriteAllText(Book, "original");
        Directory.CreateDirectory(Folder);
        string[] lookalikes =
        {
            "book.2020-01-01.bak.xlsx.old", "other.2020-01-01.bak.xlsx", "book.2020-13-45.bak.xlsx", "book.2020-01-01.bak.xlsm",
            "xbook.2020-01-01.bak.xlsx", "book.2020-01-01.xlsx", "book.first.bak.xlsx.txt", "notes.txt",
        };
        foreach (var n in lookalikes) File.WriteAllText(Path.Combine(Folder, n), "mine");
        var beside = Path.Combine(_root, "book.2019-01-01.bak.xlsx"); File.WriteAllText(beside, "user's own");   // a real-looking backup beside the workbook
        var besideBak = Path.Combine(_root, "book.bak.xlsx"); File.WriteAllText(besideBak, "user's own too");
        Change("x");
        for (var i = 0; i < 20; i++) { _clock.AddDays(1); Change("d" + i); }
        foreach (var n in lookalikes) Assert.Equal("mine", File.ReadAllText(Path.Combine(Folder, n)));
        Assert.Equal("user's own", File.ReadAllText(beside));
        Assert.Equal("user's own too", File.ReadAllText(besideBak));
        Assert.All(_recycleCalls, c => Assert.Matches(@"book\.2026-\d\d-\d\d\.bak\.xlsx$", c));
        Assert.True(_recycleCalls.Count >= 1);
    }

    [Fact]
    public void A_file_squatting_on_the_folder_name_refuses_the_change()
    {
        File.WriteAllText(Book, "original");
        File.WriteAllText(Folder, "not a folder");
        var ex = Assert.Throws<ActionException>(() => _keeper.Begin(Book));
        Assert.Contains("backup folder", ex.Message);
        Assert.Contains("the file was not changed", ex.Message);
        Assert.Equal("original", File.ReadAllText(Book));
    }

    [Fact]
    public void Rollback_removes_only_the_backup_that_call_made()
    {
        File.WriteAllText(Book, "original");
        Change("a");                                    // first backup, kept
        _clock.AddDays(1);
        var t = _keeper.Begin(Book);
        Assert.Equal(new[] { "book.2026-01-01.bak.xlsx", "book.2026-01-02.bak.xlsx", "book.first.bak.xlsx" }, Names);
        t.Rollback();
        Assert.Equal(new[] { "book.2026-01-01.bak.xlsx", "book.first.bak.xlsx" }, Names);
        Assert.Equal("original", File.ReadAllText(Path.Combine(Folder, "book.first.bak.xlsx")));
    }

    [Fact]
    public void Rollback_of_the_very_first_backup_also_removes_the_empty_folder_it_made()
    {
        File.WriteAllText(Book, "original");
        var t = _keeper.Begin(Book);
        Assert.True(Directory.Exists(Folder));
        t.Rollback();
        Assert.False(Directory.Exists(Folder));
        Assert.Equal("original", File.ReadAllText(Book));
    }

    [Fact]
    public void Rollback_never_deletes_a_backup_when_the_original_is_gone_or_changed()
    {
        // A swap that failed halfway (the original already moved away, the new version only under its temp name) must not cost the backups.
        File.WriteAllText(Book, "original");
        var t = _keeper.Begin(Book);
        File.Delete(Book);
        t.Rollback();
        Assert.Equal("original", File.ReadAllText(Path.Combine(Folder, "book.first.bak.xlsx")));

        File.WriteAllText(Book, "changed by someone");
        _clock.AddDays(1);
        var t2 = _keeper.Begin(Book);
        File.WriteAllText(Book, "newer");
        t2.Rollback();
        Assert.True(File.Exists(Path.Combine(Folder, "book.2026-01-02.bak.xlsx")));
        Assert.Equal("changed by someone", File.ReadAllText(Path.Combine(Folder, "book.2026-01-02.bak.xlsx")));
    }

    [Fact]
    public void A_future_dated_daily_is_neither_counted_nor_recycled_and_today_is_never_recycled()
    {
        File.WriteAllText(Book, "original");
        Directory.CreateDirectory(Folder);
        for (var d = 1; d <= 14; d++) File.WriteAllText(Path.Combine(Folder, $"book.2025-12-{d:00}.bak.xlsx"), "old");
        var future = Path.Combine(Folder, "book.2099-01-01.bak.xlsx"); File.WriteAllText(future, "clock was wrong once");
        Change("x");                                    // creates the first backup and today's daily: 15 real dailies now
        Assert.Equal(new[] { Path.Combine(Folder, "book.2025-12-01.bak.xlsx") }, _recycleCalls);   // only the single oldest one
        Assert.True(File.Exists(future));
        Assert.True(File.Exists(Path.Combine(Folder, "book.2026-01-01.bak.xlsx")));
    }

    [Fact]
    public void A_leftover_temp_file_from_an_interrupted_copy_is_not_a_backup_and_no_temp_file_is_left()
    {
        File.WriteAllText(Book, "original");
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, ".book.first.bak.xlsx.autoportal-tmp-deadbeef"), "");   // died mid-copy
        Change("x");
        Assert.Equal("original", File.ReadAllText(Path.Combine(Folder, "book.first.bak.xlsx")));
        Assert.DoesNotContain(Names, n => n.Contains("autoportal-tmp") && !n.EndsWith("deadbeef"));
    }

    [Fact]
    public void A_symbolic_link_in_place_of_the_backup_folder_refuses_the_change()
    {
        File.WriteAllText(Book, "original");
        var elsewhere = Path.Combine(_root, "elsewhere"); Directory.CreateDirectory(elsewhere);
        try { Directory.CreateSymbolicLink(Folder, elsewhere); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }   // this account may not create links: nothing to test here
        var ex2 = Assert.Throws<ActionException>(() => _keeper.Begin(Book));
        Assert.Contains("link", ex2.Message);
        Assert.Empty(Directory.GetFiles(elsewhere));
    }

    [Fact]
    public void A_zero_length_first_backup_is_set_aside_not_deleted_and_a_fresh_one_is_made()
    {
        File.WriteAllText(Book, "original");
        Directory.CreateDirectory(Folder);
        var bad = Path.Combine(Folder, "book.first.bak.xlsx");
        File.WriteAllBytes(bad, Array.Empty<byte>());              // a copy that died before writing anything
        Change("x");
        Assert.Equal("original", File.ReadAllText(bad));
        var aside = Assert.Single(Directory.GetFiles(Folder, "book.first.bak.xlsx.unusable-*"));
        Assert.Equal(0, new FileInfo(aside).Length);               // kept, not deleted
    }

    [Fact]
    public void A_shorter_first_backup_that_cannot_be_told_from_an_old_original_is_never_overwritten_or_deleted_and_a_daily_backup_covers_the_current_file()
    {
        File.WriteAllText(Book, "original, current");
        Directory.CreateDirectory(Folder);
        var first = Path.Combine(Folder, "book.first.bak.xlsx");
        File.WriteAllText(first, "orig");                          // maybe truncated, maybe a genuinely older original: we can't know
        Change("x");
        Assert.Equal("orig", File.ReadAllText(first));
        Assert.Equal("original, current", File.ReadAllText(Path.Combine(Folder, "book.2026-01-01.bak.xlsx")));
    }

    [Fact]
    public void A_missing_file_needs_no_backup_and_no_folder()
    {
        var t = _keeper.Begin(Book);
        Assert.Empty(t.Created);
        Assert.False(Directory.Exists(Folder));
    }
}
