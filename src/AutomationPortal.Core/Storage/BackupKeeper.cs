using System.Globalization;
using System.Text.RegularExpressions;

namespace AutomationPortal.Core;

/// <summary>
/// Keeps the way back for a file an action is about to rewrite (a workbook, a CSV). Backups live in a subfolder named
/// <see cref="FolderName"/> next to the file, so folder triggers and the user's own listing stay clean:
/// <list type="bullet">
/// <item>"name.first.bak.ext": the original, taken before the very first rewrite and kept for ever.</item>
/// <item>"name.yyyy-MM-dd.bak.ext": at most one per file per day, taken before that day's first change (a second change the same day
/// is covered by it). The last <see cref="DailyToKeep"/> are kept; older ones go to the Recycle Bin through <c>recycle</c>
/// (never deleted for good: when the bin can't take one, the file is left).</item>
/// </list>
/// Only files whose names match those patterns exactly, in that folder, and that are not links are ever pruned, and never the first
/// backup. If a backup can't be made the change is refused: nothing is written without one.
/// </summary>
public sealed class BackupKeeper
{
    public const string FolderName = "Automation Portal backups";
    public const int DailyToKeep = 14;

    private readonly Func<string, bool> _recycle;
    private readonly TimeProvider _clock;

    /// <param name="recycle">Sends one file to the Recycle Bin without any prompt; false when it could not (then the file stays).</param>
    public BackupKeeper(Func<string, bool> recycle, TimeProvider? clock = null)
    {
        _recycle = recycle ?? throw new ArgumentNullException(nameof(recycle));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>What <see cref="Begin"/> did, so the caller can undo it when the rewrite fails or tidy up when it worked.</summary>
    public sealed class Ticket
    {
        private readonly BackupKeeper _keeper;
        private readonly string _folder, _stem, _ext;
        private readonly bool _createdFolder;
        internal Ticket(BackupKeeper keeper, string folder, string stem, string ext, IReadOnlyList<string> created, bool createdFolder)
        { _keeper = keeper; _folder = folder; _stem = stem; _ext = ext; Created = created; _createdFolder = createdFolder; }

        /// <summary>The backups this call made: none when the file needed none (nothing to back up, or today's already exists).</summary>
        public IReadOnlyList<string> Created { get; }

        /// <summary>The rewrite worked: removes the daily backups beyond the last <see cref="DailyToKeep"/>. Never throws.</summary>
        public void Commit() => _keeper.Prune(_folder, _stem, _ext);

        /// <summary>The rewrite failed: removes only the backup this call made (and the folder if this call made it and it is empty).</summary>
        public void Rollback()
        {
            try
            {
                foreach (var made in Created.Where(File.Exists))
                {
                    File.SetAttributes(made, FileAttributes.Normal);
                    File.Delete(made);
                }
                if (_createdFolder && Directory.Exists(_folder) && !Directory.EnumerateFileSystemEntries(_folder).Any()) Directory.Delete(_folder, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Makes the backup the file needs before it is rewritten. Throws an <see cref="ActionException"/> (the file untouched) when the
    /// backup folder or the backup can't be made.
    /// </summary>
    public Ticket Begin(string path)
    {
        TestRootGuard.Check(path);
        var full = Path.GetFullPath(path);
        var stem = Path.GetFileNameWithoutExtension(full);
        var ext = Path.GetExtension(full);
        var folder = Path.Combine(Path.GetDirectoryName(full)!, FolderName);
        if (!File.Exists(full)) return new Ticket(this, folder, stem, ext, Array.Empty<string>(), false);

        var existed = Directory.Exists(folder);
        try
        {
            if (existed && new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("it is a link, not a folder");
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new ActionException($"Couldn't create the backup folder '{FolderName}' next to '{Path.GetFileName(full)}' ({ex.Message}); the file was not changed.", ex);
        }

        var first = Path.Combine(folder, $"{stem}.first.bak{ext}");
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var daily = Path.Combine(folder, $"{stem}.{today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.bak{ext}");
        var created = new List<string>();
        try
        {
            // The original is kept for ever. The first change of each day also gets its own daily copy (on the very first day that is
            // a second copy of the same original, which keeps the rule simple: one daily per day, the first one never counts against them).
            if (!File.Exists(first) && CopyNew(full, first)) created.Add(first);
            if (!File.Exists(daily) && CopyNew(full, daily)) created.Add(daily);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"Couldn't make a backup of '{Path.GetFileName(full)}' in '{FolderName}' ({ex.Message}); the file was not changed.", ex);
        }
        return new Ticket(this, folder, stem, ext, created, !existed);
    }

    /// <summary>Copies without ever replacing a file. False when a file was already there (someone made it a moment ago): it covers us.</summary>
    private static bool CopyNew(string from, string to)
    {
        try { File.Copy(from, to, overwrite: false); return true; }
        // ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 0x50 or 0xB7) { return false; }
    }

    private void Prune(string folder, string stem, string ext)
    {
        try
        {
            var pattern = new Regex("^" + Regex.Escape(stem) + @"\.(\d{4}-\d{2}-\d{2})\.bak" + Regex.Escape(ext) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var dailies = new List<(DateOnly Day, string Path)>();
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var m = pattern.Match(f.Name);
                if (m.Success && DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    dailies.Add((day, f.FullName));
            }
            foreach (var old in dailies.OrderByDescending(d => d.Day).Skip(DailyToKeep))
            {
                try { _recycle(old.Path); }   // false (not recycled) or an error: leave the file
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
