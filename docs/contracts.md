# Contracts and what is paid

Money that leaves as a transfer can pay a contract (a savings plan): the contract is paid and its next day moves on, the booking counts in no sum.

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old section 14). Code: `src/Finance/Contracts`, `Planned`, `Cards`, `Owed`, `Expected`.

## Contracts

- One concept for subscriptions, insurance and income (salary). A contract is matched to bookings by provider and currency, not by account, so a payment that moves to another account keeps its contract.
- Days are counted from an anchor (`anchor + n cycles`), so month ends do not drift: 31 January, 28 February, 31 March.
- Detection only proposes (from the history, never stored); confidence at least 0.68 and amounts within 35 %. A booking is linked by itself only within 35 % of the amount, and 5 % or more off only near a due day. What the person linked or refused is never touched.
- An occurrence is met by one booking within 2 (weekly), 3 (two-weekly) or else 7 days. A debit that came back is not paid.
- A price change is proposed after two equal new payments, or one that differs by 5 % and lies outside the last six; the person confirms. A change from a day to come is applied on that day.
- The deadline to cancel is derived, not stored. A contract can be left out of the fixed costs.
- Merging: amount, rhythm, day, account and end come from the one with the newest payment; the other providers become aliases. It can be taken back.

## Planned payments

- One payment to come: a day or a month, an amount (possibly "about", within 20 %). Money going out of a month-only payment counts on the 1st (never before today), money coming in on the last day.
- Linked by itself only when exactly one booking fits and shares a word with the name; else the app asks. Late up to 14 days it still counts, then a hint asks.
- A booking that met a planned payment is no regular payment of a contract.

## Cards and pay later

- The statements are kept and the instalment plans are made again from them after every import, so the order of reading does not matter. The card's balance is the debt; the plans explain it and are never summed on top.
- The next card debit is a transfer: no budget counts it.
- "Still owed" adds open card plans and PayPal purchases not yet debited (counted from day 7 to 45, only for someone who has paid that way before).

## What a guest sees

See [ARCHITECTURE.md](ARCHITECTURE.md), "One owner per row". A guest sees no planned payments and no card purchases.
