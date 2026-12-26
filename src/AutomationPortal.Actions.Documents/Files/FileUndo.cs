namespace AutomationPortal.Actions.Documents;

/// <summary>One line of the undo plan. <see cref="Automatic"/> is false for what the user has to do (or can't) themselves.</summary>
public sealed record UndoStep(FileChange Change, string Description, bool Automatic);

/// <summary>What happened to one step: done, or skipped with the reason.</summary>
public sealed record UndoOutcome(UndoStep Step, bool Done, string? Problem);

/// <summary>
/// Reverses a run's file changes, newest first. Nothing is forced: items go to the Recycle Bin only when unchanged since the run and
/// only when they certainly go there, items are moved back only when unchanged and nothing is in the way, and whatever can't be done
/// safely is skipped and reported. The journal is read as untrusted input: damaged entries, device paths, protected folders and
/// copies outside the run's own backup folder are refused.
/// </summary>
public static class FileUndo
{
    private static string DamagedEntry => Strings.Get("FileUndo_Message_ADamagedEntryIn");

    public static bool CanUndo(JournaledRun? run) => run is { UndoneAt: null } && run.Changes.Count > 0;

    public static IReadOnlyList<UndoStep> Plan(JournaledRun run) => PlanWith(run, QuickCheck);

    /// <summary>
    /// The run stopped while the replaced item still had its temporary name; since then <see cref="ReplacedItems.Recover"/> has called it
    /// "name (replaced)", which the journal doesn't know. It is taken for the same item only when exactly one there has its fingerprint.
    /// </summary>
    private static JournaledRun WithNewNames(JournaledRun run)
    {
        if (run.Final is not { } final) return run;
        var changes = run.Changes.ToArray();
        var known = new Dictionary<string, FileFingerprint>(final, StringComparer.OrdinalIgnoreCase);
        var found = false;
        for (var i = 0; i < changes.Length; i++)
        {
            var c = changes[i];
            if (c.Kind is not (FileChangeKind.Renamed or FileChangeKind.RecycleUnfinished) || !SafePath(c.Path) || !SafePath(c.From)
                || !c.Path.StartsWith(c.From + ReplacedItems.Marker, StringComparison.OrdinalIgnoreCase) || Exists(c.Path)
                || !known.TryGetValue(c.Path, out var fp) || NewName(c.From!, fp, changes.Where((_, other) => other != i)) is not { } now) continue;
            changes[i] = c with { Path = now };
            known[now] = fp with { Path = now };
            found = true;
        }
        return found ? new JournaledRun { RunId = run.RunId, Changes = changes, Final = known, UndoneAt = run.UndoneAt } : run;
    }

    /// <summary>Where the item is that was at <paramref name="target"/>, also when it had to be called "a (2).txt (replaced)"; null when that isn't certain.</summary>
    /// <param name="others">The run's other changes: what they are about, or what an item of theirs would now be called, is not this one.</param>
    private static string? NewName(string target, FileFingerprint fp, IEnumerable<FileChange> others)
    {
        try
        {
            var name = Name(target) + Transfer.KeptSuffix;
            var (stem, ext) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));   // as OutputTarget.UniquePath takes it apart
            var theirs = others.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var maybeTheirs = others.SelectMany(o => new[] { o.From, o.From + Transfer.KeptSuffix }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var same = Directory.EnumerateFileSystemEntries(Dir(target)!)
                .Where(p => !theirs.Contains(p) && (string.Equals(Name(p), name, StringComparison.OrdinalIgnoreCase) || (Numbered(Name(p), stem, ext) && !maybeTheirs.Contains(p))))
                .Where(fp.Matches).Take(2).ToList();
            return same.Count == 1 ? same[0] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True for "stem (2).ext" and so on.</summary>
    private static bool Numbered(string name, string stem, string ext) =>
        name.Length > stem.Length + ext.Length + 3
        && name.StartsWith(stem + " (", StringComparison.OrdinalIgnoreCase) && name.EndsWith(")" + ext, StringComparison.OrdinalIgnoreCase)
        && name[(stem.Length + 2)..^(ext.Length + 1)].All(char.IsAsciiDigit);

    /// <summary>What can be told without adding up folders; undoing itself checks again, folders included.</summary>
    private static RecycleBin.BinCheck QuickCheck(string path) => RecycleBin.CheckItem(path, lookInside: false);

    private static Func<string, RecycleBin.BinCheck> CheckFrom(Func<string, bool> canRecycle) =>
        p => canRecycle(p) ? RecycleBin.BinCheck.Fits : RecycleBin.BinCheck.NoBin;

    /// <param name="canRecycle">Whether the drive of a path has a Recycle Bin. Tests pass their own.</param>
    public static IReadOnlyList<UndoStep> Plan(JournaledRun run, Func<string, bool> canRecycle) => PlanWith(run, CheckFrom(canRecycle));

    private static IReadOnlyList<UndoStep> PlanWith(JournaledRun run, Func<string, RecycleBin.BinCheck> check)
    {
        run = WithNewNames(run);
        var steps = new List<UndoStep>();
        var stuck = new List<string>();   // moved items that can't be moved back
        foreach (var c in run.Changes.Reverse())
        {
            steps.Add(SendsAway(c) && HoldsAny(c.Path, stuck) ? new UndoStep(c, HoldsWhatWasMoved(c), false) : StepFor(c, run, check));
            if (c.Kind == FileChangeKind.MovedPartly) stuck.Add(c.Path);
        }
        return steps;
    }

    /// <summary>Undoing it would send what is at its path to the Recycle Bin.</summary>
    private static bool SendsAway(FileChange c) => c.Kind is FileChangeKind.Created or FileChangeKind.MoveLeftSource or FileChangeKind.Replaced;

    /// <summary>Undoing it gives the item its earlier place or name back. An item that was on its way to the Recycle Bin may still be there.</summary>
    private static bool GoesBack(FileChange c) =>
        c.Kind is FileChangeKind.Moved or FileChangeKind.Renamed || (c.Kind == FileChangeKind.RecycleUnfinished && c.From is not null && Exists(c.Path));

    /// <summary>True when one of the items is at <paramref name="path"/> or, at any depth, inside it. "Sorted" doesn't hold "Sorted2\a.txt".</summary>
    private static bool HoldsAny(string path, IEnumerable<string> items)
    {
        var self = path.TrimEnd('\\', '/');
        return items.Any(i => string.Equals(i.TrimEnd('\\', '/'), self, StringComparison.OrdinalIgnoreCase) || i.StartsWith(self + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static string HoldsWhatWasMoved(FileChange c) => Strings.Format("FileUndo_Message_HoldsWhatWasMoved", Name(c.Path), Dir(c.Path));

    private static UndoStep StepFor(FileChange c, JournaledRun run, Func<string, RecycleBin.BinCheck> check)
    {
        if (!WellFormed(c)) return new UndoStep(c, DamagedEntry, false);
        if (c.Kind is FileChangeKind.Created or FileChangeKind.MoveLeftSource or FileChangeKind.Replaced && check(c.Path) is not RecycleBin.BinCheck.Fits and var no)
            return new UndoStep(c, CantRecycle(c, no), false);
        var automatic = SendsAway(c) || GoesBack(c);
        var description = Describe(c);
        if (automatic && run.Final is { } final && final.TryGetValue(c.Path, out var fp) && fp.Sha256 is null)
            description += Strings.Get("FileUndo_Message_ItIsLargeSo");
        return new UndoStep(c, description, automatic);
    }

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));
    private static string? Dir(string path) => Path.GetDirectoryName(path.TrimEnd('\\', '/'));

    private static string CantRecycle(FileChange c, RecycleBin.BinCheck check)
    {
        var text = check == RecycleBin.BinCheck.NoBin
            ? Strings.Format("FileUndo_Message_InIsOnA", Name(c.Path), Dir(c.Path))
            : Strings.Format("FileUndo_Message_CantBeUndoneSafely", Name(c.Path), Dir(c.Path), RecycleBin.Reason(check));
        return c.Kind == FileChangeKind.Replaced && c.Backup is not null
            ? text + Strings.Format("FileUndo_Message_ACopyOfThe", c.Backup)
            : text;
    }

    /// <summary>Where the copy of an item is that was on its way to the Recycle Bin: it matters when Windows finishes moving the item after all.</summary>
    private static string CopyNote(FileChange c) =>
        c.Kind == FileChangeKind.RecycleUnfinished && c.Backup is not null ? Strings.Format("FileUndo_Message_ACopyOfThe", c.Backup) : "";

    private static string Describe(FileChange c)
    {
        var name = Name(c.Path);
        var dir = Dir(c.Path);
        var copy = CopyNote(c);
        return c.Kind switch
        {
            FileChangeKind.Created or FileChangeKind.MoveLeftSource => Strings.Format("FileUndo_Message_SendInToThe", name, dir),
            FileChangeKind.Moved => Strings.Format("FileUndo_Message_MoveBackToIf", name, Dir(c.From!)),
            FileChangeKind.Renamed => Strings.Format("FileUndo_Message_RenameBackToIn", name, Name(c.From!), dir),
            FileChangeKind.RecycleUnfinished when GoesBack(c) => Strings.Format("FileUndo_Message_RenameBackToIn", name, Name(c.From!), dir) + copy,
            FileChangeKind.RecycleUnfinished => Strings.Format("FileUndo_Message_RecycleUnfinished", name, dir) + copy,
            FileChangeKind.Replaced when c.Backup is not null => Strings.Format("FileUndo_Message_PutBackTheEarlier", name, dir),
            FileChangeKind.Replaced => Strings.Format("FileUndo_Message_SendTheNewIn", name, dir) + InBinAs(c),
            FileChangeKind.Recycled => Strings.Format("FileUndo_Message_FromWentToThe", name, dir),
            FileChangeKind.Deleted => Strings.Format("FileUndo_Message_InWasDeletedPermanently", name, dir),
            FileChangeKind.GoneUnconfirmed => Strings.Format("FileUndo_Message_GoneUnconfirmed", name, dir) + InBinAs(c),
            FileChangeKind.MovedPartly => Strings.Format("FileUndo_Message_MovedPartly", name, Dir(c.From!), c.Stayed ?? 0),
            _ => Strings.Format("FileUndo_Message_InWasChangedIn", name, dir),
        };
    }

    /// <summary>The replaced item was renamed before it went to the bin; it can only be found there under that name.</summary>
    private static string InBinAs(FileChange c) => SafePath(c.From) ? " " + Strings.Format("FileUndo_Message_InTheBinItIsCalled", Name(c.From!), Name(c.Path)) : "";

    /// <param name="recycle">Sends a path to the Recycle Bin and returns true when it is there. Tests pass their own.</param>
    /// <param name="canRecycle">Whether the drive of a path has a Recycle Bin. Tests pass their own.</param>
    /// <exception cref="ActionException">The run is already being undone, or was undone already.</exception>
    public static IReadOnlyList<UndoOutcome> Execute(JournaledRun run, FileJournal store, Func<string, bool>? recycle = null, CancellationToken ct = default,
        Func<string, bool>? canRecycle = null)
    {
        Func<string, RecycleBin.Result> send = recycle is null
            ? p => RecycleBin.Try(p, ct)
            : p => new RecycleBin.Result(recycle(p) ? ShellRecycle.Outcome.Recycled : ShellRecycle.Outcome.Failed);
        var claim = store.BeginUndo(run.RunId);
        if (claim is not null) throw new ActionException(claim);
        var finished = false;
        try
        {
            run = WithNewNames(run);
            var expected = new Dictionary<string, FileFingerprint>(run.Final ?? new Dictionary<string, FileFingerprint>(), StringComparer.OrdinalIgnoreCase);
            var results = new List<UndoOutcome>();
            var stuck = new List<string>();
            var movedBack = new List<string>();
            foreach (var step in canRecycle is null ? Plan(run) : Plan(run, canRecycle))
            {
                ct.ThrowIfCancellationRequested();
                string? problem;
                var change = step.Change;
                try { problem = step.Automatic && SendsAway(change) && HoldsAny(change.Path, stuck) ? HoldsWhatWasMoved(change) : step.Automatic ? Reverse(step.Change, run, store, expected, send, movedBack, ct) : Strings.Get("FileUndo_Message_NotDoneAutomatically"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException)
                {
                    problem = ex.Message;
                }
                // Something moved here and not moved back may be the only one there is: neither it nor a folder around it is sent away after that.
                if (change.Kind is FileChangeKind.Moved or FileChangeKind.Renamed || (change.Kind == FileChangeKind.RecycleUnfinished && change.From is not null))
                {
                    if (problem is null) movedBack.Add(change.Path);
                    else if (Exists(change.Path)) stuck.Add(change.Path);
                }
                results.Add(new UndoOutcome(step, problem is null, problem));
            }
            finished = true;
            return results;
        }
        finally { store.EndUndo(run.RunId, finished); }
    }

    /// <summary>Undoes one change; returns null when done, else why it was skipped.</summary>
    /// <param name="movedBack">Where the items were that this undo has moved back so far.</param>
    private static string? Reverse(FileChange c, JournaledRun run, FileJournal store, Dictionary<string, FileFingerprint> expected, Func<string, RecycleBin.Result> recycle, IReadOnlyList<string> movedBack, CancellationToken ct)
    {
        var finished = run.Final is not null;
        switch (c.Kind)
        {
            case FileChangeKind.Created:
            case FileChangeKind.MoveLeftSource:
            {
                ProtectedPaths.Ensure(c.Path, FileVerb.Delete);
                if (!Exists(c.Path)) return Strings.Get("FileUndo_Message_ItIsnTThere");
                // A folder the run made looks different once what was moved into it is back. With nothing left in it, it can go too.
                var emptied = finished && HoldsAny(c.Path, movedBack) && HasNoFiles(c.Path);
                var problem = (emptied ? null : Unchanged(c.Path, expected, finished)) ?? Recycle(c.Path, recycle, out _);
                if (problem is null) expected.Remove(c.Path);
                return problem;
            }
            case FileChangeKind.Moved:
            case FileChangeKind.Renamed:
            case FileChangeKind.RecycleUnfinished when c.From is not null:
            {
                var from = c.From!;
                ProtectedPaths.Ensure(c.Path, FileVerb.Move);
                ProtectedPaths.Ensure(from, FileVerb.Move);
                if (!Exists(c.Path)) return Strings.Format("FileUndo_Message_ItIsnTAt", c.Path) + CopyNote(c);
                var problem = Unchanged(c.Path, expected, finished);
                if (problem is not null) return problem;
                var caseOnly = string.Equals(from, c.Path, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly && Exists(from)) return Strings.Format("FileUndo_Message_SomethingCalledIsAlready", Name(from), Dir(from));
                TestRootGuard.Check(from);
                Directory.CreateDirectory(Dir(from)!);
                var note = Directory.Exists(c.Path) ? Transfer.MoveFolder(c.Path, from, ct: ct, store: store) : Transfer.MoveFile(c.Path, from, ct: ct, store: store);
                if (expected.Remove(c.Path, out var fp)) expected[from] = fp with { Path = from };
                return note;
            }
            case FileChangeKind.Replaced:
                return PutBackEarlier(c, run, store, expected, recycle);
            default:
                return Strings.Get("FileUndo_Message_NotDoneAutomatically");
        }
    }

    /// <summary>
    /// The backup is checked before anything is touched, then copied next to the file and checked again; only then does the newer
    /// file go to the Recycle Bin and the copy take its name. When the newer file can't go there it keeps its place; should it be gone
    /// without Windows confirming where it went, the earlier version still takes its place, so there is always one of the two.
    /// </summary>
    private static string? PutBackEarlier(FileChange c, JournaledRun run, FileJournal store, Dictionary<string, FileFingerprint> expected, Func<string, RecycleBin.Result> recycle)
    {
        var finished = run.Final is not null;
        ProtectedPaths.Ensure(c.Path, FileVerb.Replace);
        var current = Exists(c.Path);
        if (c.Backup is null)
        {
            if (!current) return Strings.Get("FileUndo_Message_NoCopyOfThe") + InBinAs(c);
            var problem = Unchanged(c.Path, expected, finished) ?? Recycle(c.Path, recycle, out _);
            if (problem is not null) return problem;
            expected.Remove(c.Path);
            return Strings.Get("FileUndo_Message_TheNewerOneWent") + InBinAs(c);
        }

        var bad = BackupProblem(c, store, run.RunId);
        if (bad is not null) return bad;
        if (current)
        {
            var problem = Unchanged(c.Path, expected, finished);
            if (problem is not null) return problem;
        }

        TestRootGuard.Check(c.Path);
        Directory.CreateDirectory(Dir(c.Path)!);
        var staged = c.Path + ".autoportal-new-" + Guid.NewGuid().ToString("N")[..8];
        if (Exists(staged)) return Strings.Get("FileUndo_Message_CouldnTPrepareThe");
        var copied = false;
        PartCopies.Begin(store, staged);
        try
        {
            File.Copy(c.Backup, staged);
            copied = true;
            if (!string.Equals(Transfer.Sha256Hex(staged), c.BackupSha256, StringComparison.OrdinalIgnoreCase))
            {
                DeleteStaged(staged);
                return Strings.Get("FileUndo_Message_TheEarlierVersionDidn");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (copied) DeleteStaged(staged);
            else PartCopies.End(staged);
            return Strings.Format("FileUndo_Message_CouldnTCopyThe", ex.Message);
        }

        var confirmed = true;
        if (current)
        {
            var problem = Recycle(c.Path, recycle, out var outcome);
            if (problem is not null && Exists(c.Path))
            {
                // Windows may still be moving the newer file to the bin, or it is gone and what is here now is something else, whatever the
                // outcome says; then the earlier version stays next to it.
                if (outcome is ShellRecycle.Outcome.Unfinished or ShellRecycle.Outcome.GoneUnconfirmed || Unchanged(c.Path, expected, finished) is not null)
                {
                    PartCopies.End(staged, told: true);
                    return problem + " " + Strings.Format("FileUndo_Message_TheEarlierVersionIsAt", staged);
                }
                DeleteStaged(staged);
                return problem;
            }
            confirmed = problem is null;
            expected.Remove(c.Path);
        }
        try { File.Move(staged, c.Path, overwrite: false); PartCopies.End(staged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PartCopies.End(staged, told: true);
            return Strings.Format("FileUndo_Message_SomethingIsAlreadyAt", c.Path, staged);
        }
        if (FileFingerprint.Of(c.Path) is { } now) expected[c.Path] = now;
        return confirmed ? null : Strings.Get("FileUndo_Message_TheEarlierVersionIsBack");
    }

    // Only for the file this class just made under a new unique name, before it took the place of anything.
    private static void DeleteStaged(string staged)
    {
        try
        {
            File.SetAttributes(staged, FileAttributes.Normal);   // a copy of a read-only file is read-only too
            File.Delete(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { PartCopies.End(staged); }
    }

    /// <summary>The backup must be a file directly in this run's own backup folder, reached without links, with the contents it had when made.</summary>
    private static string? BackupProblem(FileChange c, FileJournal store, string runId)
    {
        string Outside = Strings.Get("FileUndo_Message_TheRecordPointsTo");
        string Missing = Strings.Get("FileUndo_Message_TheCopyOfThe");
        string folder;
        try { folder = Path.GetFullPath(store.BackupFolderFor(runId)).TrimEnd('\\', '/'); }
        catch (ArgumentException) { return Outside; }
        var backup = c.Backup!;
        if (!string.Equals(Path.GetDirectoryName(backup), folder, StringComparison.OrdinalIgnoreCase)) return Outside;
        if (IsLink(store.Folder) || IsLink(folder) || IsLink(backup)) return Outside;
        if (!File.Exists(backup) || c.BackupSha256 is null) return Missing;
        try
        {
            if (!string.Equals(Transfer.Sha256Hex(backup), c.BackupSha256, StringComparison.OrdinalIgnoreCase)) return Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Missing; }
        return null;
    }

    private static bool IsLink(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool WellFormed(FileChange c) =>
        SafePath(c.Path)
        && (c.Kind is not (FileChangeKind.Moved or FileChangeKind.Renamed or FileChangeKind.MovedPartly) || SafePath(c.From))
        && (c.Kind != FileChangeKind.RecycleUnfinished || c.From is null || SafePath(c.From))
        && (c.Backup is null || SafePath(c.Backup));

    /// <summary>A plain full path exactly as the journal writes it: no device or \\?\ paths, nothing relative, nothing left to normalise.</summary>
    internal static bool SafePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\0')) return false;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            return false;
        try { return Path.IsPathFullyQualified(path) && string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static string? Unchanged(string path, Dictionary<string, FileFingerprint> expected, bool finished)
    {
        if (!finished) return Strings.Get("FileUndo_Message_TheRunDidnT");
        if (!expected.TryGetValue(path, out var fp) || !fp.Matches(path))
            return Strings.Get("FileUndo_Message_ItHasChangedSince");
        return null;
    }

    /// <summary>Null when Windows confirmed the item is in the Recycle Bin, else what happened instead.</summary>
    private static string? Recycle(string path, Func<string, RecycleBin.Result> recycle, out ShellRecycle.Outcome outcome)
    {
        ProtectedPaths.Ensure(path, FileVerb.Delete);
        var result = recycle(path);
        outcome = result.Outcome;
        return outcome switch
        {
            ShellRecycle.Outcome.Recycled => null,
            ShellRecycle.Outcome.WouldBePermanent => Strings.Format("FileUndo_Message_ItWasLeftAsItIs", result.Why),
            ShellRecycle.Outcome.Failed => Strings.Get("FileUndo_Message_ItCouldnTGo"),
            _ => RecycleBin.Problem(path, outcome, CancellationToken.None),
        };
    }

    /// <summary>True for a folder with nothing in it but empty folders; a file or a link anywhere in it, or a part that can't be read, makes it false.</summary>
    private static bool HasNoFiles(string folder)
    {
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            var all = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            return dir.EnumerateFileSystemInfos("*", all).All(e => e is DirectoryInfo d && HasNoFiles(d.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
