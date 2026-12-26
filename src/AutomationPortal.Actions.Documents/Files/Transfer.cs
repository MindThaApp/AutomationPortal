using System.Globalization;

namespace AutomationPortal.Actions.Documents;

public enum ConflictMode { KeepBoth, Replace, Skip }

public sealed record TransferResult(IReadOnlyList<string> Paths, int Skipped)
{
    /// <summary>Things the user should know although everything arrived (originals that couldn't be removed after a move).</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Move / copy files and folders into a destination, optionally sorted into subfolders by {kind} {year} {month} {day} {ext}.</summary>
public static class Transfer
{
    public static ConflictMode ParseMode(string id) => id.ToLowerInvariant() switch
    {
        "replace" => ConflictMode.Replace,
        "skip" => ConflictMode.Skip,
        _ => ConflictMode.KeepBoth,
    };

    public static string ExpandSubfolder(string template, string path)
    {
        if (string.IsNullOrWhiteSpace(template)) return "";
        var isDir = Directory.Exists(path);
        DateTime when;
        try { when = isDir ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path); } catch { when = DateTime.Now; }
        var ext = isDir ? "" : Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var expanded = template
            .Replace("{kind}", isDir ? "Folders" : FileKinds.Of(path), StringComparison.OrdinalIgnoreCase)
            .Replace("{year}", when.Year.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{monthName}", when.ToString("MMMM", CultureInfo.CurrentCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{month}", when.Month.ToString("00", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{day}", when.Day.ToString("00", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", ext.Length == 0 ? "No extension" : ext, StringComparison.OrdinalIgnoreCase);
        var segments = expanded.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NameTokens.SafeName).Where(s => s.Length > 0 && s != "." && s != "..");
        return string.Join(Path.DirectorySeparatorChar, segments);
    }

    /// <summary>
    /// Moves or copies the sources. Changes are recorded in <paramref name="journal"/>. With <paramref name="preview"/> or
    /// <paramref name="plan"/> nothing is touched: each planned step is described there instead (the result's paths are where
    /// items would go). <paramref name="step"/> names the step in the plan. <paramref name="store"/> is where the app keeps its notes
    /// about unfinished moves, when there is no journal (a preview).
    /// </summary>
    public static TransferResult Run(IEnumerable<string> sources, string destinationRoot, string subfolderTemplate,
        ConflictMode mode, bool move, CancellationToken ct = default, RunFileJournal? journal = null, List<string>? preview = null,
        Func<string, bool>? recycle = null, FileChangePlan? plan = null, string step = "", bool isRetry = false, Action<string>? progress = null,
        FileJournal? store = null)
    {
        var dryRun = preview is not null || plan is not null;
        store ??= journal?.Store;
        if (!dryRun) { TestRootGuard.Check(destinationRoot); Directory.CreateDirectory(destinationRoot); }
        var results = new List<string>();
        var notes = new List<string>();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        Func<string, ShellRecycle.Outcome> discard = recycle is not null
            ? p => recycle(p) ? ShellRecycle.Outcome.Recycled : ShellRecycle.Outcome.Failed
            : p =>
            {
                var sent = RecycleBin.Try(p, ct, journal);
                if (sent.Note is not null) notes.Add(sent.Note);
                return sent.Outcome;
            };
        var verb = (move ? FileVerb.Move : FileVerb.Copy).Text();
        foreach (var src in sources)
        {
            ct.ThrowIfCancellationRequested();
            var isDir = Directory.Exists(src);
            if (!isDir && !File.Exists(src))
            {
                if (isRetry && move && journal?.FindMovedTarget(src) is { } movedTo && (File.Exists(movedTo) || Directory.Exists(movedTo)))
                {
                    results.Add(movedTo);
                    continue;
                }
                throw new ActionException(Strings.Format("Transfer_Error_CouldnTFindCheck", Path.GetFileName(src)));
            }
            if (move) ProtectedPaths.Ensure(src, FileVerb.Move);

            var sub = ExpandSubfolder(subfolderTemplate, src);
            var destDir = sub.Length == 0 ? destinationRoot : Path.Combine(destinationRoot, sub);
            var target = Path.Combine(destDir, Path.GetFileName(src.TrimEnd('\\', '/')));

            if (!dryRun && isRetry && move && !isDir
                && journal?.FindMoveLeftSource(src) is { } left
                && File.Exists(left.Target)
                && IsUnderDirectory(left.Target, destDir)
                && HashMatches(left.Target, left.Sha256)
                && RemoveOriginal(src, left.Sha256, ct, null, out var stayed) != Removal.Changed)
            {
                // A verified copy already exists in this step's destination, and src had the same contents while it was held open.
                if (stayed is not null) notes.Add(Strings.Format("Transfer_Message_CopiedToButThe", Path.GetFileName(src), left.Target, Path.GetDirectoryName(src), stayed));
                if (!File.Exists(src)) journal.Moved(src, left.Target);
                results.Add(left.Target);
                continue;
            }

            if (!dryRun && isRetry && move && isDir && journal?.FindMovedTarget(src) is { } already && Directory.Exists(already) && IsUnderDirectory(already, destDir))
            {
                // This run moved it before the step failed on something else. What is here now is only what had to stay.
                notes.Add(Strings.Format("Transfer_Message_AlreadyMovedRest", Path.GetFileName(src.TrimEnd('\\', '/')), already) + Named(Leftovers(src).Names));
                results.Add(already);
                continue;
            }

            if (isDir && IsInside(destDir, src))
                throw new ActionException(Strings.Format("Transfer_Error_CanTPutThe", Path.GetFileName(src)));

            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                if (move)
                {
                    preview?.Add(Strings.Format("Transfer_Message_AlreadyThere", Path.GetFileName(src)));
                    plan?.Add(new PlannedChange(PlannedChangeKind.Skip, step, src, Note: Strings.Get("Transfer_Note_AlreadyThere")));
                    results.Add(src);
                    continue;
                }
                // copying onto itself: only "keep both" makes sense
                if (mode != ConflictMode.KeepBoth)
                {
                    preview?.Add(Strings.Format("Transfer_Message_SkippedItIsAlready", Path.GetFileName(src)));
                    plan?.Add(new PlannedChange(PlannedChangeKind.Skip, step, src, Note: Strings.Get("Transfer_Note_ItIsAlreadyThere")));
                    skipped++;
                    continue;
                }
            }

            if (dryRun)
            {
                bool Taken(string p) => planned.Contains(p) || (plan?.IsTaken(p) ?? (File.Exists(p) || Directory.Exists(p)));
                var taken = Taken(target);
                if (taken && mode == ConflictMode.Skip)
                {
                    preview?.Add(Strings.Format("Transfer_Message_SkippedAlreadyExists", Path.GetFileName(src), target));
                    plan?.Add(new PlannedChange(PlannedChangeKind.Skip, step, src, target, Strings.Get("Transfer_Note_AFileWithThat")));
                    skipped++;
                    continue;
                }
                var rest = taken && move && isDir && mode == ConflictMode.Replace && PartialMoves.IsRest(store, src, target);
                if (taken && (mode == ConflictMode.KeepBoth || rest))
                {
                    // The same names OutputTarget.UniquePath gives when it really runs: "name (2).ext", "name (3).ext" …
                    var stem = Path.GetFileNameWithoutExtension(target);
                    var ext = Path.GetExtension(target);
                    for (var n = 2; Taken(target); n++)
                        target = Path.Combine(destDir, $"{stem} ({n}){ext}");
                }
                planned.Add(target);
                var replacing = taken && mode == ConflictMode.Replace && !rest;
                var restNote = rest ? RestNote(src, target) : null;
                // An old one that can't go to the Recycle Bin is kept under another name; see DiscardAside.
                var why = replacing ? RecycleBin.Reason(RecycleBin.CheckItem(target, nameGrowth: AsideGrowth)) : null;
                var kept = "";
                if (why is not null)
                {
                    var keptName = Path.GetFileName(target) + KeptSuffix;
                    kept = Path.Combine(destDir, keptName);
                    for (var n = 2; Taken(kept); n++)
                        kept = Path.Combine(destDir, $"{Path.GetFileNameWithoutExtension(keptName)} ({n}){Path.GetExtension(keptName)}");
                    planned.Add(kept);
                }
                preview?.Add(replacing
                    ? why is null ? Strings.Format("Transfer_Message_TheOneThereNow", verb, src, target)
                          : Strings.Format("Transfer_Message_TheOneThereNowIsKept", verb, src, target, Path.GetFileName(kept))
                    : Strings.Format("Transfer_Message_VerbSourceTarget", verb, src, target) + (rest ? " " + restNote : ""));
                if (replacing)
                    plan?.Add(why is null ? new PlannedChange(PlannedChangeKind.Recycle, step, target, Note: Strings.Get("Transfer_Note_ReplacedByTheNew"))
                                  : new PlannedChange(PlannedChangeKind.Rename, step, target, kept, Note: why));
                plan?.Add(new PlannedChange(move ? PlannedChangeKind.Move : PlannedChangeKind.Copy, step, src, target, restNote));
                results.Add(target);
                continue;
            }

            TestRootGuard.Check(destDir);
            Directory.CreateDirectory(destDir);
            string? aside = null, backup = null;
            Action? makeRoom = null;
            if (File.Exists(target) || Directory.Exists(target))
            {
                switch (mode)
                {
                    case ConflictMode.Skip: skipped++; continue;
                    case ConflictMode.KeepBoth: target = OutputTarget.UniquePath(destDir, Path.GetFileName(target)); break;
                    case ConflictMode.Replace when move && isDir && PartialMoves.IsRest(store, src, target):
                        target = OutputTarget.UniquePath(destDir, Path.GetFileName(target));
                        notes.Add(RestNote(src, target));
                        break;
                    case ConflictMode.Replace:
                        ProtectedPaths.Ensure(target, FileVerb.Replace);
                        if (Directory.Exists(target) != isDir)
                            throw new ActionException(isDir
                                ? Strings.Format("Transfer_Error_CanTReplaceThe", Path.GetFileName(target), Path.GetFileName(src))
                                : Strings.Format("Transfer_Error_CanTReplaceThe2", Path.GetFileName(target), Path.GetFileName(src)));
                        if (Directory.Exists(target) && IsInside(src, target))
                            throw new ActionException(Strings.Format("Transfer_Error_CanTReplaceBecause", Path.GetFileName(target), Path.GetFileName(src)));
                        // The one there now keeps its place until the new one is ready next to it.
                        makeRoom = () =>
                        {
                            if (!File.Exists(target) && !Directory.Exists(target)) return;
                            if (!isDir) backup = journal?.BackUp(target);
                            aside = MoveAside(target, store);
                            TestAfterMakingRoom.Value?.Invoke(aside);
                        };
                        break;
                }
            }

            string? note = null;
            var links = new List<string>();
            try
            {
                if (isDir)
                {
                    if (move) note = MoveFolder(src, target, makeRoom, ct, progress, store);
                    else CopyDirectoryFresh(src, target, skipped: links, makeRoom: makeRoom, ct: ct, store: store);
                }
                else if (move) note = MoveFile(src, target, makeRoom, ct, progress, store);
                else CopyFileFresh(src, target, makeRoom: makeRoom, store: store);
            }
            catch (Exception ex)
            {
                var earlier = aside is null ? "" : PutBack(aside, target, destDir, journal);
                if (ex is IOException)
                    throw new ActionException(Strings.Format("Transfer_Error_CouldnTItMay", (move ? FileVerb.Move : FileVerb.Copy).Text(), Path.GetFileName(src), ex.Message) + earlier, ex);
                if (ex is UnauthorizedAccessException)
                    throw new ActionException(Strings.Format("Transfer_Error_AutomationPortalIsnT", (move ? FileVerb.Move : FileVerb.Copy).Text(), Path.GetFileName(src)) + earlier, ex);
                if (ex is ActionException && earlier.Length > 0) throw new ActionException(ex.Message + earlier, ex);
                throw;
            }
            if (aside is not null)
            {
                var old = DiscardAside(aside, destDir, discard);
                if (OldItemNote(target, old) is { } oldNote) notes.Add(oldNote);
                if (!RecordOld(journal, target, backup, old, aside)) aside = null;
            }
            if (journal is not null)
            {
                // A move whose original stayed behind (it changed meanwhile, or couldn't be removed) left a copy, not a move.
                if (move && !isDir && File.Exists(src))
                {
                    if (aside is null)
                    {
                        var sha = TryHashFile(target);
                        if (sha is not null) journal.MoveLeftSource(src, target, sha);
                        else journal.Copied(src, target);
                    }
                }
                else if (move && isDir && note is not null && Directory.Exists(src) && Leftovers(src).Names.Count is > 0 and var stayedBehind)
                    journal.MovedPartly(src, target, stayedBehind);
                else if (move) journal.Moved(src, target);
                else if (aside is null) journal.Copied(src, target);
            }
            results.Add(target);
            if (note is not null) notes.Add(note);
            if (links.Count > 0) notes.Add(SkippedLinksNote(Path.GetFileName(src.TrimEnd('\\', '/')), links));
        }
        return new TransferResult(results, skipped) { Notes = notes };
    }

    /// <summary>The rest of an earlier move goes beside the full folder.</summary>
    private static string RestNote(string src, string target) =>
        Strings.Format("Transfer_Message_RestPutBeside", Path.GetFileName(src.TrimEnd('\\', '/')), Path.GetFileName(target));

    /// <summary>How much longer the name of an item moved aside is.</summary>
    private static readonly int AsideGrowth = ReplacedItems.Marker.Length + 8;

    /// <summary>
    /// Renames the item that is about to be replaced. With a <paramref name="store"/> that is noted on disk first, so it is found
    /// again even after a crash; <see cref="DiscardAside"/> or <see cref="RestoreAside"/> ends it.
    /// </summary>
    internal static string MoveAside(string target, FileJournal? store = null)
    {
        var aside = target.TrimEnd('\\', '/') + ReplacedItems.Marker + Guid.NewGuid().ToString("N")[..8];
        try
        {
            ReplacedItems.Begin(store, aside, target);
            if (Directory.Exists(target)) Directory.Move(target, aside); else File.Move(target, aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReplacedItems.End(aside);
            throw new ActionException(Strings.Format("Transfer_Error_CouldnTReplaceIt", Path.GetFileName(target)), ex);
        }
        return aside;
    }

    /// <summary>
    /// Put the replaced item back; if something is already at the target (a finished copy whose source cleanup failed) keep both.
    /// Null when it is back under its name, else where it is. A scanner or sync client may hold it for a moment, so it tries a few times.
    /// </summary>
    internal static string? RestoreAside(string aside, string target, string destDir)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(target) || Directory.Exists(target)) return KeepAside(aside, destDir);
                    if (Directory.Exists(aside)) Directory.Move(aside, target); else File.Move(aside, target);
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 5) return aside;
                    Thread.Sleep(200);
                }
            }
        }
        finally { ReplacedItems.End(aside); }
    }

    /// <summary>After a failed replace: puts the old item back, or records where it is and returns that as a sentence to add to the error.</summary>
    private static string PutBack(string aside, string target, string destDir, RunFileJournal? journal)
    {
        if (RestoreAside(aside, target, destDir) is not { } where) return "";
        journal?.Renamed(target, where);
        return " " + Strings.Format("FileUndo_Message_TheEarlierVersionIsAt", where);
    }

    /// <summary>What became of a replaced item: in the Recycle Bin, or still there at <see cref="KeptAt"/>; neither when it is gone without Windows confirming it.</summary>
    /// <param name="Unfinished">The run stopped waiting while Windows was sending it to the Recycle Bin: it may be at <paramref name="KeptAt"/> or, by now, in the bin.</param>
    internal readonly record struct OldItem(bool Recycled, string? KeptAt, bool Unfinished = false);

    /// <summary>The new item is in place; the old one goes to the Recycle Bin, or stays next to it when that isn't possible.</summary>
    internal static OldItem DiscardAside(string aside, string destDir, Func<string, ShellRecycle.Outcome>? recycle = null)
    {
        try
        {
            var outcome = ShellRecycle.Outcome.Failed;
            try { outcome = (recycle ?? (p => RecycleBin.Try(p).Outcome))(aside); } catch (ActionException) { }
            if (outcome == ShellRecycle.Outcome.Recycled) return new(true, null);
            var unfinished = outcome == ShellRecycle.Outcome.Unfinished;
            try { return new(false, KeepAside(aside, destDir), unfinished); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(false, File.Exists(aside) || Directory.Exists(aside) ? aside : null, unfinished);
            }
        }
        finally { ReplacedItems.End(aside); }
    }

    /// <summary>What the user should know about the replaced item, or null when it is in the Recycle Bin.</summary>
    internal static string? OldItemNote(string target, OldItem old) =>
        old.Recycled ? null
        : old is { Unfinished: true, KeptAt: { } last } ? Strings.Format("FileUndo_Message_RecycleUnfinished", Path.GetFileName(last), Path.GetDirectoryName(last))
        : old.KeptAt is { } kept ? Strings.Format("Transfer_Message_TheOldOneWasKept", Path.GetFileName(target), Path.GetFileName(kept))
        : RecycleBin.Problem(target, ShellRecycle.Outcome.GoneUnconfirmed, CancellationToken.None);

    /// <summary>
    /// Records what really became of the replaced item, so undo offers only what it can do. True when it was recorded as replaced;
    /// false when the old one was recorded by itself and the new one still has to be.
    /// </summary>
    /// <param name="aside">The name it had when it was sent to the Recycle Bin, which is the name it has there.</param>
    internal static bool RecordOld(RunFileJournal? journal, string target, string? backup, OldItem old, string? aside = null)
    {
        if (old is { Unfinished: true, KeptAt: { } last }) { journal?.RecycleUnfinished(last, target, backup); return false; }
        if (old.KeptAt is { } kept) { journal?.Renamed(target, kept); return false; }
        if (!old.Recycled && backup is null) { journal?.GoneUnconfirmed(target, aside); return false; }
        journal?.Replaced(target, backup, aside);
        return true;
    }

    /// <summary>
    /// Replaces the file <paramref name="target"/> with a copy of <paramref name="src"/>. The copy is made first, then the
    /// old file is moved aside and sent to the Recycle Bin (or kept as "name (replaced)" when it can't go there). What became of
    /// the old one, and the new one, is recorded in <paramref name="journal"/>.
    /// </summary>
    internal static OldItem ReplaceWithCopy(string src, string target, Func<string, ShellRecycle.Outcome>? recycle = null, RunFileJournal? journal = null)
    {
        var destDir = Path.GetDirectoryName(Path.GetFullPath(target))!;
        var temp = target + ".autoportal-new-" + Guid.NewGuid().ToString("N")[..8];
        PartCopies.Begin(journal?.Store, temp, new FileInfo(src).Length);
        try { File.Copy(src, temp); }
        catch { TryDeleteFile(temp); throw; }
        string? backup;
        string aside;
        try { backup = journal?.BackUp(target); aside = MoveAside(target, journal?.Store); }
        catch { TryDeleteFile(temp); throw; }
        try { File.Move(temp, target); }
        catch (Exception ex)
        {
            var earlier = PutBack(aside, target, destDir, journal);
            TryDeleteFile(temp);
            if (earlier.Length == 0) throw;
            throw new ActionException(Strings.Format("Transfer_Error_CouldnTReplaceIt", Path.GetFileName(target)) + earlier, ex);
        }
        PartCopies.End(temp);
        var old = DiscardAside(aside, destDir, recycle);
        if (!RecordOld(journal, target, backup, old, aside)) journal?.Copied(src, target);
        return old;
    }

    /// <summary>
    /// Copies a file to <paramref name="target"/>, which must not exist: the copy is made under a new unique name next to it and then
    /// renamed into place without replacing anything. On failure only that new file is removed, never a file something else made
    /// at <paramref name="target"/> meanwhile.
    /// </summary>
    /// <param name="makeRoom">Called when the copy is ready, just before it gets its name: moves aside what is there now.</param>
    private static void CopyFileFresh(string src, string target, Action<string>? check = null, Action? makeRoom = null, FileJournal? store = null)
    {
        var temp = target + ".autoportal-new-" + Guid.NewGuid().ToString("N")[..8];
        if (File.Exists(temp) || Directory.Exists(temp)) throw new IOException(Strings.Format("Transfer_Error_AlreadyExists", temp));
        PartCopies.Begin(store, temp, new FileInfo(src).Length);
        try
        {
            File.Copy(src, temp);
            check?.Invoke(temp);
            makeRoom?.Invoke();
            File.Move(temp, target, overwrite: false);
            PartCopies.End(temp);
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    internal const string KeptSuffix = " (replaced)";

    /// <summary>Gives the item its old name with "(replaced)" and returns where it is.</summary>
    private static string KeepAside(string aside, string destDir)
    {
        var original = Path.GetFileName(aside.TrimEnd('\\', '/'));
        var name = original[..original.LastIndexOf(".autoportal-old-", StringComparison.Ordinal)];
        var keep = OutputTarget.UniquePath(destDir, name + KeptSuffix);
        if (Directory.Exists(aside)) Directory.Move(aside, keep); else File.Move(aside, keep);
        return keep;
    }

    // Both only for the temporary copies this class makes itself. A copy of a read-only file is read-only too, so that goes first.
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { PartCopies.End(path); }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if (f.IsReadOnly) f.IsReadOnly = false;
            Directory.Delete(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { PartCopies.End(path); }
    }

    private static bool IsInside(string candidate, string folder)
    {
        var c = Path.GetFullPath(candidate).TrimEnd('\\') + "\\";
        var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return c.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Moves a folder; across drives it copies, checks the copy, then removes the original. Returns a note for the user, or null.</summary>
    /// <param name="makeRoom">Called just before the folder gets its new name: moves aside what is there now.</param>
    internal static string? MoveFolder(string src, string target, Action? makeRoom = null, CancellationToken ct = default, Action<string>? progress = null,
        FileJournal? store = null)
    {
        if (SameDrive(src, target))
        {
            makeRoom?.Invoke();
            Directory.Move(src, target);
            PartialMoves.End(store, src);
            return null;
        }
        if (makeRoom is null && TestOtherDrive.Value is not true)
        {
            // Within one network share the volume can't be told, but a rename works.
            try { Directory.Move(src, target); PartialMoves.End(store, src); return null; }
            catch (IOException) when (!Directory.Exists(target) && !File.Exists(target)) { }
        }
        return MoveByCopy(src, target, makeRoom: makeRoom, ct: ct, progress: progress, store: store);
    }

    /// <summary>The real volume decides, not the drive letter: a junction or a mounted folder can lead to another volume. Unknown counts as different.</summary>
    private static bool SameDrive(string a, string b) => TestOtherDrive.Value is false or null && PathSafety.SameVolume(a, b);

    /// <summary>Tests only: true stands in for a target on another drive.</summary>
    internal static readonly AsyncLocal<bool?> TestOtherDrive = new();

    /// <summary>Tests only: called with each original just before it is removed.</summary>
    internal static readonly AsyncLocal<Action<string>?> TestBeforeRemoving = new();

    /// <summary>Tests only: called with the replaced item's temporary path just before the new one takes its name.</summary>
    internal static readonly AsyncLocal<Action<string>?> TestAfterMakingRoom = new();

    /// <summary>
    /// Moves a file to <paramref name="target"/>, which must not exist. On the same drive it is a rename; across drives it is
    /// copy, verify, then delete (see <see cref="MoveFileByCopy"/>). Returns a note for the user, or null.
    /// </summary>
    internal static string? MoveFile(string src, string target, Action? makeRoom = null, CancellationToken ct = default, Action<string>? progress = null,
        FileJournal? store = null)
    {
        if (!SameDrive(src, target)) return MoveFileByCopy(src, target, makeRoom: makeRoom, ct: ct, progress: progress, store: store);
        makeRoom?.Invoke();
        File.Move(src, target, overwrite: false);
        return null;
    }

    /// <summary>
    /// Copies the file next to <paramref name="target"/>, checks the copy has the same size and contents, renames it into place,
    /// and only then deletes the original, and only if its name still leads to the file that was read. Returns a note when the
    /// original stayed. Cancelling before the copy has its name leaves the original as it was and removes the copy.
    /// </summary>
    /// <param name="afterCopy">Tests only: called with the unverified copy.</param>
    internal static string? MoveFileByCopy(string src, string target, Action<string>? afterCopy = null, Action? makeRoom = null,
        CancellationToken ct = default, Action<string>? progress = null, FileJournal? store = null)
    {
        var before = new FileInfo(src);
        var isLink = before.LinkTarget is not null;
        // Held open without write sharing from hashing until the original is deleted, so nothing can change its contents in between.
        // Another file can still take its name; HeldFile.Remove looks for that.
        using (var hold = HeldFile.Hold(src))
        {
            var length = hold.Length;
            var read = Checking(before.Name, length * 2, progress);
            var hash = HeldFile.Sha256(hold, ct, read);
            CopyFileFresh(src, target, copy =>
            {
                afterCopy?.Invoke(copy);
                HeldFile.FlushToDisk(copy);
                if (new FileInfo(copy).Length != length || !string.Equals(HeldFile.Sha256(copy, ct, read), hash, StringComparison.OrdinalIgnoreCase))
                    throw new ActionException(Strings.Format("Transfer_Error_CouldnTMoveThe", before.Name));
                ct.ThrowIfCancellationRequested();
            }, makeRoom, store);
            HeldFile.FlushFolder(Path.GetDirectoryName(Path.GetFullPath(target))!);
            TestBeforeRemoving.Value?.Invoke(src);
            try
            {
                if (HeldFile.Remove(hold, hash, src, isLink) is not HeldFile.Found.Removed and var found)
                    return Strings.Format(found == HeldFile.Found.Nothing ? "Transfer_Message_OriginalGone" : "Transfer_Message_OriginalChanged",
                        before.Name, target, before.DirectoryName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Strings.Format("Transfer_Message_CopiedToButThe", before.Name, target, before.DirectoryName, ex.Message);
            }
        }
        return null;
    }

    internal static string Sha256Hex(string path) => HeldFile.Sha256(path);

    /// <summary>Turns bytes read into "Checking the copy of 'name': 42%", told once per percent.</summary>
    private static Action<long>? Checking(string name, long total, Action<string>? progress)
    {
        if (progress is null || total <= 0) return null;
        long done = 0;
        var told = -1;
        return n =>
        {
            done += n;
            var percent = (int)Math.Min(100, done * 100 / total);
            if (percent == told) return;
            told = percent;
            progress(Strings.Format("Transfer_Progress_Checking", name, percent));
        };
    }

    /// <summary>
    /// Copy, verify, then delete. The list of files is taken first; every copy is written to the disk and its contents are compared
    /// with the original before anything is renamed into place. Afterwards only those files are removed from the original, each only
    /// if it still has the contents that were copied and its name still leads to the file that was read. Files added or changed
    /// meanwhile, and folders that aren't empty then, stay where they are. Returns a note that names them, or null.
    /// Cancelling until the copy has its name leaves the whole original as it was; after that the move is finished.
    /// </summary>
    /// <param name="afterCopy">Tests only: called with the unchecked copy.</param>
    internal static string? MoveByCopy(string src, string target, Action? beforeRemovingOriginals = null, Action<string>? afterCopy = null,
        Action? makeRoom = null, CancellationToken ct = default, Action<string>? progress = null, FileJournal? store = null)
    {
        var name = Path.GetFileName(src.TrimEnd('\\', '/'));
        var listed = ListFiles(src);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Three reads for each file: the copy and the original before, and the original once more as it is removed.
        var read = Checking(name, listed.Values.Sum(f => f.Length) * 3, progress);
        CopyDirectoryFresh(src, target, staging =>
        {
            afterCopy?.Invoke(staging);
            var missing = 0;
            foreach (var (relative, (length, _)) in listed)
            {
                ct.ThrowIfCancellationRequested();
                var copy = new FileInfo(Path.Combine(staging, relative));
                if (!copy.Exists || copy.Length != length) { missing++; continue; }
                HeldFile.FlushToDisk(copy.FullName);
                var hash = HeldFile.Sha256(copy.FullName, ct, read);
                if (string.Equals(hash, HeldFile.Sha256(Path.Combine(src, relative), ct, read), StringComparison.OrdinalIgnoreCase)) hashes[relative] = hash;
                else missing++;
            }
            if (missing > 0)
                throw new ActionException(Strings.Format("Transfer_Error_CouldnTMoveThe2", name, missing, listed.Count));
            ct.ThrowIfCancellationRequested();
        }, makeRoom: makeRoom, ct: ct, store: store);
        HeldFile.FlushFolder(Path.GetDirectoryName(Path.GetFullPath(target).TrimEnd('\\', '/'))!);
        PartialMoves.Begin(store, src, target);

        beforeRemovingOriginals?.Invoke();
        string? problem = null;
        foreach (var (relative, (length, written)) in listed)
        {
            var original = new FileInfo(Path.Combine(src, relative));
            if (!original.Exists || original.Length != length || original.LastWriteTimeUtc != written) continue;
            RemoveOriginal(original.FullName, hashes[relative], CancellationToken.None, read, out var stayed);
            problem ??= stayed;
        }
        RemoveEmptyFolders(new DirectoryInfo(src));
        PartialMoves.End(store, src);
        if (!Directory.Exists(src)) return null;
        var (left, files) = Leftovers(src);
        // Every listed file is safe in the new place; something is still in the original (a file that was open, or one added during the move).
        var text = problem is not null ? Strings.Format("Transfer_Message_MovedToButSomeProblem", name, target, src, problem)
            : files > 0 ? Strings.Format("Transfer_Message_MovedToButSome", name, target, src)
            : Strings.Format(left.Count > 0 ? "Transfer_Message_MovedButLinksStayed" : "Transfer_Message_MovedButEmptyFoldersStayed", name, target, src);
        return text + Named(left);
    }

    private const int MostNamed = 10;

    /// <summary>What is left in a folder after a move: its files and the links in it, which aren't followed. Empty folders don't count.</summary>
    private static (List<string> Names, int Files) Leftovers(string folder)
    {
        var names = new List<string>();
        var files = 0;
        void Walk(DirectoryInfo dir)
        {
            foreach (var f in dir.EnumerateFiles()) { names.Add(Path.GetRelativePath(folder, f.FullName)); files++; }
            foreach (var d in dir.EnumerateDirectories())
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) names.Add(Path.GetRelativePath(folder, d.FullName));
                else Walk(d);
        }
        try { Walk(new DirectoryInfo(folder)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (names, files);
    }

    /// <summary>" Still there: 'a.txt', 'sub\b.txt'."</summary>
    private static string Named(List<string> names)
    {
        if (names.Count == 0) return "";
        var shown = string.Join(", ", names.Take(MostNamed).Select(n => $"'{n}'"));
        return " " + (names.Count > MostNamed ? Strings.Format("Transfer_Message_StillThereMore", shown, names.Count - MostNamed) : Strings.Format("Transfer_Message_StillThere", shown));
    }

    /// <summary>Every file in a folder and its subfolders (not following junctions or links), by relative path, with its size and time.</summary>
    private static Dictionary<string, (long Length, DateTime Written)> ListFiles(string root)
    {
        var files = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        void Walk(DirectoryInfo dir, string relative)
        {
            foreach (var f in dir.EnumerateFiles()) files[Path.Combine(relative, f.Name)] = (f.Length, f.LastWriteTimeUtc);
            foreach (var d in dir.EnumerateDirectories())
                if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) Walk(d, Path.Combine(relative, d.Name));
        }
        Walk(new DirectoryInfo(root), "");
        return files;
    }

    /// <summary>Removes the folder and its subfolders that are empty, children first, one at a time; junctions and links are left alone.</summary>
    private static void RemoveEmptyFolders(DirectoryInfo dir)
    {
        try
        {
            foreach (var d in dir.EnumerateDirectories())
                if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) RemoveEmptyFolders(d);
            if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Copies a folder to <paramref name="target"/>, which must not exist: the copy is made in a new hidden folder next to it and then
    /// renamed into place, so a folder something else creates at that name meanwhile is never merged into or deleted. <paramref name="check"/>
    /// can look at the copy before it is renamed and throw to stop. On failure only that new folder is removed.
    /// </summary>
    private static void CopyDirectoryFresh(string src, string target, Action<string>? check = null, List<string>? skipped = null,
        Action? makeRoom = null, CancellationToken ct = default, FileJournal? store = null)
    {
        var full = Path.GetFullPath(target).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(full)!;
        var staging = Path.Combine(parent, "." + Path.GetFileName(full) + ".autoportal-copying-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException(Strings.Format("Transfer_Error_AlreadyExists", staging));
        PartCopies.Begin(store, staging);
        try
        {
            CopyTree(src, staging, skipped, ct);
            check?.Invoke(staging);
            makeRoom?.Invoke();
            Directory.Move(staging, full);
            PartCopies.End(staging);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    /// <summary>
    /// Copies a folder's files and subfolders. Only ever writes into a new staging folder, so nothing is there to replace.
    /// Junctions and folder links are not followed (their contents belong somewhere else, they can be locked, and they can loop):
    /// they are left out and listed in <paramref name="skipped"/>.
    /// </summary>
    internal static void CopyTree(string src, string target, List<string>? skipped = null, CancellationToken ct = default)
    {
        TestRootGuard.Check(target);
        Directory.CreateDirectory(target);
        var dir = new DirectoryInfo(src);
        foreach (var f in dir.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            if (IsFolderLink(f)) { skipped?.Add(f.FullName); continue; }
            File.Copy(f.FullName, Path.Combine(target, f.Name), overwrite: false);
        }
        foreach (var d in dir.EnumerateDirectories())
        {
            if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped?.Add(d.FullName); continue; }
            CopyTree(d.FullName, Path.Combine(target, d.Name), skipped, ct);
        }
    }

    /// <summary>A link listed as a file that really points at a folder.</summary>
    private static bool IsFolderLink(FileInfo f)
    {
        if (!f.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        if (f.Attributes.HasFlag(FileAttributes.Directory)) return true;
        try { return f.LinkTarget is { } link && Directory.Exists(Path.Combine(f.DirectoryName ?? "", link)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The sentence for the step result when linked folders were left out of a copy.</summary>
    internal static string SkippedLinksNote(string folderName, IReadOnlyList<string> skipped)
    {
        var names = string.Join(", ", skipped.Take(5).Select(p => $"'{Path.GetFileName(p.TrimEnd('\\', '/'))}'"));
        var more = skipped.Count > 5 ? $" and {skipped.Count - 5} more" : "";
        return skipped.Count == 1
            ? Strings.Format("Transfer_Message_SkippedTheLinkedFolder", names, folderName)
            : Strings.Format("Transfer_Message_SkippedLinkedFoldersIn", skipped.Count, folderName, names, more);
    }

    private static bool IsUnderDirectory(string filePath, string dirPath)
    {
        try
        {
            var fullFile = Path.GetFullPath(filePath);
            var fullDir = Path.GetFullPath(dirPath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    internal static string? TryHashFile(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool HashMatches(string path, string expectedHex)
    {
        var actual = TryHashFile(path);
        return actual is not null && string.Equals(actual, expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    private enum Removal { Removed, Changed, Gone, Failed }

    /// <summary>
    /// Removes an original whose verified copy has the contents <paramref name="expectedHex"/>: it is held open without write
    /// sharing, its contents are compared, and it is removed only when its name still leads to that file.
    /// </summary>
    /// <param name="problem">Why it couldn't be removed although it is unchanged; null otherwise.</param>
    private static Removal RemoveOriginal(string src, string expectedHex, CancellationToken ct, Action<long>? read, out string? problem)
    {
        problem = null;
        try
        {
            var isLink = new FileInfo(src).LinkTarget is not null;
            using var hold = HeldFile.Hold(src);
            if (!string.Equals(HeldFile.Sha256(hold, ct, read), expectedHex, StringComparison.OrdinalIgnoreCase)) return Removal.Changed;
            TestBeforeRemoving.Value?.Invoke(src);
            return HeldFile.Remove(hold, expectedHex, src, isLink) switch
            {
                HeldFile.Found.Removed => Removal.Removed,
                HeldFile.Found.Nothing => Removal.Gone,
                _ => Removal.Changed,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return Removal.Failed;
        }
    }
}
