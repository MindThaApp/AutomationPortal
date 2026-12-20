using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ConflictVersionBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-conflict-ver-" + Guid.NewGuid().ToString("N"));
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static Shortcut Make(Guid id, string name) { var b = new ShortcutBuilder(name); b.Add("flow.nothing"); var s = b.Build(); s.Id = id; return s; }

    [Fact]
    public void Save_WithTwoConflictingCopiesDifferentContent_KeepsBothInVersions()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        File.WriteAllText(Paths.ShortcutFile(id), AutomationPortalJson.Serialize(Make(id, "Main Copy"), indented: true));
        File.WriteAllText(Path.Combine(Paths.ShortcutsFolder, $"{id:N}-DESKTOP-CONFLICT.json"), AutomationPortalJson.Serialize(Make(id, "Conflict Copy"), indented: true));

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make(id, "Updated Copy"));

        var versions = lib.Versions.List(id);
        Assert.Equal(2, versions.Count);
        Assert.Contains(versions, v => v.Name == "Main Copy");
        Assert.Contains(versions, v => v.Name == "Conflict Copy");
    }

    [Fact]
    public void Save_WithDuplicateIdenticalToMain_KeepsSingleVersion()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        var json = AutomationPortalJson.Serialize(Make(id, "Same Copy"), indented: true);
        File.WriteAllText(Paths.ShortcutFile(id), json);
        File.WriteAllText(Path.Combine(Paths.ShortcutsFolder, $"{id:N}-CONFLICT.json"), json);

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make(id, "Updated Copy"));

        var versions = lib.Versions.List(id);
        Assert.Single(versions);
    }

    [Fact]
    public void Save_Repeatedly_WithTheSameConflictingCopy_KeepsItOnlyOnce()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        File.WriteAllText(Paths.ShortcutFile(id), AutomationPortalJson.Serialize(Make(id, "Main Copy"), indented: true));
        File.WriteAllText(Path.Combine(Paths.ShortcutsFolder, $"{id:N}-DESKTOP-CONFLICT.json"), AutomationPortalJson.Serialize(Make(id, "Conflict Copy"), indented: true));

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make(id, "Edit 1"));
        lib.Save(Make(id, "Edit 2"));
        lib.Save(Make(id, "Edit 3"));

        // The conflicting copy is on disk after every save, but it is kept once; later saves must not fill the history with it.
        var copies = lib.Versions.List(id).Count(v => v.Name == "Conflict Copy");
        Assert.Equal(1, copies);
    }

    [Fact]
    public void Save_WhenOneConflictingCopyIsLockedOrUnreadable_StillBacksUpOthersAndSaves()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        File.WriteAllText(Paths.ShortcutFile(id), AutomationPortalJson.Serialize(Make(id, "Main Copy"), indented: true));
        var lockedDup = Path.Combine(Paths.ShortcutsFolder, $"{id:N}-LOCKED.json");
        File.WriteAllText(lockedDup, AutomationPortalJson.Serialize(Make(id, "Locked Copy"), indented: true));

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        using (var _ = new FileStream(lockedDup, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            lib.Save(Make(id, "Saved Despite Lock"));
        }

        Assert.Equal("Saved Despite Lock", lib.All.FirstOrDefault(x => x.Id == id)?.Name);
        Assert.Contains(lib.Versions.List(id), v => v.Name == "Main Copy");
        Assert.Contains("Saved Despite Lock", File.ReadAllText(Paths.ShortcutFile(id)));
    }
}
