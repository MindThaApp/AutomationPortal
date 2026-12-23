using System.Runtime.InteropServices;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Sends items to the Recycle Bin, and only there: whoever starts the run, an item that can't certainly go to the bin (no bin on
/// its drive, the bin deletes right away, the item is too big for it) is left as it is and the reason is given. Nothing here
/// deletes for good and nothing here shows a window.
/// </summary>
internal static class RecycleBin
{
    /// <summary>The full path without a trailing separator, except for a root: "E:\" stays "E:\", never the drive-relative "E:".</summary>
    internal static string ShellPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;
        var trimmed = full.TrimEnd('\\', '/');
        return trimmed.Length <= root.TrimEnd('\\', '/').Length ? full : trimmed;
    }

    /// <summary>Whether the drive of <paramref name="path"/> has a Recycle Bin (tests can stand in for it on this async flow).</summary>
    internal static bool DriveHasBin(string path) => (TestDriveHasBin.Value ?? RealDriveHasBin)(path);

    internal static readonly AsyncLocal<Func<string, bool>?> TestDriveHasBin = new();

    /// <summary>
    /// What became of an item. <see cref="Why"/> is the reason, as a phrase, when it was left alone because it would be deleted for
    /// good (<see cref="ShellRecycle.Outcome.WouldBePermanent"/>).
    /// </summary>
    /// <param name="Note">Something the user should know although it worked: the run has sent more than the bin holds.</param>
    internal readonly record struct Result(ShellRecycle.Outcome Outcome, string? Why = null, string? Note = null);

    /// <summary>
    /// Sends the item to the Recycle Bin when it certainly goes there. Otherwise nothing is touched. Only
    /// <see cref="ShellRecycle.Outcome.Recycled"/> means Windows confirmed it is in the bin.
    /// </summary>
    /// <param name="ct">The run's token: once it is cancelled, or after <see cref="ShellRecycle.WaitLimit"/>, this stops waiting.</param>
    /// <param name="journal">The run, so what it sends to each bin can be added up.</param>
    internal static Result Try(string path, CancellationToken ct = default, RunFileJournal? journal = null)
    {
        try
        {
            var check = Measure(path, lookInside: true, 0, out var size, out var capacity);
            var volume = check == BinCheck.Fits && journal is not null ? RealVolume(path) : null;
            if (Reason(check) is { } why) return new(ShellRecycle.Outcome.WouldBePermanent, why);
            var outcome = SendGuarded(path, ct);
            return new(outcome, outcome == ShellRecycle.Outcome.WouldBePermanent ? Strings.Get("RecycleBin_Message_ItCanTGo") : null,
                outcome == ShellRecycle.Outcome.Recycled && volume is not null ? NoteSent(journal!, volume, size, capacity) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(ShellRecycle.Outcome.Failed);
        }
    }

    /// <summary>What each run has sent to the bin of each volume. Windows drops the oldest items of a bin when it is full.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RunFileJournal, Dictionary<string, (long Sent, bool Told)>> SentByRun = new();

    /// <summary>Adds an item to what the run sent. Returns a warning the first time that is more than the bin holds.</summary>
    private static string? NoteSent(RunFileJournal run, string volume, long size, long capacity)
    {
        var bins = SentByRun.GetOrCreateValue(run);
        lock (bins)
        {
            var (sent, told) = bins.GetValueOrDefault(volume);
            sent += size;
            var tell = !told && sent > capacity;
            bins[volume] = (sent, told || tell);
            return tell ? Strings.Get("RecycleBin_Message_MoreThanItHolds") : null;
        }
    }

    /// <summary>True only when Windows confirmed that the item is in the Recycle Bin. See <see cref="Try"/>.</summary>
    public static bool TryRecycle(string path, CancellationToken ct = default) => Try(path, ct).Outcome == ShellRecycle.Outcome.Recycled;

    /// <summary>Sends the item to the Recycle Bin, or throws the reason why it wasn't and leaves it as it is.</summary>
    /// <param name="ct">The run's token. The run stops waiting for the shell once it is cancelled or after <see cref="ShellRecycle.WaitLimit"/>.</param>
    public static void Send(string path, CancellationToken ct = default)
    {
        ProtectedPaths.Ensure(path, FileVerb.Delete);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(Strings.Get("RecycleBin_Error_NotFound"), path);
        var result = Try(path, ct);
        if (result.Outcome != ShellRecycle.Outcome.Recycled) throw new ActionException(Explain(path, result, ct));
    }

    /// <summary>The sentence for an item that was to be deleted and isn't confirmed to be in the bin.</summary>
    internal static string Explain(string path, Result result, CancellationToken ct) => result.Outcome == ShellRecycle.Outcome.WouldBePermanent
        ? Strings.Format("RecycleBin_Error_LeftAsItIs", Name(path), result.Why, Strings.Get("DeleteFilesAction_Param_permanently_Label"))
        : Problem(path, result.Outcome, ct);

    /// <summary>The sentence for an item that Windows didn't confirm to be in the bin.</summary>
    internal static string Problem(string path, ShellRecycle.Outcome outcome, CancellationToken ct) => outcome switch
    {
        ShellRecycle.Outcome.Unfinished => Strings.Format(ct.IsCancellationRequested ? "RecycleBin_Error_WasnTConfirmedAs" : "RecycleBin_Error_WasnTConfirmedAs2", Name(path)),
        ShellRecycle.Outcome.GoneUnconfirmed => Strings.Format("RecycleBin_Error_IsGoneButWindows", Name(path)),
        _ => Strings.Format("RecycleBin_Error_WasnTDeletedIt", Name(path)),
    };

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>
    /// Sends the item to the bin with no window, refusing any delete the shell says wouldn't go to the bin. Tests stand in for it; without
    /// a stand-in, <see cref="ShellRecycle.Send"/> refuses in a test run.
    /// </summary>
    private static ShellRecycle.Outcome SendGuarded(string path, CancellationToken ct) =>
        (TestSendGuarded.Value ?? TestRunBin) is { } standIn ? standIn(ShellPath(path)) : ShellRecycle.Send(ShellPath(path), ct);

    internal static readonly AsyncLocal<Func<string, ShellRecycle.Outcome>?> TestSendGuarded = new();

    /// <summary>The bin of a whole test run, used where a test doesn't set <see cref="TestSendGuarded"/>. Null in the app.</summary>
    internal static Func<string, ShellRecycle.Outcome>? TestRunBin;

    // ---- Will it certainly go to the Recycle Bin? ----

    internal enum BinCheck { Fits, NoBin, DeletesRightAway, TooBig, Unknown, PathTooLong, OnlineOnly }

    /// <summary>The longest path the shell can send to the Recycle Bin.</summary>
    internal const int MaxShellPath = 259;

    /// <summary>The bin of one drive: whether it deletes right away, and how big it may grow. Null when it can't be told.</summary>
    internal readonly record struct BinSettings(bool? DeletesRightAway, long? CapacityBytes);

    /// <summary>Whether the item certainly fits in the Recycle Bin. An item that isn't there yet is judged by its drive alone.</summary>
    /// <param name="lookInside">False doesn't add up what is in a folder, for a quick answer while planning; sending always looks.</param>
    /// <param name="nameGrowth">How much longer its name will be when it is sent.</param>
    internal static BinCheck CheckItem(string path, bool lookInside = true, int nameGrowth = 0) => Measure(path, lookInside, nameGrowth, out _, out _);

    private static BinCheck Measure(string path, bool lookInside, int nameGrowth, out long bytes, out long binHolds)
    {
        bytes = binHolds = 0;
        if (!DriveHasBin(path)) return BinCheck.NoBin;
        if (ShellPath(path).Length + nameGrowth > MaxShellPath) return BinCheck.PathTooLong;
        var settings = (TestBinSettings.Value ?? ReadBinSettings)(path);
        var onlineOnly = false;
        long? size = settings is not { DeletesRightAway: false, CapacityBytes: { } capacity } ? null
            : !File.Exists(path) && (!lookInside || !Directory.Exists(path)) ? 0
            : ItemSize(path, capacity, out onlineOnly);
        bytes = size ?? 0;
        binHolds = settings.CapacityBytes ?? 0;
        return onlineOnly ? BinCheck.OnlineOnly : Check(true, settings, size);
    }

    /// <summary>Why the item must be left alone, as a phrase; null when it fits.</summary>
    internal static string? Reason(BinCheck check) => check switch
    {
        BinCheck.Fits => null,
        BinCheck.NoBin => Strings.Get("RecycleBin_Message_ItsDriveHasNo"),
        BinCheck.DeletesRightAway => Strings.Get("RecycleBin_Message_TheRecycleBinOn"),
        BinCheck.TooBig => Strings.Get("RecycleBin_Message_ItIsTooBig"),
        BinCheck.PathTooLong => Strings.Get("RecycleBin_Message_PathTooLong"),
        BinCheck.OnlineOnly => Strings.Get("RecycleBin_Message_OnlineOnly"),
        _ => Strings.Get("RecycleBin_Message_AutomationPortalCouldnT"),
    };

    /// <summary>Only a definite "fits" lets the delete go ahead; anything unknown is refused.</summary>
    internal static BinCheck Check(bool driveHasBin, BinSettings settings, long? itemBytes)
    {
        if (!driveHasBin) return BinCheck.NoBin;
        if (settings.DeletesRightAway is not { } rightAway) return BinCheck.Unknown;
        if (rightAway) return BinCheck.DeletesRightAway;
        if (settings.CapacityBytes is not { } capacity || itemBytes is not { } size || capacity <= 0 || size < 0) return BinCheck.Unknown;
        return size <= capacity ? BinCheck.Fits : BinCheck.TooBig;
    }

    internal static readonly AsyncLocal<Func<string, BinSettings>?> TestBinSettings = new();

    private const long Cluster = 4096;
    private const long MegaByte = 1024 * 1024;

    /// <summary>
    /// The space the item takes, each file rounded up to a whole cluster; a folder counts everything inside it, but links and
    /// junctions only as themselves (they go to the bin as they are). Stops early once past <paramref name="stopAbove"/>.
    /// Null when part of it can't be read.
    /// </summary>
    /// <param name="onlineOnly">
    /// True when it is, or holds, a file whose contents are only in the cloud (a OneDrive placeholder). Deleting one takes it off
    /// this PC without anything to put in the bin here. It then stops counting.
    /// </param>
    internal static long? ItemSize(string path, long stopAbove, out bool onlineOnly)
    {
        onlineOnly = false;
        try
        {
            var attributes = File.GetAttributes(path);   // throws when it is gone
            FileSystemInfo item = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
            long total = 0;
            var folders = new Stack<DirectoryInfo>();
            if (!Add(item, ref onlineOnly)) return null;
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
            while (folders.Count > 0)
            {
                foreach (var entry in folders.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (!Add(entry, ref onlineOnly)) return null;
                    if (total > stopAbove) return total;
                }
            }
            return total;

            bool Add(FileSystemInfo entry, ref bool online)
            {
                // A OneDrive file on this PC is a reparse point too, but no link: it counts with its real size.
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null) { total += Cluster; return true; }
                if ((entry.Attributes & NotOnThisPc) != 0) { online = true; return false; }
                if (entry is DirectoryInfo dir) { total += Cluster; folders.Push(dir); }
                else total += RoundUp(((FileInfo)entry).Length);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    internal static long? ItemSize(string path, long stopAbove) => ItemSize(path, stopAbove, out _);

    /// <summary>FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN and RECALL_ON_DATA_ACCESS.</summary>
    private const FileAttributes NotOnThisPc = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private static long RoundUp(long bytes) => Math.Max(Cluster, (bytes + Cluster - 1) / Cluster * Cluster);

    /// <summary>
    /// The volume that really holds the item: a folder where another drive is mounted, or a junction, leads to a volume other than
    /// the one of the drive letter. A link counts where it is itself, as that is what goes to the bin.
    /// </summary>
    private static string? RealVolume(string path)
    {
        var full = ShellPath(path);
        return PathSafety.VolumeOf(Path.GetDirectoryName(full) ?? full);
    }

    /// <summary>
    /// Only a fixed local NTFS or ReFS volume has a Recycle Bin. A network path, a USB stick (also one mounted in a folder), a
    /// drive letter made with subst, and a folder where a whole drive is mounted have none: Windows would delete for good.
    /// </summary>
    private static bool RealDriveHasBin(string path)
    {
        try
        {
            var full = ShellPath(path);
            var root = Path.GetPathRoot(full);
            if (root is not { Length: 3 } || root[1] != ':' || IsSubst(root)) return false;
            if (GetVolumeNameForVolumeMountPointW(full.TrimEnd('\\') + "\\", new char[100], 100)) return false;   // a whole drive
            if (RealVolume(full) is not { } volume || GetDriveTypeW(volume) != DriveFixed) return false;
            var format = new char[64];
            if (!GetVolumeInformationW(volume, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, format, (uint)format.Length)) return false;
            return new string(format).TrimEnd('\0') is "NTFS" or "ReFS";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>True for a drive letter that stands for a folder; also when Windows can't say what the letter stands for.</summary>
    private static bool IsSubst(string root)
    {
        var target = new char[1024];
        var length = QueryDosDeviceW(root[..2], target, (uint)target.Length);
        return length == 0 || new string(target).StartsWith(@"\??\", StringComparison.Ordinal);
    }

    private const uint DriveFixed = 3;

    private const string PoliciesKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string VolumesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\";

    /// <summary>
    /// The bin settings Windows keeps per volume (Recycle Bin properties: "Custom size" and "Don't move files to the Recycle
    /// Bin"), with the group policies that override them. A volume without saved settings counts as unknown.
    /// </summary>
    internal static BinSettings ReadBinSettings(string path)
    {
        try
        {
            if (PolicyNumber("NoRecycleFiles") is 1) return new BinSettings(true, null);
            if (RealVolume(path) is not { } name) return default;   // \\?\Volume{guid}\
            var open = name.IndexOf('{');
            var close = name.IndexOf('}');
            if (open < 0 || close < open) return default;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(VolumesKey + name[open..(close + 1)]);
            if (key?.GetValue("NukeOnDelete") is not int nuke) return default;
            if (nuke != 0) return new BinSettings(true, null);
            long? capacity = key.GetValue("MaxCapacity") is int mb ? (uint)mb * MegaByte : null;
            if (PolicyNumber("RecycleBinSize") is >= 0 and <= 100 and var percent
                && GetDiskFreeSpaceExW(name, out _, out var total, out _))
                capacity = Math.Min(capacity ?? long.MaxValue, (long)(total / 100 * (ulong)percent));
            return new BinSettings(false, capacity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return default; }
    }

    /// <summary>A Recycle Bin group policy number; the machine policy wins over the user's.</summary>
    private static int? PolicyNumber(string name)
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            using var key = hive.OpenSubKey(PoliciesKey);
            if (key?.GetValue(name) is int value) return value;
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string lpRootPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string lpDeviceName, [Out] char[] lpTargetPath, uint ucchMax);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string lpRootPathName, [Out] char[]? lpVolumeNameBuffer, uint nVolumeNameSize,
        IntPtr lpVolumeSerialNumber, IntPtr lpMaximumComponentLength, IntPtr lpFileSystemFlags, [Out] char[] lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, [Out] char[] lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string lpDirectoryName, out ulong lpFreeBytesAvailable, out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);
}
