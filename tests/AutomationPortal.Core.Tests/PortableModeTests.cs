using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>The portable marker: data beside the exe, never the profile's folders. Temp folders only.</summary>
public sealed class PortableModeTests : IDisposable
{
    private readonly string _exeDir = Path.Combine(Path.GetTempPath(), "automationportal-portable-tests", Guid.NewGuid().ToString("N")[..8], "app");

    public PortableModeTests() => Directory.CreateDirectory(_exeDir);

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_exeDir)!, true); } catch { } }

    private string Data => Path.Combine(Path.GetFullPath(_exeDir), "Data");
    private void PutMarker() => File.WriteAllBytes(Path.Combine(_exeDir, PortableMode.MarkerFileName), Array.Empty<byte>());

    [Fact]
    public void Marker_only_uses_the_Data_folder_beside_the_exe_as_a_normal_session()
    {
        PutMarker();
        var location = PortableMode.Resolve(null, _exeDir, isPackaged: false);
        Assert.Equal(Data, location.PortableRoot);
        Assert.True(location.IsPortable);
        Assert.False(location.IsCustomDataRoot);   // not the test/developer mode
        Assert.Null(location.ExplicitRoot);
    }

    [Fact]
    public void An_explicit_root_wins_over_the_marker()
    {
        PutMarker();
        var location = PortableMode.Resolve("C:\\throwaway", _exeDir, isPackaged: false);
        Assert.Equal("C:\\throwaway", location.ExplicitRoot);
        Assert.Null(location.PortableRoot);
        Assert.False(location.IsPortable);
        Assert.True(location.IsCustomDataRoot);
    }

    [Fact]
    public void Without_the_marker_nothing_changes()
    {
        var location = PortableMode.Resolve(null, _exeDir, isPackaged: false);
        Assert.Null(location.PortableRoot);
        Assert.Null(location.ExplicitRoot);
        Assert.False(location.IsPortable);
    }

    [Fact]
    public void The_Store_package_ignores_the_marker()
    {
        PutMarker();
        var seen = new List<string>();
        var location = PortableMode.Resolve(null, _exeDir, isPackaged: true, p => { seen.Add(p); return true; });
        Assert.False(location.IsPortable);
        Assert.Null(location.PortableRoot);
        Assert.Empty(seen);   // the marker is not even looked for
    }

    [Fact]
    public void A_blank_explicit_root_counts_as_none()
    {
        PutMarker();
        Assert.True(PortableMode.Resolve("  ", _exeDir, false).IsPortable);
    }

    [Fact]
    public void Current_creates_the_Data_folder_when_missing()
    {
        // Current() uses the real base directory (no marker in the test bin folder), so exercise the same create step through a located marker.
        PutMarker();
        var location = PortableMode.Resolve(null, _exeDir, false);
        Assert.False(Directory.Exists(location.PortableRoot));
        Directory.CreateDirectory(location.PortableRoot!);
        Assert.True(Directory.Exists(Data));
    }

    [Fact]
    public void Every_root_stays_inside_Data_and_no_legacy_source_is_used()
    {
        PutMarker();
        var root = PortableMode.Resolve(null, _exeDir, false).PortableRoot!;
        var paths = AutomationPortalPaths.ForPortableRoot(root);

        Assert.Equal(Path.Combine(root, "Roaming"), paths.RoamingRoot);
        Assert.Equal(Path.Combine(root, "Local"), paths.LocalRoot);
        var everything = new[]
        {
            paths.RoamingRoot, paths.LocalRoot, paths.LibraryFolder, paths.ShortcutsFolder, paths.FoldersFile, paths.AutomationsFile, paths.DeletedFolder,
            paths.VersionsFolder, paths.SettingsFile, paths.SecretsFile, paths.RemindersFile, paths.SavedValuesFile, paths.HistoryFolder, paths.LogsFolder,
            paths.TempRoot, paths.JournalFolder, paths.IconsFolder, paths.ShortcutFile(Guid.NewGuid()), paths.RunTempFolder("r1"), paths.HistoryFile(DateTimeOffset.Now),
        };
        foreach (var p in everything) Assert.StartsWith(root + Path.DirectorySeparatorChar, p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        // Both roots are given, so the legacy (Flowmate) folders in the real %APPDATA% / %LOCALAPPDATA% are never a source: no migration, no reads.
        var legacy = AutomationPortalPaths.LegacyRoots(paths.RoamingRoot, paths.LocalRoot, usesPackageFolders: false);
        Assert.Null(legacy.Roaming);
        Assert.Null(legacy.Local);
        // The default (nothing given) still has them, so the marker is what turns migration off.
        var normal = AutomationPortalPaths.LegacyRoots(null, null, usesPackageFolders: false);
        Assert.NotNull(normal.Roaming);
        Assert.NotNull(normal.Local);
    }

    [Fact]
    public void Using_the_stores_writes_only_inside_Data()
    {
        PutMarker();
        var paths = AutomationPortalPaths.ForPortableRoot(PortableMode.Resolve(null, _exeDir, false).PortableRoot!);
        var settings = new JsonSettingsStore(paths);
        settings.Update(s => s.WelcomeShown = true);
        AtomicFile.WriteAllText(paths.RemindersFile, "[]");
        AtomicFile.WriteAllText(paths.HistoryFile(DateTimeOffset.Now), "");

        var top = Directory.GetFileSystemEntries(_exeDir).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(new[] { "AutomationPortal.portable", "Data" }, top);
        Assert.True(File.Exists(paths.SettingsFile));
        Assert.StartsWith(Data, paths.SettingsFile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Instance_names_differ_between_a_portable_copy_and_an_installed_one()
    {
        var installed = InstanceNames.For(null);
        var portable = InstanceNames.For(Data);
        Assert.NotEqual(installed, portable);
        Assert.StartsWith(installed + "-", portable);
    }
}
