# Architecture

What the code does, where the rules surprise. The tables are in `src/Finance/Migrations`, the services (the only door to the data) in `src/Finance/Service`, the pages in `src/Finance/Pages`. Topic pages: [imports](imports.md), [categories](categories.md), [contracts](contracts.md), [budgets and forecast](budgets-and-forecast.md), [depot, rates and wealth](depot.md), [tax](tax.md). How a chat builds and checks: [DEVELOPMENT.md](DEVELOPMENT.md).

## One owner per row, and how sharing reads

- Every table with money data has a `user_id` that references `users` and goes with the person. Composite foreign keys keep a row from pointing at somebody else's row. A statement always names the owner.
- Own rows and shared rows are two read paths that never mix. A shared row comes only through `Shares/SharedReadStore`. The timeline without a filter, analysis, forecast, net worth, budgets, hints, Start, export, tax and the tools for one's own data stay the person's own.
- A write on a shared account resolves its target inside its own transaction (`Shares/Access`, `for share` on the share row) and gets the owner's id from there, never from the request. Not yours, not shared and not there answer the same "not found".
- A guest with `change` may book (manual accounts only), split, categorise (without learning a rule) and note. Nothing else: no delete, import, bank, account change, transfer or refund mark, ignore, collection, rule, merchant, or sharing onward. `read` may do none of it. What a guest makes is the owner's row.
- A category set by a guest stays on that booking and teaches no automatic category (`bookings.category_by_guest`).
- A guest never sees raw bank data, keys, IBAN tokens, the connection, the group, rules, contracts' notes or the owner's other accounts; the last four IBAN characters are shown. Budgets and contracts are full only when all their accounts (contracts: all their payments of 12 months) are shared, partial without figures when some are, nothing otherwise.
- The owner's AI switch also holds for the owner's data: a call that is not from a browser gets none of an owner's shared data while that owner has the AI tools off (`ToolReach`).
- Invitations name the exact sign-in name; a share starts `invited` and is readable only after the invitee accepted. Limits (installation settings): 5 people per account, 20 open invitations, 10 per hour, 14 days to answer.

## One way a booking comes in

Files and banks both produce candidates; one ingest turns them into bookings and balances. Every insert goes through one writer (`Bookings/BookingWriter`; a test refuses any other `insert into bookings`), so a booking has its merchant, category and transfer mark the moment it exists.

- **Key.** A booking is recognised by a key that depends on its source (`finanzguru:`, `file:`, `card:`, `manual:`, the bank's `er:` reference or an `fp:` print without status and purpose, `fints:`). The number at the end counts identical rows of a day, so two equal payments are two bookings. An id stays valid for other apps: a replaced or deleted booking is written to `booking_successors`.
- **Dry run.** A file is always planned first (new, same, enriches, probably same, refused) and applied only when the plan is still the same inside the lock. A second run of a file changes nothing. A plan lives 24 hours, sealed. A bank sync applies without asking, since it never touches what a person set.
- **Pairing a file and the bank.** One rule serves both directions (`Ingest.Possibles`, `OneToOne`): a payment that comes once from each is one booking, whichever came first. The booking keeps its id and what the person set.
- **Locks.** One writer per account: `pg_advisory_xact_lock` on `account:<id>`; some writes of a person on `person:<id>`; a bank connection being read on `bankconn:<id>`. Two account locks are taken in the order of their ids.
- **Rollback.** An import can be taken back: what it created is deleted and what it enriched is put back, except a booking a person changed since, or one a bank took over.
- **Undo.** Changes made for a person (fill of categories, merges, hint answers, budget changes) keep what they need to be taken back; the page offers it.

## What a sync never overwrites

The update of a sync names no owner column: not the note, "ignored", the transfer or refund link, split lines, category set by the person, collections, contract. A test lists the owner columns of `bookings` and fails for a new one that is missing from the list. A split booking whose amount the bank now reports differently keeps its amount and is counted as held back.

## Money, currency, rates, rounding

- An amount is a `numeric` beside its currency. It is made only through `src/Finance/Money`; more digits than the currency's minor unit (ISO 4217) are refused, never rounded. Two currencies never add up to one sum.
- Nothing is ever stored converted. A conversion (`Rates/Conversion`) is computed when read, with the rate of the day of the thing: a booking, balance or measured day at its own day, a stock of today at today, the future at today's rate and said to be an estimate. A rate is looked up at most 14 days back and counts as stale after 4.
- A sum says whether it is complete and names the currencies it could not convert. A missing rate never means 1 or 0.
- A converted figure is rounded once, at the display, half away from zero.
- "Today", "this month" and "this year" are the person's, by their time zone (`PersonDay`), also in a background job. A test refuses the server's local time anywhere else.

## Balances are snapshots

A balance is append-only with its source, type and date, never a running total. The current one per account and currency: latest `as_of`, then latest capture, then `ITAV > CLAV > CLBD > ITBD > XPCD > entered > others`. A balance from a file is taken only when it adds up with the bookings. Pending rows are never walked into a history. An account without a balance has no figure and offers to enter one; it is not "incomplete".

## Counting

`counted_rows` is the one definition of what a sum counts: a booking or its lines, never an ignored one or a transfer, a refund under the category of what it returns. A refund never widens a report. Budgets count booked rows; a forecast also counts pending ones as spent.

## Secrets and what leaves the server

- Sealed with `SecretBox`, bound to table, column and row: the Enable Banking private key and session, the FinTS login, PIN and state, `bookings.raw`, the import plan, and a kept IBAN (off by default per account). Another account's IBAN is kept only as an HMAC token with its last four characters. No answer, log, audit entry or export holds a secret or a whole IBAN.
- `secret.key` is in the data folder, the data in the database; a backup needs both.
- What leaves the server: the bank requests of a person, exchange rates (a date range only, so the provider learns no currencies), prices of securities (only for open positions), pictures of banks and merchants, and what a person asks an AI (off until they switch it on). Rates, prices and pictures are fetched through one guarded handler (`PublicHttp`: https to public addresses only, small bodies, no redirect for a feed); bank calls follow no redirect. Tests use `dev/fake-enable-banking`.
- There is no extra step-up confirmation in the app; bank access, sharing and export rest on the session and the permission.

## When a person's access ends (AUTH-14)

The base ends sessions, keys, links and push devices when the hub says `access_ended`, on a block and on a delete. `AccessEnd` ends in the same transaction what only Finanzen knows: shares and invitations both ways, bank connections with their sealed secrets and the person's Enable Banking key, dry-run plans, the public address of the legal texts (the texts stay), and in memory jobs, bank reads, waits and waiting uploads. The consent at the bank itself is not closed. The mark `access_ended` (migration 087) keeps every runner job away until the person's first new session. Nothing returns by itself; accounts, bookings and settings stay. A new column with a secret or a token is named in the hook or on the list of exceptions of `AccessEndTests`.

## The runner and its jobs

One background loop in the app (`Banks/BankRunner`, `RunnerJobs`): wakes every 15 minutes or on request, one tick at a time (advisory lock), jobs in a fixed order, each in its own try, state in `job_state`, back-off after failures. Jobs: rates, expiry of import plans, bank callbacks and removals, bank sync, PayPal pay-later, bank health, contract price changes, depot snapshots, prices, net worth, tax suggestions, category fill, budget rests, AI proposals (weekly, only proposals), hint clean-up, notices, share invitations, bank pictures. Health reports only that a connection or a job keeps failing.

## Export

A person's own data as a ZIP of NDJSON per kind with a manifest (format `finanzen-export`, version 12), written as one consistent read and never kept on the server; CSV copies of bookings and balances are for spreadsheets only. What is in it is an explicit list of columns, and a test fails for a column that is neither exported nor excluded with a reason. Secrets, IBAN tokens, the bank side, shares and notices are not exported. A restore adds what is missing and changes nothing that exists, after a dry run of the same file, and keeps ids. Details: [EXPORT-FORMAT.md](EXPORT-FORMAT.md).

## Notices, AI, tools, audit, legal

- The AI app calls services marked `[Tool]` through the base; `Texts/tools.en.txt` describes them. The base's switch "AI tools" is off until the person turns it on. An AI only proposes; the person takes.
- Notices are computed hourly from the person's own data and carry no names to outside services. Each kind can be switched off.
- Changes that matter are audited with codes and counts, never amounts or names (share changes also name the guest).
- Each person can publish their own privacy and terms page under a random address (`/legal/{slug}/...`). The setup is the base's guided setup.

## Where a rule lives

Pure rules stand in the folder of their subject, without clock or database, with their tests: `Imports`, `Banks`, `Bookings`, `Categories`, `Merchants`, `Transfers`, `Contracts`, `Budgets`, `Expected`, `Planned`, `Forecast`, `Free`, `Owed`, `Cards`, `Depot`, `Loans`, `Assets`, `Wealth`, `Rates`, `Tax`, `Hints`, `Notices`, `Tips`, `Goals`, `Shares`, `Export`, `Money`, `Secrets`. Writes of more than one statement are in `Logic/`; a page calls services, never SQL.

## Transfers linked by themselves (13.2)
Only what is certain is linked; everything else is a question, so a real expense or income never vanishes silently. One place holds the rule, `TransferDetection.Certain`: **both** legs must fit and one must speak for the pair. A leg speaks with the other account's reference, the person's earlier link for the same other side, their own name, the other account's own name, a card settlement (words of a settlement on the paying leg, or the card's bank or reference; the scheme "VISA" says nothing) or a payment provider. A leg fits when it speaks so, or names nobody else: no text, a word for the kind of booking ("Eingang", "Dauerauftrag", one list in `TransferFacts`), own name, own account's name. A leg naming a stranger by name or reference is not linked; a bank's name alone is not enough either. Only the other account's reference or the person's own earlier word outweigh that, each for its own leg; a bank's name and a shop in a provider's account teach nothing. Cash drawn or paid in fits no account of a bank. A split booking is never linked by itself. The funding row in a provider's account is certain when the provider writes nobody else on it, or beside the purchase it paid. Without any of this nothing is linked, however close the days.

Equal questions are one card. A "Ja" changes exactly what the card shows, and teaches for later only the same other side with the same kind of purpose (purpose without numbers and months); its rows are noted (`transfer_answer_rows`) for the undo. A link remembers what each leg was before (`transfer_marks`). "Alle zurücknehmen" reaches only links made since the update (`transfer_since`). The run through the history writes each pair and its list entry in one transaction.

## Old section numbers

Comments cite sections of the long document this replaced (git history). Where each stands now:

| Old sections | Now |
|---|---|
| 0, 1, 1.1, 7, 17, 17.1, 17.2, 17.3, 17.4, 17.5, 17.8, 17.9, 17.10 | above: One owner per row |
| 1.3 | above: Secrets |
| 2 | above: Money |
| 3, 3.1, 3.2, 3.3 | above: One way a booking comes in; [imports](imports.md) |
| 1.2, 5, 5.1, 5.2, 6, 6.1, 6.2, 6.3, 6.4, 6.5, 6.5.1, 6.5.2, 6.5.3, 6.6, 6.7, 6.8, 6.9, 6.10 | [imports](imports.md); 6.3 also: The runner |
| 4 | above: Balances |
| 8 | above: Notices, AI, tools, audit |
| 9 | [DEVELOPMENT.md](DEVELOPMENT.md) |
| 13, 13.1, 13.2, 13.3, 13.5, 13.7, 13.9, 13.11, 13.12, 13.13, 13.14 | [categories](categories.md) |
| 14, 14.1, 14.2, 14.5, 14.6, 14.9, 14.10, 14.11, 14.12, 14.13, 14.14, 14.15, 14.16 | [contracts](contracts.md) |
| 14.3, 14.4, 14.17, 16, 16.1, 16.3, 16.4, 16.5, 16.8, 16.10, 16.11, 16.12, 16.13 | [budgets and forecast](budgets-and-forecast.md) |
| 15, 15.1, 15.2, 15.3, 15.4, 15.5, 15.6, 15.7, 15.9, 15.11, 15.12, 15.13 | [depot, rates and wealth](depot.md) |
| 16.16 | [imports](imports.md), Putting doubles together |
| 18, 18.1, 18.2, 18.3, 18.4, 18.5, 18.8, 18.9, 18.10 | above: Export |
| 19, 19.3, 19.5 | above: Notices, AI, tools |
| 20, 20.1, 20.2, 20.3, 20.4, 20.5, 20.6, 20.8, 20.9, 20.10 | [tax](tax.md) |
