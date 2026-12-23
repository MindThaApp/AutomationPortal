using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>When a data file is damaged, its .bak may be the only good copy left. The saves that follow must not cost the user that one.</summary>
public sealed class DamagedFileBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static readonly byte[] Damaged = "{ cut o"u8.ToArray();

    private string FileOf(string kind) => kind switch
    {
        "secrets" => Paths.SecretsFile,
        "values" => Paths.SavedValuesFile,
        "reminders" => Paths.RemindersFile,
        "folders" => Paths.FoldersFile,
        "automations" => Paths.AutomationsFile,
        "snippets" => Path.Combine(Paths.LibraryFolder, "snippets.json"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The store as a start of the app opens it, with a way to save one more entry.</summary>
    private sealed class Opened(Action<string> save, IDisposable? owner = null) : IDisposable
    {
        public void Save(string name) => save(name);
        public void Dispose() => owner?.Dispose();
    }

    private Opened Open(string kind)
    {
        switch (kind)
        {
            case "secrets":
                var secrets = new DpapiSecretStore(Paths);
                _ = secrets.Get("any");   // the other stores read at the start, this one with every call
                return new(n => secrets.Set(n, "v"));
            case "values":
                var values = new JsonKeyValueStore(Paths);
                return new(n => values.Set(n, ContentValue.Number(1)));
            case "reminders":
                var reminders = new ReminderStore(Paths);
                return new(n => reminders.Schedule(new Reminder { Title = n, When = DateTimeOffset.Now.AddDays(1) }), reminders);
        }
        var library = new JsonShortcutLibrary(Paths, null, watch: false);
        return kind switch
        {
            "folders" => new(n => library.SaveFolder(new ShortcutFolder { Name = n }), library),
            "automations" => new(_ => library.SaveAutomation(new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } }), library),
            _ => new(n => library.SaveSnippet(new Snippet { Abbreviation = n, Text = n }), library),
        };
    }

    /// <summary>A damaged file next to a good .bak. Returns what the .bak holds.</summary>
    private byte[] DamageWithGoodBackup(string kind)
    {
        var file = FileOf(kind);
        using (var store = Open(kind)) store.Save("precious");
        var good = File.ReadAllBytes(file);
        File.WriteAllBytes(file + ".bak", good);
        File.WriteAllBytes(file, Damaged);
        return good;
    }

    private string[] FilesWith(string kind, byte[] content) =>
        Directory.GetFiles(Path.GetDirectoryName(FileOf(kind))!).Where(f => File.ReadAllBytes(f).AsSpan().SequenceEqual(content)).ToArray();

    [Theory]
    [InlineData("secrets")]
    [InlineData("values")]
    [InlineData("reminders")]
    [InlineData("folders")]
    [InlineData("automations")]
    [InlineData("snippets")]
    public void The_good_backup_of_a_damaged_file_survives_the_next_two_saves(string kind)
    {
        var good = DamageWithGoodBackup(kind);
        using var store = Open(kind);
        store.Save("first");
        store.Save("second");
        Assert.NotEmpty(FilesWith(kind, good));
        Assert.NotEmpty(FilesWith(kind, Damaged));
    }
}
