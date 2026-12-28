using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class DataRemovalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-dr-" + Guid.NewGuid().ToString("N")[..8]);
    public DataRemovalTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private AutomationPortalPaths Paths(string? library = null) =>
        new(Path.Combine(_root, "roam"), Path.Combine(_root, "local"), library, null, null);

    private const string OurSettings = "{\"StartWithWindows\":true,\"CopilotKeyOpensQuickRun\":true,\"AutomationsPaused\":false}";

    private static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    [Fact]
    public void Copies_verifies_then_removes_only_known_files()
    {
        var p = Paths();
        Write(p.SettingsFile, "s"); Write(p.ShortcutFile(Guid.NewGuid()), "sc"); Write(Path.Combine(p.HistoryFolder, "runs-2026-12.jsonl"), "h");
        var stranger = Path.Combine(p.RoamingRoot, "notes-from-user.txt"); Write(stranger, "mine");
        var backupParent = Path.Combine(_root, "docs");

        var r = DataRemoval.BackupAndRemove(p, backupParent, new DateTime(2026, 12, 5));

        Assert.True(r.Completed);
        Assert.Equal(3, r.FilesCopied); Assert.Equal(3, r.FilesRemoved);
        Assert.True(File.Exists(Path.Combine(r.BackupFolder!, "settings.json")));
        Assert.False(File.Exists(p.SettingsFile));
        Assert.True(File.Exists(stranger));           // unknown file is never touched
        Assert.False(Directory.Exists(p.ShortcutsFolder)); // emptied folder removed non-recursively
    }

    [Fact]
    public void Backup_folder_is_never_reused()
    {
        var p = Paths(); Write(p.SettingsFile, "s");
        var parent = Path.Combine(_root, "docs");
        var first = DataRemoval.UniqueBackupFolder(parent, new DateTime(2026, 12, 5));
        Directory.CreateDirectory(first);
        var second = DataRemoval.UniqueBackupFolder(parent, new DateTime(2026, 12, 5));
        Assert.NotEqual(first, second);
        Assert.EndsWith("(2)", second);
    }

    [Fact]
    public void Library_outside_the_app_folder_is_left_alone()
    {
        var lib = Path.Combine(_root, "OneDrive", "MyLib");
        var p = Paths(lib);
        Write(p.SettingsFile, "s"); Write(p.ShortcutFile(Guid.NewGuid()), "sc");
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now);
        Assert.True(r.Completed);
        Assert.Single(Directory.GetFiles(p.ShortcutsFolder));
        Assert.Contains(r.Kept, k => k.Contains("library folder"));
    }

    [Fact]
    public void Nothing_is_removed_when_the_copy_cannot_be_made()
    {
        var p = Paths(); Write(p.SettingsFile, "s");
        var blocker = Path.Combine(_root, "blocker"); File.WriteAllText(blocker, "x"); // a file where the parent folder must go
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(blocker, "docs"), DateTime.Now);
        Assert.False(r.Completed);
        Assert.True(File.Exists(p.SettingsFile));
    }

    [Fact]
    public void Nothing_to_remove_makes_no_backup_folder()
    {
        var r = DataRemoval.BackupAndRemove(Paths(), Path.Combine(_root, "docs"), DateTime.Now);
        Assert.Null(r.BackupFolder); Assert.False(Directory.Exists(Path.Combine(_root, "docs")));
    }

    [Fact]
    public void IsInside_rejects_sibling_prefixes()
    {
        Assert.True(DataRemoval.IsInside(@"C:\a\b\Library", @"C:\a\b"));
        Assert.False(DataRemoval.IsInside(@"C:\a\bb\Library", @"C:\a\b"));
        Assert.False(DataRemoval.IsInside(@"C:\a\b", @"C:\a\b"));
    }

    private static void Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows())
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            using var proc = System.Diagnostics.Process.Start(psi)!; proc.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public void A_junction_on_a_parent_folder_is_never_followed()
    {
        // roam\Library is a junction to a folder outside the app (think OneDrive). Nothing inside it may be touched.
        var outside = Path.Combine(_root, "outside"); Write(Path.Combine(outside, "shortcuts", "a.json"), "x"); Write(Path.Combine(outside, "folders.json"), "f");
        var roam = Path.Combine(_root, "roam"); Directory.CreateDirectory(roam);
        Junction(Path.Combine(roam, "Library"), outside);
        var p = Paths(); Write(p.SettingsFile, "s");

        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now);

        Assert.True(File.Exists(Path.Combine(outside, "shortcuts", "a.json")));
        Assert.True(File.Exists(Path.Combine(outside, "folders.json")));
        Assert.Contains(r.Kept, k => k.Contains("link"));
    }

    [Fact]
    public void A_junction_on_the_app_folder_itself_means_nothing_is_touched()
    {
        var outside = Path.Combine(_root, "synced"); Write(Path.Combine(outside, "settings.json"), "mine");
        Junction(Path.Combine(_root, "roam"), outside);
        var r = DataRemoval.BackupAndRemove(Paths(), Path.Combine(_root, "docs"), DateTime.Now);
        Assert.True(File.Exists(Path.Combine(outside, "settings.json")));
        Assert.Null(r.BackupFolder);
    }

    [Fact]
    public void Undo_copies_of_changed_files_are_left_where_they_are()
    {
        var p = Paths(); Write(p.SettingsFile, "s");
        var undo = Path.Combine(p.JournalFolder, "run1.backup", "report.docx"); Write(undo, "the user's old file");
        Write(Path.Combine(p.JournalFolder, "run1.jsonl"), "j");
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now);
        Assert.True(File.Exists(undo));
        Assert.True(File.Exists(Path.Combine(p.JournalFolder, "run1.jsonl")));   // the journal stays with its undo folder, or a later purge would delete the folder
        Assert.Contains(r.Kept, k => k.Contains("undo file changes"));
    }

    [Fact]
    public void Backup_files_snippets_and_ui_settings_are_removed_too()
    {
        var p = Paths();
        Write(p.SettingsFile, "s"); Write(p.SettingsFile + ".bak", "sb"); Write(Path.Combine(p.RoamingRoot, "app-ui.json"), "u");
        Write(Path.Combine(p.LibraryFolder, "snippets.json"), "sn");
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now);
        Assert.True(r.Completed);
        Assert.False(File.Exists(p.SettingsFile + ".bak"));
        Assert.False(File.Exists(Path.Combine(p.RoamingRoot, "app-ui.json")));
        Assert.False(File.Exists(Path.Combine(p.LibraryFolder, "snippets.json")));
    }

    [Fact]
    public void An_empty_backup_location_removes_nothing()
    {
        var p = Paths(); Write(p.SettingsFile, "s");
        var r = DataRemoval.BackupAndRemove(p, "", DateTime.Now);
        Assert.False(r.Completed);
        Assert.True(File.Exists(p.SettingsFile));
    }

    [Fact]
    public void A_failed_copy_cleans_up_its_unfinished_backup_and_removes_nothing()
    {
        var p = Paths(); Write(p.SettingsFile, "s"); Write(p.RemindersFile, "r");
        var docs = Path.Combine(_root, "docs");
        using var lockIt = new FileStream(p.RemindersFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);   // can't be copied
        var r = DataRemoval.BackupAndRemove(p, docs, new DateTime(2026, 12, 5));
        Assert.False(r.Completed);
        Assert.True(File.Exists(p.SettingsFile));
        Assert.Null(r.BackupFolder);
        Assert.False(Directory.Exists(Path.Combine(docs, "Automation Portal backup 2026-12-05")));
    }

    [Fact]
    public void Cleanup_never_touches_a_file_the_run_did_not_create()
    {
        var p = Paths(); Write(p.SettingsFile, "s"); Write(p.RemindersFile, "r");
        var docs = Path.Combine(_root, "docs");
        var stray = Path.Combine(docs, "Automation Portal backup 2026-12-05", "someone-elses.txt");  // only possible if the folder were reused
        using var lockIt = new FileStream(p.RemindersFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Write(stray, "keep me");
        var r = DataRemoval.BackupAndRemove(p, docs, new DateTime(2026, 12, 5));
        Assert.True(File.Exists(stray));
        Assert.True(File.Exists(p.SettingsFile));
    }

    [Fact]
    public void The_old_Flowmate_folders_are_backed_up_and_removed_like_the_rest()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        Write(p.SettingsFile, "s");
        Write(Path.Combine(rp, "Flowmate", "settings.json"), OurSettings); Write(Path.Combine(rp, "Flowmate", "Library", "shortcuts", "x.json"), "x");
        Write(Path.Combine(lp, "Flowmate", "history", "runs.jsonl"), "h");
        var stranger = Path.Combine(rp, "Flowmate", "mine.txt"); Write(stranger, "unknown file");

        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), new DateTime(2026, 12, 5), rp, lp);

        Assert.True(r.Completed);
        Assert.True(File.Exists(Path.Combine(r.BackupFolder!, "Old Flowmate data", "settings.json")));
        Assert.True(File.Exists(Path.Combine(r.BackupFolder!, "Old Flowmate data (local)", "history", "runs.jsonl")));
        Assert.False(File.Exists(Path.Combine(rp, "Flowmate", "settings.json")));
        Assert.False(File.Exists(Path.Combine(lp, "Flowmate", "history", "runs.jsonl")));
        Assert.True(File.Exists(stranger));   // a file the app never made stays where it is
    }

    [Fact]
    public void A_Flowmate_folder_that_does_not_look_like_ours_is_never_touched()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        Write(p.SettingsFile, "s");
        var other = Path.Combine(rp, "Flowmate", "OtherProduct", "data.db"); Write(other, "theirs");
        var othersSettings = Path.Combine(lp, "Flowmate", "cache", "x.bin"); Write(othersSettings, "theirs");
        DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(other)); Assert.True(File.Exists(othersSettings));
    }

    [Fact]
    public void Old_saved_keys_are_never_copied_or_removed()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        Write(p.SettingsFile, "s");
        Write(Path.Combine(rp, "Flowmate", "settings.json"), OurSettings); var secrets = Path.Combine(rp, "Flowmate", "secrets.dat"); Write(secrets, "key");
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(secrets));
        Assert.False(File.Exists(Path.Combine(r.BackupFolder!, "Old Flowmate data", "secrets.dat")));
    }

    [Fact]
    public void A_Flowmate_folder_is_never_touched_when_the_data_root_is_somewhere_else()
    {
        // e.g. a test run with its own data root: a "Flowmate" folder next to the real AppData is not in play.
        var p = Paths(); Write(p.SettingsFile, "s");
        var realish = Path.Combine(_root, "realappdata"); Write(Path.Combine(realish, "Flowmate", "settings.json"), "keep");
        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, realish, realish);
        Assert.True(File.Exists(Path.Combine(realish, "Flowmate", "settings.json")));
    }

    [Fact]
    public void A_Flowmate_folder_that_is_a_link_is_left_alone()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        Write(p.SettingsFile, "s");
        var outside = Path.Combine(_root, "elsewhere"); Write(Path.Combine(outside, "precious.txt"), "p"); Write(Path.Combine(outside, "settings.json"), OurSettings);
        Junction(Path.Combine(rp, "Flowmate"), outside);
        DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
    }

    [Fact]
    public void Another_products_Flowmate_folder_with_a_settings_file_is_not_taken()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        Write(p.SettingsFile, "s");
        var theirs = Path.Combine(rp, "Flowmate", "settings.json"); Write(theirs, "{\"theme\":\"dark\",\"volume\":3}");
        var theirsHistory = Path.Combine(lp, "Flowmate", "history", "x.log"); Write(theirsHistory, "theirs");
        DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(theirs)); Assert.True(File.Exists(theirsHistory));
    }

    [Fact]
    public void A_library_inside_the_Flowmate_folder_is_left_alone()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var lib = Path.Combine(rp, "Flowmate", "MyLibrary");
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), lib, null, null);
        Write(p.SettingsFile, "s"); Write(Path.Combine(rp, "Flowmate", "settings.json"), OurSettings);
        Write(Path.Combine(lib, "shortcuts", "a.json"), "a");
        DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(Path.Combine(lib, "shortcuts", "a.json")));
    }

    [Fact]
    public void The_current_folder_being_a_junction_into_Flowmate_means_nothing_is_taken()
    {
        var rp = Path.Combine(_root, "r"); var lp = Path.Combine(_root, "l");
        var old = Path.Combine(rp, "Flowmate"); Write(Path.Combine(old, "settings.json"), OurSettings); Write(Path.Combine(old, "Library", "shortcuts", "a.json"), "a");
        Junction(Path.Combine(rp, "Automation Portal"), old);
        var p = new AutomationPortalPaths(Path.Combine(rp, "Automation Portal"), Path.Combine(lp, "Automation Portal"), null, null, null);
        DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), DateTime.Now, rp, lp);
        Assert.True(File.Exists(Path.Combine(old, "settings.json")));
        Assert.True(File.Exists(Path.Combine(old, "Library", "shortcuts", "a.json")));
    }
}
