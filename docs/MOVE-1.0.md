# Moving Finanzen to base 1.0

The plan of the lead (2026-12-01); the owner said go on 2026-12-01. Finanzen was paused on 2026-11-30 until the base was rebuilt; base **1.0.0** was released on 2026-12-01 (tag `v1.0.0`, read live). Its design is `base/docs/DESIGN-1.0.md`, its how-to `base/docs/GUIDE.md`. This note goes away when Finanzen is released on 1.0.

## State

- **M0 done (2026-12-01, branch `migrate-1.0`, not on `dev`).** The app starts on base **1.0.0** with its frame, its menu (Start, Konten, Buchungen, Planung, Vermögen, Analyse, Einstellungen at the foot) and the base's sign-in; every address of 0.x shows "this part is being moved" (`Pages/Moving/`) until its step. `FinanzenHost` holds the definition: roles `admin` (all) and `member` (`finance.read`, `finance.write`), and `finance.admin` for the installation's own settings (held by `admin` only). All 32 migrations are untouched; the 0.x frontend is gone; the JSON endpoints of 0.x stay mapped behind a guard of their own (`Legacy.cs`, a stopgap that each step shrinks). `base/tools/check.sh`: **green** (build, file rules, page budgets, tests 1 286 of 1 286, walkthrough 360 views and no fault). Every line of the migration script's report has its step in [MOVE-1.0-REPORT.md](MOVE-1.0-REPORT.md).

## What 1.0 is, in one paragraph

Jularr's architecture without Razor: every page is built **on the server** from C# components and sent as finished HTML; a link is a full page load, a form is a POST and a redirect; JavaScript only for views that are live by nature (a part that arrives after the page, live progress, a dropdown with search). The backend has three layers: **Data** (records that check themselves), **Logic** (everything that writes, given a transaction), **Service** (one class per operation, the only door; it names a permission; one call is one transaction). A page calls services, never SQL or HTTP. Every page has budgets (3 service calls, 3 trips to the database, 100 kB, 30 ms on the server), checked by `PageBudgetTests` in CI and measured by the walkthrough.

## The decisions this plan makes

1. **One move, on its own branch.** `migrate-1.0` from `dev`; Finanzen moves as a whole (1.0 carries no 0.x kit, and the base says no half state). `dev` stays at v0.1.0-dev.1's line until the branch is green, then the branch is merged into `dev` and a pre-release `v0.2.0-dev.1` is made. The database does not change, so the 0.x version can always be started again.
2. **The money core is moved, not rewritten.** What protects and what is pure keeps its code and its tests: `Money`, `ImportNumber`/`ImportDate`, the readers (CSV, MT940, CAMT, Finanzguru), `Ingest` (plan, digest, keys, supersession), `BookingWriter` (the one insert), the Enable Banking and FinTS clients, `RowSecret`, `IbanToken`, `PublicAddress` and the guarded fetch, contract detection, budget cycles and carry-over, the expected future, forecast, analysis maths, `NetWorth`, rates, depot ledger and performance, loans, tax rules, the export format and its ZIP guard. **All 32 migrations stay as they are**; the data of a person is untouched.
3. **Stores become Logic, endpoints become Services.** Today's `*Store.cs` (32 files) are already "the only way to the database": they move into `Logic/` and take the call's transaction instead of opening their own. Today's 167 routes in 26 `*Endpoints.cs` become services in `Service/` (about 140; reads that only exist for one page fold into that page's one read). The caddy pilot's way is taken: a service may first be a thin `Execute` wrapper over the logic, and is made lean where a page's budget needs it.
4. **JSON addresses only where something besides a page calls.** Kept as `[ServiceEndpoint]`: the bank callback's finish step if the provider needs it, the capabilities door `/api/cap/` (phase I), health and about (the base's). Everything else is a page or a form; the JavaScript `api()` calls go away with the pages.
5. **Every page becomes a server page** (32 JavaScript files, about 4 600 lines, are rewritten in C# from the base's components: `DayList`, `CategoryPicker`, `Chart`, `PeriodStepper`, `SidePanel`, `Steps`, `FileDrop`, `Timeline`, `Table`, `NumberBox`, `Spark`, `Meter`, `Ring`, `Menu`, `FoldCard`, `Deferred`, `LiveFeed`/`LiveRegion` and more). A dialog is a page of its own address first (DIALOG-01 of 1.0): the booking dialog is `/bookings/{id}`, a merchant `/merchants/{id}`, and so on.
6. **The owner's feedback rule is built in, not added.** A slow part is a `Deferred` of fixed height (the skeleton), an action ends with a `Hint`, and long jobs (a 100 000-row import's dry run and apply, export, restore, a bank read, "Regeln anwenden", "Jahr prüfen", "Kurse aktualisieren") show live progress through a live part (script by nature, listed as a PAGE-01 exception). Today's job registry (`Jobs/`) feeds it.
7. **Heavy pages may be slower, by the owner's choice (2026-12-01).** Start (240 ms today), Analyse, Prognose and Vermögen' history compute much more than one list. They declare a higher budget on the page with the reason (`[Budget(...)]`, about 150 ms on the server, measured with 100 000 bookings) and show everything at once, never cached; the light pages keep the base's 30 ms. A part still arrives late only where it is slow by nature (a call outside the app). The 100 000-booking targets of `dev/measure.sh` stay and are run against the new pages.
8. **The start page editor (16.11) is built straight on 1.0** as the last page of the move: the widgets are parts, the layout is the person setting it was designed as, "Anpassen" is an edit mode of the page. It was never built on 0.x, so nothing is thrown away.
9. **Sharing keeps DATA-03.** Ownership stays in every statement (the base's permissions are per role, never per object). Each service declares whether a guest may call it (`.SharedAction` today): read services of a shared account and the ten editor writes. `ShareIsolationTests` is rebuilt around services: every service and every page is called as owner, editor, viewer, invited and stranger, with the owner's real ids in every field.
10. **Step-up is declared on the service** (`ServiceInfo(StepUp: …)`): bank connect and renew, share invite and raise to Schreiben, export, restore, tax exports. Finanzen's 60-second stopgap for the export goes if 1.0's step-up has a fresh-use variant; otherwise it stays marked.
11. **Tests move with the code.** The pure tests stay as they are. The tests that call `/api/...` (most of the 1 290) are pointed at services (a test host calls the service as a person) or at pages (GET and POST as the browser does). Added: `PageBudgetTests` with bulk rows in `budget-seed.sql` (100 000 bookings, 20 budgets, 40 contracts, 25 accounts), the walkthrough at 375, 820 and 1 440 px, light and dark, with and without script.
12. **What Finanzen built as stopgaps for 0.5.x is checked against 1.0's kit**, part by part: what 1.0 has (live progress, skeletons, menu feedback, row actions, period stepper, category picker, side panel, day list) is used and Finanzen's own goes; what 1.0 still lacks (a chart with gaps and a band, if `Chart` has none; the drag list and widget grid of the editor) is a component of Finanzen's own in `Components/`, marked, and named to the base chief (C-14).

## The order of work

Each step: the lead writes the brief, a Sonnet builder builds on `migrate-1.0`, an independent review reads it, the fixes follow (C-20). `base/tools/check.sh` green before every push of the branch.

| Step | What | Done when |
|---|---|---|
| M0 | Branch; `base/scripts/migrate-1.0.sh`; `FinanzenHost` with the menu (Start, Konten, Buchungen, Planung, Vermögen, Analyse, Einstellungen), roles and permissions, settings; `i18n/*.js` turned into `Texts/de.txt`, `en.txt`; the report of the script read and every line given a place in this plan | the app starts on 1.0 with empty pages; `check.sh` runs |
| M1 | Konten, Buchungen (the day list, both directions, search and filters, selection and bulk), the booking page with splits, notes, category, contract, budget, refund and transfer; manual bookings | the 100 000-booking list keeps its budget; the timeline works without script and better with it |
| M2 | Import (upload, mapping, dry run as day cards, apply, rollback) with live progress; Einstellungen › Daten (export, restore) | the 100 000-row import and the restore pass with live progress; the memory targets hold |
| M3 | Bankverbindungen (Enable Banking and FinTS: profile, connect, callback, choice of accounts, TAN and app approval, renew, remove, refresh, the switch); pending and "Bank meldet nicht mehr" in Buchungen | the fake bank's smoke passes on the pages |
| M4 | Ordnen: Kategorien, Regeln (with reapply and its progress), Händler (logos, pictures, spellings, merge), Sammlungen; transfers and refunds offered, with "Keine Umbuchung" (16.11) | the share probe and the owner-field gate hold |
| M5 | Planung: Verträge, Budgets, Prognose; the future in Buchungen | the plan targets of `measure.sh` hold |
| M6 | Vermögen (net worth and history, assets, loans, depot, rates), Analyse (Auswertung, Sammlungen), Steuern (Analyse › Steuern, Einstellungen › Steuern, print view, exports) | the wealth, analysis and tax targets hold |
| M7 | Teilen (invite, accept, Lesen/Schreiben, revoke) and the guest's views; Start with the editor (16.11) | every service and page passes the five-role probe; the start page keeps its budget |
| M8 | The whole: `check.sh` green, the walkthrough (every page, three sizes, light and dark, with and without script), all smokes, `dev/measure.sh`, an independent review of the whole move, the cleanup (C-21) | merged into `dev`, pre-release `v0.2.0-dev.1` |

After the move, on 1.0: phase I (capabilities with the owner's rule of 2026-11-30, AI through the hub, the inbox, the hub card), then the **test copy with the owner's Finanzguru export**, then phase K, the first release, with the owner's yes.

## Risks

- **The endless timeline without script** (PAGE-01). 1.0's `DayList` pages by cursor links and lets script add days in place; the sticky day heads, "Heute" and the future above today must be tried early (M1), because Buchungen is the heart of the app.
- **Heavy pages.** Start, Analyse, Prognose and the history declare about 150 ms (decision 7); the first measurement in M5 to M7 says whether that holds with 100 000 bookings.
- **The size of the test move.** About 1 290 tests, most over HTTP; pointing them at services is the largest single piece of work after the pages. A test is never weakened to pass (the 0.x guards say what they protect).
- **A chart with gaps and a band.** If 1.0's `Chart` cannot draw a null as a gap, a band and a dashed future part, Finanzen keeps its own chart as a marked component until the base has it.
- **The sharing probe.** Rebuilding it around services must not lose a case the 0.x probe had (the owner's ids in every body field).
- **Live progress across page loads.** A job runs in its request today; with a form POST and a redirect it must run beside the request and be reattached by its id from the page it leads to.

## Not part of the move

New features. Everything decided for phase I, the test copy and the release stays as it is in BUILD-PLAN; the ~150 choices decided without the owner stay as decided until he answers them.
