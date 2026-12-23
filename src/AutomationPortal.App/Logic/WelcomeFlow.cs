using System.IO;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The steps of the first-run welcome and where the person is in them. No UI, so it can be tested.</summary>
public sealed class WelcomeFlow
{
    public const int StepCount = 3;
    public const int HelloStep = 0, StartersStep = 1, TryItStep = 2;

    public const string WhatsSentUrl = "https://mindthaapp.github.io/automation-portal/privacy.html#crash-reports";

    /// <summary>The colour keys of the six hero squares (note, convert, link, text, folder, weather): keys the category palette knows, one per colour.</summary>
    public static readonly IReadOnlyList<string> HeroColours = new[] { "blue", "purple", "teal", "pink", "green", "orange" };

    public int Current { get; private set; }

    public bool CanGoBack => Current > 0;

    public bool IsLast => Current == StepCount - 1;

    /// <summary>Moves on one step. False on the last step, where the primary button finishes instead.</summary>
    public bool Next()
    {
        if (IsLast) return false;
        Current++;
        return true;
    }

    public bool Back()
    {
        if (!CanGoBack) return false;
        Current--;
        return true;
    }

    /// <summary>The automation id a UI Automation harness finds a step by: WelcomeStep1 to WelcomeStep3.</summary>
    public static string StepAutomationId(int step) => "WelcomeStep" + (step + 1);

    /// <summary>Crash reports are on until the person unticks them, so Skip keeps them on.</summary>
    public static bool CrashReportsDefault(AppSettings settings) => settings.SendCrashReports;

    /// <summary>
    /// What closing the welcome still has to save; null for nothing. The switch counts only while no choice is stored (a first run left
    /// untouched). After a failed save the choice the app has now is tried once more, which may be a newer one made in Settings.
    /// </summary>
    public static bool? CrashChoiceAtClose(AppSettings settings, bool switchIsOn, bool saveFailed)
    {
        if (!CrashReportsState.For(settings).WelcomeDecides) return null;
        if (settings.CrashReportsChoice is null) return switchIsOn;
        return saveFailed ? settings.SendCrashReports : null;
    }

    /// <summary>
    /// Applies the crash-report choice as soon as it is made: the reporter starts or stops first, then the choice is saved, so it counts for
    /// this run even when it can't be saved. <paramref name="saveFailed"/> then gets the reason. The welcome tries once more when it closes.
    /// </summary>
    public static void SaveCrashChoice(bool on, Action<bool> saveSetting, Action<bool>? applyToReporter, Action<Exception>? saveFailed = null)
    {
        applyToReporter?.Invoke(on);
        try { saveSetting(on); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("The crash report choice couldn't be saved: " + ex.Message);
            saveFailed?.Invoke(ex);
        }
    }

    /// <summary>
    /// The same for the app's settings. Off reaches the reporter before the settings are touched, because even reading them waits while a save
    /// is running. Otherwise it does nothing while the stored choice sits in a file that couldn't be opened.
    /// </summary>
    public static void SaveCrashChoice(ISettingsStore settings, bool on, Action<bool>? applyToReporter, Action<Exception>? saveFailed)
    {
        if (!on)
        {
            applyToReporter?.Invoke(false);
            applyToReporter = null;   // told already
        }
        if (settings.Current.CrashChoiceProblem == CrashChoiceProblem.CantOpen) return;
        SaveCrashChoice(on, v =>
        {
            settings.Update(s => s.SendCrashReports = v);
            if (settings.Current.FileNotice is SettingsFileNotice.NotSaved or SettingsFileNotice.NotSavedFromBackup) throw new IOException(Strings.Get("SettingsPage_File_CopyFailed"));
        }, applyToReporter, saveFailed);
    }

    /// <summary>Explicit Controls-rule state snapshot for each step and runtime state of the start-up wizard.</summary>
    public static WelcomeStepSnapshot Describe(int step, bool isRunningSample = false, string? sampleError = null)
    {
        if (!string.IsNullOrWhiteSpace(sampleError))
        {
            return new WelcomeStepSnapshot(
                WelcomeUiState.SampleError,
                $"Could not run the sample shortcut: {sampleError}",
                PrimaryActionLabel: "Try again",
                CanGoBack: step > 0,
                ShowSkip: true,
                ShowRecommended: false,
                PrimaryEnabled: true,
                PrimaryDisabledReason: null);
        }

        if (isRunningSample)
        {
            return new WelcomeStepSnapshot(
                WelcomeUiState.RunningSample,
                "Running your sample shortcut…",
                PrimaryActionLabel: "Running…",
                CanGoBack: false,
                ShowSkip: false,
                ShowRecommended: false,
                PrimaryEnabled: false,
                PrimaryDisabledReason: "Wait for the sample shortcut to finish.");
        }

        return step switch
        {
            HelloStep => new WelcomeStepSnapshot(
                WelcomeUiState.Hello,
                "Step 1 of 3 — Welcome to Automation Portal.",
                PrimaryActionLabel: "Next",
                CanGoBack: false,
                ShowSkip: true,
                ShowRecommended: true,
                PrimaryEnabled: true,
                PrimaryDisabledReason: null),
            StartersStep => new WelcomeStepSnapshot(
                WelcomeUiState.Starters,
                "Step 2 of 3 — Pick starter shortcuts to add to your library.",
                PrimaryActionLabel: "Next",
                CanGoBack: true,
                ShowSkip: true,
                ShowRecommended: true,
                PrimaryEnabled: true,
                PrimaryDisabledReason: null),
            _ => new WelcomeStepSnapshot(
                WelcomeUiState.TryIt,
                "Step 3 of 3 — Try a safe text shortcut and review crash-report settings.",
                PrimaryActionLabel: "Finish",
                CanGoBack: true,
                ShowSkip: false,
                ShowRecommended: false,
                PrimaryEnabled: true,
                PrimaryDisabledReason: null),
        };
    }
}

public enum WelcomeUiState
{
    Hello,
    Starters,
    TryIt,
    RunningSample,
    SampleError,
}

public sealed record WelcomeStepSnapshot(
    WelcomeUiState State,
    string StatusLine,
    string PrimaryActionLabel,
    bool CanGoBack,
    bool ShowSkip,
    bool ShowRecommended,
    bool PrimaryEnabled,
    string? PrimaryDisabledReason);

/// <summary>The sample the welcome's "Try it" step runs: it changes the case of a line of text typed into the welcome and nothing else.</summary>
public static class TrySample
{
    public const string ActionId = "text.case";
    public const string DefaultText = "hello, this is my first shortcut";
    public const int MaxLength = 60;

    public static Shortcut Create(string? text)
    {
        var line = (text ?? "").Trim();
        if (line.Length == 0) line = DefaultText;
        if (line.Length > MaxLength) line = line[..MaxLength];
        var b = new ShortcutBuilder(Strings.Get("Welcome2_TrySampleName"), "TextCaseTitle24", "violet");
        b.Shortcut.Id = SampleShortcut.SampleId;
        b.Add(ActionId, ("text", ParamValue.Text(line)), ("mode", ParamValue.Choice("upper")));
        return b.Build();
    }
}
