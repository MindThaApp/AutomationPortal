using System.IO.Compression;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Data-safety tests for backup, export, migration, and shortcut save/load failure paths.</summary>
public sealed class DataSafetyEdgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public DataSafetyEdgeTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static Shortcut Make(string name)
    {
        var b = new ShortcutBuilder(name);
        b.Add("flow.nothing");
        return b.Build();
    }

    [Fact]
    public void LibraryBackup_Create_fails_cleanly_on_locked_shortcut_and_leaves_no_partial_zip()
    {
        var backupDir = Path.Combine(_root, "backups");
        var s = Make("LockedOne");
        using (var lib = new JsonShortcutLibrary(Paths, null, watch: false))
            lib.Save(s);

        using (new FileStream(Paths.ShortcutFile(s.Id), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<LibraryException>(() => LibraryBackup.Create(Paths, backupDir, new DateTime(2026, 12, 28, 12, 0, 0)));
        }

        Assert.True(Directory.Exists(backupDir));
        Assert.Empty(Directory.GetFiles(backupDir, "*.zip"));
    }

    [Fact]
    public void LibraryBackup_Create_round_trips_shortcuts_and_keeps_existing_zip()
    {
        var backupDir = Path.Combine(_root, "backups");
        var s = Make("BackupMe");
        using (var lib = new JsonShortcutLibrary(Paths, null, watch: false))
            lib.Save(s);

        var now = new DateTime(2026, 12, 28, 12, 0, 0);
        var first = LibraryBackup.Create(Paths, backupDir, now);
        var second = LibraryBackup.Create(Paths, backupDir, now);

        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        var loaded = LibraryBackup.ReadShortcuts(first);
        Assert.Single(loaded);
        Assert.Equal("BackupMe", loaded[0].Name);
    }

    [Fact]
    public void LibraryBackup_ReadShortcuts_skips_corrupt_entry_and_returns_valid_entries()
    {
        var zipPath = Path.Combine(_root, "mixed.zip");
        var good = Make("Good");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var bad = new StreamWriter(zip.CreateEntry($"{LibraryBackup.ImportEntryFolder}/bad.autoportal").Open()))
                bad.Write("{ not valid json");
            using (var ok = new StreamWriter(zip.CreateEntry($"{LibraryBackup.ImportEntryFolder}/good.autoportal").Open()))
                ok.Write(ShortcutPackage.Serialize(good));
        }

        var loaded = LibraryBackup.ReadShortcuts(zipPath);
        Assert.Single(loaded);
        Assert.Equal("Good", loaded[0].Name);
    }

    [Fact]
    public void DataRootMigration_copies_without_deleting_old_root()
    {
        var oldRoot = Path.Combine(_root, "OldRoot");
        var newRoot = Path.Combine(_root, "NewRoot");
        Directory.CreateDirectory(oldRoot);
        File.WriteAllText(Path.Combine(oldRoot, "settings.json"), "{\"a\":1}");

        var chosen = DataRootMigration.Resolve(oldRoot, newRoot);

        Assert.Equal(newRoot, chosen);
        Assert.True(File.Exists(Path.Combine(oldRoot, "settings.json")));
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(oldRoot, "settings.json")));
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(newRoot, "settings.json")));
    }

    [Fact]
    public void PathSafety_WriteViaTemp_preserves_original_when_writer_throws_disk_full()
    {
        var file = Path.Combine(_root, "doc.txt");
        File.WriteAllText(file, "original");

        Assert.Throws<IOException>(() => PathSafety.WriteViaTemp(file, tmp =>
        {
            File.WriteAllText(tmp, "partial");
            throw new IOException("No space left on device");
        }));

        Assert.Equal("original", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(_root, "doc*"));
    }

    [Fact]
    public void ShortcutPackage_Load_rejects_corrupt_and_empty_files()
    {
        var empty = Path.Combine(_root, "empty.autoportal");
        var corrupt = Path.Combine(_root, "corrupt.autoportal");
        File.WriteAllText(empty, "");
        File.WriteAllText(corrupt, "{ broken");

        Assert.Throws<LibraryException>(() => ShortcutPackage.Load(empty));
        Assert.Throws<LibraryException>(() => ShortcutPackage.Load(corrupt));
    }
}
