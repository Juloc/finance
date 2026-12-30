# Finanzen: start here

All of a person's money in one place: accounts and every booking straight from their banks, contracts, budgets, wealth and taxes, on their own server.

Built on the shared framework. base version: **2.0.1-dev.190** (the copy in `base/`, never edited here).

**Read first:** [base/START.md](base/START.md) (how an app is built; until this copy has it, [base/RULES-INDEX.md](base/RULES-INDEX.md)), then [docs/STATE.md](docs/STATE.md) (what runs, what is open).

## Special here

- Bank data is the most private there is, and the repository is public: invented names, amounts and account numbers only, also in tests and pictures.
- Money is exact: `numeric`/`decimal` with its currency; an amount or date comes in only through `src/Finance/Money`; each money rule has a test.
- Bank credentials are sealed; every row has an owner, shares are checked (composite owner keys).
- Tests and measure runs never call a real bank or rate provider: use `dev/fake-enable-banking`.
- The folders under `src/Finance` are by topic (`Banks`, `Tax`, `Imports`, ...), not the common layout.

## Where things are

| Path | What |
|---|---|
| `src/Finance/Banks` | bank connections and the background runner |
| `src/Finance/Imports`, `src/Finance/Export` | files in and out, restore |
| `src/Finance/Money` | the only way amounts and dates come in |
| `src/Finance/Tax` | German tax rules by year |
| `dev/fixtures` | invented import files |
| `flows` | UI flows walked by the checks |

## Look up when needed

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): owners and sharing, how a booking comes in, money, secrets, jobs, export; topic pages beside it: [imports](docs/imports.md), [categories](docs/categories.md), [contracts](docs/contracts.md), [budgets and forecast](docs/budgets-and-forecast.md), [depot](docs/depot.md), [tax](docs/tax.md)
- [docs/PAGES.md](docs/PAGES.md): what each page is for and its rules; [docs/SCOPE.md](docs/SCOPE.md): scope and money rules
- [docs/DECISIONS.md](docs/DECISIONS.md): what was decided and holds
- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md), [docs/LESSONS.md](docs/LESSONS.md), [docs/EXPORT-FORMAT.md](docs/EXPORT-FORMAT.md)
- [docs/BASE-SWITCH.md](docs/BASE-SWITCH.md), [docs/IDEAS.md](docs/IDEAS.md): stopgaps waiting for base; ideas

## Checks

`.github/workflows`: `test` (tests, kit overrides, `scripts/unused-texts.py`) and `build` on every push to `dev`; `nightly` runs the suite, the walkthrough and the flows; `release` only publishes a tag whose commit had `test` and `build` green.
