using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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
        if (!proc.WaitForExit(300_000))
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
        AddPath("ProjectsRoot", @"C:\Dev\Projects");
        AddPath("RepoRoot", repoRoot);
        AddPath("UserProfile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        AddPath("LocalAppData", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        AddPath("NuGetPackages", Environment.GetEnvironmentVariable("NUGET_PACKAGES"));

        const string devMarker = @"\Dev\";
        var devIdx = repoRoot.IndexOf(devMarker, StringComparison.OrdinalIgnoreCase);
        if (devIdx == 2 && repoRoot.Length > devIdx + devMarker.Length)
            AddPath("RepoTail", repoRoot[(devIdx + devMarker.Length)..]);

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

        var leaks = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            var rel = Path.GetRelativePath(dir, file);
            ScanBytesAndMpdbForLeaks(rel, bytes, literals, leaks);

            if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var docPath in ReadEmbeddedPdbDocuments(bytes))
                    CheckPdbDocumentPath(docPath, rel, "EmbeddedPdb", literals, leaks);
            }
            else if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var docPath in ReadPortablePdbDocuments(bytes))
                    CheckPdbDocumentPath(docPath, rel, "PortablePdb", literals, leaks);
            }
        }

        return leaks;
    }

    private const int MaxMpdbUncompressedBytes = 64 * 1024 * 1024;

    private static void ScanBytesAndMpdbForLeaks(
        string rel,
        byte[] bytes,
        List<(string Name, string Needle, bool WholeWord)> literals,
        List<string> leaks)
    {
        ScanRawSpanForLeaks(rel, bytes, literals, mpdbTag: null, leaks);

        var span = bytes.AsSpan();
        var searchFrom = 0;
        while (searchFrom <= bytes.Length - 9)
        {
            var relIdx = span[searchFrom..].IndexOf("MPDB"u8);
            if (relIdx < 0)
                break;

            var pos = searchFrom + relIdx;
            searchFrom = pos + 1;
            if (pos + 9 > bytes.Length)
                break;

            var uncompressedLength = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(pos + 4, 4));
            if (uncompressedLength <= 0 || uncompressedLength > MaxMpdbUncompressedBytes)
                continue;

            var decompressed = TryDecompressMpdb(bytes, pos + 8, uncompressedLength);
            if (decompressed is { Length: > 0 })
                ScanRawSpanForLeaks(rel, decompressed, literals, mpdbTag: "MPDB", leaks);
        }
    }

    private static void ScanRawSpanForLeaks(
        string rel,
        ReadOnlySpan<byte> data,
        List<(string Name, string Needle, bool WholeWord)> literals,
        string? mpdbTag,
        List<string> leaks)
    {
        var suffix = mpdbTag is null ? string.Empty : $", {mpdbTag}";
        foreach (var (ruleName, needle, wholeWord) in literals)
        {
            if (ContainsUtf8IgnoreCase(data, needle, wholeWord))
                leaks.Add($"[{ruleName}] {rel} (UTF-8{suffix})");
            if (ContainsUtf16IgnoreCase(data, needle, wholeWord))
                leaks.Add($"[{ruleName}] {rel} (UTF-16LE{suffix})");
        }

        var utf8Text = Encoding.UTF8.GetString(data);
        if ((utf8Text.Contains("\\.", StringComparison.Ordinal) || utf8Text.Contains("/.", StringComparison.Ordinal)) &&
            HiddenToolPathRegex.IsMatch(utf8Text))
        {
            leaks.Add($"[HiddenToolPath] {rel} (UTF-8{suffix})");
        }

        var utf16Even = Encoding.Unicode.GetString(data);
        var utf16Odd = data.Length >= 3 ? Encoding.Unicode.GetString(data[1..]) : string.Empty;
        if (((utf16Even.Contains("\\.", StringComparison.Ordinal) || utf16Even.Contains("/.", StringComparison.Ordinal)) &&
             HiddenToolPathRegex.IsMatch(utf16Even)) ||
            ((utf16Odd.Contains("\\.", StringComparison.Ordinal) || utf16Odd.Contains("/.", StringComparison.Ordinal)) &&
             HiddenToolPathRegex.IsMatch(utf16Odd)))
        {
            leaks.Add($"[HiddenToolPath] {rel} (UTF-16LE{suffix})");
        }
    }

    private static byte[]? TryDecompressMpdb(byte[] data, int offset, int expectedLength)
    {
        try
        {
            using var compressed = new MemoryStream(data, offset, data.Length - offset, writable: false);
            using var deflate = new DeflateStream(compressed, CompressionMode.Decompress);
            using var output = new MemoryStream(Math.Min(expectedLength, 65536));
            Span<byte> buffer = stackalloc byte[8192];
            var total = 0;
            int read;
            while ((read = deflate.Read(buffer)) > 0)
            {
                total += read;
                if (total > MaxMpdbUncompressedBytes)
                    return null;

                output.Write(buffer[..read]);
            }

            return output.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static bool ContainsUtf8IgnoreCase(ReadOnlySpan<byte> data, string needle, bool wholeWord) =>
        ContainsEncodedIgnoreCase(data, Encoding.UTF8.GetBytes(needle.ToLowerInvariant()), step: 1, wholeWord);

    private static bool ContainsUtf16IgnoreCase(ReadOnlySpan<byte> data, string needle, bool wholeWord) =>
        ContainsEncodedIgnoreCase(data, Encoding.Unicode.GetBytes(needle.ToLowerInvariant()), step: 2, wholeWord);

    private static bool IsAsciiWordByte(byte b) =>
        b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (byte)'_';

    private static bool ContainsEncodedIgnoreCase(ReadOnlySpan<byte> data, ReadOnlySpan<byte> needleLower, int step, bool wholeWord)
    {
        if (needleLower.Length == 0 || data.Length < needleLower.Length) return false;
        byte f0 = needleLower[0];
        byte f0Upper = f0 is >= (byte)'a' and <= (byte)'z' ? (byte)(f0 - 32) : f0;
        var pos = 0;
        while (pos <= data.Length - needleLower.Length)
        {
            var idx = f0 == f0Upper
                ? data[pos..].IndexOf(f0)
                : data[pos..].IndexOfAny(f0, f0Upper);
            if (idx < 0) return false;
            var candidate = pos + idx;
            if (candidate + needleLower.Length > data.Length) return false;

            var match = true;
            for (var j = 1; j < needleLower.Length; j++)
            {
                var b = data[candidate + j];
                if ((step == 1 || (j & 1) == 0) && b is >= (byte)'A' and <= (byte)'Z')
                    b = (byte)(b + 32);
                if (b != needleLower[j])
                {
                    match = false;
                    break;
                }
            }

            if (match && wholeWord)
            {
                var end = candidate + needleLower.Length;
                bool leftBlocked = step == 1
                    ? candidate > 0 && IsAsciiWordByte(data[candidate - 1])
                    : candidate >= 2 && data[candidate - 1] == 0 && IsAsciiWordByte(data[candidate - 2]);
                bool rightBlocked = step == 1
                    ? end < data.Length && IsAsciiWordByte(data[end])
                    : end + 1 < data.Length && data[end + 1] == 0 && IsAsciiWordByte(data[end]);
                if (leftBlocked || rightBlocked)
                    match = false;
            }

            if (match) return true;
            pos = candidate + 1;
        }
        return false;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void LeakScanner_detects_utf8_and_utf16_paths_at_any_byte_offset(int byteOffset, bool utf16)
    {
        const string needle = @"C:\Build\Sample\UserWorkspace\Project";
        const string planted = @"c:\bUiLd\SaMpLe\UserWorkspace\Project\Src\File.cs";
        const string clean = @"C:\Other\Clean\Workspace\Item\Src\File.cs";

        var encoding = utf16 ? Encoding.Unicode : Encoding.UTF8;
        var literals = new List<(string Name, string Needle, bool WholeWord)> { ("SamplePath", needle, false) };

        var leakingHits = new List<string>();
        ScanBytesAndMpdbForLeaks("sample.dll", BuildPaddedPayload(byteOffset, encoding.GetBytes(planted)), literals, leakingHits);
        Assert.NotEmpty(leakingHits);

        var cleanHits = new List<string>();
        ScanBytesAndMpdbForLeaks("sample.dll", BuildPaddedPayload(byteOffset, encoding.GetBytes(clean)), literals, cleanHits);
        Assert.Empty(cleanHits);
    }

    [Fact]
    public void LeakScanner_detects_paths_inside_compressed_MPDB_and_ignores_corrupt_MPDB_markers()
    {
        const string needle = @"C:\Build\Sample\UserWorkspace\Project";
        const string planted = @"c:\bUiLd\SaMpLe\UserWorkspace\Project\Src\File.cs";
        const string clean = @"C:\Other\Clean\Workspace\Item\Src\File.cs";
        var literals = new List<(string Name, string Needle, bool WholeWord)> { ("SamplePath", needle, false) };

        Encoding[] encodings = [Encoding.UTF8, Encoding.Unicode];
        foreach (var encoding in encodings)
        {
            var innerLeaking = BuildPaddedPayload(byteOffset: 1, encoding.GetBytes(planted));
            var outerLeaking = BuildPaddedPayload(byteOffset: 3, BuildMpdbBlock(innerLeaking));
            var leakingHits = new List<string>();
            ScanBytesAndMpdbForLeaks("sample.dll", outerLeaking, literals, leakingHits);
            Assert.NotEmpty(leakingHits);

            var innerClean = BuildPaddedPayload(byteOffset: 1, encoding.GetBytes(clean));
            var outerClean = BuildPaddedPayload(byteOffset: 3, BuildMpdbBlock(innerClean));
            var cleanHits = new List<string>();
            ScanBytesAndMpdbForLeaks("sample.dll", outerClean, literals, cleanHits);
            Assert.Empty(cleanHits);
        }

        byte[] corruptHeader = [0x4D, 0x50, 0x44, 0x42, 0xFF, 0xFF, 0xFF, 0x7F, 0x01, 0x02, 0x03, 0x04];
        byte[] badDeflate = [0x4D, 0x50, 0x44, 0x42, 0x20, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00];
        var corruptHits = new List<string>();
        ScanBytesAndMpdbForLeaks("sample.dll", corruptHeader, literals, corruptHits);
        ScanBytesAndMpdbForLeaks("sample.dll", badDeflate, literals, corruptHits);
        Assert.Empty(corruptHits);
    }

    private static byte[] BuildPaddedPayload(int byteOffset, byte[] payload)
    {
        var buffer = new byte[byteOffset + payload.Length + 4];
        for (var i = 0; i < byteOffset; i++)
            buffer[i] = (byte)(0xA1 + i);
        payload.CopyTo(buffer, byteOffset);
        buffer[^4] = 0xDE;
        buffer[^3] = 0xAD;
        buffer[^2] = 0x00;
        buffer[^1] = 0xFF;
        return buffer;
    }

    private static byte[] BuildMpdbBlock(byte[] uncompressed)
    {
        using var ms = new MemoryStream();
        ms.Write("MPDB"u8);
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBytes, uncompressed.Length);
        ms.Write(lenBytes);
        using (var deflate = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(uncompressed);
        return ms.ToArray();
    }

    private static void CheckPdbDocumentPath(
        string docPath,
        string rel,
        string sourceTag,
        List<(string Name, string Needle, bool WholeWord)> literals,
        List<string> leaks)
    {
        foreach (var (ruleName, needle, wholeWord) in literals)
        {
            if (wholeWord) continue;
            if (docPath.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                leaks.Add($"[{ruleName}/{sourceTag}] {rel} :: {docPath}");
                return;
            }
        }

        if (HiddenToolPathRegex.IsMatch(docPath))
            leaks.Add($"[HiddenToolPath/{sourceTag}] {rel} :: {docPath}");
    }

    private static List<string> ReadEmbeddedPdbDocuments(byte[] peBytes)
    {
        var docs = new List<string>();
        try
        {
            using var stream = new MemoryStream(peBytes, writable: false);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return docs;

            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
                    continue;

                using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                var reader = provider.GetMetadataReader();
                foreach (var handle in reader.Documents)
                    docs.Add(reader.GetString(reader.GetDocument(handle).Name));
            }
        }
        catch (BadImageFormatException)
        {
            // Native apphost executables do not carry managed PE metadata.
        }
        return docs;
    }

    private static List<string> ReadPortablePdbDocuments(byte[] pdbBytes)
    {
        var docs = new List<string>();
        try
        {
            using var stream = new MemoryStream(pdbBytes, writable: false);
            using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
            var reader = provider.GetMetadataReader();
            foreach (var handle in reader.Documents)
                docs.Add(reader.GetString(reader.GetDocument(handle).Name));
        }
        catch (BadImageFormatException)
        {
        }
        return docs;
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
        Assert.Contains("$(_PathMapRepo)", pathMapText);
        Assert.Contains("$(_PathMapDev)", pathMapText);
        Assert.Contains("$(MSBuildThisFileDirectory)", xml);
        Assert.Contains(@"C:\Dev\=/_/dev/", xml);
        Assert.Contains(@".nuget\packages\", xml);
        Assert.Contains("$(USERPROFILE)", xml);
        Assert.Contains("$(NUGET_PACKAGES)", xml);
        Assert.Contains("$(LOCALAPPDATA)", xml);
        Assert.Contains("/_/nuget/", xml);
        Assert.Contains("/_/localappdata/", xml);
        Assert.Contains("/_/user/", xml);

        var packagingProps = File.ReadAllText(Path.Combine(root, "Directory.Packaging.props"));
        Assert.Contains("'$(NoPdb)' != 'true'", packagingProps);

        var packScript = File.ReadAllText(Path.Combine(root, "scripts", "pack.ps1"));
        Assert.Contains("-p:NoPdb=false", packScript);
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
    public void DirectoryBuildProps_maps_repo_root_and_dev_prefix_under_all_casings()
    {
        var root = Root();
        var proj = Path.Combine(root, "src", "AutomationPortal.App", "AutomationPortal.App.csproj");
        var (code, output) = RunProcess(
            "dotnet",
            $"msbuild \"{proj}\" -getProperty:PathMap -nologo",
            root);
        Assert.True(code == 0, $"dotnet msbuild -getProperty:PathMap failed: {output}");

        var evaluated = output.Trim();
        foreach (var prefix in new[] { @"C:\Dev\", @"C:\dev\", @"c:\dev\", @"C:\DEV\", @"c:\Dev\" })
            Assert.Contains($"{prefix}=/_/dev/", evaluated, StringComparison.Ordinal);

        foreach (var variant in new[] { "C:\\Dev\\", "C:\\dev\\", "c:\\dev\\", "C:\\DEV\\", "all-lowercase" })
        {
            var spelled = RespellRoot(root, variant).TrimEnd('\\') + "\\";
            Assert.Contains($"{spelled}=/_/", evaluated, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Scratch_Release_publish_to_temp_has_zero_pdbs_and_zero_path_leaks()
    {
        var root = Root();
        var leaks = RunScratchReleasePublishLeakScan(root, rebuild: false);
        Assert.True(leaks.Count == 0, "Leaks found in Release publish:" + Environment.NewLine + string.Join(Environment.NewLine, leaks));
    }

    // Intermediate XAML/generated outputs under obj\ retain the path casing of the build that generated them.
    // Publish with one root casing (full rebuild), then publish across alternate root casings on top of that output:
    // no casing may leave a local repo or dev-root path in the published .dll/.exe/.pdb files.
    [Fact]
    public void Scratch_Release_publish_has_zero_leaks_when_the_repo_path_casing_changes_between_builds()
    {
        var root = Root();
        var problems = new List<string>();
        var first = true;
        foreach (var variant in new[] { "C:\\DEV\\", "C:\\dev\\", "all-lowercase", "C:\\Dev\\" })
        {
            var spelled = RespellRoot(root, variant);
            Assert.True(Directory.Exists(spelled), $"Respelled root does not exist: {spelled}");
            var leaks = RunScratchReleasePublishLeakScan(spelled, rebuild: first);
            first = false;
            if (leaks.Count > 0)
                problems.Add($"[{variant}] {string.Join(" | ", leaks.Take(5))}");
        }
        Assert.True(problems.Count == 0, "Release publish leak(s) across casing changes:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    private static string RespellRoot(string root, string variant)
    {
        const string devMarker = "\\Dev\\";
        var idx = root.IndexOf(devMarker, StringComparison.OrdinalIgnoreCase);
        Assert.True(idx == 2, $"Repo root is not under <drive>:\\Dev\\: {root}");
        var driveUpper = char.ToUpperInvariant(root[0]);
        var driveLower = char.ToLowerInvariant(root[0]);
        var rest = root[(idx + devMarker.Length)..];
        return variant switch
        {
            "C:\\Dev\\" => $"{driveUpper}:\\Dev\\{rest}",
            "C:\\dev\\" => $"{driveUpper}:\\dev\\{rest}",
            "c:\\dev\\" => $"{driveLower}:\\dev\\{rest}",
            "C:\\DEV\\" => $"{driveUpper}:\\DEV\\{rest}",
            "all-lowercase" => root.ToLowerInvariant(),
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, null),
        };
    }

    private static List<string> RunScratchReleasePublishLeakScan(string root, bool rebuild)
    {
        var scratch = Path.Combine(Path.GetTempPath(), $"ap-pack-rel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            var proj = Path.Combine(root, "src", "AutomationPortal.App", "AutomationPortal.App.csproj");
            var args = !rebuild
                ? $"publish \"{proj}\" -c Release -p:Platform=x64 -o \"{scratch}\" --no-restore --disable-build-servers -p:UseSharedCompilation=false -m:1 -nr:false -v q --nologo"
                : $"msbuild \"{proj}\" -restore -t:Rebuild;Publish -p:Configuration=Release -p:Platform=x64 -p:_IsPublishing=true -p:NoPdb=true -p:Deterministic=true -p:PublishDir=\"{scratch}\\\\\" -p:UseSharedCompilation=false -m:1 -nr:false -v:q -nologo";
            var (code, output) = RunProcess("dotnet", args, root);
            Assert.True(code == 0, $"Scratch Release publish failed ({root}): {output}");

            var pdbs = Directory.GetFiles(scratch, "*.pdb", SearchOption.AllDirectories);
            Assert.Empty(pdbs);
            Assert.True(File.Exists(Path.Combine(scratch, "AutomationPortal.exe")));
            Assert.True(File.Exists(Path.Combine(scratch, "AutomationPortal.dll")));

            return ScanDirectoryForLeaks(scratch, root);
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
