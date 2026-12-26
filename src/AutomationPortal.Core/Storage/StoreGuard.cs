using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>What one read of a store file found. <see cref="Value"/> is only set when there was no <see cref="Problem"/>.</summary>
internal sealed class StoreContent<T>
{
    public SettingsLoadProblem Problem { get; init; }
    public bool Missing { get; init; }
    public T? Value { get; init; }
    /// <summary>The version the file says it has; 1 when it says nothing.</summary>
    public int Version { get; init; } = 1;
    /// <summary>The parsed file when it is from a newer version, so a caller can still show what it understands.</summary>
    public JsonElement Root { get; init; }
    public byte[]? Bytes { get; init; }
    /// <summary>Tells one content from another; "" when there is no file.</summary>
    public string Hash => Bytes is null ? "" : StoreGuard.HashOf(Bytes);
    /// <summary>The technical reason (for the log and "Copy details").</summary>
    public string? Detail { get; init; }
}

/// <summary>The copies made when a file was found damaged: the damaged bytes, and the .bak from before (only named when it can be read).</summary>
internal readonly record struct KeptCopies(string Damaged, string? LastGood);

/// <summary>
/// The one rule for every JSON store file. Missing means empty. A file that can't be read, is damaged, or was saved by a newer version is
/// never taken as empty: it may only be replaced when it was damaged and a copy of it was kept first. A newer version marks its files with a
/// higher <see cref="VersionProperty"/>: on the root object, or on any item when the root is a list.
/// </summary>
internal static class StoreGuard
{
    public const string VersionProperty = "schemaVersion";
    private const string DamagedTag = "corrupt";
    private const string LastGoodTag = "before-damage";

    /// <summary>For each file the damaged content that was last copied aside, so it may be replaced and never becomes the "last good" .bak.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> KeptDamaged = new(StringComparer.OrdinalIgnoreCase);

    public static string HashOf(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Reads and checks a file. <paramref name="parse"/> only sees files this version can read; a <see cref="JsonException"/> from it means damaged.</summary>
    public static StoreContent<T> Read<T>(string path, int currentVersion, Func<JsonElement, T?> parse, string versionProperty = VersionProperty)
    {
        var r = StoreFile.ReadBytes(path);
        return r.Status switch
        {
            StoreReadStatus.Missing => new() { Missing = true },
            StoreReadStatus.Unreadable => new() { Problem = SettingsLoadProblem.CantRead, Detail = r.Error },
            _ => Parse(r.Bytes!, currentVersion, parse, versionProperty),
        };
    }

    /// <summary>The same check for content that is already in memory (decrypted, say).</summary>
    public static StoreContent<T> Parse<T>(byte[] bytes, int currentVersion, Func<JsonElement, T?> parse, string versionProperty = VersionProperty)
    {
        var version = 1;
        try
        {
            using var doc = JsonDocument.Parse(StoreFile.StripBom(bytes), Lenient);
            var root = doc.RootElement;
            version = VersionOf(root, versionProperty);
            if (version > currentVersion) return new() { Problem = SettingsLoadProblem.NewerVersion, Version = version, Root = root.Clone(), Bytes = bytes };
            var value = parse(root) ?? throw new JsonException("The file has no content.");
            return new() { Value = value, Version = version, Bytes = bytes };
        }
        // The second one: half an escaped character.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new() { Problem = SettingsLoadProblem.Damaged, Version = version, Bytes = bytes, Detail = ex.Message }; }
    }

    /// <summary>Reads a file whose root is a list. From a newer version, the items this version can parse come along in <c>Items</c>.</summary>
    public static (StoreContent<List<T>> Content, List<T> Items) ReadList<T>(string path, int currentVersion)
    {
        var c = Read(path, currentVersion, root =>
        {
            var list = root.Deserialize<List<T>>(AutomationPortalJson.Options);
            return list is not null && list.Any(i => i is null) ? throw new JsonException("The list has an empty item.") : list;
        });
        var items = c.Value ?? new();
        if (c.Problem == SettingsLoadProblem.NewerVersion && c.Root.ValueKind == JsonValueKind.Array)
            foreach (var e in c.Root.EnumerateArray())
            {
                try { if (e.Deserialize<T>(AutomationPortalJson.Options) is { } item) items.Add(item); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* only the newer version understands it; the file keeps it */ }
            }
        return (c, items);
    }

    private static int VersionOf(JsonElement root, string property)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? VersionOf(e, property) : 1).DefaultIfEmpty(1).Max();
        if (root.ValueKind != JsonValueKind.Object) return 1;
        foreach (var p in root.EnumerateObject())
            if (IsVersion(p, property)) return p.Value.TryGetInt32(out var v) ? v : p.Value.GetDouble() > 1 ? int.MaxValue : 1;
        return 1;
    }

    /// <summary>Only a number counts, so a saved value or key a person named "schemaVersion" is never taken for it.</summary>
    public static bool IsVersion(JsonProperty p, string property = VersionProperty) =>
        p.Value.ValueKind == JsonValueKind.Number && string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Call right before replacing a file: looks at what is on disk now, which may have changed since it was loaded. Throws
    /// <see cref="LibraryException"/> when it can't be read or is from a newer version. A damaged file is copied aside first.
    /// Returns false for a damaged file, so it doesn't become the "last good" .bak either.
    /// </summary>
    /// <param name="expected">The hash the file had when the caller last looked: a file that is another one by now is not written over.</param>
    public static bool CheckBeforeWrite(string path, int currentVersion, string? label = null, string versionProperty = VersionProperty, string? expected = null)
    {
        var c = Read(path, currentVersion, _ => new object(), versionProperty);
        // Whole JSON with a value nobody can read passes here, but its store found it damaged and a copy was kept.
        if (c.Bytes is not null && KeptDamaged.TryGetValue(path, out var damaged) && damaged == c.Hash) return false;
        if (c.Problem == SettingsLoadProblem.None)
            return expected is null || c.Missing || c.Hash == expected ? true
                : throw new LibraryException(Strings.Format("StoreGuard_ChangedElsewhere", label ?? Path.GetFileName(path))) { ChangedMeanwhile = true };
        if (c.Problem == SettingsLoadProblem.Damaged && KeepDamagedCopy(path, c) is { } kept)
        {
            StoreDiagnostics.Report(MessageFor(c.Problem, label ?? Path.GetFileName(path), kept));
            return false;
        }
        throw new LibraryException(MessageFor(c.Problem, label ?? Path.GetFileName(path)));
    }

    /// <summary>Items read from a newer version's file lack what this version couldn't read, so they are never written, not even after that file itself was damaged or removed.</summary>
    public static void CheckItems(string path, int currentVersion, IEnumerable<int> versions)
    {
        if (versions.Any(v => v > currentVersion)) throw new LibraryException(MessageFor(SettingsLoadProblem.NewerVersion, Path.GetFileName(path)));
    }

    /// <summary>
    /// Copies a damaged file's bytes next to it under a name not used yet, and its .bak too: that may be the last good version, and
    /// the second save from now on would write over it. Null when either failed: then the file must not be written.
    /// </summary>
    public static KeptCopies? KeepDamagedCopy<T>(string path, StoreContent<T> content)
    {
        if (content.Bytes is not { } bytes || StoreFile.KeepCopy(path, bytes, DamagedTag) is not { } copy) return null;
        var bak = StoreFile.ReadBytes(path + ".bak");
        if (bak.Status == StoreReadStatus.Missing || (bak.Status == StoreReadStatus.Ok && bak.Bytes.AsSpan().SequenceEqual(bytes))) { KeptDamaged[path] = HashOf(bytes); return new(copy, null); }
        if (bak.Status != StoreReadStatus.Ok || StoreFile.KeepCopy(path, bak.Bytes!, LastGoodTag) is not { } good) return null;
        KeptDamaged[path] = HashOf(bytes);
        return new(copy, Parse(bak.Bytes!, int.MaxValue, _ => new object()).Problem == SettingsLoadProblem.None ? good : null);
    }

    /// <summary>One plain sentence for the person: what is wrong with the file and what the app does about it.</summary>
    public static string MessageFor(SettingsLoadProblem problem, string label, KeptCopies? kept = null) => problem switch
    {
        SettingsLoadProblem.NewerVersion => Strings.Format("StoreGuard_NewerVersion", label),
        SettingsLoadProblem.Damaged when kept is { LastGood: { } good } k => Strings.Format("StoreGuard_DamagedLastGood", label, Path.GetFileName(k.Damaged), Path.GetFileName(good)),
        SettingsLoadProblem.Damaged when kept is { } k => Strings.Format("StoreGuard_Damaged", label, Path.GetFileName(k.Damaged)),
        SettingsLoadProblem.Damaged => Strings.Format("StoreGuard_DamagedNoCopy", label),
        _ => Strings.Format("StoreGuard_CantRead", label),
    };

    /// <summary>Reads one of the "purge-state.dat" files. Null means leave the file and everything it is about alone.</summary>
    public static T? ReadPurgeState<T>(string path, Func<JsonElement, T?> parse) where T : class, new()
    {
        var c = Read(path, 1, parse);
        if (c.Problem == SettingsLoadProblem.None) return c.Value ?? new T();
        var kept = c.Problem == SettingsLoadProblem.Damaged ? KeepDamagedCopy(path, c) : null;
        // Three folders have a file of this name, so say which one.
        var name = Path.GetFileName(Path.GetDirectoryName(path)) + "\\" + Path.GetFileName(path);
        StoreDiagnostics.Report(kept is null ? MessageFor(c.Problem, name) + " " + Strings.Get("StoreGuard_CleanupPaused") : MessageFor(c.Problem, name, kept));
        return kept is null ? null : new T();
    }
}

/// <summary>Fields of a JSON object that this version doesn't know, kept so saving it again doesn't drop them.</summary>
internal sealed class ExtraFields : IEquatable<ExtraFields>
{
    private readonly (string Name, JsonElement Value)[] _fields;
    private ExtraFields((string, JsonElement)[] fields) { _fields = fields; }

    public static ExtraFields? Of(JsonElement e, params string[] known)
    {
        var extra = e.EnumerateObject().Where(p => !known.Contains(p.Name)).Select(p => (p.Name, p.Value.Clone())).ToArray();
        return extra.Length == 0 ? null : new ExtraFields(extra);
    }

    public void WriteTo(Utf8JsonWriter writer)
    {
        foreach (var (name, value) in _fields) { writer.WritePropertyName(name); value.WriteTo(writer); }
    }

    public bool Equals(ExtraFields? other) =>
        other is not null && _fields.Select(f => (f.Name, f.Value.GetRawText())).SequenceEqual(other._fields.Select(f => (f.Name, f.Value.GetRawText())));
    public override bool Equals(object? obj) => Equals(obj as ExtraFields);
    public override int GetHashCode() => _fields.Length;
}
