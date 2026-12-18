using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Explicit UI state of the Share target dialog.</summary>
public enum ShareTargetDialogState
{
    NoSharedContent,
    NoShortcuts,
    NoSelection,
    ReadyToRunGoodFit,
    ReadyToRun,
}

/// <summary>The single primary action available in the current Share target dialog state.</summary>
public enum ShareTargetPrimaryAction
{
    None,
    RunShortcut,
    Close,
}

/// <summary>Input snapshot used to evaluate the Share target dialog state.</summary>
public sealed record ShareTargetDialogInput(
    ShareItems Items,
    IReadOnlyList<Shortcut> Shortcuts,
    Shortcut? SelectedShortcut = null);

/// <summary>UI row model for a single ranked shortcut in the Share target dialog.</summary>
public sealed record ShareTargetShortcutRow(
    Shortcut Shortcut,
    string Name,
    bool IsGoodFit,
    string? BadgeText);

/// <summary>Explicit, unit-tested UI state for the Share target dialog.</summary>
public sealed record ShareTargetDialogViewState(
    ShareTargetDialogState State,
    string Title,
    string IntroText,
    string? SharedSummaryText,
    string StatusLine,
    IReadOnlyList<ShareTargetShortcutRow> Rows,
    int GoodFitCount,
    Shortcut? SelectedShortcut,
    bool ShowShortcutList,
    bool ShowEmptyMessage,
    string? EmptyMessage,
    bool ShowPrimaryButton,
    string? PrimaryButtonText,
    bool CanRunShortcut,
    string SecondaryButtonText,
    ShareTargetPrimaryAction PrimaryAction);

/// <summary>Computes the honest status line, primary action, and valid controls for every Share target dialog state.</summary>
public static class ShareTargetDialogStateModel
{
    private const int NamesShown = 4;
    private const int TextPreview = 80;

    /// <summary>One friendly line about what was shared.</summary>
    public static string Describe(ShareItems items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.IsEmpty) return string.Empty;

        if (items.Files.Count > 0)
        {
            var names = items.Files
                .Take(NamesShown)
                .Select(p => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p);
            var text = string.Join(", ", names);
            if (items.Files.Count > NamesShown)
                text += " " + string.Format(Strings.Get("Share_More"), items.Files.Count - NamesShown);
            return string.Format(Strings.Get("Share_SharedFiles"), text);
        }

        var oneLine = (items.Text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (oneLine.Length > TextPreview) oneLine = oneLine[..TextPreview] + "…";
        return string.Format(Strings.Get(items.IsLink ? "Share_SharedLink" : "Share_SharedText"), oneLine);
    }

    public static ShareTargetDialogViewState Evaluate(ShareTargetDialogInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Items);
        ArgumentNullException.ThrowIfNull(input.Shortcuts);

        var title = Strings.Get("Share_Title");
        var intro = Strings.Get("Share_Intro");
        var cancelText = Strings.Get("Share_Cancel");

        if (input.Items.IsEmpty)
        {
            return new ShareTargetDialogViewState(
                State: ShareTargetDialogState.NoSharedContent,
                Title: title,
                IntroText: intro,
                SharedSummaryText: null,
                StatusLine: Strings.Get("Share_CouldntRun"),
                Rows: Array.Empty<ShareTargetShortcutRow>(),
                GoodFitCount: 0,
                SelectedShortcut: null,
                ShowShortcutList: false,
                ShowEmptyMessage: true,
                EmptyMessage: Strings.Get("Share_CouldntRun"),
                ShowPrimaryButton: false,
                PrimaryButtonText: null,
                CanRunShortcut: false,
                SecondaryButtonText: cancelText,
                PrimaryAction: ShareTargetPrimaryAction.Close);
        }

        var summary = Describe(input.Items);
        var ranked = input.Items.Rank(input.Shortcuts);

        if (ranked.Count == 0)
        {
            var emptyMessage = Strings.Get("Share_NoShortcuts");
            return new ShareTargetDialogViewState(
                State: ShareTargetDialogState.NoShortcuts,
                Title: title,
                IntroText: intro,
                SharedSummaryText: summary,
                StatusLine: emptyMessage,
                Rows: Array.Empty<ShareTargetShortcutRow>(),
                GoodFitCount: 0,
                SelectedShortcut: null,
                ShowShortcutList: false,
                ShowEmptyMessage: true,
                EmptyMessage: emptyMessage,
                ShowPrimaryButton: false,
                PrimaryButtonText: null,
                CanRunShortcut: false,
                SecondaryButtonText: cancelText,
                PrimaryAction: ShareTargetPrimaryAction.Close);
        }

        var goodFitLabel = "✓ " + Strings.Get("Share_GoodFit");
        var rows = ranked
            .Select(s =>
            {
                var fits = input.Items.Fits(s);
                return new ShareTargetShortcutRow(
                    Shortcut: s,
                    Name: s.Name,
                    IsGoodFit: fits,
                    BadgeText: fits ? goodFitLabel : null);
            })
            .ToList();

        var goodFitCount = rows.Count(r => r.IsGoodFit);
        var selected = input.SelectedShortcut is not null && ranked.Contains(input.SelectedShortcut)
            ? input.SelectedShortcut
            : null;
        var runText = Strings.Get("Share_Run");

        if (selected is null)
        {
            return new ShareTargetDialogViewState(
                State: ShareTargetDialogState.NoSelection,
                Title: title,
                IntroText: intro,
                SharedSummaryText: summary,
                StatusLine: intro,
                Rows: rows,
                GoodFitCount: goodFitCount,
                SelectedShortcut: null,
                ShowShortcutList: true,
                ShowEmptyMessage: false,
                EmptyMessage: null,
                ShowPrimaryButton: true,
                PrimaryButtonText: runText,
                CanRunShortcut: false,
                SecondaryButtonText: cancelText,
                PrimaryAction: ShareTargetPrimaryAction.None);
        }

        var selectedFits = input.Items.Fits(selected);
        var state = selectedFits
            ? ShareTargetDialogState.ReadyToRunGoodFit
            : ShareTargetDialogState.ReadyToRun;
        var statusLine = selectedFits
            ? $"{selected.Name} · {Strings.Get("Share_GoodFit")}"
            : $"{runText}: {selected.Name}";

        return new ShareTargetDialogViewState(
            State: state,
            Title: title,
            IntroText: intro,
            SharedSummaryText: summary,
            StatusLine: statusLine,
            Rows: rows,
            GoodFitCount: goodFitCount,
            SelectedShortcut: selected,
            ShowShortcutList: true,
            ShowEmptyMessage: false,
            EmptyMessage: null,
            ShowPrimaryButton: true,
            PrimaryButtonText: runText,
            CanRunShortcut: true,
            SecondaryButtonText: cancelText,
            PrimaryAction: ShareTargetPrimaryAction.RunShortcut);
    }
}
