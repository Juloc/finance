# State: where Finanzen stands (hand-over page)

Every session updates this page at the end of its work: what was built, what was tested, and **Not checked:** spelled out. Short on purpose; the full log up to 2026-12-07 (every phase, every review table, every measurement) is in the history file at the end.

## Paused (2026-12-12, the owner's decision: focus on JulOS and the main apps)

Pick up here. Nothing half-done is left in a working tree.
- **Branch `finance-chief`** (pushed, not merged into `dev`): base 2.0.0-dev.68 is already on `dev` with 0.1.0-dev.2. On top: the store install block on the shared PostgreSQL (`"database": true`, `BASE_DB: ${DB_CONNECTION}`, networks default + proxy + db-apps; the owner's decision of 2026-12-11, confirmed by the docker app), ARCHITECTURE 19 on CONTRACT §4 (`person=` filter, `person` on every row, shared bookings only with `person=`, the owner's decision via Belege), the planned capability `utilities.payments` of home-utilities, the plan `docs/plans/START-B.md`.
- **Branch `start-b`** (pushed): the start page B "Banking" (the owner chose it from two drafts on 2026-12-11). Built: `ReadStart`, `StartPage` and its parts, hint links on 1.0 paths, `StartPageTests`, seed rows relative to today, the docs. **Not yet run:** the `[Budget]` measurement (the values are a guess), the full test suite, the walkthrough, and the chief's own look at 375 and 1440 px, light and dark. Do these, then merge `start-b` into `finance-chief`, `finance-chief` into `dev`, and tag `v0.1.0-dev.3`.
- **Then:** tell the docker-app chat to rebuild the live catalog. The owner installs with one click (Finanzen is not installed on the server yet). Check the server: health, sign-in through the hub, the window in the JulOS desk.
- **The owner's order of work after that** (form of 2026-12-11): Buchungen (today at the top, the future folded; a dense table on the PC), the small faults (forecast figures overlap, Vermögen too wide on the phone, the account group head, an icon on every button: 600 walkthrough faults of KIT), then the missing parts (Depot, Analyse, Steuern, Teilen). The first real bank comes after Start and Buchungen; the owner types its access himself.
- **Belege and Gehalt** have their own chief chats (started from this chat on 2026-12-11). **FullWorth** goes off once Finanzen, Belege and Gehalt run and Finanzen shows the bank's balance on every account; the switch-off itself needs the owner's yes that day.

## Where it stands (2026-12-13, 17:15, stop until midnight)

- `int-1` (pushed) = `dev` plus Start B, Buchungen, the small faults, savings goals, on base 2.0.1-dev.4 (19:30): the AI tool switch is the base's now (`AiToolsOffByDefault`, `/settings/ai-tools`), Finance's own gate is gone. Builds with 0 errors; its full check has not run.
- Local branches from `int-1`, each in `.claude/worktrees/<name>`, none compiled green yet, none pushed: `m6b-depot-2` (Depot, build fixed to tests red), `m7a-2` (Teilen, build red then fixed), `m6c-2` (Analyse and Steuern, not compiled), `m7b-2` (Start editor and hints, not compiled), `fix-banks`, `fix-import`, `fix-plan` (confirmed review findings, not compiled).
- Branch `reviews-2026-12-13` (pushed): six area reviews, their verification and `docs/reviews/2026-12-13-FIXES.md`; `docs/BASE-SWITCH.md` plans the switch of every stopgap to its base part.
- Next: one quick check per branch through devq, fix to green, read each diff, merge into `int-1` (expect overlaps in Pages/Plan, Forecast, RulePages, CollectionPages between fix-import and fix-plan), then the accounts and Ordnen fixes (they wait for M7a), the "today in the person's zone" slice, the end of the move, one full check, pictures to the owner, then `dev`.
- Owner questions (sent to the coordinator): the depot and Teilen look questions, and whether a shared account reaches the guest's AI while the owner's switch is off.

## Where it stands

- **In `dev` (31b06f9 at the hand-over of 2026-12-05, pushed; base sync to 2.0.0-dev.3 since):** the move to base 1.0 has M0 to M5 and **M6a Vermögen** (net worth and history, assets, loans, rates as server pages; 20 endpoints are services) done, plus the 22 fixes of the light reviews of M2 to M5, the sync to base dev (black accent, base kit parts, `PageResult.RedirectOut` for the bank's authorization address with `BankUrls.AuthHosts`, `BounceCrossSite = true` on the bank callback, `[Tool]`/`[NoTool]` on all 125 services with `Texts/tools.en.txt`). Full suite on M6a: 1 346 of 1 347; the one failure is the flaky FinTS test below. State per step: [MOVE-1.0.md](MOVE-1.0.md).
- The 0.x phases are all built and reviewed: A (import, milestone 1), B (banks: Enable Banking and FinTS), C (categories, rules, merchants, collections, transfers), D (contracts, budgets, the expected future), E (rates, net worth, depot, loans), F (analysis, forecast, hints, start), G (sharing a single account), H (export and restore), J (taxes), plus the feedback rule (jobs and progress). Every independent review (A2, B, C4, D4, E5, F4, G6, H4, J4) is worked off; the tables are in the history file and the designs in ARCHITECTURE.md.
- No unfinished slice: every slice is merged into `dev`. `migrate-1.0` is merged (keep for reference); `wip-m4-stash` is an old stash, all pushed (delete later); `fix-forecast-test` (remote only) is old.
- Scope: [SCOPE.md](SCOPE.md) (agreed 2026-11-27); design: [ARCHITECTURE.md](ARCHITECTURE.md); pages: [PAGES.md](PAGES.md); owner's answers (nine, 2026-12-04): [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md).

## Next step, in order

1. Run the walkthrough of M6a once (the pages of M6a were never looked at in a browser; on Debian the script should run as is).
2. **M6b depot** (15 endpoints). In the same slice give `FinTsFlowTests.One_FinTS_bank_to_a_person` its own PIN and login like the PIN tests, so it counts only its own requests (leftover reads of other tests on the shared `FakeFinTsBank` make it flaky); no retry.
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
