# Package rule check: does a program started by a shortcut change real Windows settings?

Ledger row 280. The Microsoft Store package keeps the app's own registry and AppData writes private (virtualized). The open question: when a shortcut starts a program (a PowerShell step, Open App, Run Command), does that program change the real Windows settings, or only a private copy like the app does?

About 5 minutes. The test changes one thing, the Windows app colour mode (light or dark), and you change it back at the end. Nothing else is touched. Use the Microsoft Store build of Automation Portal installed on your PC.

## Steps

1. **Import the test shortcut.** In Automation Portal choose **Import a shortcut file** (palette: "import"), pick `docs\qa\package-rule-flip-theme.autoportal` from the repository, and add it. It appears as **QA: flip app theme (package rule test)**. Open it and look at its two steps: a PowerShell step that flips the apps' colour mode once, then Show result.
2. **Note the starting mode.** Open Windows **Settings > Personalization > Colors** and read **Choose your mode**. Note whether apps are Light or Dark. Leave that Settings window open.
3. **Run it once.** Run the shortcut from Automation Portal. The result should read `Apps use light theme: 1 -> 0` (or `0 -> 1`). That line is read by the program itself, so it does not prove anything yet.
4. **Check the real setting.** Look at the Settings window (or reopen it) and at File Explorer: do they now follow the other mode?
   - **Yes, the mode really changed:** programs started by shortcuts are NOT stopped by the package rule. Record "child programs change real settings".
   - **No, nothing changed on screen:** the change stayed in the package's private copy. Record "child programs are virtualized too". To be sure, open a normal **Windows Terminal** from the Start menu (not from Automation Portal) and run `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize /v AppsUseLightTheme`: the value there is the real one.
5. **Put it back.** Run the shortcut a second time (it flips again) and confirm in Settings > Personalization > Colors that the mode is what you noted in step 2. If it is not, set it by hand there. Then delete the test shortcut (it goes to Recently deleted).

## What to send back

One line: the mode at the start, the line the shortcut printed, and what Settings showed after step 3.
