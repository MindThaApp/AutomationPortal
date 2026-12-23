namespace AutomationPortal.Core;

/// <summary>
/// Keeps test runs away from the user's own data. With AUTOMATIONPORTAL_NO_REAL_DATA=1 (set by every test project before its first test,
/// and inherited by the programs a test starts) each way to the real data folders and shell registration throws before anything is
/// read, made, copied or cleaned up there. Without the variable nothing changes.
/// </summary>
public static class RealDataGuard
{
    public const string EnvVar = "AUTOMATIONPORTAL_NO_REAL_DATA";

    /// <summary>True in a run that may not touch the user's own data.</summary>
    public static bool IsOn => IsSet(Environment.GetEnvironmentVariable(EnvVar));

    internal static bool IsSet(string? value) => value == "1";

    /// <summary>AppDomain data slot for an <see cref="Action{T}"/> that is told about every refusal, also one the caller then swallows. Test runs count them there.</summary>
    internal const string RefusedSlot = "AutomationPortal.RealDataRefused";

    private static RealDataAccessException Refuse(string what)
    {
        (AppDomain.CurrentDomain.GetData(RefusedSlot) as Action<string>)?.Invoke(what);
        return new RealDataAccessException(what);
    }

    /// <summary>Throws when the guard is on. <paramref name="what"/> completes "This run may not use …".</summary>
    public static void Check(string what)
    {
        if (IsOn) throw Refuse(what);
    }

    /// <summary>Throws when the guard is on and <paramref name="path"/> is the user's real <paramref name="folder"/> (Desktop, Send To …), or inside it.</summary>
    public static void CheckFolder(string? path, Environment.SpecialFolder folder)
    {
        if (!IsOn || FullPath(path) is not { } full) return;
        if (FullPath(Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify)) is { } real && IsAtOrIn(full, real))
            throw Refuse($"the real {folder} folder \"{real}\"");
    }

    private static bool IsAtOrIn(string full, string folder) =>
        full.Equals(folder, StringComparison.OrdinalIgnoreCase) || full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The full path in its normal form: \\?\C:\x and \\.\C:\x name the same folder as C:\x. Null for no path or one that can't be read.</summary>
    private static string? FullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var plain = path.Replace('/', '\\');
        if (plain.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || plain.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)) plain = @"\\" + plain[8..];
        else if (plain.StartsWith(@"\\?\", StringComparison.Ordinal) || plain.StartsWith(@"\\.\", StringComparison.Ordinal) || plain.StartsWith(@"\??\", StringComparison.Ordinal)) plain = plain[4..];
        if (plain.Length == 0) return null;
        try { return Path.GetFullPath(plain).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>Throws when the guard is on and <paramref name="path"/> is one of the real data folders (current or from before the rename), or inside one.</summary>
    internal static void CheckPath(string? path)
    {
        if (!IsOn || FullPath(path) is not { } full) return;
        foreach (var parent in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            var folder = Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify);
            if (folder.Length == 0) continue;
            foreach (var name in new[] { "Automation Portal", DataRootMigration.LegacyFolderName })
            {
                var real = Path.Combine(folder, name);
                if (IsAtOrIn(full, real))
                    throw Refuse($"the real data folder \"{real}\"");
            }
        }
    }
}

/// <summary>
/// A test run was about to use the user's own data. Not an <see cref="IOException"/> or similar on purpose, so the places that carry on
/// after a file problem don't take it for one.
/// </summary>
public sealed class RealDataAccessException(string what)
    : Exception($"This run may not use {what}, because {RealDataGuard.EnvVar} is set (test runs never touch the user's own data). Give the code under test a temp folder, for example AutomationPortalPaths.ForRoot(...) or TestHost.");
