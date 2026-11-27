# Inventory: what FullWorth's finance part holds, does and is set to

Read on 2026-11-27 from the FullWorth repository (Juloc/FullWorth) at commit `070db14e` (release 0.90.0), read-only, from the code and nothing else. Nothing was run, and FullWorth's real data was not read. The counts are rough: scripts over migration files and route maps.

Caddy found two real bugs only on switch day, because the settings of the old installation had not been compared, only its data. This inventory is there so that does not happen again. It is the input for [ARCHITECTURE.md](ARCHITECTURE.md) and, on switch day, the checklist. No data is taken over from FullWorth (SCOPE.md), so the risks that matter are the settings, clamps, keys and quirks that Finanzen has to get right on its own.

| File | What |
|---|---|
| [inventory/data-and-rules.md](inventory/data-and-rules.md) | Entities, special cases (each with file:line), the money rules and one rule per defect of FullWorth's `IMPROVEMENT_PLAN.md`, background jobs, settings, links into receipts and salary |
| [inventory/bank-and-import.md](inventory/bank-and-import.md) | Enable Banking, FinTS (ING), file imports (CSV, PDF, MT940/CAMT, Finanzguru, depot), every setting with its default and the clamps in code, quirks, tests worth copying, a switch-day checklist |
| [inventory/pages.md](inventory/pages.md) | The menu, every finance page with what it shows and does, cross-page features, what is half-built or duplicated |

## In one page

**Size.** About 85 finance tables (of about 153), about 380 finance routes (of about 650), 16 finance menu entries, about 100 dialogs. FullWorth stores data in two ways (EF entities and raw SQL), and the drift between them was a source of defects. Finanzen has one way only: plain SQL (DATA-01).

**The core model that works and is taken over as an idea:**
- A booking has a signed amount in its original currency, a status (booked or pending) and an external key (`er:`, `fp:`, `fints:`, `finanzguru:` …) that is its identity. A bank's `transaction_id` is never an identity.
- A balance is an append-only snapshot (amount, currency, type, source, date). The current balance is derived by one selection rule and never stored.
- A split is an allocation, a transfer is a group of two bookings, and a refund points to its booking.
- A depot position is derived from a ledger of trades and never stored. Overselling is refused.

**What is taken over as a rule** (all listed in data-and-rules.md, section 3): the five money rules, one rule per finance defect of the improvement plan, about ten more found in code comments.

**Switch-day risks found** (bank-and-import.md, sections 0 and 13):
1. **The bank settings live in FullWorth's database** (`auth.InstanceSettings`), not in files. Dump them and compare them with the new defaults.
2. **The code silently clamps stored settings:** sync at least every 360 min per connection, FinTS history at most 90 days, the wake-up between 5 and 60 min. Take the clamps over, not only the keys.
3. **Enable Banking:** every person has their own application (id and private key, stored encrypted). The new redirect address must be registered with Enable Banking before anything connects, and every consent needs a new authorisation.
4. **FinTS (ING):** the PIN is stored inside the encrypted connection. Connecting again is safer than moving it over. The key of an MT940 row must stay byte-identical (including an old newline-to-space form), or history doubles.
5. **External keys decide identity.** A booking read twice (from the bank and from the Finanzguru export, or after a new consent) must be recognised as one. The same goes for pending rows a bank keeps reporting after booking.
6. **A possible bug in FullWorth:** Enable Banking balance types are stored as the bank sends them (`CLBD` …), but the rule that picks the current balance knows only other names (`closingBooked` …). This has to be checked against the real data before the balance rule of Finanzen is decided.
7. **PDF import** needs `pdftotext`, `pdftoppm` and `tesseract` (German) in the image, or it is dropped on purpose.
8. **CSV** is read as UTF-8 only, and German bank files are often cp1252. **Finanzguru dates** are still parsed with a culture. Both are decided again, not copied.

**Packages (CODE-02):** nothing in banking or import needs a package beyond .NET. Enable Banking (a JWT client of its own) and FinTS are already own code. One thing to fix on the way: FinTS writes `DateTime.Now` in two headers (CODE-05).

**Duplicated or half-built in FullWorth; Finanzen does each of these once** (pages.md, section 5):
- two net-worth histories;
- the depot in two places;
- three ways to connect a bank;
- four import flows;
- three different "forecasts";
- a contracts page that also holds income and price changes;
- a settings page that mixes the installation with finance;
- notifications without an inbox;
- dialogs patched in by DOM injection.

**Belongs to none of the three apps yet:** the tax assistant (later in Finanzen, #232), the Coach and the AI stack (a separate database with 27 tables; in Finanzen through JulOS's AI access, without the operator console).

**Links into the other apps, which become capabilities:**
- Receipts: purchases on a booking, payment links, refunds, and a split line that is a purchase item.
- Pension: a company pension contract points to an asset and a contract.
- Salary: no foreign key, only the income schedules.
- Collections share one table with receipt tags today.

## Open for the design

Each of these is answered in ARCHITECTURE.md, or put to the owner where it is his to decide:

1. **Sharing:** FullWorth has three layers (owner and viewer per account, capability grants, templates). The owner decided: single accounts, one person, read-only or editable (#232). Against DATA-03, see SCOPE.md.
2. ~~Who owns collections?~~ Decided: Finanzen, separate from receipt tags.
3. **Depot:** a ledger of trades as the truth, and a proper table for position snapshots instead of FullWorth's `fints_snapshot` rest rule.
4. **What the "balance check" of the Finanzguru import is:** the code has three mechanisms (a recomputed anchor balance, a flag for the balance history, a three-step link and merge of accounts). The design defines one.
5. ~~Enable Banking: one application per person or per installation?~~ Decided: one per person.
6. **PayPal booking dates** (FullWorth#109): needs a raw provider row.
