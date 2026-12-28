using System.Runtime.InteropServices;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Whatever goes wrong while a file or its backup is written, the old one stays whole and nothing is left behind.</summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private string Main => Path.Combine(_root, "data.json");
    private string Backup => Main + ".bak";

    public AtomicFileTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existing, IntPtr security);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int PosixLink(string oldpath, string newpath);

    private static bool MakeHardLink(string newName, string existing) =>
        OperatingSystem.IsWindows()
            ? CreateHardLink(newName, existing, IntPtr.Zero)
            : PosixLink(existing, newName) == 0;

    private string[] Names() => Directory.GetFiles(_root).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void A_write_that_fails_half_way_keeps_the_old_file_and_removes_only_its_own_temp_file()
    {
        File.WriteAllText(Main, "old");
        File.WriteAllText(Main + ".12345678.tmp", "not ours");
        var error = Record.Exception(() => AtomicFile.Write(Main, file =>
        {
            file.Write(new byte[10000]);
            throw new IOException("disk full");
        }));
        Assert.Equal("disk full", Assert.IsType<IOException>(error).Message);
        Assert.Equal("old", File.ReadAllText(Main));
        Assert.Equal(new[] { "data.json", "data.json.12345678.tmp" }, Names());
    }

    [Theory]
    [InlineData(1, true)]       // ERROR_INVALID_FUNCTION
    [InlineData(50, true)]      // ERROR_NOT_SUPPORTED
    [InlineData(5, false)]      // ERROR_ACCESS_DENIED
    [InlineData(112, false)]    // ERROR_DISK_FULL
    [InlineData(1117, false)]   // ERROR_IO_DEVICE
    public void Only_a_drive_that_cannot_flush_saves_without_it(int code, bool saves)
    {
        File.WriteAllText(Main, "old");
        var error = Record.Exception(() => AtomicFile.Write(Main, file => file.Write("new"u8), _ => throw new IOException("flush", unchecked((int)0x80070000) | code)));
        if (saves) Assert.Null(error);
        else Assert.Equal("flush", Assert.IsType<IOException>(error).Message);
        Assert.Equal(saves ? "new" : "old", File.ReadAllText(Main));
        Assert.Equal(new[] { "data.json" }, Names());
    }

    [Fact]
    public void A_file_that_cannot_be_replaced_throws_and_leaves_no_temp_file()
    {
        File.WriteAllText(Main, "old");
        using (new FileStream(Main, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (var i = 0; i < 3; i++)
                Assert.True(Record.Exception(() => AtomicFile.WriteAllText(Main, "new")) is IOException or UnauthorizedAccessException);
        }
        Assert.Equal("old", File.ReadAllText(Main));
        Assert.Equal(new[] { "data.json" }, Names());
    }

    [Fact]
    public void Text_is_written_as_utf8_without_a_mark_in_front()
    {
        AtomicFile.WriteAllText(Main, "\u00e9");
        Assert.Equal(new byte[] { 0xC3, 0xA9 }, File.ReadAllBytes(Main));
        AtomicFile.WriteAllText(Main, "");
        Assert.Empty(File.ReadAllBytes(Main));
        Assert.Equal(new[] { "data.json" }, Names());
    }

    [Fact]
    public void The_backup_is_replaced_as_a_whole_and_never_written_in_place()
    {
        File.WriteAllText(Main, "second");
        File.WriteAllText(Backup, "first");
        var old = Path.Combine(_root, "second-name");   // of the same file, so it shows what happens to the old content
        Assert.True(MakeHardLink(old, Backup));
        StoreFile.Backup(Main);
        Assert.Equal("second", File.ReadAllText(Backup));
        Assert.Equal("first", File.ReadAllText(old));   // another file took its place
        Assert.Equal(new[] { "data.json", "data.json.bak", "second-name" }, Names());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_backup_that_cannot_be_replaced_stays_whole_and_the_save_goes_on(bool readOnly)
    {
        File.WriteAllText(Main, "second");
        File.WriteAllText(Backup, "first");
        if (readOnly) File.SetAttributes(Backup, FileAttributes.ReadOnly);
        try
        {
            using (readOnly ? null : new FileStream(Backup, FileMode.Open, FileAccess.Read, FileShare.Read)) StoreFile.WriteText(Main, "third");
            Assert.Equal("first", File.ReadAllText(Backup));
        }
        finally { File.SetAttributes(Backup, FileAttributes.Normal); }
        Assert.Equal("third", File.ReadAllText(Main));
        Assert.Equal(new[] { "data.json", "data.json.bak" }, Names());
    }
}
