using System.Runtime.InteropServices;
using AutomationPortal.Core;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// The real shell and the real drive checks, only ever on small files these tests made in their own temp folder. Nothing here
/// shows a window or changes a Recycle Bin setting.
/// </summary>
public class RealRecycleTests
{
    [RealBinFact]
    public void AFileAReadOnlyFileAndAFolderAreConfirmedInTheBin()
    {
        using var d = new TempDir();
        var file = d.File("plain.txt", "x");
        var readOnly = d.File("read-only.txt", "x");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var inner = d.File("folder/deep/read-only.txt", "x");
        File.SetAttributes(inner, FileAttributes.ReadOnly);
        foreach (var path in new[] { file, readOnly, Path.Combine(d.Path, "folder") })
        {
            Assert.Equal(ShellRecycle.Outcome.Recycled, RecycleBin.Try(path).Outcome);
            Assert.False(File.Exists(path) || Directory.Exists(path));
        }
    }

    [RealBinFact]
    public void AnItemOpenInAnotherProgramStaysWhole()
    {
        using var d = new TempDir();
        var file = d.File("folder/open.txt", "x");
        var other = d.File("folder/other.txt", "y");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(ShellRecycle.Outcome.Failed, RecycleBin.Try(file).Outcome);
            Assert.Equal(ShellRecycle.Outcome.Failed, RecycleBin.Try(Path.Combine(d.Path, "folder")).Outcome);
        }
        Assert.Equal("x", File.ReadAllText(file));
        Assert.Equal("y", File.ReadAllText(other));
    }

    [RealBinFact]
    public void ThisPcsOwnDriveCountsAndANetworkPathDoesNot()
    {
        using var d = new TempDir();
        var file = d.File("a.txt", "x");
        Assert.True(RecycleBin.DriveHasBin(file));
        Assert.True(RecycleBin.DriveHasBin(Path.Combine(d.Path, "not", "there", "yet.txt")));
        Assert.False(RecycleBin.DriveHasBin(@"\\localhost\c$\somewhere\a.txt"));
        Assert.False(RecycleBin.DriveHasBin(@"\\?\C:\somewhere\a.txt"));
        Assert.False(RecycleBin.DriveHasBin(Path.GetPathRoot(Path.GetFullPath(file))!));   // a whole drive
    }

    [RealBinFact]
    public void ADriveLetterMadeWithSubstHasNoBin()
    {
        using var d = new TempDir();
        d.File("a.txt", "keep");
        var used = DriveInfo.GetDrives().Select(x => char.ToUpperInvariant(x.Name[0])).ToHashSet();
        var letter = Enumerable.Range('G', 20).Select(c => (char)c).Reverse().First(c => !used.Contains(c)) + ":";
        var folder = Path.GetFullPath(d.Path);
        // Without telling the desktop, so no window anywhere notices the drive.
        Assert.True(DefineDosDeviceW(NoBroadcast, letter, folder));
        try
        {
            var path = letter + @"\a.txt";
            Assert.Equal("keep", File.ReadAllText(path));
            Assert.False(RecycleBin.DriveHasBin(path));
            Assert.Contains("its drive has no Recycle Bin", Assert.Throws<ActionException>(() => RecycleBin.Send(path)).Message);
        }
        finally { DefineDosDeviceW(NoBroadcast | RemoveDefinition | ExactMatch, letter, folder); }
        Assert.Equal("keep", File.ReadAllText(Path.Combine(d.Path, "a.txt")));
    }

    private const uint RemoveDefinition = 2, ExactMatch = 4, NoBroadcast = 8;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DefineDosDeviceW(uint dwFlags, string lpDeviceName, string lpTargetPath);
}

/// <summary>A fact that runs only when Windows says the temp folder's drive has a Recycle Bin that takes a small file.</summary>
public sealed class RealBinFact : FactAttribute
{
    public RealBinFact()
    {
        var why = RecycleBin.Reason(RecycleBin.CheckItem(Path.Combine(Path.GetTempPath(), "automationportal-bin-check.txt")));
        if (why is not null) Skip = $"Needs a Recycle Bin on the temp folder's drive, but {why}.";
    }
}
