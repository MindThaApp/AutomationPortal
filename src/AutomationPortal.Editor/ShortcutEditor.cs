using System.Windows;
using AutomationPortal.Core;
using AutomationPortal.Editor.ViewModels;

namespace AutomationPortal.Editor;

/// <summary>Things to do as soon as a new shortcut's editor opens.</summary>
/// <param name="Describe">A sentence to turn into an AI draft right away (the library's "Describe it").</param>
/// <param name="Record">Start recording clicks and typing right away ("Record a new shortcut").</param>
/// <param name="SampleFiles">Files to try the shortcut on: Run in the editor hands them to it as its input (automationportal://new, ap new).
/// The editor only passes the paths along; it never opens or changes the files.</param>
/// <param name="SampleMissing">Those of <paramref name="SampleFiles"/> that couldn't be found when the editor opened.</param>
/// <param name="SampleFrom">The app that sent the files, shown in the note (null when unknown).</param>
public sealed record EditorOpenOptions(string? Describe = null, bool Record = false, IReadOnlyList<string>? SampleFiles = null,
    IReadOnlyList<string>? SampleMissing = null, string? SampleFrom = null, AiDraftResult? SuggestedFix = null);

/// <summary>Entry point: opens the shortcut editor window.</summary>
public static class ShortcutEditor
{
    /// <summary>
    /// Opens the editor for a shortcut in the library. If it is already open, that window is brought to the front.
    /// Returns null when no shortcut with this id exists. Call on the UI thread.
    /// </summary>
    public static Window? Open(Guid shortcutId, EditorContext context, Window? owner = null)
    {
        if (ShortcutEditorWindow.FindOpen(shortcutId) is { } existing) { Bring(existing); return existing; }
        var shortcut = context.Library.GetById(shortcutId);
        if (shortcut is null) return null;
        return Show(shortcut.Clone(), isNew: false, context, owner);
    }

    /// <summary>
    /// Opens the editor with one step selected and scrolled into view. <paramref name="stepFound"/> is false when the
    /// shortcut no longer has that step (the editor still opens). Returns null when the shortcut doesn't exist.
    /// </summary>
    public static Window? OpenAtStep(Guid shortcutId, string? stepUid, EditorContext context, out bool stepFound, Window? owner = null)
    {
        stepFound = false;
        var window = Open(shortcutId, context, owner);
        if (window is ShortcutEditorWindow w && !string.IsNullOrEmpty(stepUid)) stepFound = w.SelectStep(stepUid);
        return window;
    }

    /// <summary>
    /// Opens the editor for a new, unsaved shortcut. It is saved to the library as soon as you change something.
    /// If the shortcut's id already exists in the library the existing one is edited instead.
    /// </summary>
    public static Window Open(Shortcut shortcut, EditorContext context, Window? owner = null, EditorOpenOptions? options = null)
    {
        if (ShortcutEditorWindow.FindOpen(shortcut.Id) is { } existing) { Bring(existing); return existing; }
        var inLibrary = context.Library.GetById(shortcut.Id) is not null;
        return Show(inLibrary ? context.Library.GetById(shortcut.Id)!.Clone() : shortcut, isNew: !inLibrary, context, owner, options);
    }

    /// <summary>
    /// Shows an AI-suggested fix for <paramref name="original"/> as a new, unsaved draft in its own editor window under a
    /// "Suggested fix" banner. The original is never changed; nothing is saved or run until the user keeps the draft.
    /// Null when the fix has no shortcut or the plan has no room for another shortcut.
    /// </summary>
    public static Window? OpenSuggestedFix(Shortcut original, AiDraftResult fix, EditorContext context, Window? owner = null)
    {
        if (fix.Shortcut is not { } draft || !context.Host.AllowNewShortcut(owner)) return null;
        var copy = draft.Clone();
        var wanted = original.Name + Strings.Get("ExplainFix_NameSuffix");
        copy.Name = wanted;
        for (var n = 2; context.Library.IsNameTaken(copy.Name); n++) copy.Name = $"{wanted} {n}";
        var blank = new Shortcut { Name = copy.Name, FolderId = original.FolderId, SortOrder = original.SortOrder };
        return Open(blank, context, owner, new EditorOpenOptions(SuggestedFix: fix with { Shortcut = copy }));
    }

    private static Window Show(Shortcut working, bool isNew, EditorContext context, Window? owner, EditorOpenOptions? options = null)
    {
        EditorResources.Ensure();
        var vm = new EditorViewModel(context, working, isNew)
        {
            AutoDescribe = options?.Describe, StartRecording = options?.Record ?? false,
            SampleFiles = options?.SampleFiles is { Count: > 0 } sample ? sample : null,
            SampleMissing = options?.SampleMissing ?? Array.Empty<string>(), SampleFrom = options?.SampleFrom,
        };
        var window = new ShortcutEditorWindow(vm);
        if (owner is { IsLoaded: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Register();
        window.Show();
        if (options?.SuggestedFix is { } fix) vm.ApplyAiResult(fix, isChange: false, headline: Strings.Get("ExplainFix_Banner"));
        return window;
    }

    /// <summary>An open editor window that has unsaved changes or an unkept draft.</summary>
    public sealed record OpenEditorUnsaved(Guid ShortcutId, string Name, bool IsUnkeptDraft);

    /// <summary>An open editor window currently running a shortcut.</summary>
    public sealed record OpenEditorRunning(Guid ShortcutId, string Name);

    /// <summary>An open editor window with an active recording or a finished recording waiting in the review sheet.</summary>
    public sealed record OpenEditorRecording(Guid ShortcutId, string Name, bool WaitingForReview);

    /// <summary>Commits pending inline names and returns open editor windows with unsaved work.</summary>
    public static IReadOnlyList<OpenEditorUnsaved> GetUnsavedEditors() => ShortcutEditorWindow.GetUnsavedEditors();

    /// <summary>Names of open editor windows currently running.</summary>
    public static IReadOnlyList<string> GetRunningEditorNames() => ShortcutEditorWindow.GetRunningEditorNames();

    /// <summary>Open editor windows currently running a shortcut.</summary>
    public static IReadOnlyList<OpenEditorRunning> GetRunningEditorItems() => ShortcutEditorWindow.GetRunningEditorItems();

    /// <summary>Open editor windows currently recording or waiting for recording review.</summary>
    public static IReadOnlyList<OpenEditorRecording> GetRecordingEditors() => ShortcutEditorWindow.GetRecordingEditors();

    /// <summary>Stops active or pending-review recordings across open editors and inserts their steps into each editor before saving.</summary>
    public static void StopAndInsertAllRecordings() => ShortcutEditorWindow.StopAndInsertAllRecordings();

    /// <summary>Tries to save all open editors that have unsaved work. Returns false with per-shortcut reasons on any failure.</summary>
    public static bool TrySaveAllEditors(out IReadOnlyList<(string Name, string Error)> failures, IReadOnlySet<Guid>? skipIds = null) =>
        ShortcutEditorWindow.TrySaveAllEditors(out failures, skipIds);

    /// <summary>Discards unsaved edits and unkept drafts across all open editor windows.</summary>
    public static void DiscardAllUnsavedEditors() => ShortcutEditorWindow.DiscardAllUnsavedEditors();

    /// <summary>Returns the first visible open editor window, if any.</summary>
    public static Window? FirstVisibleEditorWindow() => ShortcutEditorWindow.FirstVisibleEditorWindow();

    /// <summary>Closes all open editor windows when the host application is exiting or Windows is shutting down.</summary>
    public static void CloseAllForExit(bool isShuttingDown = false) => ShortcutEditorWindow.CloseAllForExit(isShuttingDown);

    private static void Bring(Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        WindowActivation.Run(() => w.Activate());
    }
}
