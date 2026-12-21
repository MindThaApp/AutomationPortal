using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AutomationPortal.App.Tests;

public class PackagingHardeningTests
{
    private static readonly Regex HiddenToolPathRegex = new(
        @"(?i)(?:[\\/]\.[a-z0-9_-]+[\\/]worktrees[\\/]|[\\/]\.worktrees[\\/]|C:[\\/]Users[\\/][^\\/]+[\\/]\.[a-z0-9_-]+[\\/])",
        RegexOptions.Compiled);

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static (int ExitCode, string Output) RunProcess(string fileName, string arguments, string workingDirectory)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        var sync = new object();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (sync) sb.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (sync) sb.AppendLine(e.Data); };
        Assert.True(proc.Start(), $"Failed to start {fileName}");
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        if (!proc.WaitForExit(120_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            Assert.Fail($"{fileName} {arguments} timed out.");
        }
        proc.WaitForExit();
        lock (sync) return (proc.ExitCode, sb.ToString());
    }

    private static List<string> ScanDirectoryForLeaks(string dir, string repoRoot)
    {
        var literals = new List<(string Name, string Needle, bool WholeWord)>();

        void AddPath(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var back = value.Replace('/', '\\');
            var fwd = value.Replace('\\', '/');
            literals.Add((name, back, false));
            if (!string.Equals(fwd, back, StringComparison.Ordinal))
                literals.Add((name, fwd, false));
        }

        AddPath("DevRoot", @"C:\Dev\");
        AddPath("RepoRoot", repoRoot);
        AddPath("UserProfile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        AddPath("LocalAppData", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        AddPath("NuGetPackages", Environment.GetEnvironmentVariable("NUGET_PACKAGES"));

        var userNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(Environment.UserName)) userNames.Add(Environment.UserName);
        var profileLeaf = Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'));
        if (!string.IsNullOrWhiteSpace(profileLeaf)) userNames.Add(profileLeaf);

        foreach (var user in userNames)
        {
            AddPath("UserSegment", $@"\Users\{user}\");
            if (user.Length >= 6)
                literals.Add(("UserToken", user, true));
        }

        static bool IsWordBoundary(string text, int index, int length)
        {
            static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
            if (index > 0 && IsWordChar(text[index - 1])) return false;
            var after = index + length;
            if (after < text.Length && IsWordChar(text[after])) return false;
            return true;
        }

        var leaks = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            var rel = Path.GetRelativePath(dir, file);
            var encodings = new (string Name, string Text)[]
            {
                ("UTF-8", Encoding.UTF8.GetString(bytes)),
                ("UTF-16LE", Encoding.Unicode.GetString(bytes)),
            };

            foreach (var (encName, text) in encodings)
            {
                foreach (var (ruleName, needle, wholeWord) in literals)
                {
                    var idx = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                    while (idx >= 0)
                    {
                        if (!wholeWord || IsWordBoundary(text, idx, needle.Length))
                        {
                            leaks.Add($"[{ruleName}] {rel} ({encName})");
                            break;
                        }
                        idx = text.IndexOf(needle, idx + 1, StringComparison.OrdinalIgnoreCase);
                    }
                }

                if (text.Contains("\\.", StringComparison.Ordinal) || text.Contains("/.", StringComparison.Ordinal))
                {
                    if (HiddenToolPathRegex.IsMatch(text))
                        leaks.Add($"[HiddenToolPath] {rel} ({encName})");
                }
            }
        }

        return leaks;
    }

    [Fact]
    public void DirectoryBuildProps_enforces_deterministic_expanded_PathMap_and_Release_NoPdb()
    {
        var root = Root();
        var propsPath = Path.Combine(root, "Directory.Build.props");
        var doc = XDocument.Load(propsPath);
        var xml = File.ReadAllText(propsPath);

        Assert.Equal("true", doc.Descendants("Deterministic").FirstOrDefault()?.Value);
        Assert.Contains("ContinuousIntegrationBuild", xml);
        Assert.Contains("PublishRelease", xml);
        Assert.Contains("<NoPdb", xml);
        Assert.Contains("<DebugType>embedded</DebugType>", xml);
        Assert.Contains("<DebugSymbols>true</DebugSymbols>", xml);
        Assert.Contains("<CopyOutputSymbolsToPublishDirectory>false</CopyOutputSymbolsToPublishDirectory>", xml);
        Assert.Contains("<CopyOutputSymbolsToOutputDirectory>false</CopyOutputSymbolsToOutputDirectory>", xml);

        var pathMapText = string.Join(",", doc.Descendants("PathMap").Select(e => e.Value));
        Assert.Contains("$(MSBuildThisFileDirectory)=/_/", pathMapText);
        Assert.Contains(@"C:\Dev\=/_/dev/", pathMapText);
        Assert.Contains(@"$(USERPROFILE)\.nuget\packages\=/_/nuget/", pathMapText);
        Assert.Contains(@"$(USERPROFILE)\=/_/user/", pathMapText);
        Assert.Contains("$(NUGET_PACKAGES)", xml);
        Assert.Contains("$(LOCALAPPDATA)", xml);

        var packagingProps = File.ReadAllText(Path.Combine(root, "Directory.Packaging.props"));
        Assert.Contains("'$(NoPdb)' != 'true'", packagingProps);

        var packScript = File.ReadAllText(Path.Combine(root, "scripts", "pack.ps1"));
        Assert.Contains("-p:NoPdb=false", packScript);
    }

    [Fact]
    public void DirectoryBuildTargets_and_Props_map_all_and_on_disk_repo_root_casings()
    {
        var root = Root();
        var propsPath = Path.Combine(root, "Directory.Build.props");
        var targetsPath = Path.Combine(root, "Directory.Build.targets");

        Assert.True(File.Exists(propsPath), "Directory.Build.props is missing.");
        Assert.True(File.Exists(targetsPath), "Directory.Build.targets is missing.");

        var propsDoc = XDocument.Load(propsPath);
        var propsElements = propsDoc.Descendants().ToList();
        Assert.Contains(propsElements, e => e.Name.LocalName == "_RepoRootTail");
        Assert.Contains(propsElements, e => e.Name.LocalName == "_RepoRootCasings");
        var pathMapText = string.Join(",", propsElements
            .Where(e => e.Name.LocalName == "PathMap")
            .Select(e => e.Value));
        Assert.Contains("$(_RepoRootCasings)", pathMapText, StringComparison.Ordinal);

        var targetsDoc = XDocument.Load(targetsPath);
        var usingTask = targetsDoc.Descendants("UsingTask")
            .FirstOrDefault(t => (string?)t.Attribute("TaskName") == "ApCanonicalCasePath");
        Assert.NotNull(usingTask);
        Assert.Equal("RoslynCodeTaskFactory", (string?)usingTask!.Attribute("TaskFactory"));

        var target = targetsDoc.Descendants("Target")
            .FirstOrDefault(t => (string?)t.Attribute("Name") == "_ApPathMapOnDiskCasing");
        Assert.NotNull(target);
        Assert.Contains("CoreCompile", (string?)target!.Attribute("BeforeTargets") ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("_OnDiskTail", target.ToString(), StringComparison.Ordinal);
        Assert.Contains("PathMap", target.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void PackagingScripts_have_valid_PowerShell_AST_and_Store_DryRun_succeeds()
    {
        var root = Root();
        var scripts = new[]
        {
            Path.Combine(root, "scripts", "publish.ps1"),
            Path.Combine(root, "scripts", "package-msix.ps1"),
            Path.Combine(root, "scripts", "bundle-msix.ps1"),
            Path.Combine(root, "scripts", "pack.ps1"),
            Path.Combine(root, "scripts", "check-leaks.ps1"),
        };

        foreach (var script in scripts)
        {
            Assert.True(File.Exists(script), $"Missing script: {script}");
            var cmd = $"-NoProfile -NonInteractive -Command \"$e=$null;$t=$null;[void][System.Management.Automation.Language.Parser]::ParseFile('{script.Replace("'", "''")}',[ref]$t,[ref]$e);if($e.Count -gt 0){{$e|ForEach-Object{{$_.Message}};exit 1}}\"";
            var (code, output) = RunProcess("powershell.exe", cmd, root);
            Assert.True(code == 0, $"PowerShell AST parse failed for {script}: {output}");
        }

        var buildsDir = Path.Combine(root, "builds");
        var buildsExisted = Directory.Exists(buildsDir);

        foreach (var args in new[]
        {
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(root, "scripts", "package-msix.ps1")}\" -Flavor store -DryRun",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(root, "scripts", "package-msix.ps1")}\" -Arch x64 -Flavor store -DryRun",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(root, "scripts", "publish.ps1")}\" -DryRun",
        })
        {
            var (code, output) = RunProcess("powershell.exe", args, root);
            Assert.True(code == 0, $"DryRun failed ({args}): {output}");
            Assert.Contains("[DryRun]", output);
        }

        if (!buildsExisted)
            Assert.False(Directory.Exists(buildsDir), "DryRun must not create builds/ directory.");
    }

    [Fact]
    public void All_20_App_and_Editor_resx_files_are_valid_xml_with_matching_keys_and_manifest_languages()
    {
        var root = Root();
        foreach (var project in new[] { "AutomationPortal.App", "AutomationPortal.Editor" })
        {
            var dir = Path.Combine(root, "src", project);
            var files = Directory.GetFiles(dir, "Strings*.resx");
            Assert.Equal(20, files.Length);

            var baseDoc = XDocument.Load(Path.Combine(dir, "Strings.resx"));
            var baseKeys = baseDoc.Descendants("data")
                .Select(e => (string?)e.Attribute("name"))
                .Where(n => n is not null)
                .ToHashSet(StringComparer.Ordinal);
            Assert.NotEmpty(baseKeys);

            foreach (var file in files)
            {
                var doc = XDocument.Load(file);
                var keys = doc.Descendants("data")
                    .Select(e => (string?)e.Attribute("name"))
                    .Where(n => n is not null)
                    .ToHashSet(StringComparer.Ordinal);
                Assert.True(baseKeys.SetEquals(keys), $"Key parity mismatch in {file}");
            }
        }

        var manifest = XDocument.Load(Path.Combine(root, "packaging", "AppxManifest.store.template.xml"));
        XNamespace foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        var manifestLangs = manifest.Descendants(foundation + "Resource")
            .Select(e => (string?)e.Attribute("Language"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        Assert.Equal(20, manifestLangs.Count);
    }

    [Fact]
    public void Scratch_Release_publish_to_temp_has_zero_pdbs_and_zero_path_leaks()
    {
        var root = Root();
        var scratch = Path.Combine(Path.GetTempPath(), $"ap-pack-rel-{Guid.NewGuid():N}");
        try
        {
            var proj = Path.Combine(root, "src", "AutomationPortal.App", "AutomationPortal.App.csproj");
            var (code, output) = RunProcess(
                "dotnet",
                $"publish \"{proj}\" -c Release -p:Platform=x64 -o \"{scratch}\" --no-restore --disable-build-servers -p:UseSharedCompilation=false -v q --nologo",
                root);
            Assert.True(code == 0, $"Scratch Release publish failed: {output}");

            var pdbs = Directory.GetFiles(scratch, "*.pdb", SearchOption.AllDirectories);
            Assert.Empty(pdbs);
            Assert.True(File.Exists(Path.Combine(scratch, "AutomationPortal.exe")));
            Assert.True(File.Exists(Path.Combine(scratch, "AutomationPortal.dll")));

            var leaks = ScanDirectoryForLeaks(scratch, root);
            Assert.True(leaks.Count == 0, "Leaks found in Release publish:" + Environment.NewLine + string.Join(Environment.NewLine, leaks));
        }
        finally
        {
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
            Assert.False(Directory.Exists(scratch));
        }
    }

    [Fact]
    public void Scratch_Debug_build_to_temp_preserves_pdbs_with_zero_path_leaks()
    {
        var root = Root();
        var scratch = Path.Combine(Path.GetTempPath(), $"ap-pack-dbg-{Guid.NewGuid():N}");
        try
        {
            var proj = Path.Combine(root, "src", "AutomationPortal.App", "AutomationPortal.App.csproj");
            var (code, output) = RunProcess(
                "dotnet",
                $"build \"{proj}\" -c Debug -p:Platform=x64 -o \"{scratch}\" --no-restore --disable-build-servers -p:UseSharedCompilation=false -v q --nologo",
                root);
            Assert.True(code == 0, $"Scratch Debug build failed: {output}");

            var pdbs = Directory.GetFiles(scratch, "*.pdb", SearchOption.AllDirectories);
            Assert.NotEmpty(pdbs);
            Assert.Contains(pdbs, p => Path.GetFileName(p).Equals("AutomationPortal.pdb", StringComparison.OrdinalIgnoreCase));

            var leaks = ScanDirectoryForLeaks(scratch, root);
            Assert.True(leaks.Count == 0, "Leaks found in Debug build/PDBs:" + Environment.NewLine + string.Join(Environment.NewLine, leaks));
        }
        finally
        {
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
            Assert.False(Directory.Exists(scratch));
        }
    }
}
