using System.Text;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>
/// Direct coverage for <see cref="StoreFile.ReadBytes(string)"/>, <see cref="StoreFile.ReadText(string)"/>,
/// <see cref="StoreFile.WriteBytes(string, byte[])"/>, <see cref="StoreFile.Quarantine(string)"/>, and
/// <see cref="AtomicFile.WriteAllBytes(string, byte[])"/>.
/// </summary>
public sealed class StoreFileAndAtomicBytesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private string Main => Path.Combine(_root, "store.json");
    private string Backup => Main + ".bak";

    public StoreFileAndAtomicBytesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string[] FileNames(string? dir = null) =>
        Directory.GetFiles(dir ?? _root).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    // --- AtomicFile.WriteAllBytes ---

    [Fact]
    public void WriteAllBytes_creates_missing_parent_directories_and_writes_exact_bytes()
    {
        var nested = Path.Combine(_root, "sub", "deep", "blob.bin");
        byte[] data = [0x00, 0xFF, 0xEF, 0xBB, 0xBF, 0x42, 0x0A];

        AtomicFile.WriteAllBytes(nested, data);

        Assert.Equal(data, File.ReadAllBytes(nested));
        Assert.Equal(new[] { "blob.bin" }, FileNames(Path.GetDirectoryName(nested)));
    }

    [Fact]
    public void WriteAllBytes_replaces_existing_file_and_handles_empty_payload()
    {
        File.WriteAllBytes(Main, new byte[] { 1, 2, 3, 4 });

        AtomicFile.WriteAllBytes(Main, new byte[] { 9, 8 });
        Assert.Equal(new byte[] { 9, 8 }, File.ReadAllBytes(Main));

        AtomicFile.WriteAllBytes(Main, Array.Empty<byte>());
        Assert.Empty(File.ReadAllBytes(Main));
        Assert.Equal(new[] { "store.json" }, FileNames());
    }

    [Fact]
    public void WriteAllBytes_when_target_is_a_directory_throws_and_leaves_no_temp_file()
    {
        var dirTarget = Path.Combine(_root, "existing-dir");
        Directory.CreateDirectory(dirTarget);

        var ex = Record.Exception(() => AtomicFile.WriteAllBytes(dirTarget, new byte[] { 1, 2, 3 }));

        Assert.True(ex is IOException or UnauthorizedAccessException);
        Assert.Empty(FileNames());
        Assert.True(Directory.Exists(dirTarget));
    }

    // --- StoreFile.ReadBytes ---

    [Fact]
    public void ReadBytes_returns_missing_for_absent_file_or_absent_directory()
    {
        var missingFile = StoreFile.ReadBytes(Main);
        Assert.Equal(StoreReadStatus.Missing, missingFile.Status);
        Assert.Null(missingFile.Bytes);
        Assert.Null(missingFile.Text);
        Assert.Null(missingFile.Error);

        var missingDir = StoreFile.ReadBytes(Path.Combine(_root, "no-such-dir", "store.json"));
        Assert.Equal(StoreReadStatus.Missing, missingDir.Status);
        Assert.Null(missingDir.Bytes);
        Assert.Null(missingDir.Error);
    }

    [Fact]
    public void ReadBytes_returns_ok_with_exact_bytes_including_empty_and_bom()
    {
        byte[] empty = [];
        File.WriteAllBytes(Main, empty);
        var rEmpty = StoreFile.ReadBytes(Main);
        Assert.Equal(StoreReadStatus.Ok, rEmpty.Status);
        Assert.Empty(rEmpty.Bytes!);
        Assert.Null(rEmpty.Text);
        Assert.Null(rEmpty.Error);

        byte[] withBom = [0xEF, 0xBB, 0xBF, 0x7B, 0x7D, 0x00];
        File.WriteAllBytes(Main, withBom);
        var rBom = StoreFile.ReadBytes(Main);
        Assert.Equal(StoreReadStatus.Ok, rBom.Status);
        Assert.Equal(withBom, rBom.Bytes);
        Assert.Null(rBom.Error);
    }

    [Fact]
    public void ReadBytes_returns_unreadable_and_retries_with_backoff_when_path_is_a_directory()
    {
        var dirTarget = Path.Combine(_root, "dir-as-file");
        Directory.CreateDirectory(dirTarget);
        var waits = new List<int>();

        var result = StoreFile.ReadBytes(dirTarget, attempts: 3, wait: waits.Add);

        Assert.Equal(StoreReadStatus.Unreadable, result.Status);
        Assert.Null(result.Bytes);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(new[] { 40, 80 }, waits);
    }

    // --- StoreFile.ReadText ---

    [Fact]
    public void ReadText_returns_missing_for_absent_file()
    {
        var result = StoreFile.ReadText(Main);
        Assert.Equal(StoreReadStatus.Missing, result.Status);
        Assert.Null(result.Text);
        Assert.Null(result.Bytes);
        Assert.Null(result.Error);
    }

    [Fact]
    public void ReadText_strips_utf8_bom_from_text_while_preserving_original_bytes()
    {
        var raw = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("{\"name\":\"caf\u00e9\"}")).ToArray();
        File.WriteAllBytes(Main, raw);

        var result = StoreFile.ReadText(Main);

        Assert.Equal(StoreReadStatus.Ok, result.Status);
        Assert.Equal("{\"name\":\"caf\u00e9\"}", result.Text);
        Assert.Equal(raw, result.Bytes);
        Assert.Null(result.Error);
    }

    [Fact]
    public void ReadText_reads_empty_file_and_unreadable_directory()
    {
        File.WriteAllBytes(Main, Array.Empty<byte>());
        var empty = StoreFile.ReadText(Main);
        Assert.Equal(StoreReadStatus.Ok, empty.Status);
        Assert.Equal("", empty.Text);

        var dirTarget = Path.Combine(_root, "folder");
        Directory.CreateDirectory(dirTarget);
        var unreadable = StoreFile.ReadText(dirTarget, attempts: 2, wait: _ => { });
        Assert.Equal(StoreReadStatus.Unreadable, unreadable.Status);
        Assert.Null(unreadable.Text);
        Assert.False(string.IsNullOrEmpty(unreadable.Error));
    }

    // --- StoreFile.WriteBytes ---

    [Fact]
    public void WriteBytes_creates_new_file_without_backup()
    {
        byte[] first = [0x10, 0x20, 0x30];

        StoreFile.WriteBytes(Main, first);

        Assert.Equal(first, File.ReadAllBytes(Main));
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void WriteBytes_backs_up_previous_file_before_replacing_it()
    {
        byte[] first = [0x01, 0x02, 0x03];
        byte[] second = [0x04, 0x05];
        File.WriteAllBytes(Main, first);

        StoreFile.WriteBytes(Main, second);

        Assert.Equal(second, File.ReadAllBytes(Main));
        Assert.Equal(first, File.ReadAllBytes(Backup));

        StoreFile.WriteBytes(Main, Array.Empty<byte>());
        Assert.Empty(File.ReadAllBytes(Main));
        Assert.Equal(second, File.ReadAllBytes(Backup));
    }

    [Fact]
    public void WriteBytes_creates_parent_directory_when_missing()
    {
        var nested = Path.Combine(_root, "nested", "data.bin");
        byte[] payload = [0xAA, 0xBB];

        StoreFile.WriteBytes(nested, payload);

        Assert.Equal(payload, File.ReadAllBytes(nested));
        Assert.False(File.Exists(nested + ".bak"));
    }

    // --- StoreFile.Quarantine ---

    [Fact]
    public void Quarantine_returns_false_for_missing_file_or_directory()
    {
        Assert.False(StoreFile.Quarantine(Main));
        Assert.Empty(FileNames());

        var dirTarget = Path.Combine(_root, "dir");
        Directory.CreateDirectory(dirTarget);
        Assert.False(StoreFile.Quarantine(dirTarget));
        Assert.Empty(FileNames());
    }

    [Fact]
    public void Quarantine_copies_corrupt_file_aside_without_backup_when_no_bak_exists()
    {
        var corrupt = "{ broken"u8.ToArray();
        File.WriteAllBytes(Main, corrupt);

        var ok = StoreFile.Quarantine(Main, out var keptBackup);

        Assert.True(ok);
        Assert.Null(keptBackup);
        Assert.Equal(corrupt, File.ReadAllBytes(Main));
        var corruptCopy = Assert.Single(Directory.GetFiles(_root, "store.json.corrupt-*"));
        Assert.Equal(corrupt, File.ReadAllBytes(corruptCopy));
        Assert.Empty(Directory.GetFiles(_root, "store.json.before-damage-*"));
    }

    [Fact]
    public void Quarantine_preserves_both_corrupt_file_and_good_backup_and_reuses_copies()
    {
        var corrupt = "{ broken"u8.ToArray();
        var good = "{\"ok\":true}"u8.ToArray();
        File.WriteAllBytes(Main, corrupt);
        File.WriteAllBytes(Backup, good);

        Assert.True(StoreFile.Quarantine(Main, out var firstKeptBackup));
        Assert.NotNull(firstKeptBackup);
        Assert.StartsWith("store.json.before-damage-", firstKeptBackup, StringComparison.Ordinal);

        // Second call with identical contents must not pile up duplicate copies.
        Assert.True(StoreFile.Quarantine(Main, out var secondKeptBackup));
        Assert.Equal(firstKeptBackup, secondKeptBackup);

        var corruptCopy = Assert.Single(Directory.GetFiles(_root, "store.json.corrupt-*"));
        var backupCopy = Assert.Single(Directory.GetFiles(_root, "store.json.before-damage-*"));
        Assert.Equal(corrupt, File.ReadAllBytes(corruptCopy));
        Assert.Equal(good, File.ReadAllBytes(backupCopy));
        Assert.Equal(corrupt, File.ReadAllBytes(Main));
        Assert.Equal(good, File.ReadAllBytes(Backup));
    }

    [Fact]
    public void Quarantine_does_not_duplicate_backup_when_bak_matches_corrupt_bytes()
    {
        var corrupt = "{ same"u8.ToArray();
        File.WriteAllBytes(Main, corrupt);
        File.WriteAllBytes(Backup, corrupt);

        Assert.True(StoreFile.Quarantine(Main, out var keptBackup));
        Assert.Null(keptBackup);
        Assert.Single(Directory.GetFiles(_root, "store.json.corrupt-*"));
        Assert.Empty(Directory.GetFiles(_root, "store.json.before-damage-*"));
    }

    [Fact]
    public void Quarantine_still_copies_corrupt_bak_but_does_not_report_it_as_last_good()
    {
        var corrupt = "{ broken"u8.ToArray();
        var badBak = "{ also broken"u8.ToArray();
        File.WriteAllBytes(Main, corrupt);
        File.WriteAllBytes(Backup, badBak);

        Assert.True(StoreFile.Quarantine(Main, out var keptBackup));
        Assert.Null(keptBackup);
        var backupCopy = Assert.Single(Directory.GetFiles(_root, "store.json.before-damage-*"));
        Assert.Equal(badBak, File.ReadAllBytes(backupCopy));
    }
}
