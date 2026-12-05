# Scope: what we build now

One page, to keep us on track. **This file says what we build right now and wins whenever a wish and this page disagree.** A new idea goes into [IDEAS.md](IDEAS.md), not into code. The owner decided the content on 2026-11-27, one question at a time; the decisions are in Juloc/FullWorth#231 and #232 and at the end of this page.

Status: **scope agreed, nothing built.** The repository holds only the start project of the base. The next steps are the inventory of the old app ([INVENTORY.md](INVENTORY.md)) and then the design in [ARCHITECTURE.md](ARCHITECTURE.md). No feature code comes before the design.

## What this app is

**Finanzen** is the money app of the family: accounts, bank connections, bookings, categories, contracts, budgets, wealth, depot, loans, analysis and forecast, for one person and the people they share single accounts with. It replaces the finance part of FullWorth. Receipts go to their own app (Belege), and so do salary and pension (Gehalt).

## Goal

1. Every number is right. Each one can be traced to its bookings, and an amount is never rounded, converted in place or guessed.
2. Data arrives by itself from the banks. Files (CSV, PDF, CAMT/MT940, the Finanzguru export) are the way in for everything else.
3. It looks and works like the other apps of the family (base, sign-in through JulOS), on the phone and on the desktop.
4. It runs alone. The other apps (Belege, Gehalt, JulOS) only add comfort through capabilities.

## The way

- **A new app next to the old one.** It is built on the base and developed only against **test data and test banks** on the development machine. The real FullWorth and the real bank accounts are not touched by development.
- **FullWorth keeps running** until this app can do everything in "Version 1.0" below. After the switch it stays on for Belege and Gehalt until their apps exist, with its finance pages read-only.
- **Nothing is taken over from FullWorth** (owner, 2026-11-27). Its finance data is little more than connected accounts and broken Finanzguru imports. Finanzen starts empty: the banks are connected again and the Finanzguru export is read in again, into the new app. There is no export from FullWorth and no import of its data.
- **The switch happens only with the owner's yes.** Finanzen must show the same balance as the bank on every account first. FullWorth's finance pages stay readable as the way back until the owner says they can go.

## Version 1.0: the app that replaces the finance part of FullWorth

Only one milestone is open at a time. Each one ends in something that runs against the test data and can be shown. **Before a milestone is built, its pages are designed with the owner**: one page after the other, each with three clickable drafts, and the owner picks one (decided 2026-11-27).

| # | Milestone | Done when |
|---|---|---|
| 0 | **What the base and JulOS bring** (each when an app needs it) | Background jobs are built in this app first (ARCHITECTURE 6.3) and move to the base once Caddy and Finanzen both have one. Push comes with milestone 7, capabilities with 8, passkeys before the switch. AI access comes through JulOS. No file store is needed. |
| 1 | **Core: accounts, bookings, the money rules, import from files** | Manual accounts of every kind with their own currency, balances, bookings with the amount in their original currency and split lines. Import of CSV, MT940/CAMT and the **Finanzguru export with its balance check**, each with a dry run first and idempotent (a second run changes nothing), with rollback and audit. The money rules below each have a test; every endpoint has an isolation test. |
| 2 | **Bank connections** | Enable Banking (current accounts, savings, credit cards): connecting, consent renewal, sync by the app's own background runner, pending against booked with its pairing rule. Then FinTS (the FinTS bank, including the depot). Tried against the providers' sandboxes and recorded answers. A real bank is used only with the owner's yes, and he types every credential himself. |
| 3 | **Categories, rules, merchants, collections** | Rules by merchant, text and IBAN; merchants recognised; any booking can be corrected by hand; a collection is a second assignment beside the category. |
| 4 | **Contracts and subscriptions, budgets** | Recurring payments recognised, the cost per month and per year, the next due date, the notice period. Budgets per category and period, with what is left. |
| 5 | **Wealth, depot, loans** | Exchange rates (fetched by the background runner). Net worth over all accounts and its history (each day at that day's rate; a missing rate marks the day as incomplete). Depot with positions and prices. Assets entered by hand. Loans with a repayment plan and the remaining debt, counted as debt in the net worth. |
| 6 | **Overview, analysis, forecast** | Balances, income and spending, by category and merchant; every number opens its bookings. A forecast page from contracts, budgets and the usual income (Juloc/FullWorth#223). |
| 7 | **AI help and push notices** | Category suggestions and the coach through JulOS's AI access (no AI bridge of its own), each off until the person turns it on; the AI always leaves a log, can be undone and tells the person. Notices: amounts and names only in the in-app inbox, push without them, no e-mail. Taxes (annual summary, exports) are in 1.0 and off by default. Push for a large debit, an exceeded budget, a contract that is due, and a bank consent that runs out. |
| 8 | **Sharing and capabilities** | First DATA-03 and SEC-03 are changed in the base (ARCHITECTURE 7). Then single accounts with their bookings, budgets and contracts shared with a person, read-only or editable; everything else stays private. The capabilities in the table below are offered and used. |
| 9 | **The switch** | The real banks are connected (the owner types every credential himself), and the Finanzguru export is read in. On every account, the balance in Finanzen equals the bank's. The way back is written down. Then the owner's yes. |
| 10 | **Export of all data** (the last feature of 1.0) | Everything a person has in Finanzen can be written to one file (no secrets, second factor, audited) and read in again through the same ingest path (ARCHITECTURE 11). Bank statement PDFs (bank-specific readers) are not in 1.0 (owner, 2026-12-04). |

### Done for 1.0 when all of this works, on the phone and on the desktop

1. Opened through JulOS, I am signed in at once. Without JulOS I sign in with my own account and a passkey or second factor.
2. My accounts update themselves from the banks. When a consent runs out, I hear about it before it does.
3. Every balance equals the bank's. If a rate or a booking is missing, the app says so and does not guess.
4. I see where my money goes, by category and merchant, and every number opens its bookings.
5. I see my contracts with their cost and notice period, and my budgets with what is left.
6. I see my net worth over the years, including the depot and the loans.
7. I see how the coming weeks will probably go.
8. I share one account with one person, and they see nothing else.

## Capabilities (comfort, never a condition)

The names and fields are fixed in milestone 8 as files in `base/docs/capabilities/`.

| Finanzen offers | Used by |
|---|---|
| Search bookings (date, amount, merchant) | Belege: match a receipt to a booking. Gehalt: find the salary payment on the account |
| Balances and net worth | JulOS start page, Gehalt's pension forecast |
| Fixed costs and contracts | Gehalt: what is left of the net pay after fixed costs |
| Spending per category per month | Gehalt (earnings against prices), reports elsewhere |

| Finanzen uses, when present | From | Without the other app |
|---|---|---|
| A receipt with its items on a booking, read from Belege (Belege holds the link; Finanzen stores nothing of Belege) | Belege | the booking alone |
| The expected salary (when, how much net) for forecast and budgets | Gehalt | an estimate from the last payments |
| Gross and net per month for the savings rate | Gehalt | the incoming payments only |

**The boundary with Belege** (agreed with its project chat, 2026-11-27):
- A receipt is a *link* to one or more bookings, held by Belege and confirmed by the person. Finanzen offers the search, and Belege proposes the match.
- No split lines from receipt items in 1.0. Later, Belege may at most *propose* a split; the person applies it as a normal split, which then belongs to Finanzen.
- Cash receipts create no bookings. A door "a booking on a cash account" is a later idea.
- Each app has its own categories and merchants. A mapping between them is a later capability.

## Rules that are special to this app

These are the money rules FullWorth learned, each the result of a real defect (FullWorth `CLAUDE.md` and `docs/IMPROVEMENT_PLAN.md`). They are taken over and not invented again:

- **Imported numbers are parsed by one parser that knows no culture.** `"1234.56"` must never become `123456`.
- **An original-currency amount is never overwritten by a conversion.** A conversion is a derived value.
- **An account's own balance reaches the person without any manual step after an import.**
- **A missing exchange rate marks the result as incomplete.** It is never treated as 1:1 and never as 0.
- **A historical value is kept as of its date.** The past is never recomputed with today's rate.
- **Sharing narrows DATA-03's "read and change":** a person with change rights on a shared account may book, split, categorise and note, but may not import, roll back, connect a bank, delete or share. What they make on the account belongs to the account and both see it, **but the owner's own rules, merchants, contracts and transfer rules never answer a guest's booking**: it is assigned nothing until the owner applies her rules or links it by hand, so a guest can learn nothing of the owner's plans from what he books.
- Amounts are exact decimals (`numeric` in PostgreSQL, `decimal` in C#), never floating point.

## Out of scope for 1.0

- Real-estate, depot (benchmark, watchlist, broker import) and analysis (Sankey, saved views, chart builder) extras of FullWorth: after 1.0 ([IDEAS.md](IDEAS.md), owner 2026-12-04).
- Bank-statement PDF readers: not in 1.0 (owner 2026-12-04).
- Pension and the pension statements: the Gehalt app.
- Receipts, purchases, prices, Paperless, Amazon: the Belege app.
- A new feature in FullWorth itself: FullWorth only gets bug fixes from now on.

## Open questions (each with a proposal; they do not block the inventory or the design)

1. ~~Sharing against DATA-03~~ decided by the orchestrator: no exception here; DATA-03 and SEC-03 are changed in the base before milestone 8, agreed with the base's lead and the owner.
2. ~~Bank code against CODE-02~~ checked in the inventory: nothing in banking or import needs a package beyond .NET.
3. ~~How we get to the server on switch day~~ answered (owner, 2026-12-04): Finanzen 1.0 runs as its own stack on a new subdomain; FullWorth's finance pages stay read-only until the owner's yes.

## How we work here

1. **Inventory first** ([INVENTORY.md](INVENTORY.md)): everything FullWorth holds, does and is set to, including settings, timeouts, provider quirks and special cases. In Caddy, two real bugs showed only on switch day because settings of the old installation had not been compared.
2. **Then the design** in [ARCHITECTURE.md](ARCHITECTURE.md): the data in plain SQL; how a booking comes in, is checked, kept and corrected; how a bank sync runs and recovers; what is read from FullWorth and what is not; how sharing fits DATA-03. The orchestrator reads it, the corrections are worked in, and then it counts as accepted.
3. **Then one milestone at a time:** first its pages with the owner, then the build. Tests cover what protects and the pure logic (all money rules); everything else is checked by running it against the test data, at phone width and wide, light and dark. Docs change with behaviour, in the same commit.
4. **A milestone is done** when its smoke script in `dev/` is green, its tests pass, [STATE.md](STATE.md) says what was built and, explicitly, what was **not** checked, the pages have been looked at, and an **independent security review** has run and its findings have been worked off (table in STATE).
5. **Measured, not guessed:** a `dev/measure.sh` with fixed targets (idle CPU, memory, database size, a sync of many bookings) that prints PASS or FAIL.
6. **Who:** this project's chat plans, writes the design and reviews. Agents build one step at a time, each step ending in a commit and a short report. Releases, the GitHub repository, the image, the deployment and anything real (FullWorth, the banks, the server) need the owner's yes, each time.

## Decisions of the owner (2026-11-27, asked one by one)

- Three apps instead of one: Finanzen, Belege, Gehalt. Each has its own container and its own PostgreSQL database on the base, sign-in also through JulOS, and they exchange data only through capabilities. Finanzen comes first. (#231)
- Version 1 holds almost the whole finance part of today; taxes come later; pension goes to Gehalt. The switch happens only once everything is done; the data comes through an export file from FullWorth, repeatable. No AI bridge of its own. (#232)
- **Nothing is taken over from FullWorth**: no export there, no import here. The banks are connected again, and the Finanzguru export is read in again. Exporting all data is a feature of Finanzen and comes last. This replaces the export file of #232.
- **Collections belong to Finanzen** and hang on bookings. Belege gets tags of its own; linking the two would be a capability, later.
- **Enable Banking: one application per person**, as in FullWorth, because free private use only covers the accounts of the application's owner.
- The repository is called `finance` (public, MIT), the app is called "Finanzen". The old private repository of that name is now `finance-2025`.
- The pages are designed **before each milestone**, three clickable drafts per page.
- For now this is **planning only**: inventory and design. The build starts when one of the two building slots of the family plan is free.
