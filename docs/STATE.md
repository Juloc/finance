# State

As of 29 Dec 2026.

## What runs

- v1.0.5-dev.78, since 28 Dec 2026; the state of this commit follows it. Last release: 1.0.4.
- Banks and file import, credit card statements with their instalment purchases, bookings, categories and rules with one place to tidy up (also merchants in several spellings and duplicates), contracts (with changes ahead and a cancellation with its end), planned payments, budgets with suggestions, what is free until payday, what is still owed, warnings, a picture of where the money goes, start page with cards the person arranges, forecast, wealth with depot and loans, tax, sharing, AI tools (off until the person turns them on).

## On `dev`, not yet live

- Base 2.0.1-dev.190.
- A person whose access ends loses shares, bank connections with their secrets, waiting uploads and the public legal address at once (migration 087; docs/ARCHITECTURE.md 23).
- On the way to the real app on 29 December: pending rows that end when their payment is booked, planned transfers, budgets with accounts, the reserve, savings tips, a depot beside an index, "Was it worth it?", warnings that name the account.
- Raised rows in a set-in tray on most pages: import, bank access, sharing, export, loans and their schedule, depot, merchants, categories, collections, rules, transfers to check.
- A page of its own for each depot; assets, merchants, categories and collections show the result first and the form only with "Edit".
- Tax: one line per merchant with the categories beside it. The window of a start card: the way it is drawn as tabs.
- Every page on `dev` offers one look only; no choice is open in the code.

## Open

- Questions in words (`feat/ask`): to be finished as a chat with the part base has since 2.0.1-dev.184; waits for the owner's word on its look.
- Valuables with a market price: waits for the owner (metals by weight from a price source, watches by hand).
- The app's own CSS only shrinks (`scripts/own-css.txt`); which parts belong in base is listed outside this repository.
- Trays drawn by the app's own style sheets (Start, a booking, budgets and goals, contracts, the banks on Konten) can move to the base's `ListVariant.Tray` as well; on a phone they have no tray today, the base's has one.
- Savings goals: how they are used, in three looks; waits for answers of the owner.
- Pages not reworked yet: some forms and windows.
- Before a state goes to the real app no page may offer more than one look (`docs/ARCHITECTURE.md`).
- Receipts at bookings.
- Stopgaps that wait for base parts (`docs/BASE-SWITCH.md`); no release while one is left.
- Owner question: commit author and bank names in the public repository (`docs/ARCHITECTURE.md`, open points).

## Known faults and gaps

- A backup needs both: the database and the data folder with `secret.key`. Tried on 29 Dec 2026 with made-up data: with both everything comes back; with the database alone every figure and the sign-in are right, but the bank application and the sessions of the banks do not open, the app says so and the key file is entered again.
- Pay later through PayPal counts once only when the PayPal account is kept in the app; a debit the bank reports as pending counts beside the purchase until it is booked; more than 45 days apart they are not matched.
- The import of 100 000 rows peaks at 285 MB, above its target of 256 MB, and no longer runs at a heap ceiling of 160 MB (docs/DECISIONS.md, 29 Dec 2026): the dry run needs less memory, not a lower ceiling.
- `dev/measure.sh`: the parts for the second page of a dry run, the restore's dry run and the tax run still read pages as they were and say FAIL without a fault of the app being shown.

## Not checked

- Real data, the real banking provider, a real phone, a screen reader.
- By hand: reading an import again and taking it back to the end, checking and removing the bank application (the test data has none).
