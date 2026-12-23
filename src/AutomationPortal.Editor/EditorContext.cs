using System.Windows;
using AutomationPortal.Core;

namespace AutomationPortal.Editor;

/// <summary>One automation that runs a shortcut, as shown in the editor's Details sheet.</summary>
public sealed record AutomationSummary(Guid Id, string Sentence, bool Enabled, string? NextRun = null);

/// <summary>An AI explanation, or why there is none. <paramref name="NeedsSetup"/> means the AI isn't set up: offer Settings › AI.</summary>
public sealed record AiExplanation(string? Text, string? Error, bool NeedsSetup = false);

/// <summary>Things the editor needs from the app around it. Implemented by AutomationPortal.App at integration.</summary>
public interface IEditorHost
{
    IReadOnlyList<AutomationSummary> GetAutomationsFor(Guid shortcutId);
    /// <summary>Starts the "new automation" flow with this shortcut preselected. The shortcut is saved before this is called.</summary>
    void AddTrigger(Guid shortcutId);
    void EditAutomation(Guid id);
    void AddToDesktop(Shortcut shortcut);
    void AddToStartMenu(Shortcut shortcut);
    void Export(Shortcut shortcut);
    /// <summary>True when the default AI provider is set up, so "Describe it" and "Describe a change" can be offered.</summary>
    bool CanDescribeWithAi { get; }
    /// <summary>Opens Settings › AI (the hint shown when no AI is set up links here).</summary>
    void OpenAiSettings() { }
    /// <summary>
    /// Builds a draft from a plain sentence, or (when <paramref name="current"/> is given) a revised copy of that shortcut.
    /// Never throws for AI trouble: the failure comes back in <see cref="AiDraftResult.Error"/> in plain words. Nothing is run or saved.
    /// </summary>
    Task<AiDraftResult> DescribeWithAiAsync(string description, Shortcut? current, CancellationToken ct = default);
    /// <summary>
    /// Asks the AI whether a new description is missing anything essential: at most three questions, each with a default.
    /// Empty when none are needed or anything goes wrong (the editor then builds straight away). Nothing is saved or run.
    /// </summary>
    Task<IReadOnlyList<AiQuestion>> ClarifyWithAiAsync(string description, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AiQuestion>>(Array.Empty<AiQuestion>());
    /// <summary>Where a description and its answers go ("Stays on this PC" or "Sends your description and answers to ..."); empty when unknown.</summary>
    string AiDescribePrivacyLine => "";
    /// <summary>Where "Explain" and "Fix it" questions go ("Stays on this PC" or "Sends step names and the error to ..."); empty when unknown.</summary>
    string AiPrivacyLine => "";
    /// <summary>Where "Fix it" goes: it also sends the shortcut's step settings, including typed text.</summary>
    string AiFixPrivacyLine => "";
    /// <summary>Plain-language explanation of why a run failed. Never throws for AI trouble. Nothing is saved or run.</summary>
    Task<AiExplanation> ExplainRunAsync(Shortcut shortcut, RunResult run, CancellationToken ct = default) =>
        Task.FromResult(new AiExplanation(null, "AI isn't available here."));
    /// <summary>A corrected draft of a shortcut whose run failed. Nothing is saved or run.</summary>
    Task<AiDraftResult> FixRunAsync(Shortcut shortcut, RunResult run, CancellationToken ct = default) =>
        Task.FromResult(AiDraftResult.Failed("AI isn't available here."));
    /// <summary>A short step-by-step description of the shortcut, including which steps change files.</summary>
    Task<AiExplanation> ExplainShortcutAsync(Shortcut shortcut, CancellationToken ct = default) =>
        Task.FromResult(new AiExplanation(null, "AI isn't available here."));
    /// <summary>The user accepted an automation the AI suggested: open the new-automation wizard prefilled. The shortcut is saved before this is called.</summary>
    void AddSuggestedAutomation(Guid shortcutId, SuggestedAutomation suggestion) { }
    /// <summary>True when "Record" can be offered (the host owns the recorder and its floating bar).</summary>
    bool CanRecord => false;
    /// <summary>
    /// Records clicks and typing while showing the host's floating recording bar. The editor window is minimised meanwhile and
    /// restored afterwards. Returns the recorded steps, or null when recording couldn't start or nothing was kept.
    /// </summary>
    Task<IReadOnlyList<ActionInstance>?> RecordMacroAsync(Window editor) => Task.FromResult<IReadOnlyList<ActionInstance>?>(null);
    /// <summary>Stops an active recording for <paramref name="editor"/> and returns any steps captured so far so closing never loses them.</summary>
    IReadOnlyList<ActionInstance> StopRecording(Window editor) => Array.Empty<ActionInstance>();
    /// <summary>True when a finished recording for <paramref name="editor"/> is waiting in the review sheet.</summary>
    bool IsRecordingReviewOpen(Window editor) => false;
    /// <summary>Opens the run details (Run History) for a run started from the editor. <paramref name="runId"/> is <c>RunResult.RunId</c> (Core uses a 12-character string, not a Guid).</summary>
    void ShowRunDetails(string runId);
    /// <summary>True when the run changed files that "Undo file changes" can put back.</summary>
    bool CanUndoRun(string runId) => false;
    /// <summary>Shows what will be undone, undoes it after the user agrees, and reports. True when the undo ran.</summary>
    Task<bool> UndoRunAsync(string runId, Window? owner) => Task.FromResult(false);
    /// <summary>Why this hotkey can't work for the shortcut (already used by Automation Portal, another shortcut or another app), or null when it is fine.</summary>
    string? HotkeyProblem(string hotkey, Guid shortcutId) => null;
    /// <summary>What automationportal:// links may do for this shortcut (its own setting, or the global default); null when the host has no such setting.</summary>
    LinkMode? LinksMode(Guid shortcutId) => null;
    void SetLinksMode(Guid shortcutId, LinkMode mode) { }
    /// <summary>Whether links run this shortcut without asking (counts when its links setting is Per shortcut).</summary>
    bool LinksRunWithoutAsking(Guid shortcutId) => false;
    void SetLinksRunWithoutAsking(Guid shortcutId, bool on) { }
    /// <summary>
    /// Asked before the editor makes a new shortcut of its own (Duplicate shortcut, open a version as a copy). False when the
    /// person's plan has no room; the host then explains and nothing is made.
    /// </summary>
    bool AllowNewShortcut(Window? owner) => true;
}

/// <summary>Host that does nothing; handy for tests and the harness.</summary>
public sealed class NullEditorHost : IEditorHost
{
    public static NullEditorHost Instance { get; } = new();
    public IReadOnlyList<AutomationSummary> GetAutomationsFor(Guid shortcutId) => Array.Empty<AutomationSummary>();
    public void AddTrigger(Guid shortcutId) { }
    public void EditAutomation(Guid id) { }
    public void AddToDesktop(Shortcut shortcut) { }
    public void AddToStartMenu(Shortcut shortcut) { }
    public void Export(Shortcut shortcut) { }
    public bool CanDescribeWithAi => false;
    public Task<AiDraftResult> DescribeWithAiAsync(string description, Shortcut? current, CancellationToken ct = default) =>
        Task.FromResult(AiDraftResult.Failed("AI isn't available here."));
    public void ShowRunDetails(string runId) { }
}

/// <summary>Everything an editor window needs. Build one per app and pass it to <see cref="ShortcutEditor.Open(Guid, EditorContext, System.Windows.Window?)"/>.</summary>
public sealed class EditorContext
{
    public EditorContext(AutomationPortalServices services, ActionRegistry actions, IEditorHost? host = null,
        IShortcutLibrary? library = null, IShortcutRunner? runner = null)
    {
        Services = services;
        Actions = actions;
        Host = host ?? NullEditorHost.Instance;
        Library = library ?? services.Library;
        Runner = runner ?? services.Runner;
    }

    public AutomationPortalServices Services { get; }
    public ActionRegistry Actions { get; }
    public IShortcutLibrary Library { get; }
    public IShortcutRunner Runner { get; }
    public IEditorHost Host { get; }

    public AppSettings Settings => Services.Settings.Current;
}
