using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Removes the original after a verified copy, and only when its name still leads to the very file that was read. Many programs
/// save by writing a new file, renaming the old one away and giving the new one its name; deleting by name would then delete the
/// new version. The file is deleted through a handle that was compared with the one that was read, so nothing can slip in between.
/// </summary>
internal static class HeldFile
{
    /// <summary>Opens the file so nobody can change its contents meanwhile. Others may still rename or delete it.</summary>
    public static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    /// <summary>
    /// Removes <paramref name="path"/> when it is still the held file. False when the name leads to another file, or to nothing, now:
    /// then nothing is removed. A link that led to the held file is removed itself, never what it points at.
    /// </summary>
    /// <param name="sha256">The held file's contents, for drives that can't say whether two open files are the same one.</param>
    /// <exception cref="IOException">It is the held file, but it can't be removed.</exception>
    public static bool Remove(FileStream held, string sha256, string path, bool isLink)
    {
        using var named = Open(path, DELETE | FILE_READ_ATTRIBUTES, FileShareAll, FILE_FLAG_OPEN_REPARSE_POINT);
        if (named is null) return false;
        if (IsLinkHandle(named))
        {
            if (!isLink) return false;
            using var end = Open(path, FILE_READ_ATTRIBUTES, FileShareAll, 0);
            if (end is null || Same(held.SafeFileHandle, end) is not true) return false;
            Delete(named);
            return true;
        }
        if (isLink) return false;
        switch (Same(held.SafeFileHandle, named))
        {
            case true: Delete(named); return true;
            case false: return false;
        }
        // The drive gives its files no numbers: read what the name leads to and compare the contents, then remove exactly that.
        named.Dispose();
        using var again = Open(path, DELETE | GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, FILE_FLAG_OPEN_REPARSE_POINT);
        if (again is null || IsLinkHandle(again)) return false;
        using var stream = new FileStream(again, FileAccess.Read);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), sha256, StringComparison.OrdinalIgnoreCase)) return false;
        Delete(again);
        return true;
    }

    /// <summary>Whether two open handles are the same file on the same volume; null when the drive can't tell.</summary>
    internal static bool? Same(SafeFileHandle a, SafeFileHandle b)
    {
        if (GetFileInformationByHandleEx(a, FileIdInfoClass, out FILE_ID_INFO x, (uint)Marshal.SizeOf<FILE_ID_INFO>())
            && GetFileInformationByHandleEx(b, FileIdInfoClass, out FILE_ID_INFO y, (uint)Marshal.SizeOf<FILE_ID_INFO>())
            && (x.IdLow | x.IdHigh) != 0)
            return x.Volume == y.Volume && x.IdLow == y.IdLow && x.IdHigh == y.IdHigh;
        // FAT and some network drives only have the older, shorter number.
        if (!GetFileInformationByHandle(a, out var i) || !GetFileInformationByHandle(b, out var j) || (i.IndexHigh | i.IndexLow) == 0) return null;
        return i.VolumeSerial == j.VolumeSerial && i.IndexHigh == j.IndexHigh && i.IndexLow == j.IndexLow;
    }

    /// <summary>Makes sure a finished copy is on the disk and not only in memory, before the original goes.</summary>
    public static void FlushToDisk(string copy)
    {
        var attributes = File.GetAttributes(copy);
        var readOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        if (readOnly) File.SetAttributes(copy, attributes & ~FileAttributes.ReadOnly);
        try
        {
            using var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            stream.Flush(flushToDisk: true);
        }
        finally { if (readOnly) File.SetAttributes(copy, attributes); }
    }

    public static string Sha256(string path, CancellationToken ct = default, Action<long>? read = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Sha256(stream, ct, read);
    }

    /// <param name="read">Told how many bytes were read, a piece at a time.</param>
    public static string Sha256(Stream stream, CancellationToken ct = default, Action<long>? read = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
            read?.Invoke(n);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // ---- Windows ----------------------------------------------------------------------------

    private const uint GENERIC_READ = 0x80000000, DELETE = 0x10000, FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4, FileShareAll = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    private const uint OPEN_EXISTING = 3, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const int FileDispositionInfoClass = 4, FileAttributeTagInfoClass = 9, FileIdInfoClass = 18, FileDispositionInfoExClass = 21;
    private const uint FILE_DISPOSITION_DELETE = 1, FILE_DISPOSITION_POSIX_SEMANTICS = 2;
    private const uint NameSurrogate = 0x20000000;   // the reparse tag of a link or junction; cloud and deduplicated files don't have it

    /// <summary>Null when nothing has that name.</summary>
    private static SafeFileHandle? Open(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFileW(LongForm(path), access, share, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        return error is 2 or 3 ? null : throw Problem(error);
    }

    /// <summary>The form that isn't limited to 260 characters.</summary>
    private static string LongForm(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length < 250 || full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }

    private static bool IsLinkHandle(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FILE_ATTRIBUTE_TAG_INFO info, (uint)Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>())
        && (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (info.ReparseTag & NameSurrogate) != 0;

    private static void Delete(SafeFileHandle handle)
    {
        var flags = FILE_DISPOSITION_DELETE | FILE_DISPOSITION_POSIX_SEMANTICS;   // the name is free as soon as this handle closes
        if (SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref flags, sizeof(uint))) return;
        var error = Marshal.GetLastPInvokeError();
        if (error is 1 or 50 or 87 or 124)   // a drive (FAT, some networks) that doesn't know that way
        {
            byte delete = 1;
            if (SetFileInformationByHandle(handle, FileDispositionInfoClass, ref delete, sizeof(byte))) return;
            error = Marshal.GetLastPInvokeError();
        }
        throw Problem(error);
    }

    private static Exception Problem(int error)
    {
        var text = new Win32Exception(error).Message;
        return error == 5 ? new UnauthorizedAccessException(text) : new IOException(text, unchecked((int)0x80070000) | error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO { public ulong Volume; public ulong IdLow; public ulong IdHigh; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ATTRIBUTE_TAG_INFO { public uint Attributes; public uint ReparseTag; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FILE_ID_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte info, uint size);
}
