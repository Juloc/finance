# Finanzen: working rules

Built on the shared base of the app family. base version: **0.4.6** (the copy in `base/`).

0. **Scope first.** Read [docs/SCOPE.md](docs/SCOPE.md) before starting: one milestone is open at a time, the design is in `docs/ARCHITECTURE.md` before any feature code, new ideas go into [docs/IDEAS.md](docs/IDEAS.md), and [docs/STATE.md](docs/STATE.md) is updated at the end of every session. Development touches only test data and test banks: the real FullWorth, the real bank accounts and the server are production.
1. **The rulebook is [base/RULES.md](base/RULES.md).** Every rule there applies here; cite the numbers (`AUTH-03`) in comments and reviews. A SHOULD rule that this app does not follow is written down with its reason in `docs/DECISIONS.md`.
2. **`base/` is a copy and is never edited here** (CODE-07). A change to it goes into the base repository and comes back with its `scripts/sync-base.sh`; `scripts/check-app.sh` shows drift. After a sync, the version above changes with it.
3. **Before building a part of the interface, look at the catalogue** (`/base/catalog.html`, KIT-02) and use what is there: `shell()`, `field()`, `openDialog()`, `toast()`, `emptyState()`, icons through `icon()`. Something missing that a second app would need too belongs into the base, not here.
4. **The colour of this app is one variable** (COLOR-01): `--accent-color: light-dark(#272727, #e8e8e8)` in `src/Finance/wwwroot/app.css`, and `AccentColor` in `Program.cs`. No colour values anywhere else.
5. **Every text goes through `t()`** in German and English (I18N-01); the server answers failures with a code that has a text (I18N-02).
6. **The server:** endpoints under `/api` are behind the guard (SEC-03, SEC-04); take the person from `ctx.Person()`, check input with a `Validator` (FORM-02), name the owner in every SQL statement, or the person a row is shared with through an explicit share (DATA-03), return `Result` or `Error` (CODE-04). Schema changes are a new numbered script in `Migrations/` (DATA-02). A new setting gets a `SettingRule` (OPS-03). An endpoint that needs a role is mapped with `.RequireRole("admin")` (SEC-03). What the app is (name, description, icon, roles, `AccentHue` equal to `--accent-hue`) stands once in the `BaseAppOptions` of `Program.cs`; `/api/about`, the web manifest, the icons and the service worker are made from it (CONTRACT-02, SEC-08). An app that names a colour (`--accent-color`) writes the same as `AccentColor`; more static files for offline go into `ShellPaths`. Pages of its own around a sign-in use `authCard()` and `stateCard()` of `/base/gate.js`; `app.js` calls `pwa()` once.
7. **No new packages, no build step in the browser, no variables in the Compose file** (CODE-02, CODE-06, OPS-02).
8. **Nothing private in the repository** (SEC-06): no names, amounts, IBANs or account numbers, also not in test data or screenshots. **Never type a real password**; test accounts are throwaway values on localhost.
9. **Verify by running** (TEST-02): `docker compose up -d --build`, then look at the change at 375 px and wide, light and dark. Say what was not checked.
10. **Money is exact.** Amounts are `numeric`/`decimal` with their currency; the money rules in `docs/SCOPE.md` each have a test.
11. **Docs change with behaviour.** Commits are small with a clear subject.

## Map

| Where | What |
|---|---|
| `src/Finance/Program.cs` | Start: `AddBase`, `StartBaseAsync`, `UseBase`, `MapBase`, then the app's own services and endpoints. |
| `src/Finance/Accounts/`, `Balances/`, `Bookings/`, `Imports/`, `Audit/` | One folder per table family: its store (`*Store.cs`, plain SQL, every statement names the owner) and its endpoints (`*Endpoints.cs`). `CurrentBalance` is the one rule for the current balance; `Ingest` is the one way a booking comes in (pure plan, ARCHITECTURE 3), `ImportStore` keeps, applies and rolls back its runs, `DryRunLists` makes and keeps the pages of a dry run's lists; `AccountLock` is the one writer-per-account lock (an import and a booking by hand take it); `Imports/Readers/` turns a file (CSV, MT940, CAMT, Finanzguru) into candidates (ARCHITECTURE 5.1). |
| `src/Finance/Banks/` | Bank connections (milestone 2, ARCHITECTURE 6): `BankRunner` (the one background runner: jobs due by `job_state`, an advisory lock per tick, back-off, health signals), `JobStateStore`, `RunnerJobs`, `RunnerWake`; `BankSettings` (the settings with their clamps) and `BankUrls` (which addresses are allowed); `BankStore`, `BankService` and `BankEndpoints` (profile, connect, choice, removal); `EnableBanking/` (`EbClient`, `EbJwt`, `EbFailure`, `EbData`, `PsuContext`). |
| `src/Finance/Secrets/` | `RowSecret`: an encrypted column bound to its table, column and row; `PasswordStepUp`: the current password asked before a key changes; `IbanToken`: the HMAC token of an account reference (ARCHITECTURE 1.3). |
| `src/Finance/Money/` | `Money` (ISO 4217 minor units), `ImportNumber`, `ImportDate`: the only way an amount or a date comes in (ARCHITECTURE 2); `MoneyJson`: amounts in the API (a number in, a string out). |
| `src/Finance/Migrations/` | The app's numbered SQL scripts (`NNN_name.sql`). |
| `src/Finance/wwwroot/` | `index.html`, `app.css` (the accent and the few own rules), `app.js` (frame, routes), `pages/` (accounts, bookings, import, settings), `lib.js` (money, dialogs shared by pages), `i18n/` (texts), `icon.svg`. |
| `tests/Finance.Tests/` | The tests (TEST-01): money rules, guards; `scripts/test.sh` runs them, with a throwaway PostgreSQL unless `FINANCE_TEST_DB` is set. |
| `dev/FakeEnableBanking/` | The fake Enable Banking (ARCHITECTURE 6.10): the provider's side, in memory, for `dev/smoke-bank.sh`; started by `dev/docker-compose.fake-bank.yml`, never in the app's image. `dev/smoke-lib.sh` is what the smoke scripts share. |
| `dev/fixtures/` | Invented test files, one per format ([README](dev/fixtures/README.md)). `dev/smoke.sh` imports each one twice into the app in Docker and rolls it back. `dev/measure.sh` measures the fixed targets of ARCHITECTURE 9 (idle CPU and memory, PostgreSQL, an import of 100 000 rows, the first page of the list) on a throwaway stack. |
| `base/` | The copy of the base: C# modules (`src/Base.*`), the look (`ui/`), `RULES.md`, `VERSION`, `MANIFEST`. |
| `Dockerfile`, `docker-compose.yml` | One container plus PostgreSQL, volumes `data` and `db` (OPS-01); the Compose file is minimal, the rest is in the image (OPS-02). |
