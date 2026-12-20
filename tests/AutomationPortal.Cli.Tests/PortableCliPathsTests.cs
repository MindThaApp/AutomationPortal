using System.IO;
using AutomationPortal.Cli;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Cli.Tests;

/// <summary>ap.exe next to the portable marker keeps every folder it resolves inside <c>&lt;exe folder&gt;\Data</c>.</summary>
public sealed class PortableCliPathsTests : IDisposable
{
    private readonly string _top = Path.Combine(Path.GetTempPath(), "automationportal-portable-cli-tests", Guid.NewGuid().ToString("N")[..8]);
    private string ExeDir => Path.Combine(_top, "app");

    public PortableCliPathsTests() => Directory.CreateDirectory(ExeDir);

    public void Dispose() { try { Directory.Delete(_top, true); } catch { } }

    [Fact]
    public void With_the_marker_beside_the_exe_every_resolved_root_is_inside_Data()
    {
        File.WriteAllBytes(Path.Combine(ExeDir, PortableMode.MarkerFileName), Array.Empty<byte>());
        var location = PortableMode.Resolve(null, ExeDir, isPackaged: false);
        var paths = CliHost.ResolveBasePaths(null, location);

        var data = Path.Combine(ExeDir, "Data");
        var all = new[]
        {
            paths.RoamingRoot, paths.LocalRoot, paths.LibraryFolder, paths.ShortcutsFolder, paths.FoldersFile, paths.AutomationsFile,
            paths.DeletedFolder, paths.VersionsFolder, paths.SettingsFile, paths.SecretsFile, paths.RemindersFile, paths.SavedValuesFile,
            paths.HistoryFolder, paths.LogsFolder, paths.TempRoot, paths.JournalFolder, paths.IconsFolder,
            paths.ShortcutFile(Guid.NewGuid()), paths.RunTempFolder("r1"), paths.HistoryFile(DateTimeOffset.Now),
        };
        foreach (var p in all)
            Assert.StartsWith(data + Path.DirectorySeparatorChar, p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        // Constructing the paths did not create anything outside the fake exe folder (the real profile is untouched).
        Assert.Empty(Directory.GetDirectories(_top).Where(d => !d.Equals(ExeDir, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void An_explicit_data_root_still_wins_over_the_marker()
    {
        File.WriteAllBytes(Path.Combine(ExeDir, PortableMode.MarkerFileName), Array.Empty<byte>());
        var location = PortableMode.Resolve(null, ExeDir, isPackaged: false);
        var root = Path.Combine(_top, "throwaway");
        var paths = CliHost.ResolveBasePaths(root, location);
        Assert.StartsWith(root + Path.DirectorySeparatorChar, paths.RoamingRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(root + Path.DirectorySeparatorChar, paths.LocalRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
