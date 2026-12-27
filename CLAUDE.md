# Finanzen: start here

All of a person's money in one place: accounts and every booking straight from their banks, contracts, budgets, wealth and taxes, on their own server.

Built on the shared framework. base version: **2.0.1-dev.135** (the copy in `base/`, never edited here).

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

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): design and money rules; read by section
- [docs/PAGES.md](docs/PAGES.md): what each page shows
- [docs/SCOPE.md](docs/SCOPE.md): scope and money rules
- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are
- [docs/BASE-SWITCH.md](docs/BASE-SWITCH.md), [docs/IDEAS.md](docs/IDEAS.md): stopgaps waiting for base; ideas
- [docs/BUILD-PLAN.md](docs/BUILD-PLAN.md), [docs/MOVE-1.0.md](docs/MOVE-1.0.md), [docs/OWNER-QUESTIONS.md](docs/OWNER-QUESTIONS.md), [docs/EXPORT-FORMAT.md](docs/EXPORT-FORMAT.md): older plans and answers, the export
