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
    /// <param name="journal">Gets an item that is gone, or may still go, without Windows confirming that it is in the bin.</param>
    public static void Send(string path, CancellationToken ct = default, RunFileJournal? journal = null)
    {
        ProtectedPaths.Ensure(path, FileVerb.Delete);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(Strings.Get("RecycleBin_Error_NotFound"), path);
        var result = Try(path, ct);
        if (result.Outcome == ShellRecycle.Outcome.Recycled) return;
        if (result.Outcome == ShellRecycle.Outcome.GoneUnconfirmed) journal?.GoneUnconfirmed(path);
        else if (result.Outcome == ShellRecycle.Outcome.Unfinished) journal?.RecycleUnfinished(path);
        throw new ActionException(Explain(path, result, ct));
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

    /// <summary>Sends the item to the bin with no window, refusing any delete the shell says wouldn't go to the bin. Tests stand in for it.</summary>
    private static ShellRecycle.Outcome SendGuarded(string path, CancellationToken ct)
    {
        if ((TestSendGuarded.Value ?? TestRunBin) is { } standIn) return standIn(ShellPath(path));
        RealDataGuard.Check("the real Recycle Bin");
        return ShellRecycle.Send(ShellPath(path), ct);
    }

    /// <summary>The bin of a whole test run, used where a test doesn't set <see cref="TestSendGuarded"/>. Null in the app.</summary>
    internal static Func<string, ShellRecycle.Outcome>? TestRunBin;

    internal static readonly AsyncLocal<Func<string, ShellRecycle.Outcome>?> TestSendGuarded = new();

    // ---- Will it certainly go to the Recycle Bin? ----

    internal enum BinCheck { Fits, NoBin, DeletesRightAway, TooBig, Unknown, PathTooLong, PathInsideTooLong, OnlineOnly }

    /// <summary>The longest path the shell can send to the Recycle Bin: MAX_PATH (260) without the closing null character.</summary>
    internal const int MaxShellPath = 259;

    /// <summary>
    /// How long a full path is for the shell: from the drive ("C:\") on, without a \\?\ in front. A folder counts with the "\*"
    /// that is added to list what is in it.
    /// </summary>
    internal static int ShellLength(string fullPath, bool folder)
    {
        var length = ShellPath(fullPath).Length + (folder ? 2 : 0);
        return fullPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? length - 6
            : fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? length - 4 : length;
    }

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
        BinCheck? refused = null;
        long? size = settings is not { DeletesRightAway: false, CapacityBytes: { } capacity } ? null
            : !File.Exists(path) && (!lookInside || !Directory.Exists(path)) ? 0
            : ItemSize(path, capacity, out refused, nameGrowth);
        bytes = size ?? 0;
        binHolds = settings.CapacityBytes ?? 0;
        return refused ?? Check(true, settings, size);
    }

    /// <summary>Why the item must be left alone, as a phrase; null when it fits.</summary>
    internal static string? Reason(BinCheck check) => check switch
    {
        BinCheck.Fits => null,
        BinCheck.NoBin => Strings.Get("RecycleBin_Message_ItsDriveHasNo"),
        BinCheck.DeletesRightAway => Strings.Get("RecycleBin_Message_TheRecycleBinOn"),
        BinCheck.TooBig => Strings.Get("RecycleBin_Message_ItIsTooBig"),
        BinCheck.PathTooLong => Strings.Get("RecycleBin_Message_PathTooLong"),
        BinCheck.PathInsideTooLong => Strings.Get("RecycleBin_Message_PathInsideTooLong"),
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
    /// <param name="refused">
    /// Set when something found on the way rules out the bin; it then stops counting. <see cref="BinCheck.OnlineOnly"/>: it is, or
    /// holds, a file whose contents are only in the cloud (a OneDrive placeholder), and deleting one takes it off this PC without
    /// anything to put in the bin here. <see cref="BinCheck.PathTooLong"/> and <see cref="BinCheck.PathInsideTooLong"/>: the shell
    /// can't handle its path, or that of something in it.
    /// </param>
    /// <param name="nameGrowth">How much longer its name will be when it is sent, and with it the path of everything inside.</param>
    internal static long? ItemSize(string path, long stopAbove, out BinCheck? refused, int nameGrowth = 0)
    {
        refused = null;
        try
        {
            var attributes = File.GetAttributes(path);   // throws when it is gone
            FileSystemInfo item = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
            long total = 0;
            var folders = new Stack<DirectoryInfo>();
            if (!Add(item, ref refused)) return null;
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
            while (folders.Count > 0)
            {
                foreach (var entry in folders.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (!Add(entry, ref refused)) return null;
                    if (total > stopAbove) return total;
                }
            }
            return total;

            bool Add(FileSystemInfo entry, ref BinCheck? no)
            {
                if (ShellLength(entry.FullName, entry is DirectoryInfo) + nameGrowth > MaxShellPath)
                {
                    no = ReferenceEquals(entry, item) ? BinCheck.PathTooLong : BinCheck.PathInsideTooLong;
                    return false;
                }
                // A OneDrive file on this PC is a reparse point too, but no link: it counts with its real size.
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null) { total += Cluster; return true; }
                if ((entry.Attributes & NotOnThisPc) != 0) { no = BinCheck.OnlineOnly; return false; }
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
    /// Bin"), with the group policies that override them. See <see cref="Decide"/>.
    /// </summary>
    internal static BinSettings ReadBinSettings(string path)
    {
        try
        {
            var policyOff = PolicyNumber("NoRecycleFiles");
            var volume = RealVolume(path);   // \\?\Volume{guid}\
            var open = volume?.IndexOf('{') ?? -1;
            var close = volume?.IndexOf('}') ?? -1;
            if (volume is null || open < 0 || close < open) return Decide(policyOff, null, null, null);
            var saved = ReadSaved(() => OpenKey(Microsoft.Win32.RegistryHive.CurrentUser, VolumesKey + volume[open..(close + 1)]));
            return Decide(policyOff, PolicyNumber("RecycleBinSize"), saved,
                GetDiskFreeSpaceExW(volume, out _, out var total, out _) ? (long)Math.Min(total, long.MaxValue) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return default; }
    }

    /// <summary>What Windows has saved for the bin of one volume; <see cref="Exists"/> is false when it has saved nothing yet.</summary>
    internal readonly record struct SavedBin(bool Exists, int? NukeOnDelete = null, int? MaxCapacityMb = null);

    /// <summary>
    /// Until Windows saves settings for a volume (a new Windows profile, a new drive), its bin works with the Windows defaults: it is
    /// on, and takes between a tenth (small volumes) and a twentieth (big ones). The lowest share is used here for all of them.
    /// </summary>
    internal const int DefaultPercent = 5;

    /// <summary>
    /// Opens a key for reading. Null only when Windows says there is no such key; every other error throws. (OpenSubKey also gives
    /// null for errors such as a damaged key, and that must never pass for "nothing saved".)
    /// </summary>
    internal static Microsoft.Win32.RegistryKey? OpenKey(Microsoft.Win32.RegistryHive hive, string name)
    {
        // The hive's own fixed handle: RegistryKey.Handle would ask for write access, which a standard user doesn't have to HKLM.
        using var root = new Microsoft.Win32.SafeHandles.SafeRegistryHandle(new IntPtr((int)hive), ownsHandle: false);
        var error = RegOpenKeyExW(root, name, 0, KeyRead, out var handle);
        if (error == 0) return Microsoft.Win32.RegistryKey.FromHandle(handle);
        handle?.Dispose();
        return error is ErrorFileNotFound or ErrorPathNotFound ? null
            : throw new IOException($"The registry key couldn't be opened (error {error}).", unchecked((int)0x80070000) | error);
    }

    private const int KeyRead = 0x20019, ErrorFileNotFound = 2, ErrorPathNotFound = 3;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey, string lpSubKey, int ulOptions, int samDesired,
        out Microsoft.Win32.SafeHandles.SafeRegistryHandle phkResult);

    /// <summary>Reads the saved settings of a volume. Null when they are there but can't be read; a missing key is a certain answer.</summary>
    /// <param name="open">Opens the key of the volume; null when there is none.</param>
    internal static SavedBin? ReadSaved(Func<Microsoft.Win32.RegistryKey?> open)
    {
        try
        {
            using var key = open();
            return key is null ? new SavedBin(false) : new SavedBin(true, key.GetValue("NukeOnDelete") as int?, key.GetValue("MaxCapacity") as int?);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>
    /// Policies win over what is saved, and what is saved wins over the Windows defaults. A null anywhere it matters (an unknown
    /// volume, settings that are there but can't be read) gives an unknown, which is refused; so does a policy size that is no percentage.
    /// </summary>
    /// <param name="policyOff">The policy "Do not move deleted files to the Recycle Bin".</param>
    /// <param name="policyPercent">The policy "Maximum allowed Recycle Bin size", in percent of the volume.</param>
    /// <param name="saved">Null when the volume is unknown or its settings can't be read.</param>
    internal static BinSettings Decide(int? policyOff, int? policyPercent, SavedBin? saved, long? volumeBytes)
    {
        if (policyOff is not (null or 0)) return new BinSettings(true, null);
        if (saved is not { } bin) return default;
        if (bin.Exists && bin.NukeOnDelete is null) return default;
        if (bin.NukeOnDelete is not (null or 0)) return new BinSettings(true, null);
        if (policyPercent is < 0 or > 100) return default;
        long? capacity = bin.Exists ? (bin.MaxCapacityMb is { } mb ? (uint)mb * MegaByte : null) : volumeBytes / 100 * DefaultPercent;
        if (policyPercent is { } percent)
            capacity = volumeBytes is { } total ? Math.Min(capacity ?? long.MaxValue, total / 100 * percent) : null;
        return new BinSettings(false, capacity);
    }

    /// <summary>A policy value as Windows keeps it: null when it isn't there. One that is there but is no number says nothing certain, so it throws.</summary>
    internal static int? PolicyValue(object? value) => value switch
    {
        null => null,
        int number => number,
        _ => throw new IOException("A Recycle Bin policy isn't a number."),
    };

    /// <summary>A Recycle Bin group policy number; the machine policy wins over the user's.</summary>
    private static int? PolicyNumber(string name)
    {
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
        {
            using var key = OpenKey(hive, PoliciesKey);
            if (PolicyValue(key?.GetValue(name)) is { } value) return value;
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
