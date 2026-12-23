using AutomationPortal.Core;

namespace AutomationPortal.App.Services;

public sealed class LocalUiSettingsData
{
    /// <summary>Opens the Quick Panel at the mouse pointer (integration binds the hotkey). Empty = off.</summary>
    public string? QuickPanelHotkey { get; set; }
    /// <summary>Grabs the selected text and opens Quick Run with it (integration binds the hotkey).</summary>
    public string? RunOnSelectionHotkey { get; set; }
    /// <summary>Most recently run shortcut ids from Quick Run, newest first.</summary>
    public List<Guid> QuickRunRecents { get; set; } = new();
    /// <summary>Where the main window was last left, in physical pixels (null = never saved, open centred).</summary>
    public SavedWindow? MainWindow { get; set; }
    /// <summary>The page that was open when the main window was last hidden or closed (an AppPage name).</summary>
    public string? LastPage { get; set; }
    public Guid? LastFolderId { get; set; }
    /// <summary>True once the "That was your first shortcut" line has been shown.</summary>
    public bool FirstRunOfferShown { get; set; }
    /// <summary>True once the "just ran by itself for the first time" notification has been shown.</summary>
    public bool FirstAutomationRunShown { get; set; }
    /// <summary>Plays a soft sound when a run the person started finishes. Off by default.</summary>
    public bool PlayRunSounds { get; set; }
    /// <summary>Store ids of the add-ons last seen as owned (Plus, Pro, the upgrade). Null until the Store has been read once.</summary>
    public List<string>? OwnedAddOns { get; set; }
}

public sealed class SavedWindow
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// App-only settings that Core's AppSettings doesn't have yet (see docs/core-requests/d1-app.md).
/// Stored in <c>app-ui.json</c> next to settings.json.
/// </summary>
public sealed class LocalUiSettings
{
    private readonly string _file;
    private readonly object _gate = new();
    private LocalUiSettingsData _data = new();
    private enum FileState { Usable, CantOpen, NotCopied }
    /// <summary>Unless it is Usable, app-ui.json must not be written: it can't be opened, or is damaged and has no copy yet.</summary>
    private FileState _state;

    public LocalUiSettings(AutomationPortalPaths paths)
    {
        _file = Path.Combine(paths.RoamingRoot, "app-ui.json");
        var r = StoreFile.ReadText(_file);
        if (r.Status == StoreReadStatus.Unreadable) { _state = FileState.CantOpen; AppLog.Write("app-ui.json can't be opened, so it isn't written until it can: " + r.Error); }
        else if (r.Status == StoreReadStatus.Ok) Take(r.Text!);
    }

    /// <summary>Uses what the file holds. A damaged one is copied first; what is in memory stays then.</summary>
    private void Take(string text)
    {
        _state = FileState.Usable;
        try { _data = AutomationPortalJson.Deserialize<LocalUiSettingsData>(text) ?? new(); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            if (!StoreFile.Quarantine(_file)) _state = FileState.NotCopied;
            AppLog.Write("app-ui.json is damaged. " + (_state == FileState.Usable ? "A copy was kept next to it: " : "It couldn't be copied, so it isn't written: ") + ex.Message);
        }
    }

    /// <summary>Tries once, without waiting, because this comes with every change. What the file holds then replaces what is in memory.</summary>
    private void TryAgain()
    {
        try { Take(File.ReadAllText(_file)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { _state = FileState.Usable; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// One-time move of the hotkeys D1 kept here into Core's AppSettings. They leave this file only once settings.json really holds them;
    /// otherwise the next start tries again. A failure never stops the start.
    /// </summary>
    public void MigrateHotkeys(ISettingsStore settings)
    {
        var d = Current;
        if (d.QuickPanelHotkey is null && d.RunOnSelectionHotkey is null) return;
        var panel = d.QuickPanelHotkey; var selection = d.RunOnSelectionHotkey;
        var defaults = new AppSettings();
        try
        {
            settings.Update(s =>
            {
                // On a second try the user may have chosen another key meanwhile: that one stays.
                if (panel is not null && s.QuickPanelHotkey == defaults.QuickPanelHotkey) s.QuickPanelHotkey = panel;
                if (selection is not null && s.RunOnSelectionHotkey == defaults.RunOnSelectionHotkey) s.RunOnSelectionHotkey = selection;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("The hotkeys couldn't be moved to settings.json, the next start tries again: " + ex.Message);
            return;
        }
        if (settings is JsonSettingsStore { ChangesAreSaved: false }) return;
        Update(x => { x.QuickPanelHotkey = null; x.RunOnSelectionHotkey = null; });
    }

    public event EventHandler? Changed;

    public LocalUiSettingsData Current { get { lock (_gate) return _data; } }

    public void Update(Action<LocalUiSettingsData> change)
    {
        lock (_gate)
        {
            if (_state != FileState.Usable) TryAgain();
            change(_data);
            if (_state == FileState.Usable) try { AtomicFile.WriteAllText(_file, AutomationPortalJson.Serialize(_data, indented: true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void PushRecent(Guid shortcutId)
    {
        Update(d =>
        {
            d.QuickRunRecents.Remove(shortcutId);
            d.QuickRunRecents.Insert(0, shortcutId);
            if (d.QuickRunRecents.Count > 20) d.QuickRunRecents.RemoveRange(20, d.QuickRunRecents.Count - 20);
        });
    }
}
