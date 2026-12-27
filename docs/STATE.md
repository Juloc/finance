# State: where Finanzen stands (hand-over page)

Every session updates this page at the end of its work: what was built, what was tested, and **Not checked:** spelled out. Short on purpose; the full log up to 2026-12-07 (every phase, every review table, every measurement) is in the history file at the end.

## Where it stands (2026-12-27, dev, v1.0.5-dev.70)

- **Fixed:** a purchase paid later through PayPal ("pay in 30 days") counts once: the bank's debit up to 45 days after it is a transfer to the PayPal account (`Transfers/PayLater.cs`, no migration). The daily job `pay_later` also corrects what is already there, on its first run after the start.
- **Limits:** without the PayPal account in the app the debit counts as before; a debit the bank reports as pending counts beside the purchase until it is booked.
- **Not checked:** real data, a real phone.

## Before (2026-12-26, dev, v1.0.5-dev.68)

- **Fixed:** no text of the start page covers another at any width: the board follows its own room (the base's `WidgetBoard`, decision 1073), every card its own; the keys of arranging stand in a row of their own. The base's walk measures it every night.
- **Net worth before a first entry:** a loan counts from its beginning, worked back with its plan (`started_on`, `original_amount`, migration 065); an asset from its purchase; the last known price counts on, with its day. An own card "Vermögen" can count single accounts, depots, assets and loans.
- **Base:** 2.0.1-dev.131.
- **Not checked:** real data, a real phone, a screen reader.

## Before (2026-12-25, dev, v1.0.5-dev.67)

- **Built:** "Anpassen" as in its accepted draft, on the start page itself with the real cards: drag, width in quarters, remove, add, apart for computer and phone (`Start/BoardLayout.cs`, setting `start.board`; the base's `WidgetBoard`). "Karte zusammenstellen": nine sources as figure, course, columns, ring or bars, with a picture that follows every choice (`Start/OwnCard.cs`, `OwnFigures.cs`, `Pages/Start/StartWindow.cs`). An arrangement made before is taken over; `start.layout` is only read.
- **Base:** 2.0.1-dev.126.
- **Differs from the draft:** the heading with the back arrow over the page (the base's, on every page); net worth offers groups, not single assets; the ring has the base's look; comparisons are with the same days of the month before.
- **Not checked:** real data, a real phone, a screen reader.

## Before (2026-12-25, dev, v1.0.5-dev.66)

- **Fixed:** Analyse is no wider than a phone; the view every sum reads finds the booking of a refund by its id alone (migration 064), so nothing waits on a database that was just filled; the CSV file of a period reads its words in a step of its own; "Am wenigsten" counts today; "n Buchungen kategorisiert" is one line on a phone. `AdBlockerNamesTests` keeps class names clear of words an ad blocker hides.
- **Open from the night's walk:** `div.key-file` appears after the load on a bank's settings; `span.ch-key` goes after the load on pages with a chart (perhaps the base's chart).
- **New:** "Ist das dieselbe Zahlung?" (two bookings from different origins, `Hints/SamePayment.cs`); the choice of a category has a search and the six used last; a third contract of one name is asked about after a merge.
- **Not checked:** real data, a real phone; a booking kept by hand that is hidden stays in the balance of its account.

## Before (2026-12-25, dev, v1.0.5-dev.65)

- **Built:** Analyse and Prognose as their accepted drafts. The months of Start and Analyse are one part (`Components/MonthsChart.cs`); the six months of a category are the base's columns; "Anders als sonst" names a merchant only when it makes more than half of the change; "Zeitraum als CSV" under "Exportieren" (`Analysis/AnalysisExport.cs`). Prognose: signs, second lines, the rule of the signs, heights of the phone. Start: "n Buchungen kategorisiert" is one slim line.
- **Differs from the drafts:** one column a month instead of two, its legend above; no figures over the six months (the tip has them); no category signs inside an opened kind of Prognose. In the file a loan payment stands whole, Analyse counts its principal apart.
- **Not checked:** real data, a real phone, an ad blocker.

## Before (2026-12-24, dev, v1.0.5-dev.64)

- **Built:** the start page as its accepted draft: four figures of the month, "Wichtig" from the hints there are, budgets, spending by category, income and spending month by month, the net worth of twelve months, "Beträge verbergen" (kept per device, the server writes dots). A person who had changed the page keeps it and may take the new one over in "Anpassen". One batch reads what the shown cards need: 8 trips to the database instead of 47 in the walk's data (`Start/StartData.cs`).
- **Differs from the draft:** one column a month in a groove, what was spent below, what is left on top; no "Ungewöhnliche Ausgabe"; spending is compared with the same days of the month before; a gap in the net worth makes its course a line.
- **Not checked:** real data, a real phone, the trips of a page that still has the old cards.

## Where it stands (2026-12-24, dev, v1.0.5-dev.63)

- **Built:** every chart of Verträge, one contract, Budgets, one budget, Sparziele and one booking is the base's chart in form B (columns in grooves); the app draws no columns of its own there. The dashed line (average, limit) is named above the chart. The payments of a month open from the figures of this and the next month, and the window goes back and forward through the twelve.
- **Changed by it:** a column cannot be pressed (the base's chart has no link per column); a budget's chart has one limit line, the latest; the small columns of a budget row do not turn red.
- **Still their own:** Analyse, Prognose, the months one picks in the filter of Buchungen, the shares on the card of a bank.
- **Not checked:** real data, a real phone, weekly and yearly budgets, other currencies.

## Where it stands (2026-12-24, dev, v1.0.5-dev.62)

- **Built** (ARCHITECTURE 14.2, 14.12): a contract has one hint about its payments at most; two contracts of one provider paid one after the other are one question whatever their amounts. Two contracts, or a contract and a newly found one, become one from either side also when provider and amount changed: the newest payment decides amount, day and provider, the other providers become aliases. "Läuft jetzt woanders" beside "Keine Zahlung mehr" opens the choice. A merge can be taken back (migration 063).
- **Tried in a real browser (375 and 1440 px):** the hint, the window with its choice, the merge and "Zurück" (`flows/merge-contracts.flow`).
- **Limits:** the window takes one other contract at a time; what was merged before this version cannot be taken back.
- **Not checked:** real data, a contract with a loan, a real phone, an entry of the choice pressed by the runner (it cannot).

## Where it stands (2026-12-24, dev, v1.0.5-dev.61)

- **Matched to the accepted drafts and compared by picture (375 and 1440 px, light):** Konten, one account, one bank, Verträge, one contract, a new contract, Buchungen, one booking, the filter of Buchungen, Kategorien, Budgets, one budget, Sparziele. A form for something new opens as a window over its list.
- **Contracts read real data better** (ARCHITECTURE 14.2): the due day follows the last payments, a contract whose payments stopped is in no figure, one that goes on under another name is asked about, an answer to a price can be taken back, a term renews by its own months (migration 061).
- **New:** a sign for each savings goal (migration 062), "Beide behalten" for two categories, the filters "Verträge" and "Ohne Umbuchungen".
- **Base 2.0.1-dev.97:** the database runs without JIT for the pages again, and no page waits for the service worker.
- **Flows in a real browser (375 and 1440 px):** the contracts with filter and "Undo", a day pressed in the windows of a contract, a cancellation and a budget, a cancellation taken back, a changed booking, an account out of the sum.
- **Differs from the drafts:** no full IBAN and so no key to copy it, no line about the debit of a credit card, no receipts, the dialog "Neue Buchung", Prognose, Analyse and the start page are as before.
- **Not checked:** real data, a real phone, the tabs "Details" and "Abruf" of an account by picture, restore of a kept pair of categories.

## Where it stands (2026-12-24, dev, v1.0.5-dev.60)

- **Built and compared with the accepted drafts by picture (375, 1440, 2560 px, light and dark):** Verträge (draft "A Reihen": what needs an answer, the list in groups with search and filters in the address, the fixed costs month by month) and one contract (cancelling with its last day, the price over time, the payments of the year).
- **Under it** (ARCHITECTURE 14.2, 14.12; DECISIONS of 2026-12-24): hints are answered as done or ignored and come back only for a new reason; payments are missing only on accounts that were read; rhythms, prices, shared payments and deadlines are read stricter. Migration 060, export format version 4.
- **Differs from the drafts:** "Löschen" of a contract is behind the dots; an answer to a price has no "Zurück"; the dialog of a new contract is the old one.
- **Not checked:** real data, a real phone, filtering in place by hand, the filter sheet of a phone by picture.

## Where it stands (2026-12-24, dev, v1.0.5-dev.59)

- **Built and compared with the accepted draft by picture (375, 1440, 2560 px, light and dark):** Sparziele with the course of each goal. Migration 059 keeps a step whenever the saved figure of a goal really changes (`savings_goal_steps`, `GoalSteps`); a goal that was there starts with the one figure known. The band says what is free on the savings accounts. Export format version 3.
- **Differs from the draft:** every goal wears the same sign, because a goal has no icon of its own.
- **Fixed:** Prognose ran out of time right after a large import (a join walked all bookings for each row while the server had no statistics; four reads changed). Kategorien says which part of a category a budget counts and shows as many bookings without a category as fit beside the groups.
- **Not checked:** several currencies by picture, the tips of the charts, a real phone.

## Where it stands (2026-12-24, dev, v1.0.5-dev.58)

- **Fixed:** Kategorien with a budget that is over (its text had gone with the old Budgets page); a test now looks for every text a page asks for by name, and `AllPagesTests` opens every page of the walkthrough with its sample rows.
- **Built:** base 2.0.1-dev.89; a bare bank code such as `PMNT` is no purpose; Buchungen share a very wide row evenly; the bar of a phone names every main page.
- **Looked at with the new base (375 and 1440 px):** Konten, Buchungen, Analyse, Budgets, one budget, Prognose, Start, Bankverbindungen. **Not checked:** the other pages, a real phone.

## Where it stands (2026-12-24, dev, v1.0.5-dev.57)

- **Built:** every tool says whether it gives something to the outside (`GoesOut`; true for `fetch_merchant_picture`, `save_legal` and `reset_legal`) and whether its answer holds text of others (`ForeignText`); `ToolOutsideTests` keeps the list complete.
- **Not checked:** the tools through the real tool door.

## Where it stands (2026-12-24, dev, v1.0.5-dev.56)

- **Built and compared with the accepted drafts by picture (375, 1440, 2560 px):** Budgets (what is left of all, a row per budget with its last months), one budget (spending against an even course, the bookings it counts, last months, where) and Sparziele (a card per goal, under them the savings accounts).
- **A rule of its own:** a goal is "im Plan" when what is saved is at or above an even line from the day it was made to its due day (`SavingsGoals.Behind`).
- **Differs from the drafts:** a goal shows no course of its own, because the app keeps no history of a goal and ties no money to one; "Auf dem Tagesgeld frei" is missing for the same reason; "Löschen" of a budget is behind the three dots.
- **Not checked:** shared budgets, weekly budgets, several currencies, the empty states, the dialogs by picture, English, a real phone.

## Where it stands (2026-12-24, dev, v1.0.5-dev.55)

- **Built and compared with the accepted drafts by picture (375, 1440, 2560 px):** Analyse (`AnalysisService.LookAsync`: the figures, twelve months, categories, largest bookings and what differs from one scan) and Kategorien (the month and the budget of every group, bookings without a category with a suggestion, archived ones at the end).
- **Differs from the drafts:** "Exportieren" offers the tax year and the export of all data, there is no file of one span; "Anders als sonst" compares with the time before, not with an average; "Beide behalten" is missing (nothing could remember it yet).
- **Not checked:** the finger on the chart, the dialogs Zeitraum and Exportieren by picture, a real phone.

## Where it stands (2026-12-24, dev, v1.0.5-dev.54)

- **Built and compared with the accepted drafts by picture (375, 1440, 2560 px, light):** Buchungen (a card per day, planned days flat above the line "Geplant") and one booking (large head, six facts, note on the page, budget, months and latest bookings); the whole overview of a merchant or contract is `/bookings/{id}/overview`.
- **Differs from the drafts:** "Heute" carries no date (a label of the base); no receipt card, because no receipts are connected.
- **Not checked:** the note saving itself in a real browser, a real phone, dark.

## Where it stands (2026-12-24, branch `feat/bank-logos`, pull request against `dev`)

- **Built:** the plate of a known bank shows the bank's own picture, fetched by the runner from the fixed addresses in `BankLook` and kept in `bank_pictures` (migration 058, ARCHITECTURE 13.7). No logo is in the repository.
- **Tested:** build here; the tests run on GitHub with the pull request (`BankPictureTests`).
- **Not checked:** no real website was ever asked (which banks give a usable icon at the fixed paths is unknown, and whether each website in the table is the right one); the plate with a picture was not looked at in a browser (375 px, wide, dark, the filter tile).

## Where it stands (2026-12-24, dev, v1.0.5-dev.53)

- **On dev:** the pages of pull requests 84 and 90 (Buchungen, one booking, Planung, Analyse, Kategorien, Konten, one account, one bank, the filter, Prognose) on base 2.0.1-dev.87, with migration 057. Build and tests green on GitHub.
- **Compared with the accepted drafts by picture:** Konten, one account, one bank, the filter (375, 1440, 2560 px, light; Konten dark). One colour and sign per bank (`BankLook`, colours in AccountCards.css).
- **Differs from the drafts, for the next round:** real logos of the banks (never in this repository: fetched while running, like the picture of a merchant), the head of a bank on a phone, the red key filled.
- **Not checked by picture:** Buchungen, one booking, Planung, Analyse, Kategorien against their drafts; a real phone. The page Verträge follows when its draft is accepted.

## Where it stands (2026-12-23, branch `feat/look-accounts`, pull request 90 against `feat/look-pages`)

- **Built in the accepted look, one commit each:** Konten, one account (`/accounts/{id}/details`), one bank (`/accounts/banks/{id}`), Prognose, the filter of Buchungen. What each page shows is in PAGES.md; migration 057 adds `accounts.in_sum`.
- **Decided on the way:** the lowest day of the forecast always counts from tomorrow; an account counts in the past before its first day with its opening amount; a collection or a contract is no longer chosen in the filter (links with one still work); an amount in the filter is meant without its sign.
- **What the base lacks (nothing changed there):** a place for a figure in the head of `DialogCard`; `Capsule` and `ToolbarFilter` cannot mark their links as dialog links (the pages' scripts do it); the frame finds a toolbar for the phone's top bar only as a direct child of the page, not inside `ListSpec` (Buchungen adds it itself); a part for shares in a bar; `row.wrap` cannot keep an amount and a key on one line; `DialogHost` loads the old address again after a post; the key of an autosave form without script always reads "Speichern".
- **The ui guard is red** because these pages have CSS of their own; it was red on `feat/look-pages` before.
- **An unsteady test, older than this branch:** `ExportTests.A_client_that_leaves_in_the_middle_of_the_download…` fails about one run in six when its whole class runs (on 8d1297d as well): one connection still counts as idle in a read-only transaction.
- **Not checked:** real banks and real accounts, a real phone (only Chromium in the size of one), Safari and Firefox.

## Where it stands (2026-12-21)

- **dev = 523f616:** base is the tag v2.0.1-dev.67 (07e9b64b, lifted by the night tag; build and test on dev green). The last dev pre-release is v1.0.5-dev.44 (ac8ba41, image on ghcr). base/VERSION on dev names a real base tag; a work branch may sync a base branch, but it merges into dev only once base has tagged what it uses.
- **Waiting on base:** branch `css-w2` (CSS waves 2 and 3 plus the new base parts Money, DayEndAmount, Badge text, QuietMark, WidgetGrid, MoreLink, DayLead, DayList Dense, FoldCard/LinkButton/Card Data) runs on base branch `feat/finance-parts` (untagged dev.68). It goes into dev after base merges that batch and tags it.
- **Not checked:** the "Mehr" load-in on Konten with more accounts than one page (the seed has six); dark pictures of the wave 2/3 pages.

## Where it stands (2026-12-14, v1.0.0 released)

- **v1.0.0 is released** (main = dev = 3a52119, tag v1.0.0, GitHub Release, image `ghcr.io/juloc/finance:1.0.0`), with the owner's yes (2026-12-13 here, and the release round of 2026-12-14 through the coordinator). Before the tag every page was walked at 375/820/1440 px, light and dark: no error; the /tax bar that was cut off is fixed (5f2f0c2). Installed from the store on the home server on 2026-12-14: one stack, healthy, 70 migrations; the address finance points to finance:8080 behind Caddy (the old redirect on that name was removed, the owner's choice), trusted proxy is Caddy's proxy network, time zone Europe/Berlin. A first try left an empty database that blocked the next install (`db_exists`); it was removed by hand.
- **Installs and deploys run only through the coordinator chat** (from 2026-12-14). This chat builds and releases; it does not install, reinstall or change stacks on the server.
- In it: the whole 1.0 round (see CHANGELOG 1.0.0), ORDNEN-6 and AI-3 (the owner's decisions of 2026-12-14), the rebuilt sharing probes, the fast /tax.
- **Looks for later (not broken):** the hint chips on Start are wider than a phone (569 px, they scroll sideways); the floating bar on wide shows a "⋮" next to the round button; buttons of many dialogs have no icon; the budget page jumps while loading (shift 0.08) and its rows part makes 4 trips (budget 3); the walkthrough seed shows category groups twice.
- **Next:** build in base `FileAnswer` cache headers/ETag/304 and `FoldCard` continued head and hooks (BASE-SWITCH 3, 9), then switch 10 and 11 to base dev.9 (JobPanel, CategoryPicker, MarkChoice); ORDNEN-10 and 15 (search in the merchant dialog); the review sections AB and "today in the person's zone" (AI-10).
- **Not checked:** a full walk of the installed app on the server (only the Start page was opened); AI-3 through a real token on `/api/mcp/v1`; the tax plans on a database with statistics.

## Where it stands

- **In `dev` (31b06f9 at the hand-over of 2026-12-05, pushed; base sync to 2.0.0-dev.3 since):** the move to base 1.0 has M0 to M5 and **M6a Vermögen** (net worth and history, assets, loans, rates as server pages; 20 endpoints are services) done, plus the 22 fixes of the light reviews of M2 to M5, the sync to base dev (black accent, base kit parts, `PageResult.RedirectOut` for the bank's authorization address with `BankUrls.AuthHosts`, `BounceCrossSite = true` on the bank callback, `[Tool]`/`[NoTool]` on all 125 services with `Texts/tools.en.txt`). Full suite on M6a: 1 346 of 1 347; the one failure is the flaky FinTS test below. State per step: [MOVE-1.0.md](MOVE-1.0.md).
- The 0.x phases are all built and reviewed: A (import, milestone 1), B (banks: Enable Banking and FinTS), C (categories, rules, merchants, collections, transfers), D (contracts, budgets, the expected future), E (rates, net worth, depot, loans), F (analysis, forecast, hints, start), G (sharing a single account), H (export and restore), J (taxes), plus the feedback rule (jobs and progress). Every independent review (A2, B, C4, D4, E5, F4, G6, H4, J4) is worked off; the tables are in the history file and the designs in ARCHITECTURE.md.
- No unfinished slice: every slice is merged into `dev`. `migrate-1.0` is merged (keep for reference); `wip-m4-stash` is an old stash, all pushed (delete later); `fix-forecast-test` (remote only) is old.
- Scope: [SCOPE.md](SCOPE.md) (agreed 2026-11-27); design: [ARCHITECTURE.md](ARCHITECTURE.md); pages: [PAGES.md](PAGES.md); owner's answers (nine, 2026-12-04): [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md).

## Next step, in order

1. Run the walkthrough of M6a once (the pages of M6a were never looked at in a browser; on Debian the script should run as is).
2. **M6b depot** is built on branch `m6b-depot-2` (not merged): services, the depot cards on `/wealth`, trade and price pages, the FinTS test counts its own PIN. Not looked at in a browser.
3. M6c Analyse and Steuern (14 endpoints), then M7 Teilen (10) with the Start editor and the hints, from `docs/drafts/finanzen-m6-m7.html` with the first option of each open choice. The PC view must feel like a desktop program (dense tables, list and detail side by side), the phone stays compact; look at both at the end of a phase.
4. M8 full check (suite, walkthrough, `dev/measure.sh`), then phase I (capabilities, AI suggestions and the tools the AI app asks for: bookings, summary, budgets, savings goals, off until the person turns them on and then answering "turned off" rather than empty rows, answers not kept, the base's tool names; no coach of its own, DECISIONS 2026-12-12, inbox and hub push, hub card), the test copy with the owner's export; 1.0 only with the owner's yes.
- `/wealth` declares 30 trips as a stopgap until M6b/M7 move the reads of accounts, bookings and the depot onto the request's connection (the net worth reads are `Op.Execute` wrappers until then).

## How to start, test, publish

- Run: `docker compose up -d --build`. Tests: `scripts/test.sh` (throwaway PostgreSQL unless `FINANCE_TEST_DB` is set; CI runs it against PostgreSQL 18). Before a push `base/tools/check.sh`. Drift: `scripts/check-app.sh .`. Smoke scripts in `dev/` (`smoke.sh`, `smoke-assign.sh`, `smoke-bank.sh`, `smoke-plan.sh`, `smoke-wealth.sh`, `smoke-tax.sh`, `smoke-share.sh`, `smoke-export.sh`, `smoke-analysis.sh`) run on a throwaway stack; `dev/measure.sh` measures the fixed targets of ARCHITECTURE 9.
- Working rules: slices straight to 1.0 on `dev`, no releases without the owner's yes; before each slice look at the weekly usage and start nothing new at 95 % or more; Opus plans and reviews, Sonnet builds (high effort for bank access, keys and money logic); the full suite per finished slice, then merge into `dev`; one walkthrough per merged slice. Releases, the repository, the image, the deployment and anything real (FullWorth's database, the banks, the server) are the orchestrator's and need the owner's yes.
- Windows notes: builds and tests through the heavy-job wrapper (at most two heavy jobs, CPU under 70 %); `.gitignore` says `/data/` (not `data/`); `.gitattributes` keeps `eol=lf` and the PC's `core.autocrlf=true` breaks bash scripts; commit with `-c user.name=Juloc -c user.email=<the GitHub noreply address>` (the PC's global address is private); walkthroughs need `WALK_CHROME` (or base dev's script, which finds Chrome or Edge); tests that print numbers use the invariant culture, RSA keys over the limit need `MaxKeyBits + 64` on CNG.

## Known deviations and open points

- **Check.sh findings written down, not fixed:** OPS-02, `docker-compose.yml` starts PostgreSQL with `-c jit=off` (measured, ARCHITECTURE 16.10: the start page is 300 ms with it; the rule wants the start command in the image, i.e. an image of our own for the database), open with the lead. DOC-04, the README has no screenshots yet (they come with the first release).
- **Open lows:** `500 /api/live/jobs` on the export-job page (walkthrough); the import's peak memory 263 to 275 MB against the target of 256 (cause not found, not the upload buffer); `SharedPlanning` reads shared budgets and contracts one by one; the booking link page has a fixed error text; the future of Buchungen shows the nearest 40 rows (no year-by-year loading); base's wide desktop layout is not on the base copy yet; the base copy should be synced to base dev (fixed walkthrough disk check).
- **Idle targets:** idle CPU and idle memory failed the fixed targets in the first measurement because of the base's health check (reported to the base); the later run gave 0.087 % CPU and 21 MB.
- **Stopgaps:** `wealth-chart.js` (a line chart with gaps; the base chief chat was asked); the small line on Start leaves a gap week out because `spark()` cannot show one; Belege's receipts are `IReceiptLookup`/`NoReceipts` until phase I; the provisional bank callback page `wwwroot/bank/callback.html`.
- **AI tools (2026-12-12):** the savings-goal and summary tools are not marked "not kept" (the base copy has no `Transient` mark yet); the per-app tool switch is the base's (`AiToolsOffByDefault`, `/settings/ai-tools`, base 2.0.1-dev.4); the own gate is removed (ARCHITECTURE 21).
- **Seen, not ours (base parts):** the flow steps of Import run past the right edge at 387 px; the range tabs of Vermögen are cut in the narrow card at 1280 px.

## Not verified

- Everything against the real world: the real Enable Banking provider (numbers and shapes marked [unconfirmed]: page size and order, `date_from`, `Retry-After`, `maximum_consent_validity`, balance types), a real bank, real FinTS (product id, endpoint, TAN flow, segment versions, a real depot report; FinTS has no fake in Docker, so its TAN and approval pages are held by tests only), the live ECB and price sources, real exports of real banks and of Finanzguru (invented fixtures only), the logo fetch against a real website and real DNS rebinding.
- The pages of M6a and of the restore and rollback pages in a browser; the rule, category, merge and split dialogs, "Logo holen" and the photo upload clicked through; the tax pages at exactly 375 px (the pane is 387 px) and in dark; the browser's print dialog to PDF; screen readers; the second factor typed in a browser (tests and smokes pass it).
- A year of 100 000 bookings analysed for tax (cap of 20 000 cases is a number, not a measurement); the forecast over real bank data; budgets over several currencies by rates; the future for a person with several currencies; two people uploading big files at once; how long `IdleTrim` takes to give memory back; files of other formats at 100 000 rows; the 60 s limit of the fresh proof against a real browser's clock skew; a restore of a file from another installation; a restore of a tax case for a booking missing on the target (shared code refuses it, no tax-specific test); the runner watched running in the Docker stack (tests drive it with a stepping clock); the "endet in n Tagen" warning; the AI for the tax sorter (not built, as designed).

## For the security review

Reviews A2, B, C4, D4, E5, F4, G6, H4 and J4 are worked off (tables in the history file). Pointers for the next review: the guard and composite owner keys of every table (`import_effects`, shares, tax), secrets bound to their row (`RowSecret`, `IbanToken`, `ContentMac`: never change `FinTsKeys` material), the bank step-up (`bank.key`), outbound calls only through the guarded handler (provider address rules in production, `BoundedBody`), the ZIP guard of uploads and restores, the share resolver `Access`/`Narrowing` and the `shared_*` views, the audit without amounts, the exports behind the second factor and rate limits. Names of real banks are public facts kept in code, not in docs (DECISIONS.md).

## Open questions for the owner

- None. The nine answers of 2026-12-04 are in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md). Decision still to come: commit author and bank names in the public repository (ARCHITECTURE open point; the history was rewritten once on 2026-11-27 so all commits use the GitHub noreply address).

Older history: [docs/history/STATE-until-2026-12-07.md](history/STATE-until-2026-12-07.md)
