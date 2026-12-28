# State

As of 28 Dec 2026.

## What runs

- v1.0.5-dev.78, since 28 Dec 2026; the state of this commit follows it. Last release: 1.0.4.
- Banks and file import, credit card statements with their instalment purchases, bookings, categories and rules with one place to tidy up (also merchants in several spellings and duplicates), contracts (with changes ahead and a cancellation with its end), planned payments, budgets with suggestions, what is free until payday, what is still owed, warnings, a picture of where the money goes, start page with cards the person arranges, forecast, wealth with depot and loans, tax, sharing, AI tools (off until the person turns them on).

## Open

- Before a state goes to the real app no page may offer more than one look (`docs/ARCHITECTURE.md`).
- Receipts at bookings.
- Test bringing back a backup on a copy.
- Stopgaps that wait for base parts (`docs/BASE-SWITCH.md`); no release while one is left.
- Owner question: commit author and bank names in the public repository (`docs/ARCHITECTURE.md`, open points).

## Known faults and gaps

- Pay later through PayPal counts once only when the PayPal account is kept in the app; a debit the bank reports as pending counts beside the purchase until it is booked; more than 45 days apart they are not matched.
- The export-job page answers 500 on `/api/live/jobs` in the walkthrough.
- The import's peak memory is above its target of 256 MB.

## Not checked

- Real data, the real banking provider, a real phone, a screen reader.
