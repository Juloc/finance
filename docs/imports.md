# Imports and banks

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old sections 1.2, 3, 5, 6). Code: `src/Finance/Imports`, `src/Finance/Banks`.

## Files

- Formats: CSV (UTF-8, else cp1252; the column layout of a bank is remembered), Finanzguru XLSX (splits must add up), MT940, CAMT.053, a Revolut statement and a credit card statement as PDF (it must add up to the cent or gives nothing). A file is read in memory and not kept beyond its sealed plan; at most 20 MB and 100 000 rows. XML has no DTD; archives have entry, size and ratio limits.
- Amounts and dates come in only through `src/Finance/Money`: the separators decide, never a culture; `1.234` is grouping for money in text files and a decimal number in MT940 and CAMT.
- A CSV cell that opens a quote and never closes it, and a cut-off last line, are refused.
- A balance in a file becomes an anchor only if it adds up with the rows (a statement: opening plus rows equals closing), and every one of those rows is written.
- The dry run shows new, same, enriches, probably same and refused (with a reason). Apply plans again inside the account lock and refuses when the answer changed. "Read again" works only while the original is kept.
- One-to-one pairing only: a file of another source enriches a booking only when exactly one row and one booking match; otherwise all are "probably same" and unselected.
- A later file books a pending row of an earlier one and says which pending rows fall away; a file with an unreadable row drops nothing.

## Banks

- Enable Banking and FinTS (one bank). The FinTS product id is a setting; empty means FinTS is off.
- A first read asks for the whole history; later reads start a few days before the newest booked day (setting) or at the oldest open pending row, at most 90 days back. At most 250 pages per account; a read cut short does not move the mark and resolves no pending row.
- A connection is read at most every 6 hours (setting, up to a week), at most 20 per tick, one after another. A rate limit rests it; failures back off up to a day; from the third the state is `failing`. A consent that ended or a wanted TAN is the person's to act on and never degrades health. A person can switch unattended reading off.
- One account that fails does not stop its connection (`partial`), and what was written stays. A sync has no rollback: the bank is the truth and the next read puts it right.
- A new account from a bank takes the product name, never the holder's name. A currency the bank does not name stays empty, never EUR by guess. An account made from a file can be chosen when its bank is connected.
- Keys: the bank's `entry_reference` (`er:`), else a print of account, booking day, amount, currency and counterparty without status and purpose (`fp:`, which banks change between pending and booked). A `transaction_id` is never an identity. When a reference appears later, the row is re-keyed in place.
- Balances are stored as the bank sends them; a figure is appended only when it changed. An unreadable balance is counted, never shown as 0.

## Pending against booked

1. The same key updates the row in place.
2. After a complete read, a pending row that was not seen goes, unless a person put something on it: then it is kept and marked ended.
3. A pending row the bank still reports although it booked is paired with a booked one: same amount to the cent, 1 day before to 10 days after, same first word of the counterparty. When in doubt nothing is paired: a duplicate is better than a lost payment.
4. A replaced key is remembered for 90 days, so the pending row does not come back.

"Untouched" is one definition (`BookingStore.Untouched`): no note, not ignored, no transfer, refund or split.

## Putting doubles together

Only a person merges (`Finance.Merges`), never an AI. Clear: a file's and a bank's booking of one account, at most two days apart, nothing by hand contradicting; other pairs stay a question. A file's account and a bank's become one. Nothing a person entered is dropped: a contract goes only if it holds nothing, a planned transfer only if all of it is equal; of clashing transfer rules the newer stays, said before. The question's numbers and fingerprint cover what changes. For 30 days a journal (migration 086) takes it back, a share never with more than the merged one has; what cannot go back fails as a whole. A large merge runs in stretches of 1,000.
