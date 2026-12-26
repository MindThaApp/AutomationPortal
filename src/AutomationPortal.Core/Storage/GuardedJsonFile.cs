using System.Text;
using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>
/// A small settings file outside the main stores, kept by the same rules as they are: missing means defaults; one that can't be read or was
/// saved by a newer version is never written; a damaged one is copied aside before it is replaced. A newer version marks it with a
/// "schemaVersion" number above <see cref="CurrentSchemaVersion"/>. Give <typeparamref name="T"/> an extension-data property to keep fields it doesn't know.
/// </summary>
public sealed class GuardedJsonFile<T> where T : class, new()
{
    public const int CurrentSchemaVersion = 1;
    // Several instances may point at the same file: one change at a time in this app.
    private static readonly object Gate = new();
    private readonly string _path;
    private readonly JsonSerializerOptions _options;
    private string? _said;

    /// <param name="options">How it is stored; the app's usual indented JSON when null.</param>
    public GuardedJsonFile(string path, JsonSerializerOptions? options = null) { _path = path; _options = options ?? AutomationPortalJson.Indented; }

    /// <summary>Why the last read couldn't use the file, or the last change couldn't be saved, in one plain sentence; null when it could.</summary>
    public string? LoadError { get; private set; }

    /// <summary>What is in the file, or defaults. With a <see cref="LoadError"/> the defaults are only a stand-in: don't keep them.</summary>
    public T Read() { lock (Gate) return Load().Value ?? new T(); }

    /// <summary>Makes a change to what is in the file now and saves it. Throws <see cref="LibraryException"/>, before <paramref name="change"/> is called, when the file must not be written.</summary>
    public void Update(Action<T> change)
    {
        lock (Gate)
        {
            var c = Load();
            if (LoadError is { } why) throw new LibraryException(why);
            var value = c.Value ?? new T();
            change(value);
            StoreFile.WriteText(_path, JsonSerializer.Serialize(value, _options), backup: c.Problem == SettingsLoadProblem.None);
        }
    }

    private StoreContent<T> Load()
    {
        var c = StoreGuard.Read(_path, CurrentSchemaVersion, r => r.Deserialize<T>(_options));
        KeptCopies? kept = c.Problem == SettingsLoadProblem.Damaged ? StoreGuard.KeepDamagedCopy(_path, c) : null;
        var message = c.Problem == SettingsLoadProblem.None ? null : StoreGuard.MessageFor(c.Problem, Path.GetFileName(_path), kept);
        if (message is not null && message != _said) StoreDiagnostics.Report(message);
        _said = message;
        LoadError = kept is null ? message : null;
        return c;
    }
}
