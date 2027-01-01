# Decisions

What was decided and still holds, one entry each. Longer reasons are in git. A MUST rule of the base that does not fit is changed in the base, never broken here.

## Money, names, imports
- The import parsers (`ImportNumber`, `ImportDate`) refuse or throw with the text; a reader turns that into a refused row (ported from FullWorth, tests kept).
- A number never reads "0,125" as 125; slash dates are day-first only; a rate or percent takes comma or point and has no grouping (`PlainNumber`). One file has one reading.
- The amounts of an export file are read by one shape (`-?digits(.digits)?`).
- A page shows the merchant's name, else the cleaned bank text; stored text never changes. A card text's `*` gives a name only when what follows is a name.
- A Revolut statement is read as the bank books it: day started as booking day, fee included in one booking; the file key keeps the completed day.
- A shown day or purpose a person sets changes only lists and the booking page, never sums or periods.
- Every import file and bank answer is kept sealed and every source of a booking is noted; the export leaves them out.
- A CSV header has at most 200 columns and a cell at most 32 768 characters.
- Choosing a bank account without an account of its own in the import makes it and keeps the link.
- A bank row and a file row of one payment are matched in a window of days (more than the exact day).

## Depot aus Datei
- Ported from FullWorth's depot import: CSV and Excel, and a broker's PDF (text layer by the base's OCR module, at most 5 pages). Unread rows are listed; a depot is not cash.

## Banks
- The bank's public identifiers (name, BLZ, BIC, address) are public facts and stay in code.
- Bank connections ask for no confirmation: neither connecting nor the key, a PIN, export, restore, sharing or tax deletion has a second step (owner, 2026-12-14/15).
- The sign-in fields a bank's provider lists are typed in the app, sent once, never stored or logged.
- A FinTS account's kind is the bank's Kontoart, taken over once, for accounts the bank link made. A new FinTS PIN and connecting have two tries in fifteen minutes; only a refusal of the bank ends an approval wait.
- A read of one account leaves the connection's schedule and success alone; a read that cannot begin is a failed run with back-off; a person starts at most six reads a minute.
- A connect left at the bank goes when its sign-in has run out.
- A failed bank read logs the database message and SqlState, never row data.

## Contracts and budgets
- A proposal is answered Add, No, "Gekündigt" or "Gehört zu"; "Gehört zu" adds an alias, and changes can be undone. A provider covered by a running contract is not proposed again; "No" holds per size.
- A monthly income needs two payments in following months. A contract ends only through "Gekündigt" with its last day.
- A change from a day to come is kept apart and applied by the daily job; a price a person set is not reported back from older payments.
- A debit that came back is not paid; a contract whose payments stopped is in no figure; a payment is missing only once the account was read past it.
- Contracts of one amount share the payments; a new name is asked about, never merged alone; a merge can be taken back.
- A person has at most 500 contracts and 200 budgets; carry "from this period" stores the day chosen.
- A loan's form never changes its contract link; a contract made from a loan ends with the loan.
- Budgets are proposed for categories with spending in 4 of the last 6 months, without what contracts already carry.

## Categories, merchants, transfers
- Old bookings are filled once, only where certain, and it can be taken back. A person's history teaches only when unanimous and from what the person or a file set.
- A booking to one of the person's own accounts is a transfer by the IBAN token alone. A transfer un-marked or taken apart by hand stays so.
- Two legs link by themselves only when certain (1 Jan 2027, the owner): evidence (account reference, the person's own full name, the name of an own account or its bank, a card settlement, a payment provider, an earlier answer) up to 5 days, or next day at the latest with the amount once that month on both accounts and one side without a name. A leg whose account reference is a stranger's never does. Everything else is a question, without a time limit: a false link hides real spending.
- A booking whose other side is the own name, an own account or a savings plan, with no counterpart, is asked once; the answer holds for its other side, account and direction. A contract on a transfer stays a contract.
- The whole history was looked through once after that change; what it linked can be taken back, singly or all.
- In a list over all accounts a linked transfer is one grey line "from → to"; bulk steps on it act on the leg where the money leaves.
- Spellings of one merchant are proposed, never put together alone; no AI looks for duplicates.
- A merchant's own category rule marks no transfer. A person has at most 500 rules, 1 000 categories, 20 000 merchants, 500 collections.
- The rules page's scans run one at a time per person, 30 seconds each.

## Figures
- A loan payment is interest (spending) and principal (saving), with a personal switch, on by default.
- "Frei" counts current accounts by default; money moved to an own account that does not count is saved. A transfer by hand never books on a bank or file account.
- The forecast is contracts, budgets and the person's recent behaviour. A savings rate below −100 % is not shown.
- The spending summary is signed and per currency. Savings goals use the goal's own currency; nothing moves money.
- Prices are the plain close with splits taken back; dividends stay trades.

## App, pages, AI
- The look is the base's family look with a black accent (`#121212`); JulOS may frame the app.
- A list is raised rows in a tray. Looks are compared on the development server only, never by a setting.
- A job is a form post, a redirect and a live part that the page reads again; live progress is kept per person in memory and gone a minute after it ended; without script the page refreshes.
- The restore asks for the same file again. The export is a temporary file, sent once, then deleted; leftovers are swept after an hour.
- Stopgap of base 1.x: the base has no "this once" proof; FinTS tries are counted by the app.
- AI is off until the person turns the tools on; a model reads and makes small writes of the person's own data, never money, credentials or rights. An owner with AI tools off is hidden from a guest's AI.
- The coach lives in the AI app. Notices carry no amount and no name; no e-mail.
- Taxes are off by default. The bank-statement PDF readers stay few (a credit card statement only).

## Merchant logos
- A merchant's logo or picture is the person's content, not a symbol of the app. Fetched only on the person's action, never while a page is shown; kept and served by the app; public https addresses only; every redirect checked.
- The bytes decide the type: PNG, JPEG or WebP by signature, at most 256 KB and 1024 × 1024, no SVG, `nosniff`. No image codec of our own.

## Running it
- PostgreSQL is used without JIT (`jit=off` on the app's connection): the queries are short.
- The .NET heap ceiling is 224 MB: a 100 000-row file must import (it failed at 208 MB). Measured 2026-12-29: the import peaks at 285 MB and fails at 160 MB; lower the dry run's memory, not the ceiling. The garbage is let go first.
- Test packages (`xunit.v3`, `Mvc.Testing`) are in `tests/` only, never in the image.
- Picture tests use public resolver addresses (8.8.8.8, 1.1.1.1) because documentation ranges are refused.
- The image is published on every version tag to `ghcr.io/juloc/finance`, installed with `store/install.json`; the database comes from the shared PostgreSQL.
