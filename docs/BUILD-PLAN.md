# Build plan: everything that can be built before the next pages (owner, 2026-11-28)

The owner: "plan as far as you can, a Sonnet 5.5 builds it all; with questions and faults it turns to the project chat, the project chat turns to me; build as much as possible, then we look at the next pages." This file is the order of work, who does what, and when a step counts as done. The specification stays where it is: [SCOPE.md](SCOPE.md) (what), [ARCHITECTURE.md](ARCHITECTURE.md) (how), [PAGES.md](PAGES.md) (looks), [INVENTORY.md](INVENTORY.md) (what FullWorth knew).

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

## Phase A: finish milestone 1

| Step | What | Done when |
|---|---|---|
| A1 = 1f (part 1) | `dev/measure.sh` with the targets of ARCHITECTURE 9: idle CPU, memory, PostgreSQL, an import of 100 000 Finanzguru rows, the first page of 100 000 bookings. It reads `/proc`, prints PASS or FAIL per target, runs against the stack in Docker, and cleans up after itself | all PASS, or each FAIL written down with its cause and fixed |
| A2 = 1f (part 2) | Independent security review of milestone 1: the guard, isolation, composite keys, uploads (size, ZIP, XML), secrets bound to their row, audit without amounts, error texts without data | its findings are worked off, with a table in STATE.md as Caddy does it |
| A3 = 1e | The pages Konten, Buchungen, Import and Einstellungen as PAGES.md decides. The drafts (throw-away, outside the repo) are the picture: `/tmp/claude-1000/-home-juloc-projects-FullWorth/ca10780b-1976-48b8-855f-0d2024cd0893/scratchpad/drafts/` (`drafts.js`, `draft.css`); it is re-created from PAGES.md if the folder is gone | **only once the base has tagged v0.4.5** (timeline list, choosing several, container columns, round avatar). Done when looked at at 375 px and wide, light and dark, and the owner has seen it |

## Phase B: milestone 2, bank connections (server, dev, tests)

The design comes from ARCHITECTURE 6, FullWorth #210 and `inventory/bank-and-import.md`.

| Step | What |
|---|---|
| B0 | Detail ARCHITECTURE 6: tables (`bank_profiles`, `bank_connections`, `bank_callbacks`, `booking_successors`), the sync states, the settings with their limits, what a complete sync is |
| B1 | The background runner (ARCHITECTURE 6.3): one `BackgroundService`, an advisory lock, due work from the database, `TimeProvider`, failures in `HealthState`. First jobs: expire import plans (1c), later the sync |
| B2 | The Enable Banking client (own JWT RS256 with .NET's RSA, one application per person, numbers [unconfirmed]); connecting through the callback page and `POST …/finish` with a hashed, single-use state; a sync into the one ingest path with the `er:`/`fp:` keys; pending supersession (port with tests); a complete sync resolves pending rows; `booking_successors` |
| B3 | A fake Enable Banking in `dev/`, started by a Compose override for development only. It serves fixture accounts, pending rows that later book, a 429 and an ended consent. `dev/smoke-bank.sh` connects, syncs twice (nothing changes), books a pending row and lets a consent end |
| B4 | FinTS (port of FullWorth's own code, with `TimeProvider`): bookings through MT940 into the ingest, the exact key material pinned by a test, the TAN state. MT535 depot reports are stored raw for phase E |
| B5 | Security review of phase B (callback, state, secrets, outbound calls, rate limits) and fixes |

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
