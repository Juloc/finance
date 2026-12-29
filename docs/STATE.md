# State

As of 29 Dec 2026.

## What runs

- v1.0.5-dev.78, since 28 Dec 2026; the state of this commit follows it. Last release: 1.0.4.
- Banks and file import, credit card statements with their instalment purchases, bookings, categories and rules with one place to tidy up (also merchants in several spellings and duplicates), contracts (with changes ahead and a cancellation with its end), planned payments, budgets with suggestions, what is free until payday, what is still owed, warnings, a picture of where the money goes, start page with cards the person arranges, forecast, wealth with depot and loans, tax, sharing, AI tools (off until the person turns them on).

## On `dev`, not yet live

- Base 2.0.1-dev.161.
- Raised rows in a set-in tray on most pages: import, bank access, sharing, export, loans and their schedule, depot, merchants, categories, collections, rules, transfers to check.
- A page of its own for each depot; assets, merchants, categories and collections show the result first and the form only with "Edit".
- Tax: one line per merchant with the categories beside it. The window of a start card: the way it is drawn as tabs.
- Every page on `dev` offers one look only; no choice is open in the code.

## Open

- **The tray as a base part.** `ListVariant.Tray` is built in the base repository on the branch `feat/row-tray`, not merged. One check is red: the two catalogue examples make the catalogue page 250,648 bytes, allowed are 245,000 (`CatalogueTests`). Shorten the examples, run the checks again, then it is for the base to take over and tag. After the tag: lift the base copy, use the variant in place of `Components/PartRow.cs` and `PartRow.css`, and for the lists that are still plain white (`grep "new RowList" src/Finance`). The from-to bar of `PartRow` (page "Frei") has no base part and stays.
- Savings goals: how they are used, in three looks; waits for answers of the owner.
- Pages not reworked yet: `/settings/figures`, `/settings/banks/reads`, `/settings/banks/connect`, the import of a depot, the setup pages, some forms.
- Before a state goes to the real app no page may offer more than one look (`docs/ARCHITECTURE.md`).
- Receipts at bookings.
- Test bringing back a backup on a copy.
- Stopgaps that wait for base parts (`docs/BASE-SWITCH.md`); no release while one is left.
- Owner question: commit author and bank names in the public repository (`docs/ARCHITECTURE.md`, open points).
- To tidy up: the branches `feat/ai-access`, `feat/budget-kinds`, `feat/free-accounts`, `feat/free-card`, `feat/new-booking`, `feat/one-bank-overview`, `feat/tidy-one-list`, `feat/warnings` and `fix/walk-through` are wholly in `dev`.

## Known faults and gaps

- Pay later through PayPal counts once only when the PayPal account is kept in the app; a debit the bank reports as pending counts beside the purchase until it is booked; more than 45 days apart they are not matched.
- The export-job page answers 500 on `/api/live/jobs` in the walkthrough.
- The import's peak memory is above its target of 256 MB.

## Not checked

- Real data, the real banking provider, a real phone, a screen reader.
- By hand: reading an import again and taking it back to the end, checking and removing the bank application (the test data has none).
