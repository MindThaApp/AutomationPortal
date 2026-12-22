namespace AutomationPortal.Actions.Documents;

/// <summary>Lets other action packages send an old backup to the Recycle Bin the safe way (no window, never deleted for good).</summary>
public static class BackupRecycle
{
    /// <summary>True when the file went to the Recycle Bin; false when it could not be sent, in which case it is left where it is.</summary>
    public static bool TryRecycleUnattended(string path)
    {
        try { return RecycleBin.TryRecycle(path); }
        catch (ActionException) { return false; }
    }
}
