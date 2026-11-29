namespace AutomationPortal.Actions.Documents;

/// <summary>What a file step does to a file. Messages take the verb from a resource string, never from an English word in code.</summary>
internal enum FileVerb { Move, Copy, Rename, Delete, Replace }

internal static class FileVerbs
{
    /// <summary>The translated verb (infinitive), for messages like "Automation Portal won't {0} ...".</summary>
    public static string Text(this FileVerb verb) => Strings.Get("FileVerb_" + verb);
}

/// <summary>Refuses to delete, move, rename or replace a drive, the Windows folder, the user profile or a known folder as a whole.</summary>
internal static class ProtectedPaths
{
    public static void Ensure(string path, FileVerb verb)
    {
        TestRootGuard.Check(path);
        if (!PathSafety.IsProtected(path)) return;
        throw new ActionException(Strings.Format("ProtectedPaths_Error_AutomationPortalWonT", verb.Text(), path.Trim()));
    }
}
