using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Portal.Tools;

/// <summary>Size limits for files passed between apps (protocol 2).</summary>
public static class TransferLimits
{
    /// <summary>Bytes per chunk. Base64 of a chunk stays well inside <see cref="PortalTools.MaxFrameBytes"/>.</summary>
    public const int ChunkBytes = 256 * 1024;

    /// <summary>Default total for one file (about 2 GB, enough for a video). A tool may set its own with max_import_bytes.</summary>
    public const long DefaultMaxBytes = 2L * 1024 * 1024 * 1024;
}

/// <summary>A file in an app's inbox, by handle. The path never leaves the app.</summary>
public sealed record InboxFile(string Id, string Path, string? Name, string? MediaType, long Bytes, string? Tool = null);

/// <summary>
/// An app's inbox: the only folder imports may write to. Every import is a new file with a unique name
/// ("in_" + 32 hex digits + a safe extension), written as "….partial" until its hash is checked. Nothing in it is ever
/// overwritten, and only files matching the inbox's own name pattern are ever removed: partials, and finished files
/// older than <see cref="MaxAge"/> when <see cref="Sweep"/> runs.
/// </summary>
public sealed partial class ToolInbox
{
    private readonly string _folder;
    private readonly string _appId;
    private readonly Dictionary<string, InboxFile> _known = [];

    public ToolInbox(string folder, string appId)
    {
        _folder = System.IO.Path.GetFullPath(folder);
        _appId = appId;
    }

    public string Folder => _folder;

    /// <summary>Most bytes the inbox may hold at once.</summary>
    public long QuotaBytes { get; init; } = 20L * 1024 * 1024 * 1024;

    /// <summary>Free space that must remain on the drive after an import.</summary>
    public long MinFreeBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Finished imports older than this are removed by <see cref="Sweep"/>.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Free bytes on the inbox's drive. Replaceable for tests.</summary>
    public Func<string, long> FreeSpace { get; init; } = folder => new DriveInfo(System.IO.Path.GetPathRoot(folder)!).AvailableFreeSpace;

    [GeneratedRegex(@"^in_[0-9a-f]{32}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\.[a-z0-9]{1,8}\z")]
    private static partial Regex ExtPattern();

    /// <summary>Every name this inbox can have made: finished or partial.</summary>
    [GeneratedRegex(@"^in_[0-9a-f]{32}\.[a-z0-9]{1,8}(\.partial)?\z")]
    private static partial Regex OwnName();

    /// <summary>
    /// A plain reason the inbox can't take <paramref name="bytes"/> more on top of <paramref name="reserved"/> (the
    /// announced size of imports still in progress), or null. Partial files are not counted from disk: their full
    /// announced size is already in <paramref name="reserved"/>. The caller must hold its reservation lock.
    /// </summary>
    public string? CheckRoom(long bytes, long reserved = 0)
    {
        if (FreeSpace(_folder) - reserved - bytes < MinFreeBytes) return "There isn't enough free space on this PC for that file.";
        if (UsedBytes() + reserved + bytes > QuotaBytes) return "This app's inbox is full. Older files leave it after a day.";
        return null;
    }

    private long UsedBytes()
    {
        if (!Directory.Exists(_folder)) return 0;
        long total = 0;
        foreach (var f in new DirectoryInfo(_folder).EnumerateFiles("in_*"))
        {
            if (OwnName().IsMatch(f.Name) && !f.Name.EndsWith(".partial", StringComparison.Ordinal)) total += f.Length;
        }
        return total;
    }

    /// <summary>
    /// Removes leftover partial files and finished imports older than <see cref="MaxAge"/>. Only names matching the
    /// inbox's own pattern, directly inside it, are touched. Run it at start, before any import begins.
    /// </summary>
    public int Sweep(DateTime? nowUtc = null)
    {
        if (!Directory.Exists(_folder)) return 0;
        var now = nowUtc ?? DateTime.UtcNow;
        var removed = 0;
        foreach (var f in new DirectoryInfo(_folder).EnumerateFiles("in_*"))
        {
            if (!OwnName().IsMatch(f.Name)) continue;
            var partial = f.Name.EndsWith(".partial", StringComparison.Ordinal);
            if (!partial && now - f.LastWriteTimeUtc < MaxAge) continue;
            try
            {
                f.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }

    /// <summary>Starts a new file. The display name is only used for its extension and to show the person.</summary>
    internal (InboxFile File, string PartialPath, FileStream Stream) Create(string? displayName, string? mediaType, string? tool)
    {
        Directory.CreateDirectory(_folder);
        var safeName = SafeDisplayName(displayName);
        var ext = System.IO.Path.GetExtension(safeName).ToLowerInvariant();
        if (!ExtPattern().IsMatch(ext)) ext = ".bin";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var id = "in_" + Guid.NewGuid().ToString("N");
            var path = System.IO.Path.Combine(_folder, id + ext);
            var partial = path + ".partial";
            if (File.Exists(path)) continue;
            try
            {
                var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return (new InboxFile(id, path, safeName, mediaType, 0, tool), partial, stream);
            }
            catch (IOException) when (File.Exists(partial))
            {
            }
        }
        throw new IOException("No free name in the inbox.");
    }

    /// <summary>Turns a checked partial into the finished file (a new name; nothing is replaced) and remembers it.</summary>
    internal void Complete(InboxFile file, string partialPath)
    {
        File.Move(partialPath, file.Path, overwrite: false);
        lock (_known) _known[file.Id] = file;
    }

    /// <summary>Removes a partial file this inbox created. Anything outside the inbox or not of its pattern is refused.</summary>
    internal void RemovePartial(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        if (!string.Equals(System.IO.Path.GetDirectoryName(full), _folder, StringComparison.OrdinalIgnoreCase)) return;
        if (!OwnName().IsMatch(System.IO.Path.GetFileName(full))) return;
        try
        {
            File.Delete(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Finds an imported file by handle: "&lt;this app&gt;/in_&lt;id&gt;", or "portal/in_&lt;id&gt;" from providers
    /// written before protocol 2. Anything else, including any path or a partial file, is null.
    /// </summary>
    public InboxFile? Resolve(string? handle)
    {
        var file = FileRef.FromHandle(handle);
        if (file is null || (file.App != _appId && file.App != "portal") || !IdPattern().IsMatch(file.Id)) return null;
        lock (_known)
        {
            if (_known.TryGetValue(file.Id, out var known) && File.Exists(known.Path)) return known;
        }
        if (!Directory.Exists(_folder)) return null;
        foreach (var candidate in Directory.EnumerateFiles(_folder, file.Id + ".*"))
        {
            var full = System.IO.Path.GetFullPath(candidate);
            var name = System.IO.Path.GetFileName(full);
            if (string.Equals(System.IO.Path.GetDirectoryName(full), _folder, StringComparison.OrdinalIgnoreCase)
                && OwnName().IsMatch(name) && !name.EndsWith(".partial", StringComparison.Ordinal))
                return new InboxFile(file.Id, full, null, null, new FileInfo(full).Length);
        }
        return null;
    }

    /// <summary>
    /// Like <see cref="Resolve(string?)"/>, but only for a file that was imported for <paramref name="tool"/>. A file
    /// sent for one tool can't be used as another tool's argument; a file whose tool is unknown (for example after a
    /// restart) is refused, so the sender passes it again.
    /// </summary>
    public InboxFile? Resolve(string? handle, string tool)
    {
        var file = Resolve(handle);
        return file is not null && string.Equals(file.Tool, tool, StringComparison.Ordinal) ? file : null;
    }

    /// <summary>True when the handle names a file in this inbox (whatever tool it was sent for).</summary>
    public bool IsInboxHandle(string? handle) => Resolve(handle) is not null;

    /// <summary>The last part of a name, with path separators, control and reserved characters replaced. Never a path.</summary>
    public static string SafeDisplayName(string? name)
    {
        var last = (name ?? "").Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var clean = new string([.. last.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().TrimStart('.');
        if (clean.Length > 120) clean = clean[^120..];
        return clean.Length == 0 ? "file" : clean;
    }
}

/// <summary>Implemented by a provider that lets its outputs be exported to another app (protocol 2).</summary>
public interface IToolFileExporter
{
    /// <summary>Opens one of this app's own files by id, read-only. Null when the id is unknown or not exportable.</summary>
    Task<ExportSource?> OpenExportAsync(string fileId, CancellationToken ct);
}

/// <summary>A file being exported: a read-only stream plus what the receiver may know about it.</summary>
public sealed class ExportSource(Stream content, string name, string mediaType, long length) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public string Name { get; } = ToolInbox.SafeDisplayName(name);

    public string MediaType { get; } = mediaType;

    public long Length { get; } = length;

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>What arrived from an export.</summary>
public sealed record ExportedFile(string Name, string MediaType, long Bytes);

internal static class Sha
{
    public static string Hex(IncrementalHash hash) => Convert.ToHexStringLower(hash.GetHashAndReset());
}
