using AutomationPortal.Core;
using AutomationPortal.Core.Models;
using AutomationPortal.Core.Storage;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ConflictVersionBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-conflict-ver-" + Guid.NewGuid().ToString("N"));
    private AppPaths Paths => new(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static Shortcut Make(Guid id, string name) => new()
    {
        Id = id,
        Name = name,
        Steps = [new StepInstance { ActionId = "text.copy", Parameters = new() { ["text"] = name } }],
    };

    [Fact]
    public void Save_WithTwoConflictingCopiesDifferentContent_KeepsBothInVersions()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsDir);
        File.WriteAllText(Paths.ShortcutFile(id), AutomationPortalJson.Serialize(Make(id, "Main Copy"), indented: true));
        File.WriteAllText(Path.Combine(Paths.ShortcutsDir, $"{id:N}-DESKTOP-CONFLICT.json"), AutomationPortalJson.Serialize(Make(id, "Conflict Copy"), indented: true));

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make(id, "Updated Copy"));

        var versions = lib.Versions.List(id);
        Assert.Equal(2, versions.Count);
    }

    [Fact]
    public void Save_WithDuplicateIdenticalToMain_KeepsSingleVersion()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsDir);
        var json = AutomationPortalJson.Serialize(Make(id, "Same Copy"), indented: true);
        File.WriteAllText(Paths.ShortcutFile(id), json);
        File.WriteAllText(Path.Combine(Paths.ShortcutsDir, $"{id:N}-CONFLICT.json"), json);

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make(id, "Updated Copy"));

        var versions = lib.Versions.List(id);
        Assert.Single(versions);
    }

    [Fact]
    public void Save_WhenOneConflictingCopyIsLockedOrUnreadable_StillBacksUpOthersAndSaves()
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Paths.ShortcutsDir);
        File.WriteAllText(Paths.ShortcutFile(id), AutomationPortalJson.Serialize(Make(id, "Main Copy"), indented: true));
        var lockedDup = Path.Combine(Paths.ShortcutsDir, $"{id:N}-LOCKED.json");
        File.WriteAllText(lockedDup, AutomationPortalJson.Serialize(Make(id, "Locked Copy"), indented: true));

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        using (var _ = new FileStream(lockedDup, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            lib.Save(Make(id, "Saved Despite Lock"));
        }

        Assert.Equal("Saved Despite Lock", lib.Get(id)?.Name);
        Assert.NotEmpty(lib.Versions.List(id));
    }
}
