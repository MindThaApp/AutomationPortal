using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>The Appearance values (theme, accent, background, corners, density, text size, motion, tile look, size and colouring) as one comparable unit.</summary>
public sealed record AppearanceSnapshot(
    ThemeSetting Theme, AccentMode AccentMode, string AccentPreset, MaterialSetting Material, CornerStyle CornerStyle, Density Density,
    int TextScale, MotionSetting MotionMode, TileLook TileLook, TileSize TileSize, TileColouring TileColouring)
{
    public static AppearanceSnapshot Of(AppSettings s) =>
        new(s.Theme, s.AccentMode, s.AccentPreset, s.Material, s.CornerStyle, s.Density, s.TextScale, s.MotionMode, s.TileLook, s.TileSize, s.TileColouring);

    /// <summary>Writes these values into <paramref name="s"/> (and nothing else).</summary>
    public void ApplyTo(AppSettings s)
    {
        s.Theme = Theme; s.AccentMode = AccentMode; s.AccentPreset = AccentPreset; s.Material = Material; s.CornerStyle = CornerStyle; s.Density = Density;
        s.TextScale = TextScale; s.MotionMode = MotionMode; s.TileLook = TileLook; s.TileSize = TileSize; s.TileColouring = TileColouring;
    }
}

/// <summary>
/// The one big Revert for the Appearance settings. Appearance changes apply at once; before the first change this keeps the values as they were, in
/// <c>appearance-before.json</c> beside settings.json (the app's own settings folder, nothing else is written), so Revert puts back exactly those values,
/// also after a restart. Each app session takes its own snapshot at its first change (an older one stays until then, so Revert still works right after a
/// restart). Reverting never deletes the file: once the appearance equals the snapshot there is simply nothing left to revert.
/// </summary>
public sealed class AppearanceRevert
{
    public const string FileName = "appearance-before.json";

    private readonly string _file;
    private readonly object _gate = new();
    private AppearanceSnapshot? _snapshot;
    private bool _takenThisSession;

    public AppearanceRevert(AutomationPortalPaths paths)
    {
        _file = Path.Combine(paths.RoamingRoot, FileName);
        _snapshot = Read();
    }

    /// <summary>The values before the first change, or null when nothing was changed yet.</summary>
    public AppearanceSnapshot? Snapshot { get { lock (_gate) return _snapshot; } }

    /// <summary>True when there is a snapshot and the appearance is different from it.</summary>
    public bool CanRevert(AppSettings current) { lock (_gate) return _snapshot is { } s && s != AppearanceSnapshot.Of(current); }

    /// <summary>
    /// Call with the settings as they are, just before an appearance change is applied. The first change in a session takes the snapshot (replacing the one
    /// an earlier session left); later changes in the session keep it.
    /// </summary>
    public void BeforeChange(AppSettings current)
    {
        lock (_gate)
        {
            if (_takenThisSession) return;
            _takenThisSession = true;
            _snapshot = AppearanceSnapshot.Of(current);
            Write(_snapshot);
        }
    }

    /// <summary>Puts the snapshot's values into <paramref name="settings"/>. Does nothing without a snapshot.</summary>
    public void Revert(AppSettings settings)
    {
        lock (_gate) _snapshot?.ApplyTo(settings);
    }

    private AppearanceSnapshot? Read()
    {
        var r = StoreFile.ReadText(_file);
        if (r.Status != StoreReadStatus.Ok) return null;
        try { return AutomationPortalJson.Deserialize<AppearanceSnapshot>(r.Text!); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }   // the second one: half an escaped character
    }

    private void Write(AppearanceSnapshot snapshot)
    {
        try { StoreFile.WriteText(_file, AutomationPortalJson.Serialize(snapshot, indented: true), backup: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreDiagnostics.Report($"The appearance values before your change couldn't be saved ({ex.Message}). Revert works until the app closes.");
        }
    }
}
