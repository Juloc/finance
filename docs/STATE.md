# State

As of 30 Dec 2026.

## What runs

- The state of 30 December (v1.0.5-dev.81) goes live; before it v1.0.5-dev.80. Last release: 1.0.4.
- Banks and file import, credit card statements with instalment purchases, bookings, categories and rules with one place to tidy up, contracts, planned payments and transfers, budgets, free until payday, what is still owed, warnings, money flow, a start page the person arranges, forecast, wealth with depot and loans, tax, sharing, AI tools (off until the person turns them on).

## On `dev`, not yet live

- Base 2.0.1-dev.190, access ending (AUTH-14), putting doubles together, the nightly run.

## Open

- Questions in words (`feat/ask`): to be finished as a chat with the part base has since 2.0.1-dev.184; waits for the owner's word on its look.
- Valuables with a market price; how savings goals are used (three looks): wait for the owner.
- Receipts at bookings.
- The app's own CSS only shrinks (`scripts/own-css.txt`); trays drawn by the app's own style sheets can move to the base's `ListVariant.Tray`.
- Stopgaps that wait for base parts ([BASE-SWITCH.md](BASE-SWITCH.md)); no release while one is left.
- Commit author and bank names in this public repository: the owner decides.
- Earlier choices made without the owner stand; he changes them when he sees them.
- Large files to split (contracts store, start service, import apply).

## Known faults and gaps

- A backup needs both the database and the data folder with `secret.key`; with the database alone the bank application and the bank sessions do not open.
- Pay later through PayPal counts once only when the PayPal account is kept in the app; a pending debit counts beside the purchase until it is booked; more than 45 days apart they are not matched.
- "Accounts for the AI" only narrows the sorting by AI, not what the AI's read tools see.
- A guest of a shared account: an invitation names the owner even while the owner's AI is off; a booking by a guest can meet the owner's planned payment; splitting a booking can show a guest that a tax case is decided.
- A contract in another currency than its budget counts beside the budget.
- Some tests take the real clock and can be red on a turn of a month or year; the nightly has no step with a set date.
- The import of 100 000 rows peaked at 285 MB on 29 Dec, above its target of 256 MB (see [DECISIONS.md](DECISIONS.md)); not measured since.
- `dev/measure.sh`: the parts for the second page of a dry run, the restore's dry run and the tax run read pages as they were and say FAIL without a fault (as of 29 Dec, not run since).

## Not checked

- Real data, the real banking provider, a real phone, a screen reader.
- By hand: reading an import again and taking it back to the end, checking and removing the bank application.
