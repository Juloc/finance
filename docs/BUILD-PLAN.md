# Build plan: everything that can be built before the next pages (owner, 2026-11-28)

The owner: "plan as far as you can, a Sonnet 5.5 builds it all; with questions and faults it turns to the project chat, the project chat turns to me; build as much as possible, then we look at the next pages." This file is the order of work, who does what, and when a step counts as done. The specification stays where it is: [SCOPE.md](SCOPE.md) (what), [ARCHITECTURE.md](ARCHITECTURE.md) (how), [PAGES.md](PAGES.md) (looks), the old inventory (git history) (what FullWorth knew).

## How it is built

- **Who:**
  - **Builder:** an agent on Sonnet 5.5. It builds one step at a time, and each step ends in one bundled commit on `main`, unpushed, and a report of at most 15 lines.
  - **Project chat:** reads every report and the diff, then pushes or sends the step back with what to fix. It answers the builder's questions. Only what needs the owner goes to him, collected in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md).
  - **Reviewer:** an independent agent at the end of every phase. It gets the code and the rules, not the builder's report.
- **Design before code** (SCOPE, "How we work here"):
  - Every phase starts with its section in ARCHITECTURE.md: the data in plain SQL, the rules, and what is taken from FullWorth.
  - The source for that section is the FullWorth concept issue of the topic (`gh issue view <n> -R Juloc/FullWorth`, including its comments) and the inventory.
  - The project chat reads the section before the phase is built.
  - Where the concept issue leaves a question of taste or of money open, the builder writes down a proposal and asks. It does not decide silently.
- **No pages without the owner.** Pages of a later milestone are designed with the owner first (PAGES.md). This plan builds the server, the data, the rules, the tests and the dev tools of those milestones. Their pages wait for "Seiten anschauen" after this plan.
- **Parts of the look come from the base** (CODE-07). A missing one is asked for at the base's chief chat, never built here.
- **Every step, without exception:**
  - the Release build has 0 errors and 0 warnings;
  - `scripts/test.sh` is green and leaves no container;
  - the smoke scripts of the phase are green;
  - STATE.md is updated, including "Not checked:";
  - only invented data, nothing private (SEC-06);
  - commits as `Juloc <25334456+Juloc@users.noreply.github.com>`, with no AI mention.
- **Something real** (a real bank, the owner's accounts or credentials, the server, a release) is never touched. Those steps belong to the owner and the switch (milestone 9).

## The owner's mandate of 2026-11-30 (replaces the waiting rules above where they differ)

The owner: "continue the whole finance plan, every feature, commit to main in feature chunks, do not stop until every feature is finished; save your questions in one file for later; do not wait for my approval; you may push and change workflows and actions; until Finanzen has every feature of our plan and of FullWorth's finance part, and is compatible with Belege, the hub, its AI and the other apps."

- **Pages are no longer held back.** The builder designs the pages of a phase itself and keeps to PAGES.md, the base's parts and the decided look (white cards on a soft shadow, black and white, round marks, no titles where the page speaks for itself, actions in the floating bar, the bar on top for long lists). Each design is written into PAGES.md, and its choices go into OWNER-QUESTIONS.md as "decided without the owner, to look at", so he can turn them later.
- **Questions never stop the build.** Each is answered with a proposal, built that way, and listed in OWNER-QUESTIONS.md.
- **Every phase ends pushed:** after the project chat's review and the independent review, with its findings fixed. Workflows and actions may be changed.
- **Missing parts of the look** are still asked for at the base. Until the base has them, Finanzen uses a marked stopgap and replaces it when the part arrives.

**Branch (the owner, 2026-11-30, C-04):** all work goes to `dev`; after each finished and reviewed phase a dev pre-release `v0.1.0-dev.N`; `main` only with the first release after phase K and the owner's yes in this chat.

**2026-12-01: the move to base 1.0 comes first** (the owner paused Finanzen on 2026-11-30 until the base was rebuilt; base 1.0.0 is out). The plan: [MOVE-1.0.md](MOVE-1.0.md). The order below continues after it.

## Order from 2026-11-30

| Phase | What |
|---|---|
| 0 | The base's newest release; the cleanup to-do below (Compose truly minimal, `docs/LESSONS.md`, actions pinned, Dependabot, names, the README kept); CI that runs the tests |
| B-pages | The pages of milestone 2: bank connections in Einstellungen (profile, connect, accounts, state, TAN, remove), refresh and state on Konten and in Buchungen, pending and "Bank meldet nicht mehr" in Buchungen |
| C | Categories, rules, merchants (logos, own pictures, spellings), collections, transfers, refunds, splits. Server and pages: Kategorien, Regeln, Händler, Sammlungen; the category in Buchungen and the booking's dialog |
| D | Contracts and subscriptions, budgets, the expected future in Buchungen. Server and pages |
| E | Rates, net worth and its history, manual assets, the depot (prices by ISIN from a free source), loans. Server and pages (Vermögen) |
| F | Analysis, the forecast, a start page (overview). Server and pages |
| G | Sharing single accounts (DATA-03 shares). Server and pages |
| H | Export and import of all data |
| I | The family: capabilities for Belege, Gehalt and the hub (`base/docs/CONTRACT.md` 4); AI through the hub (`base/docs/AI-CLIENT.md`): category suggestions and the coach; push notices and an inbox; the hub's start-page card |
| J | Taxes (FullWorth's tax assistant: annual overview, exports), as the last feature |
| K | First release: screenshots by script against the fake bank, README, CHANGELOG, a GitHub Release |

Every phase: design → build in chunks (one commit each) → the independent review → fixes → push.

### The base's version plan for Finanzen's wishes (the base chief, 2026-11-30)

Every marked stopgap stays until its version is tagged; the base chief says when.

- **0.5.0:** HubAi and the key store (`base/docs/AI-CLIENT.md`). Phase I's AI waits for it.
- **0.5.1 (the look):** the category picker (from `assign.js`' `pickCategory`), a "Heute" slot in `toolbar()` that costs no height, `dayList` reading the toolbar's sticky offset, numbered steps in dialogs, a menu item current for other paths, a menu badge, a side panel (the coach), a conditional `capsule()` entry, a period switcher.
- **0.5.2:** `chart()` with lines, grouped and stacked bars (negative too), gaps for null, a dashed future part, a band, a zero line and a tooltip with an own format; then `wealth-chart.js` goes.
- **0.6.0 (server):** a person directory for the share dialog, a step-up for one fresh operation (export), `ctx.HubSub` and finding a person by `sub`.
- **Waiting for JulOS:** notify with an outbox; the capabilities store (pair keys, `base/docs/capabilities/`, hub state fields).
- **Capabilities rule (the owner's, confirmed in chat 2026-11-30; every person sees only their own linked data, see OWNER-QUESTIONS "Answered"):** a pair key opens all data of the two linked apps; no per-person header and no per-person consent. This replaces 19.2's `X-Person` + `capability_consents`. The base's answer (CONTRACT 4, next base release): a person is **only a filter**, the query parameter `person=<hub sub>` (without it every person's rows), every returned row carries `person` (the owner's hub `sub`, null for a local-only account), and "the filter is never the protection". Phase I builds the capabilities **last**, on that contract, and keeps two limits of Finanzen's own: never a share's data, and the narrow field lists of 19.2. Asked of the owner too (OWNER-QUESTIONS, phase I), because it came through another chat (C-04/C-05).

## Phase A: finish milestone 1

| Step | What | Done when |
|---|---|---|
| A1 = 1f (part 1) | `dev/measure.sh` with the targets of ARCHITECTURE 9: idle CPU, memory, PostgreSQL, an import of 100 000 Finanzguru rows, the first page of 100 000 bookings. It reads `/proc`, prints PASS or FAIL per target, runs against the stack in Docker, and cleans up after itself | all PASS, or each FAIL written down with its cause and fixed |
| A2 = 1f (part 2) | Independent security review of milestone 1: the guard, isolation, composite keys, uploads (size, ZIP, XML), secrets bound to their row, audit without amounts, error texts without data | its findings are worked off, with a table in STATE.md as Caddy does it |
| A3 = 1e | The pages Konten, Buchungen, Import and Einstellungen as PAGES.md decides. The drafts (throw-away, outside the repo) are the picture: the project chat's scratch folder (ask the project chat for the drafts) (`drafts.js`, `draft.css`); it is re-created from PAGES.md if the folder is gone | **only once the base has tagged v0.4.5** (timeline list, choosing several, container columns, round avatar). Done when looked at at 375 px and wide, light and dark, and the owner has seen it |

## Phase B: milestone 2, bank connections (server, dev, tests)

The design is ARCHITECTURE 6 and 1.2 (written in B0), from FullWorth #210 (which holds no answers) and `inventory/bank-and-import.md`. B2 and the old B3 of the first plan were cut into smaller steps, and the fake moved before the sync, so every later step can be proven against it.

| Step | What | Done when |
|---|---|---|
| B0 | **Done.** ARCHITECTURE 6 and 1.2: the tables in SQL, the runner, the settings with their limits, the connect flow, the sync, pending and successors, FinTS, the fake | read by the project chat |
| B1 | `009_jobs.sql`; the runner (6.3): one `BackgroundService`, the advisory lock, `job_state`, `TimeProvider`, the signals `runner.job_failed` and `bank.failing`; the settings rules of 6.4 (all of them, with their clamps); first job: expire import plans | two runners and one works; a failing job does not stop the next; the clock moves a week in a test; every setting refuses a value outside its rule |
| B2 | `010_banks.sql`; the profile (PEM, verify, password step-up); the Enable Banking client (JWT, pace, retries, no retry on 429, error classes, PSU rule, target rule); the connect flow with the callback page, the hashed single-use state, `finish`, the choice of accounts; audit | the pure and handler-fake tests of 6.2 and 6.1 pass; no secret in an answer or a log |
| B3 | The fake Enable Banking (6.10) and its Compose override; `dev/smoke-bank.sh` for connect, choose, renew | the script connects, chooses and ends in `active` against the fake, from a fresh stack |
| B4 | `011_bank_sync.sql`; the sync (6.5): keys, window, paging, updates that touch no owner field, key upgrade; the complete-sync rule; supersession (port with tests); `booking_successors` and the changed delete and rollback; balances; the sync as runner job and as manual refresh; consent end, rest and renewal; the smoke completed | the second sync changes nothing; a pending row books, vanishes, a 429 rests, a consent ends and a renewal keeps the accounts |
| B5 | `012_bank_reports.sql`; FinTS (6.9): the port with its 85 tests, `TimeProvider`, the key pinned by a test, the TAN machine and its routes, cash and depot, MT535 kept raw | the ported tests pass; the TAN states are tested with a capturing transport; nothing real was called |
| B6 | Security review of phase B (callback, state, secrets, outbound calls, rate limits, the runner as another person's data) and fixes | its findings worked off, with a table in STATE.md |

## Phase C: milestone 3, categories, rules, merchants, collections

The design comes from FullWorth #197, #196 and #218 and `inventory/data-and-rules.md` 2.4 and 2.6.

| Step | What |
|---|---|
| C0 | Design: categories with stable dotted keys, seeded once per person (a deleted one never returns); rules (merchant, text, IBAN token, amount, MCC; priority; stop); the precedence (person's rule > learned > manual stays > built-in); merchants with spellings (aliases) and the proposal of similar ones; collections (a second assignment, never summed across) |
| C1 | Categories and the rules engine (port of the precedence and the matching with tests); recategorising on demand; a booking's manual category is never overwritten |
| C2 | Merchants: normalisation, spellings, proposals; the picture: "Logo holen" from the merchant's website and the upload, with the limits of DECISIONS.md (https only, no private addresses, redirects checked, PNG/JPEG/WebP, 256 KB, 1024 × 1024, no SVG, served by the app itself) |
| C3 | Collections; transfers between own accounts (detection and learned transfer rules, ported); refunds linked to their booking; split lines editable |
| C4 | Security review of phase C (above all the logo fetch) and fixes |

## Phase D: milestone 4, contracts and budgets

The design comes from FullWorth #200 and #199 and `inventory/data-and-rules.md` 2.8.

| Step | What |
|---|---|
| D0 | Design: contracts (cycle, amount, next due day, notice period, price changes, counts as a fixed cost) and their detection; budgets (category scope, period and cycle, carry-over modes, what counts) |
| D1 | Contract detection (port of the cycle and confidence rules) as proposals the person confirms; contracts by hand; merging |
| D2 | Budgets with cycles and carry-over (port of the calculator with tests); "what is left" per period |
| D3 | The expected payments of contracts and the rest of budgets as rows of the future that Buchungen shows, replaced by the real booking when it comes (ARCHITECTURE 3.2, PAGES.md) |
| D4 | Review and fixes |

## Phase E: milestone 5, rates, wealth, depot, loans

The design comes from FullWorth #205, #204 and #201 and `inventory/data-and-rules.md` 2.1, 2.9 and 2.10.

| Step | What |
|---|---|
| E0 | Design: `fx_rates`, the fetch by the runner (ECB through Frankfurter, deep backfill once); `Fx.Convert` and `Sum` with "incomplete"; the net-worth history (measured days kept, back-cast in between); manual assets; the depot as a ledger of trades and position snapshots (MT535 from B4); loans with a repayment plan |
| E1 | Rates and conversion with the money rules' tests (a missing rate is never 1:1 and never 0; the past at its own day's rate) |
| E2 | Net worth today and as a history over all accounts, manual assets and loans; incomplete when a rate is missing |
| E3 | The depot (securities, trades, positions derived, snapshots, prices; **the source of prices is an owner question**); loans with the repayment plan (port) |
| E4 | Review and fixes |

## Phase F: milestone 6, analysis and forecast (server)

The design comes from FullWorth #209 and #223 (forecast, with the owner's open questions).

| Step | What |
|---|---|
| F0 | Design: the sums (by category, merchant, month; spending = expenses − refunds; transfers and ignored ones never count); the forecast as a day series from today's balance, the expected payments (D3) and the usual income |
| F1 | The sums with tests against the money rules |
| F2 | The forecast series, endless in steps of a year, as the future of Buchungen and for a forecast page later |
| F3 | Review and fixes |

## Phase G: milestone 8, sharing (server)

Built on DATA-03 and SEC-03 of base 0.4.1 and ARCHITECTURE 7.

| Step | What |
|---|---|
| G1 | `account_shares` (without a copied owner); reading through a share, as one view per kind of row; changing within Finanzen's narrowing (book, split, categorise, note; no import, rollback, bank, delete, share); budgets and contracts with *partial access*; tests in both directions on every endpoint |
| G2 | Review and fixes |

## Phase H: milestone 10, export of all data

ARCHITECTURE 11: one file (JSON in a ZIP, with a version), no secrets, written with the second factor and audited; read in again through the same ingest path, dry run first, idempotent. Then a review.

## Not part of this plan

- **Milestone 7:** AI through JulOS and push through the base. They wait for JulOS and the base; ask them when phase F is done.
- **Milestone 9:** the switch, with the owner, on the real installation.
- **Every page after milestone 1:** designed with the owner after this plan ("Seiten anschauen").
- **Taxes:** after the switch.

## Cleanup to-do (owner, 2026-11-29, passed on by the base's chief)

Written down now, built only when the owner says go (two chats build at once).

**For every project:**
- **README rules DOC-01 to DOC-05** (`base/docs/RULES.md`):
  - The README is the product page, in English and in the user's words.
  - Screenshots use made-up data, live in `docs/screenshots/` and are made by a script (example: `calendar/dev/screenshots.sh`).
  - Work notes go to `docs/`.
  - Every release reads the README again, renews the screenshots when something visible changed, and becomes a GitHub Release with notes for users from `CHANGELOG.md`.
- **Commits** only as `Juloc <25334456+Juloc@users.noreply.github.com>`.
- **Nothing private anywhere:** use example.com and 192.0.2.x.
- **Actions** are pinned by hash. **Dependabot** runs monthly, with one grouped PR per kind.
- **Since base 0.4.12:**
  - The Compose file is truly minimal: the app has no `environment`, the db only `POSTGRES_PASSWORD`. An existing database keeps `BASE_DB`, `TZ` can go. The database never gets a port.
  - Read `base/LESSONS.md` and keep `docs/LESSONS.md`.
  - Names are in kebab-case.
  - A missing shared part gets a stopgap, the base is told, and the part is handed over.
  - Versions are looked up live, never from memory. Npgsql stays on 10 (.NET 10 LTS).

**Finanzen:**
- The README (product page, "not released yet") and `docs/DEVELOPMENT.md` are new (3c710b5).
- **Screenshots** come with the first release (DOC-05), made by a script against the fake bank.
- **Dependencies** follow the base sync. There is no `dependabot.yml` and no GitHub Release yet.
- **To read from the old repos.** They are private and archived; read them with `gh repo clone Juloc/<name> <empty-folder> -- --depth 1`, read only, run nothing:
  - `fullworth-demo/src/FullWorth.Demo.Seeder`: a realistic, repeatable test-data generator with profiles, for the screenshots and the measurements;
  - `finance-2025/docs/LIVE_BANK_TEST_PLAN.md`: a checklist for real banks (milestone 9);
  - `finance-2025/docs/FINANCIAL_DATA_CONSISTENCY.md`: source data against derived data;
  - `finance-2025/docs/TAX_ASSISTANT_IMPLEMENTATION_PLAN.md`: a tax assistant, as an idea (after the switch);
  - `fullworth-cloud/docs/BRAND_ASSET_PIPELINE_PLAN.md`: merchant logos (phase C2).
