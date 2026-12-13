# Switching Finanzen's stopgaps to base parts

Every stopgap of Finanzen that waits on a base part, with the steps for the day the part is tagged. No release while one is left (the owner, 2026-12-13). Each switch is one small slice: sync the base (`scripts/sync-base.sh` from the base repository), switch, delete the stopgap, quick check.

| # | Stopgap in Finanzen | Base part (status 2026-12-13) | Switch |
|---|---|---|---|
| 1 | `Service/AiService.cs`, the start in `FinanzenHost.cs`, the `#! override` of `err.ai_off` | per-app tool switch `ai.tools`, `ai_off`, `ServiceInfo.Transient` (base dev.3) | the 39 `[Tool]` services derive from the base's service again; the person's switch page uses the base's; the table `ai_access` moves into the base's setting (migration with the export format's version); delete `AiService.cs` and the override; the gate tests point at the base's |
| 2 | `Export/ExportDownloadEndpoint.cs` | `PageResult.File` / `PageContext.File`, streamed from disk in 64 KiB pieces (base dev.4, wave A3) | the download becomes a page `/settings/data/export/{id}/file` whose Load checks the job is the person's and answers `PageContext.File` with the file stream; delete the endpoint and its mapping |
| 3 | `Merchants/PictureEndpoint.cs` | `FileAnswer.GuardedAsync` raw door (base dev.4, wave A3) | the picture door uses `FileAnswer.GuardedAsync` (405, 401, 403 by the base), the owner or a share is checked in the app's code after it; delete the hand-made checks |
| 4 | the 60 s window of `Service/DataServices.cs` | step-up "fresh, this once" (second base chief, after the jobs part) | export and restore declare the base's step-up; delete the window and its test of the clock |
| 5 | `Components/PlanChart.cs` and its lines in `Assets/app.css` | chart extras: negative series, gaps, band, dashed part, day cursor (second base chief, in review) | Prognose and Vermögen draw with the base's `Chart`; delete `PlanChart.cs` and its CSS |
| 6 | plain DayList rows in `Assets/app.css` | DayList rows that cannot be selected (base dev.4, wave B2) | the future of Buchungen and a shared account's list use the base's option; delete the CSS |
| 7 | `Components/FilterChips.cs` | `ToolbarChip.TextKey` (already in base v2.0.0) | the filters use `Toolbar` chips with `TextKey`; delete `FilterChips.cs`. Can be done now. |
| 8 | the app's own mark in `Assets/app.css` | an app's own icons in the base's icon file (second base chief, in review) | the icons go into the base's file as the base says; delete the CSS |
| 9 | `Components/GroupCard.cs` | FoldCard head with a sum per currency and continuation (base dev.4, wave B2) | Konten's groups use the base's `FoldCard`; delete `GroupCard.cs` |
| 10 | `Components/JobPanel.cs`, `Pages/JobPanel.css`, `Pages/JobPanel.js` | the base's job panel (second base chief, in review) | every long job (import, export, restore, rules, bank read, rates, depot prices) uses the base's panel; delete the three files |
| 11 | category picker, `Components/MarkChoice.cs` | being checked by the second base chief | to be filled in when the base answers |
| 12 | the runner of Finanzen's timed jobs (`Jobs/`) | the base's jobs part (timed jobs with tick lock, back-off, health, wake; second base chief, being built) | the bank reads, rates and depot prices register as base jobs; delete the app's runner |

The unfinished move to base 1.0 (`Op.Execute` wrappers, `Legacy.cs`, `Jobs/LegacyJobs.cs`, `Pages/Moving/`) is Finanzen's own work, done by the slices M6b, M6c, M7 and the end of the move; it is listed in `docs/MOVE-1.0.md`.
