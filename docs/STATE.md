# State and handover

As of 31 Dec 2026. This is the only handover: whoever goes on starts here and keeps this page true and one page long.

## What runs

- **The real app: v1.0.5-dev.81**, since 30 December 2026, from `dev` at `5b806440`. Last release: 1.0.4.
- **On `dev`, not in the real app:** base 2.0.1-dev.190, a person whose access ends loses everything at once, putting doubles together (`/tidy/double`), smaller fixes for shared accounts, budgets in another currency and importing again, a nightly run, short docs. Migrations 086 and 087.
- **The test server** follows the branch `claude/nice-franklin-mvvbau` and shows `feat/looks`: `dev` as of 30 December plus the page `/looks`.

## Go on here, in this order

1. **`perf/pages`** (pushed, unfinished, no pull request). The nightly's walk is red only because about 30 pages load more or ask the database more often than declared. Three commits: the depot page, goals, reserve, free, doubles, tips, notices, transfer form, categories. Not reviewed, the full suite has not run on it. Left: bookings, one booking with split and category, contracts, budgets, long forms. Compare every page before and after: no figure may change. Raise a `[Budget]` only with a reason.
2. **Accounts hidden from the AI** hold only for the sorting. The read tools see all accounts. It needs a hook in base (a setting per call on the database connection); the text in the settings is honest until then.
3. **Large files to split:** `Contracts/ContractStore.cs`, `Start/StartService.cs` (`AnswerAsync`), `Imports/ImportStore.cs` (`ApplyAsync`).
4. **Trays, rows and folds in the form of base** instead of the app's own: about 390 declarations of CSS could go, with small visible changes, so the owner sees it first. Moving the start board into base (about 280) only when a second app wants one.
5. Later: `transactions_extended_history` when a bank is connected (leave it out: the bank asks for one more confirmation and gives more than 90 days; `false`: no extra step), receipts at bookings, search and widgets in the hub, a page that checks every account against the bank, a household view with shared costs, valuables with a market price, savings goals reworked, two pay-later cases (below).

## Waits for the owner

- His own "Ja, aufspielen" for everything that goes to the real app, each time anew. Putting doubles together is ready; he wants to see on the test server first whether he has any.
- On `/looks`: loan page, wealth, accounts as a list. **The three heads of the bookings there are dropped:** they were not what he meant. Do not ask about them again; the page of bookings stays as it is until he shows what he dislikes.
- Questions in words (`feat/ask`): sources only, to be finished as a chat with base's chat part; waits for his word on its look.
- Commit author and bank names in this public repository.

## How to work here

- Branch from `dev`, pull request, `test` and `build` green, then `dev`. Never force, never by hand in `base/` (`scripts/sync-base.sh` of the base repository, always from a tag).
- Into the real app: the commit's message holds a line `Live: ...`, push `dev` as the branch `go-live`; the server runs the tests, makes a dump, starts the version and marks the commit. Then delete the branch. No page with several looks may go there.
- The test server holds a copy of real data: only check that pages answer. Everything else is tried with `scripts/walkthrough-seed.sql` on `localhost`.
- What touches bookings gets a second reader before `dev`: it found seven serious faults in putting doubles together that all tests had passed.
- When the owner calls something ugly and it is not certain what he means, ask one question first.

## Known faults and gaps

- **A bank that corrects a booking can bring it twice** (changelog of Enable Banking for November 2026). Where a bank gives no reference, Enable Banking makes one from the booking day and the place within the day, and it changes when the bank corrects the day or the order. `BankIngest` then knows neither key: the stored row has only its old `er:` key, so the row is inserted again. To do: before inserting a row with an unknown `er:` key, look for a stored row of the same account with the same amount, direction and counterparty within a few days that this read did not bring under its old reference, and re-key it; a test for a corrected day and one for two equal payments of a day. It touches bookings: second reader.
- A backup needs both the database and the data folder with `secret.key`; with the database alone the bank application and the bank sessions do not open.
- Pay later through PayPal counts once only when the PayPal account is kept in the app; a pending debit counts beside the purchase until it is booked; more than 45 days apart they are not matched.
- Payments that are stored twice, older than 13 months and more than 2 days apart are not asked about.
- When a person's access ends, the consent at the bank itself is not closed.
- Some tests take the real clock and can be red on a turn of a month or year.
- The import of 100 000 rows peaked at 285 MB on 29 Dec, above its target of 256 MB.
- `dev/measure.sh` says FAIL for three parts without a fault (as of 29 Dec).
- Stopgaps that wait for base: [BASE-SWITCH.md](BASE-SWITCH.md); no release while one is left.

## Not checked

- Real data, the real banking provider, a real phone, a screen reader, the hub's switch between several accounts with this app.
- By hand: reading an import again and taking it back to the end, checking and removing the bank application.
