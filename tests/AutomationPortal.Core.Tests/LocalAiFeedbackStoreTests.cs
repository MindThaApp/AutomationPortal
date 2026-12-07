using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class LocalAiFeedbackStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-ai-feedback-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void Record_and_reload_persists_newest_first()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new LocalAiFeedbackStore(paths);
        Assert.Empty(store.LoadAll());

        var t1 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 6, 1, 10, 5, 0, TimeSpan.Zero);

        var e1 = store.Record(AiFeedbackSourceKind.AiDraft, helpful: true, reason: "Clean steps", contextLabel: "AI draft", timestamp: t1);
        var e2 = store.Record(AiFeedbackSourceKind.ExplainError, helpful: false, reason: "Missed permission issue", contextLabel: "Explain failure", timestamp: t2);

        var reloaded = new LocalAiFeedbackStore(paths).LoadAll();
        Assert.Equal(2, reloaded.Count);
        Assert.Equal(e2.Id, reloaded[0].Id);
        Assert.False(reloaded[0].Helpful);
        Assert.Equal("Missed permission issue", reloaded[0].Reason);
        Assert.Equal(AiFeedbackSourceKind.ExplainError, reloaded[0].Source);
        Assert.Equal(e1.Id, reloaded[1].Id);
        Assert.True(reloaded[1].Helpful);
        Assert.Equal("Clean steps", reloaded[1].Reason);
    }

    [Fact]
    public void Update_modifies_existing_entry_reason_and_rating()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new LocalAiFeedbackStore(paths);
        var entry = store.Record(AiFeedbackSourceKind.FixDraft, helpful: true, reason: null, contextLabel: "Fix draft");

        Assert.True(store.Update(entry.Id, helpful: false, reason: "  Changed my mind after running  "));
        Assert.False(store.Update("nonexistent-id", helpful: true, reason: "nope"));

        var loaded = Assert.Single(store.LoadAll());
        Assert.Equal(entry.Id, loaded.Id);
        Assert.False(loaded.Helpful);
        Assert.Equal("Changed my mind after running", loaded.Reason);
    }

    [Fact]
    public void Clear_removes_all_entries_and_raises_changed()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new LocalAiFeedbackStore(paths);
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.Record(AiFeedbackSourceKind.ExplainShortcut, helpful: true);
        Assert.True(File.Exists(paths.AiFeedbackFile));

        store.Clear();
        Assert.Empty(store.LoadAll());
        Assert.False(File.Exists(paths.AiFeedbackFile));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Corrupt_file_is_quarantined_and_returns_empty()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.AiFeedbackFile)!);
        File.WriteAllText(paths.AiFeedbackFile, "{not valid json");

        var store = new LocalAiFeedbackStore(paths);
        Assert.Empty(store.LoadAll());
        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(paths.AiFeedbackFile)!, "ai-feedback.json.corrupt-*"));
    }

    [Fact]
    public void Reason_is_capped_and_ai_feedback_file_is_included_in_data_removal()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new LocalAiFeedbackStore(paths);
        var longReason = new string('a', LocalAiFeedbackStore.MaxReasonLength + 50);

        var entry = store.Record(AiFeedbackSourceKind.AiDraft, helpful: true, reason: longReason);
        Assert.Equal(LocalAiFeedbackStore.MaxReasonLength, entry.Reason!.Length);

        var targets = DataRemoval.Targets(paths, Array.Empty<(string, string)>());
        Assert.Contains(targets, t => string.Equals(t.Path, paths.AiFeedbackFile, StringComparison.OrdinalIgnoreCase));
    }
}
