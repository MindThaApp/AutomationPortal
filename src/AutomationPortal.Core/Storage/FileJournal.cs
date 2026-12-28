using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AutomationPortal.Core;

public enum FileChangeKind
{
    /// <summary>A new file or folder was made at <see cref="FileChange.Path"/>.</summary>
    Created,
    /// <summary>Moved from <see cref="FileChange.From"/> to <see cref="FileChange.Path"/>.</summary>
    Moved,
    /// <summary>Renamed from <see cref="FileChange.From"/> to <see cref="FileChange.Path"/>.</summary>
    Renamed,
    /// <summary>Sent to the Recycle Bin.</summary>
    Recycled,
    /// <summary>Deleted for good (the user chose "Delete permanently").</summary>
    Deleted,
    /// <summary>The item at <see cref="FileChange.Path"/> is new; the one it replaced is kept at <see cref="FileChange.Backup"/> (or only in the Recycle Bin when null, under the name of <see cref="FileChange.From"/> if that is set).</summary>
    Replaced,
    /// <summary>Changed in place without a copy of the old version.</summary>
    Changed,
    /// <summary>A cross-drive move copied and verified the file at <see cref="FileChange.Path"/>, but removing <see cref="FileChange.From"/> failed.</summary>
    MoveLeftSource,
    /// <summary>Gone after it was sent to the Recycle Bin, but Windows didn't confirm that it is there.</summary>
    GoneUnconfirmed,
    /// <summary>
    /// On its way to the Recycle Bin when the run stopped waiting; it may be there or still at <see cref="FileChange.Path"/>. For an
    /// item that was being replaced, <see cref="FileChange.From"/> is the name it had.
    /// </summary>
    RecycleUnfinished,
    /// <summary>A folder was moved to another drive, but <see cref="FileChange.Stayed"/> of its items had to stay in <see cref="FileChange.From"/>.</summary>
    MovedPartly,
}

/// <summary>One change a run made to files. <see cref="Path"/> is where the item is after the change.</summary>
public sealed record FileChange
{
    public FileChangeKind Kind { get; init; }
    public string Path { get; init; } = "";
    public string? From { get; init; }
    public string? Backup { get; init; }
    /// <summary>SHA-256 (hex) of <see cref="Backup"/> when it was made, so undo can tell a damaged or swapped copy.</summary>
    public string? BackupSha256 { get; init; }
    /// <summary>How many files and links stayed behind in a <see cref="FileChangeKind.MovedPartly"/>.</summary>
    public int? Stayed { get; init; }
    public DateTimeOffset At { get; init; }
}

/// <summary>
/// Size and last write time of a file, or of everything in a folder (file count, total size, newest write), plus a SHA-256 of the
/// contents when they are no larger than <see cref="FileJournal.MaxBackupBytes"/>.
/// </summary>
public sealed record FileFingerprint
{
    public string Path { get; init; } = "";
    public bool IsFolder { get; init; }
    public long Length { get; init; }
    public int Files { get; init; }
    public DateTime LastWriteUtc { get; init; }
    /// <summary>SHA-256 (hex) of the file, or of every file in the folder with its relative name; null when too large or unreadable.</summary>
    public string? Sha256 { get; init; }

    /// <summary>The fingerprint of what is at <paramref name="path"/> now (with its hash), or null when nothing is there or it can't be read.</summary>
    public static FileFingerprint? Of(string path) => Of(path, withHash: true);

    internal static FileFingerprint? Of(string path, bool withHash)
    {
        try
        {
            if (File.Exists(path))
            {
                var f = new FileInfo(path);
                return new FileFingerprint
                {
                    Path = path, Length = f.Length, Files = 1, LastWriteUtc = f.LastWriteTimeUtc,
                    Sha256 = withHash && f.Length <= FileJournal.MaxBackupBytes ? HashOf(path, false) : null,
                };
            }
            if (!Directory.Exists(path)) return null;
            long length = 0;
            var files = 0;
            var newest = DateTime.MinValue;
            foreach (var f in FilesUnder(path))
            {
                files++;
                length += f.Length;
                if (f.LastWriteTimeUtc > newest) newest = f.LastWriteTimeUtc;
            }
            return new FileFingerprint
            {
                Path = path, IsFolder = true, Length = length, Files = files, LastWriteUtc = newest,
                Sha256 = withHash && length <= FileJournal.MaxBackupBytes ? HashOf(path, true) : null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Same kind, size, file count and write time, and the same hash when both have one; the path isn't compared.</summary>
    public bool SameContentAs(FileFingerprint? other) =>
        other is not null && IsFolder == other.IsFolder && Length == other.Length && Files == other.Files && LastWriteUtc == other.LastWriteUtc
        && (Sha256 is null || other.Sha256 is null || string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when what is at <paramref name="path"/> now has this size and date and, when this fingerprint has a hash, the same contents.</summary>
    public bool Matches(string path)
    {
        if (!SameContentAs(Of(path, withHash: false))) return false;
        return Sha256 is null || string.Equals(Sha256, HashOf(path, IsFolder), StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<FileInfo> FilesUnder(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var f in dir.EnumerateFiles()) yield return f;
            foreach (var d in dir.EnumerateDirectories())
                if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Push(d);
        }
    }

    private static string? HashOf(string path, bool folder)
    {
        try
        {
            if (!folder) return FileJournal.Sha256Hex(path);
            var root = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
            var files = FilesUnder(root).Select(f => (Relative: f.FullName[(root.Length + 1)..], f.FullName))
                .OrderBy(f => f.Relative, StringComparer.OrdinalIgnoreCase).ToList();
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var (relative, full) in files)
            {
                h.AppendData(Encoding.UTF8.GetBytes(relative.ToUpperInvariant() + "\0"));
                using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                h.AppendData(SHA256.HashData(fs));
            }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>What the journal holds for one run.</summary>
public sealed class JournaledRun
{
    public string RunId { get; init; } = "";
    public IReadOnlyList<FileChange> Changes { get; init; } = Array.Empty<FileChange>();
    /// <summary>The state of every changed path when the run ended, by full path; null when the run never finished (the app closed).</summary>
    public IReadOnlyDictionary<string, FileFingerprint>? Final { get; init; }
    public DateTimeOffset? UndoneAt { get; init; }
}

/// <summary>
/// Per-run journals of file changes, one <c>runId.jsonl</c> per run in the app's own folder, with copies of replaced files in
/// <c>runId.backup</c>. Only the latest <see cref="KeepRuns"/> runs of the last <see cref="KeepFor"/> are kept.
/// The journal files are treated as untrusted input by undo: they live in a user-writable folder.
/// </summary>
public sealed class FileJournal
{
    public const int KeepRuns = 20;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);
    /// <summary>Larger files aren't copied before they are replaced (undo then points to the Recycle Bin), nor hashed for the "unchanged" check.</summary>
    public const long MaxBackupBytes = 256L * 1024 * 1024;
    /// <summary>A journal or backup folder written this recently is never removed, and an expired one only by a purge this long after the purge that first saw it expired.</summary>
    internal static readonly TimeSpan PurgeConfirmAfter = TimeSpan.FromHours(24);
    private static readonly TimeSpan StaleUndoClaim = TimeSpan.FromDays(1);
    private const string StateFileName = "purge-state.dat";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> ActiveRuns = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> UndoingNow = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<long> ProcessStarted = new(() =>
    {
        using var p = Process.GetCurrentProcess();
        return p.StartTime.ToUniversalTime().Ticks;
    });
    private static readonly Regex IdRx = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public FileJournal(string folder) { Folder = Path.GetFullPath(folder); }
    public FileJournal(AutomationPortalPaths paths) : this(paths.JournalFolder) { }

    public string Folder { get; }

    private sealed class Line
    {
        public DateTimeOffset? Started { get; set; }
        public FileChange? Change { get; set; }
        public List<FileFingerprint>? Final { get; set; }
        public DateTimeOffset? UndoneAt { get; set; }
        public UndoClaim? Undoing { get; set; }
        public DateTimeOffset? UndoStopped { get; set; }
        public NewPlace? NowAt { get; set; }
    }

    private sealed class NewPlace
    {
        public string Path { get; set; } = "";
        public string Now { get; set; } = "";
    }

    private sealed class UndoClaim
    {
        public DateTimeOffset At { get; set; }
        public int ProcessId { get; set; }
        public long ProcessStarted { get; set; }
    }

    private sealed class PurgeMark
    {
        public DateTime? JournalWritten { get; set; }
        public DateTimeOffset SeenExpiredAt { get; set; }
        [JsonInclude, JsonExtensionData]
        internal Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>The state file is one object: a run id per note, plus whatever else is in it (written back as it was).</summary>
    private sealed class PurgeState
    {
        public Dictionary<string, PurgeMark> Marks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, JsonElement> Other { get; } = new();
    }

    private string FileFor(string runId) => Path.Combine(Folder, Id(runId) + ".jsonl");
    public string BackupFolderFor(string runId) => Path.Combine(Folder, Id(runId) + ".backup");

    private static string Id(string runId) =>
        IdRx.IsMatch(runId) ? runId : throw new ArgumentException("A run id has only letters, digits and dashes.", nameof(runId));

    public bool Has(string runId) => IdRx.IsMatch(runId) && File.Exists(FileFor(runId));

    public void Append(string runId, FileChange change) => Write(runId, new Line { Change = change });
    public void Seal(string runId, IEnumerable<FileFingerprint> final) => Write(runId, new Line { Final = final.ToList() });
    public void MarkUndone(string runId, DateTimeOffset when) => Write(runId, new Line { UndoneAt = when });

    /// <summary>
    /// A replaced item that a run left at <paramref name="path"/> is at <paramref name="now"/> since. Noted for every run that never
    /// finished and recorded it there, so undo names the item as it is called now. A run that is still going notes it itself
    /// (<see cref="RunFileJournal.NowAt"/>), and a finished one is found by how the item looks.
    /// </summary>
    public void NoteNewPlace(string path, string now)
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder, "*.jsonl"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            // One journal that can't be written doesn't keep the others from being told.
            try
            {
                if (!IdRx.IsMatch(id) || IsActive(id) || Read(id) is not { Final: null } run || !run.Changes.Any(c => IsLeftAt(c, path))) continue;
                var written = File.GetLastWriteTimeUtc(file);
                Write(id, new Line { NowAt = new NewPlace { Path = path, Now = now } });
                File.SetLastWriteTimeUtc(file, written);   // the run is as old as it was: this decides which journals are kept
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StoreDiagnostics.Report("Couldn't note where a replaced file is now: " + ex.Message, ex); }
        }
    }

    private static bool IsLeftAt(FileChange c, string path) =>
        c.Kind is FileChangeKind.RecycleUnfinished or FileChangeKind.Renamed && c.From is not null && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes the run's first line if it has no journal yet, so its backup folder never exists without one.</summary>
    public void Start(string runId, DateTimeOffset at)
    {
        lock (Gate)
            if (!File.Exists(FileFor(runId))) Write(runId, new Line { Started = at });
    }

    /// <summary>A run that is still going: <see cref="Purge"/> never touches its journal or backups.</summary>
    internal void RunStarted(string runId)
    {
        var key = FileFor(runId);
        lock (ActiveRuns) ActiveRuns[key] = ActiveRuns.GetValueOrDefault(key) + 1;
    }

    internal void RunEnded(string runId)
    {
        var key = FileFor(runId);
        lock (ActiveRuns)
        {
            if (!ActiveRuns.TryGetValue(key, out var n)) return;
            if (n <= 1) ActiveRuns.Remove(key); else ActiveRuns[key] = n - 1;
        }
    }

    private bool IsActive(string runId)
    {
        lock (ActiveRuns) return ActiveRuns.ContainsKey(FileFor(runId));
    }

    private void Write(string runId, Line line)
    {
        var file = FileFor(runId);
        lock (Gate)
        {
            Directory.CreateDirectory(Folder);
            // A line cut short (the app closed mid-write) must not swallow the next one.
            File.AppendAllText(file, (EndsMidLine(file) ? "\n" : "") + JsonSerializer.Serialize(line, Json) + "\n");
        }
    }

    private static bool EndsMidLine(string file)
    {
        if (!File.Exists(file)) return false;
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length == 0) return false;
        fs.Seek(-1, SeekOrigin.End);
        return fs.ReadByte() != '\n';
    }

    public JournaledRun? Read(string runId)
    {
        if (!Has(runId)) return null;
        string[] lines;
        lock (Gate)
        {
            try { lines = File.ReadAllLines(FileFor(runId)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        return Parse(runId, lines).Run;
    }

    /// <summary>Lines that aren't valid (damaged, cut short, or from a newer version) are skipped.</summary>
    private static (JournaledRun Run, UndoClaim? Claim, DateTimeOffset? Stopped) Parse(string runId, IEnumerable<string> lines)
    {
        var changes = new List<FileChange>();
        Dictionary<string, FileFingerprint>? final = null;
        DateTimeOffset? undone = null, stopped = null;
        UndoClaim? claim = null;
        var places = new List<NewPlace>();
        foreach (var text in lines)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            Line? l;
            try { l = JsonSerializer.Deserialize<Line>(text, Json); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException) { continue; }
            if (l is null) continue;
            if (l.Change is { } c && !string.IsNullOrEmpty(c.Path)) changes.Add(c);
            if (l.NowAt is { Path.Length: > 0, Now.Length: > 0 } place) places.Add(place);
            if (l.Final is { } f)
                final = f.Where(x => x is not null && !string.IsNullOrEmpty(x.Path))
                    .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            if (l.UndoneAt is { } u) undone = u;
            if (l.Undoing is { } claimed) claim = claimed;
            if (l.UndoStopped is { } s) stopped = s;
        }
        foreach (var place in places)
        {
            // Only another name in the same folder is taken from the line. A run that did finish knows the item by its old path, and undo finds it by how it looks.
            if (final?.ContainsKey(place.Path) == true || !string.Equals(Path.GetDirectoryName(place.Path), Path.GetDirectoryName(place.Now), StringComparison.OrdinalIgnoreCase)) continue;
            for (var i = changes.Count - 1; i >= 0; i--)
            {
                if (!IsLeftAt(changes[i], place.Path)) continue;
                if (string.Equals(changes[i].From, place.Now, StringComparison.OrdinalIgnoreCase)) changes.RemoveAt(i);   // its own name is back: nothing left to undo
                else changes[i] = changes[i] with { Path = place.Now };
            }
        }
        return (new JournaledRun { RunId = runId, Changes = changes, Final = final, UndoneAt = undone }, claim, stopped);
    }

    /// <summary>True while this app is undoing the run.</summary>
    public bool IsUndoing(string runId)
    {
        if (!IdRx.IsMatch(runId)) return false;
        lock (UndoingNow) return UndoingNow.Contains(FileFor(runId));
    }

    /// <summary>
    /// Claims the run for undo: in this app, and on disk so another copy of the app sees it too. Null when claimed; else why not.
    /// Every successful claim must be followed by <see cref="EndUndo"/>.
    /// </summary>
    public string? BeginUndo(string runId)
    {
        const string Busy = "This run's file changes are already being undone.";
        var file = FileFor(runId);
        lock (UndoingNow)
            if (!UndoingNow.Add(file)) return Busy;
        string? problem = null;
        try
        {
            lock (Gate)
            {
                // Held without write sharing from reading to appending, so another copy of the app can't claim it in between.
                using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                string text;
                using (var reader = new StreamReader(fs, Encoding.UTF8, false, 4096, leaveOpen: true)) text = reader.ReadToEnd();
                var (run, claim, stopped) = Parse(runId, text.Split('\n'));
                if (run.UndoneAt is not null) problem = "This run's file changes were already undone.";
                else if (claim is not null && ClaimLive(claim, stopped)) problem = Busy;
                else
                {
                    var line = JsonSerializer.Serialize(new Line
                    {
                        Undoing = new UndoClaim { At = DateTimeOffset.Now, ProcessId = Environment.ProcessId, ProcessStarted = ProcessStarted.Value },
                    }, Json);
                    var bytes = AutomationPortalJson.Utf8NoBom.GetBytes((text.Length > 0 && text[^1] != '\n' ? "\n" : "") + line + "\n");
                    fs.Seek(0, SeekOrigin.End);
                    fs.Write(bytes);
                    fs.Flush(flushToDisk: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "Couldn't open this run's record of file changes, so nothing was undone. " + ex.Message;
        }
        if (problem is not null)
            lock (UndoingNow) UndoingNow.Remove(file);
        return problem;
    }

    /// <summary>Ends an undo claimed by <see cref="BeginUndo"/>: marks the run undone when every step ran, else releases the claim.</summary>
    public void EndUndo(string runId, bool finished)
    {
        try { Write(runId, finished ? new Line { UndoneAt = DateTimeOffset.Now } : new Line { UndoStopped = DateTimeOffset.Now }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StoreDiagnostics.Report("Couldn't note how undoing a run ended: " + ex.Message, ex); }
        finally
        {
            lock (UndoingNow) UndoingNow.Remove(FileFor(runId));
        }
    }

    /// <summary>A claim by another running copy of the app. This app's own claims are tracked in memory.</summary>
    private static bool ClaimLive(UndoClaim claim, DateTimeOffset? stopped)
    {
        if (stopped is { } s && s >= claim.At) return false;
        if (DateTimeOffset.Now - claim.At > StaleUndoClaim) return false;
        if (claim.ProcessId == Environment.ProcessId && claim.ProcessStarted == ProcessStarted.Value) return false;
        try
        {
            using var p = Process.GetProcessById(claim.ProcessId);
            return p.StartTime.ToUniversalTime().Ticks == claim.ProcessStarted;
        }
        catch (ArgumentException) { return false; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return true; }
    }

    /// <summary>
    /// Copies a file into the run's backup folder before it is replaced or changed. Returns the copy, or null when the file is
    /// too big or couldn't be copied. Never copies over anything.
    /// </summary>
    public string? KeepBackup(string runId, string path) => KeepBackupWithHash(runId, path)?.Path;

    /// <summary>The copy and the SHA-256 of its contents, checked by reading the copy back.</summary>
    internal (string Path, string Sha256)? KeepBackupWithHash(string runId, string path)
    {
        string? target = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBackupBytes) return null;
            Start(runId, DateTimeOffset.Now);
            var dir = BackupFolderFor(runId);
            Directory.CreateDirectory(dir);
            var candidate = Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + "-" + info.Name);
            string hash;
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var copy = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                target = candidate;
                using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    h.AppendData(buffer, 0, read);
                    copy.Write(buffer, 0, read);
                }
                copy.Flush(flushToDisk: true);
                hash = Convert.ToHexString(h.GetHashAndReset());
            }
            File.SetLastWriteTimeUtc(target, info.LastWriteTimeUtc);
            if (!string.Equals(Sha256Hex(target), hash, StringComparison.OrdinalIgnoreCase))
            {
                DeleteOwnCopy(target);
                return null;
            }
            return (target, hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (target is not null) DeleteOwnCopy(target);
            return null;
        }
    }

    // Only ever called on a copy this class just created with FileMode.CreateNew under a new unique name in its own backup folder.
    private static void DeleteOwnCopy(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string Sha256Hex(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>
    /// Removes journals beyond the newest <see cref="KeepRuns"/> and those older than <see cref="KeepFor"/>, with their backup folders,
    /// and backup folders whose journal is gone. Only touches <c>*.jsonl</c> files and <c>*.backup</c> folders named after a run id
    /// directly in <see cref="Folder"/>. Runs still going, and anything written in the last <see cref="PurgeConfirmAfter"/> (or in the
    /// future), are never removed. Removal takes two purges so a clock that jumps ahead once can't remove everything: one notes an
    /// item as expired, and a later one at least <see cref="PurgeConfirmAfter"/> after that removes it.
    /// </summary>
    public int Purge(DateTimeOffset now)
    {
        if (!Directory.Exists(Folder)) return 0;
        var removed = 0;
        lock (Gate)
        {
            var dir = new DirectoryInfo(Folder);
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return 0;
            var journals = dir.EnumerateFiles("*.jsonl").Where(f => IdRx.IsMatch(Path.GetFileNameWithoutExtension(f.Name)))
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            var rank = new Dictionary<string, (FileInfo File, int Rank)>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < journals.Count; i++) rank[Path.GetFileNameWithoutExtension(journals[i].Name)] = (journals[i], i);
            var backups = dir.EnumerateDirectories("*.backup").Where(b => IdRx.IsMatch(b.Name[..^".backup".Length]))
                .ToDictionary(b => b.Name[..^".backup".Length], StringComparer.OrdinalIgnoreCase);

            if (ReadState() is not { } stored) return 0;   // what was noted before can't be read: nothing is removed and the file stays
            var state = stored.Marks;
            var next = new Dictionary<string, PurgeMark>(StringComparer.OrdinalIgnoreCase);
            var remove = new List<string>();
            foreach (var id in rank.Keys.Union(backups.Keys, StringComparer.OrdinalIgnoreCase))
            {
                if (IsActive(id)) continue;
                var journal = rank.TryGetValue(id, out var j) ? j.File : null;
                var backup = backups.GetValueOrDefault(id);
                if (journal is not null && Recent(journal.LastWriteTimeUtc)) continue;
                if (backup is not null && (backup.Attributes.HasFlag(FileAttributes.ReparsePoint) || Recent(backup.LastWriteTimeUtc))) continue;
                var expired = journal is null || j.Rank >= KeepRuns || now.UtcDateTime - journal.LastWriteTimeUtc >= KeepFor;
                if (!expired) continue;
                var written = journal?.LastWriteTimeUtc;
                var mark = state.TryGetValue(id, out var m) && m.JournalWritten == written && m.SeenExpiredAt <= now ? m : null;
                if (mark is not null && now - mark.SeenExpiredAt >= PurgeConfirmAfter) remove.Add(id);
                else next[id] = mark ?? new PurgeMark { JournalWritten = written, SeenExpiredAt = now };
            }
            if (state.Count == 0 && next.Count == 0 && remove.Count == 0) return 0;
            stored.Marks = next;
            try { WriteState(stored); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StoreDiagnostics.Report("Couldn't save the file change record cleanup state, so nothing was removed. " + ex.Message, ex);
                return 0;
            }

            foreach (var id in remove)
            {
                if (rank.TryGetValue(id, out var j))
                {
                    try { j.File.Delete(); removed++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                }
                if (backups.TryGetValue(id, out var b) && !b.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    // A backup folder this class made, named after the run: everything in it is the app's own copies.
                    try { b.Delete(recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return removed;

        bool Recent(DateTime writtenUtc) => writtenUtc > now.UtcDateTime || now.UtcDateTime - writtenUtc < PurgeConfirmAfter;
    }

    /// <summary>Null = there is a state but it can't be read, or a newer version saved it.</summary>
    private PurgeState? ReadState() => StoreGuard.ReadPurgeState(Path.Combine(Folder, StateFileName), root =>
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Not a list of notes.");
        var state = new PurgeState();
        foreach (var p in root.EnumerateObject())
        {
            // A note without a time would count as made long ago, so it is kept but not used: it may be something of a newer version.
            if (p.Value.ValueKind == JsonValueKind.Object && p.Value.Deserialize<PurgeMark>(Json) is { } mark && mark.SeenExpiredAt != default) state.Marks[p.Name] = mark;
            else state.Other[p.Name] = p.Value.Clone();
        }
        return state;
    });

    private void WriteState(PurgeState state)
    {
        var path = Path.Combine(Folder, StateFileName);
        var temp = Path.Combine(Folder, $"{StateFileName}.{Guid.NewGuid():N}.tmp");
        using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var file = new Dictionary<string, object>();
            foreach (var (k, v) in state.Marks) file[k] = v;
            foreach (var (k, v) in state.Other) file.TryAdd(k, v);
            fs.Write(AutomationPortalJson.Utf8NoBom.GetBytes(JsonSerializer.Serialize(file, Json)));
            fs.Flush(flushToDisk: true);
        }
        // Replaces only this class's own state file (a fixed name that is never a journal or backup).
        try { File.Move(temp, path, overwrite: true); }
        catch
        {
            DeleteOwnCopy(temp);
            throw;
        }
    }
}

/// <summary>
/// Records the file changes of one run (shared with the shortcuts it runs). Actions call it right after each change.
/// Recording never fails the run; paths in the app's temp folders aren't recorded.
/// </summary>
public sealed class RunFileJournal
{
    private readonly FileJournal _store;
    private readonly string? _ignoreRoot;
    private readonly object _gate = new();
    private readonly List<FileChange> _changes = new();
    private readonly Dictionary<string, (string Path, string Sha256)?> _backups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _nowAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _now;
    private bool _ended;

    private readonly Action<FileChange>? _onRecorded;

    /// <param name="onRecorded">Told about every change once it is recorded (a folder watch uses it to know what the run made).</param>
    public RunFileJournal(FileJournal store, string runId, string? ignoreRoot = null, Func<DateTimeOffset>? now = null, Action<FileChange>? onRecorded = null)
    {
        _onRecorded = onRecorded;
        _store = store;
        RunId = runId;
        _ignoreRoot = ignoreRoot is null ? null : Path.GetFullPath(ignoreRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        _now = now ?? (() => DateTimeOffset.Now);
        store.RunStarted(runId);
    }

    public string RunId { get; }
    public FileJournal Store => _store;
    public bool HasChanges { get { lock (_gate) return _changes.Count > 0; } }

    public void Created(string path) => Add(FileChangeKind.Created, path);
    /// <summary>A copy made from <paramref name="from"/>: recorded like a new file (undo recycles it), with the source noted so reports can tell it from a new file.</summary>
    public void Copied(string from, string to)
    {
        try { if (Ignored(Path.GetFullPath(to))) return; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        Add(FileChangeKind.Created, to, from);
    }
    public void Moved(string from, string to) => Add(FileChangeKind.Moved, to, from);
    /// <summary>Records a cross-drive move whose verified copy is at <paramref name="to"/> (with SHA-256 <paramref name="sha256"/>) while <paramref name="from"/> could not be removed.</summary>
    public void MoveLeftSource(string from, string to, string sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return;
        try { if (Ignored(Path.GetFullPath(to))) return; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        Add(FileChangeKind.MoveLeftSource, to, from, backupSha256: sha256);
    }
    public void Renamed(string from, string to) => Add(FileChangeKind.Renamed, to, from);
    /// <summary>An item this run recorded at <paramref name="path"/> has another name since. <see cref="Seal"/> notes how it looks, so undo can find it.</summary>
    public void NowAt(string path, string now)
    {
        lock (_gate) _nowAt[Path.GetFullPath(path)] = now;
    }
    public void Recycled(string path) => Add(FileChangeKind.Recycled, path);
    public void Deleted(string path) => Add(FileChangeKind.Deleted, path);
    public void Changed(string path) => Add(FileChangeKind.Changed, path);
    public void MovedPartly(string from, string to, int stayed) => Add(FileChangeKind.MovedPartly, to, from, stayed: stayed);
    /// <param name="inBinAs">The name it had when it was sent to the Recycle Bin, when that is another one.</param>
    public void GoneUnconfirmed(string path, string? inBinAs = null) => Add(FileChangeKind.GoneUnconfirmed, path, from: inBinAs);
    /// <param name="from">The name a replaced item had, when it is now at <paramref name="path"/> to make room.</param>
    /// <param name="backup">The copy of a replaced item that <see cref="BackUp"/> made, if any.</param>
    public void RecycleUnfinished(string path, string? from = null, string? backup = null) => Add(FileChangeKind.RecycleUnfinished, path, from, backup);
    /// <param name="inBinAs">The path the replaced item had when it went to the Recycle Bin; its name there is the last part.</param>
    public void Replaced(string path, string? backup, string? inBinAs = null) => Add(FileChangeKind.Replaced, path, from: inBinAs, backup: backup);

    /// <summary>
    /// Keeps a copy of a file about to be replaced or changed in place. The first copy made in a run is reused, so undo returns the
    /// file to how it was before the run. Null when no copy could be kept (too big, unreadable) or the path isn't recorded.
    /// </summary>
    public string? BackUp(string path)
    {
        var full = Path.GetFullPath(path);
        if (Ignored(full)) return null;
        lock (_gate)
        {
            if (_backups.TryGetValue(full, out var existing)) return existing?.Path;
            var copy = _store.KeepBackupWithHash(RunId, full);
            _backups[full] = copy;
            return copy?.Path;
        }
    }

    /// <summary>
    /// True when this run already made, replaced or changed the item at this path, so a later change to its contents needs no new
    /// record. An item the run only moved or renamed here still needs one.
    /// </summary>
    public bool Recorded(string path)
    {
        var full = Path.GetFullPath(path);
        lock (_gate)
            return _changes.Any(c => c.Kind is FileChangeKind.Created or FileChangeKind.Replaced or FileChangeKind.Changed
                                     && string.Equals(c.Path, full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the destination path if this run already moved <paramref name="fromPath"/>, whole or in part, or null otherwise.</summary>
    public string? FindMovedTarget(string fromPath)
    {
        string fullFrom;
        try { fullFrom = Path.GetFullPath(fromPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        lock (_gate)
        {
            for (int i = _changes.Count - 1; i >= 0; i--)
            {
                var c = _changes[i];
                if (c.Kind is FileChangeKind.Moved or FileChangeKind.MovedPartly && string.Equals(c.From, fullFrom, StringComparison.OrdinalIgnoreCase))
                    return c.Path;
            }
            return null;
        }
    }

    /// <summary>Returns the recorded destination and SHA-256 if this run recorded a <see cref="FileChangeKind.MoveLeftSource"/> for <paramref name="fromPath"/>, or null otherwise.</summary>
    public (string Target, string Sha256)? FindMoveLeftSource(string fromPath)
    {
        string fullFrom;
        try { fullFrom = Path.GetFullPath(fromPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        lock (_gate)
        {
            for (int i = _changes.Count - 1; i >= 0; i--)
            {
                var c = _changes[i];
                if (c.Kind == FileChangeKind.MoveLeftSource
                    && !string.IsNullOrEmpty(c.From)
                    && !string.IsNullOrEmpty(c.BackupSha256)
                    && string.Equals(c.From, fullFrom, StringComparison.OrdinalIgnoreCase))
                    return (c.Path, c.BackupSha256);
            }
            return null;
        }
    }

    /// <summary>True when this run already deleted or recycled <paramref name="path"/>, confirmed or not.</summary>
    public bool WasDeleted(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        lock (_gate)
            return _changes.Any(c => c.Kind is FileChangeKind.Deleted or FileChangeKind.Recycled or FileChangeKind.GoneUnconfirmed or FileChangeKind.RecycleUnfinished
                                     && string.Equals(c.Path, full, StringComparison.OrdinalIgnoreCase));
    }

    private bool Ignored(string full) => _ignoreRoot is not null && full.StartsWith(_ignoreRoot, StringComparison.OrdinalIgnoreCase);

    private void Add(FileChangeKind kind, string path, string? from = null, string? backup = null, string? backupSha256 = null, int? stayed = null)
    {
        string full, fullFrom;
        try
        {
            full = Path.GetFullPath(path);
            fullFrom = from is null ? "" : Path.GetFullPath(from);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        if (Ignored(full) && (from is null || Ignored(fullFrom))) return;
        FileChange recorded;
        lock (_gate)
        {
            string? hash = backupSha256;
            if (hash is null && backup is not null)
                foreach (var kept in _backups.Values)
                    if (kept is { } k && string.Equals(k.Path, backup, StringComparison.OrdinalIgnoreCase)) { hash = k.Sha256; break; }
            var change = new FileChange { Kind = kind, Path = full, From = from is null ? null : fullFrom, Backup = backup, BackupSha256 = hash, Stayed = stayed, At = _now() };
            _changes.Add(change);
            recorded = change;
            try { _store.Append(RunId, change); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StoreDiagnostics.Report("Couldn't record a file change for undo: " + ex.Message, ex); }
        }
        _onRecorded?.Invoke(recorded);
    }

    /// <summary>Called when the run ends: notes how every changed path looks now (so undo can tell later edits apart), then trims old journals.</summary>
    public void Seal()
    {
        List<string> paths;
        Dictionary<string, string> nowAt;
        bool first;
        lock (_gate)
        {
            nowAt = new(_nowAt, StringComparer.OrdinalIgnoreCase);
            first = !_ended;
            _ended = true;
            paths = _changes.Where(c => c.Kind is FileChangeKind.Created or FileChangeKind.MoveLeftSource or FileChangeKind.Moved or FileChangeKind.Renamed or FileChangeKind.Replaced or FileChangeKind.RecycleUnfinished)
                .Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (_changes.Count == 0)
            {
                if (first) _store.RunEnded(RunId);
                return;
            }
        }
        try
        {
            _store.Seal(RunId, paths.Select(p => FileFingerprint.Of(p) ?? (nowAt.TryGetValue(p, out var now) ? FileFingerprint.Of(now) is { } f ? f with { Path = p } : null : null)).OfType<FileFingerprint>());
            if (first) _store.RunEnded(RunId);
            first = false;
            _store.Purge(_now());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StoreDiagnostics.Report("Couldn't finish the file change record: " + ex.Message, ex); }
        finally
        {
            if (first) _store.RunEnded(RunId);
        }
    }
}
