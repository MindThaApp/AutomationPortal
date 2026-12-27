using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Saving a <c>.autoportal</c> file writes safely via a flushed temp file and leaves no temp file behind.</summary>
public sealed class ShortcutPackageSaveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);

    public ShortcutPackageSaveTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static Shortcut Make(string name)
    {
        var b = new ShortcutBuilder(name);
        b.Add("flow.nothing");
        return b.Build();
    }

    [Fact]
    public void An_export_can_leave_typed_header_values_out()
    {
        var s = Make("Fetch");
        Assert.False(ShortcutPackage.HasTypedHeaders(s));
        s.Actions.Add(ActionInstance.Create("web.fetch", ("url", ParamValue.Text("https://a.test")), ("headers", ParamValue.Dict(
            ("X-Api-Key", ParamValue.Text("k-123")), ("Authorization", ParamValue.Text("Bearer k-456", VarRef.Named("x"))), ("X-Var", ParamValue.Named("token"))))));
        Assert.True(ShortcutPackage.HasTypedHeaders(s));

        var clean = ShortcutPackage.WithoutTypedHeaders(s);
        var file = ShortcutPackage.Serialize(clean);
        Assert.DoesNotContain("k-123", file);
        Assert.DoesNotContain("k-456", file);
        Assert.Contains("X-Api-Key", file);
        Assert.Contains("token", file);
        Assert.False(ShortcutPackage.HasTypedHeaders(clean));
        Assert.Contains("k-123", ShortcutPackage.Serialize(s));   // the user's own shortcut is not changed
    }

    private string[] Entries(string dir) =>
        Directory.GetFileSystemEntries(dir).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void Save_writes_utf8_without_bom_round_trips_and_leaves_no_temp_file()
    {
        var dir = Path.Combine(_root, "nested");
        var path = Path.Combine(dir, "sample.autoportal");
        var shortcut = Make("Caf\u00e9");

        ShortcutPackage.Save(shortcut, path);

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var loaded = ShortcutPackage.Load(path);
        Assert.Equal(shortcut.Id, loaded.Id);
        Assert.Equal("Caf\u00e9", loaded.Name);
        Assert.Equal(new[] { "sample.autoportal" }, Entries(dir));
    }

    [Fact]
    public void Save_replaces_existing_file_and_leaves_no_temp_file()
    {
        var path = Path.Combine(_root, "sample.autoportal");
        ShortcutPackage.Save(Make("First"), path);
        var second = Make("Second");

        ShortcutPackage.Save(second, path);

        var loaded = ShortcutPackage.Load(path);
        Assert.Equal(second.Id, loaded.Id);
        Assert.Equal("Second", loaded.Name);
        Assert.Equal(new[] { "sample.autoportal" }, Entries(_root));
    }

    [Fact]
    public void Save_throws_library_exception_and_cleans_up_temp_when_target_cannot_be_replaced()
    {
        var path = Path.Combine(_root, "blocked.autoportal");
        Directory.CreateDirectory(path);

        Assert.Throws<LibraryException>(() => ShortcutPackage.Save(Make("Nope"), path));

        Assert.True(Directory.Exists(path));
        Assert.Equal(new[] { "blocked.autoportal" }, Entries(_root));
    }

    [Fact]
    public void Save_does_not_remove_unrelated_temp_files_on_failure()
    {
        var path = Path.Combine(_root, "blocked.autoportal");
        var other = path + ".12345678.tmp";
        Directory.CreateDirectory(path);
        File.WriteAllText(other, "keep");

        Assert.Throws<LibraryException>(() => ShortcutPackage.Save(Make("Nope"), path));

        Assert.Equal("keep", File.ReadAllText(other));
        Assert.Equal(new[] { "blocked.autoportal", "blocked.autoportal.12345678.tmp" }, Entries(_root));
    }
}
