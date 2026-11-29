# Questions for the owner

Collected while building ([BUILD-PLAN.md](BUILD-PLAN.md)); asked in batches, never one at a time. Each question has a proposal, so the build can go on with the proposal until he answers. An answered question moves to the decisions of the document it belongs to and leaves this file.

| # | Phase | Question | Proposal (used until answered) |
|---|---|---|---|
| 2 | F | The forecast's seven open questions in FullWorth #223 | Built with the issue's own proposals; asked when the forecast page is designed (owner, 2026-11-28) |

## Answered (2026-11-28, by form; to be moved into ARCHITECTURE 6 and the phases' designs)

- **The FinTS bank's real name (B5, question 3):** yes, it is shown as the institution of its accounts (SEC-06). `FinTsBanks.Default.Name` is the bank's real public name; the decision and its limits are in DECISIONS.md.
- **Depot prices (E3):** a free price source like FullWorth's Yahoo preset (no key; found by the ISIN). Only the security's ISIN goes out, never a quantity or a value; values are computed in Finanzen. The owner: "kann ja einfach nur abfragen und selbst berechnen".
- **base 0.4.7 and 0.4.8:** yes, both; Finanzen replaces its marked transitions then. Passed on to the base's chief.
- **FinTS product id (B5):** use FullWorth's existing registration. It is entered as the setting `bank.fints_product_id` by the owner and never stands in the repository.
- **Enable Banking application (B2):** made by hand, as proposed.
- **Same IBAN as a file account (B4):** the bank always fills a new account; the file is read onto it; the old file account is deleted by the person. As proposed.
- **Sync cadence (B4):** every 6 hours, a person can switch it off, "Jetzt aktualisieren" always works except while a bank rests. As proposed.
- **A noted pending row the bank dropped (B4):** stays, marked "Bank meldet nicht mehr", never counted, and may be deleted. As proposed.

## Decided without the owner, to look at (2026-11-30, phase 0)

| What | Decision | Turn it if |
|---|---|---|
| Kebab-case names | `dev/FakeEnableBanking/` became `dev/fake-enable-banking/`; the C# project file and types keep their names; `docs/` keeps the base's upper-case file names (`BUILD-PLAN.md`, `LESSONS.md`) | the owner wants `docs/` lower-case too |
| Compose database | The minimal Compose file uses the image's user and database (`postgres`), so a development volume from before needs `docker compose down -v` once | a database with data must be kept: set `BASE_DB` for it |
| Dependabot | Monthly, one grouped pull request each for NuGet (no new major), GitHub Actions and Docker (both Dockerfiles); the base's own file is weekly | another interval |
| CI | A second workflow `test.yml` (tests against a PostgreSQL service) beside `build.yml` (build and image), both on push to `main` and pull requests | one workflow is wanted |

## Outside Finanzen (kept here so all questions are in one file)

| # | Question | Proposal |
|---|---|---|
| R1 | Jularr (public) still has the private Gmail address in AGENTS.md, scripts/verify-authorship.sh and a test, and pull request #587 holds commits with the work address (name and employer). school-notes (public) holds the school's intranet host in pull requests #2 and #3. Private, GitHub Support, or delete and recreate? | Make both private now (nothing lost); ask GitHub Support only if they must be public again |
| R2 | FullWorth is private and its current files are clean; its history still holds the real depot, IBAN, town and names. Rewrite the history? | No, private is enough |
| R3 | FullWorth's real-estate test (92.5 m², built 1998, bought 2022-05 for 200,000): real values? | Replace them anyway the next time FullWorth is touched |
