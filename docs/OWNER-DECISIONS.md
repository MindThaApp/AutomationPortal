# Owner decisions

Living list. One line per item: what, options, recommendation, what it blocks.
Only these wait for the owner: Store submits, pricing/money, paid API runs, legal/licence/privacy wording, deleting user data, creating repos or accounts, brand/identity choices.

## Open (waiting on the owner)

1. Three Store add-ons: create them or not, and their prices. Recommend: decide pricing first. Blocks: add-on listings, any paid-tier gating.
2. `unvirtualizedResources` capability (gaps #2 and #3): keep or drop in the Store package. Recommend: drop unless a feature needs it. Blocks: next Store package.
3. 30-day trial: confirm length and what it unlocks. Recommend: 30 days, full features. Blocks: trial wiring and Store text.
4. Store shipping: submit the next version after 1.0.8 certifies. Recommend: wait for the 1.0.8 result first. Blocks: all Store-visible changes (remove-links-data, l10n, access keys).
5. Native-speaker skim of ar, hi, th, vi, and the `AiModels` hint text in es, pt-BR, nl, tr, ru. Recommend: ship as is, skim when convenient. Blocks: nothing; quality only.
6. Old Flowmate `secrets.dat`: the removal feature leaves it and does not mention it. Options: add a note, or leave. Recommend: add a note only (never delete). Blocks: nothing. Touches deleting-user-data wording.
7. Templates gallery: the backlog lists it, but the app already has a Gallery page with a template sheet. Options: treat the Gallery as the templates gallery (done), or build a separate one. Recommend: treat as done. Blocks: nothing.
8. Run again from Run History cannot replay shortcuts that asked for files, because history never stores the input. Options: keep (re-asks), or store input paths. Recommend: keep, for privacy. Blocks: nothing.
9. Feature-tour screenshots for ai, recorder and explorer are still placeholders. Needs real captures of an AI host connection, a recording and an Explorer window (on-screen, off the primary monitor). Recommend: capture when the owner allows on-screen runs. Blocks: tour polish.

## Proceeding on default (owner may override)

1. "Remove links and data": merged to main (f07338e) after four reviews with no blockers; five small edge cases are on the follow-up list (pause state in backup settings.json, manual run during removal, tray Exit, old Flowmate `secrets.dat` note, alternate path spellings). Default: ship as is, fix in a later version.
2. After "Remove links and data" the links come back at next launch (the flag is deleted with settings). Default: accept; the app is being removed anyway.
3. (moved to Open item 9)
4. Remaining resx string moves (Store strings, about 52 trigger titles, inline App/Editor strings). Default: proceed in batches.
5. Access-key gaps (`AutomationWizard`, `NewShortcutMenu`, `UpgradeDialog`, `RecentlyDeleted` rows, `ResultView`). Default: proceed.

## Decided

- 2026-12-05, owner via Orchestrator: build "Remove links and data" with persistent "Remove links", a way to turn it back on, and legacy Flowmate removal, behind a confirmation dialog and the destructive-code gate.
- 2026-12-05, owner (in chat): merge `auto/l10n-parity` into main.
- 2026-12-05, owner (in chat): merges to main may be done on the Orchestrator's command.
- 2026-12-06, owner (in chat): merge `auto/remove-links-data` now.

## Pop-up windows: keep vs inline (modal audit)

Converted to the inline panel in the main window (Esc closes, focus moves in and returns): trial-ended summary, upgrade offer, Get ready sheet.
KEEP as owned windows: What's New (already non-modal, the app stays usable, Esc closes, long scrolling content) and Tour (multi-step walkthrough).
Kept as owned windows (they gather data or confirm): Prompts, ImportRestore, RecentlyDeleted, Record dialogs, Pick shortcut, Automation wizard, Flow, Template sheet, Share target, Welcome.
