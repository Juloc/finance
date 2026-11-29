# Questions for the owner

Collected while building ([BUILD-PLAN.md](BUILD-PLAN.md)); asked in batches, never one at a time. Each question has a proposal, so the build can go on with the proposal until he answers. An answered question moves to the decisions of the document it belongs to and leaves this file.

| # | Phase | Question | Proposal (used until answered) |
|---|---|---|---|
| 2 | F | The forecast's seven open questions in FullWorth #223 | Decided in the design of milestone 6 (below); #223 had no proposal of its own, so they are this design's |

## Answered (2026-11-28, by form; to be moved into ARCHITECTURE 6 and the phases' designs)

- **The FinTS bank's real name (B5, question 3):** yes, it is shown as the institution of its accounts (SEC-06). `FinTsBanks.Default.Name` is the bank's real public name; the decision and its limits are in DECISIONS.md.
- **Depot prices (E3):** a free price source like FullWorth's Yahoo preset (no key; found by the ISIN). Only the security's ISIN goes out, never a quantity or a value; values are computed in Finanzen. The owner: "kann ja einfach nur abfragen und selbst berechnen".
- **base 0.4.7 and 0.4.8:** yes, both; Finanzen replaces its marked transitions then. Passed on to the base's chief.
- **FinTS product id (B5):** use FullWorth's existing registration. It is entered as the setting `bank.fints_product_id` by the owner and never stands in the repository.
- **Enable Banking application (B2):** made by hand, as proposed.
- **Same IBAN as a file account (B4):** the bank always fills a new account; the file is read onto it; the old file account is deleted by the person. As proposed.
- **Sync cadence (B4):** every 6 hours, a person can switch it off, "Jetzt aktualisieren" always works except while a bank rests. As proposed.
- **A noted pending row the bank dropped (B4):** stays, marked "Bank meldet nicht mehr", never counted, and may be deleted. As proposed.

## Decided without the owner, to look at (2026-11-30, phase 0)

| What | Decision | Turn it if |
|---|---|---|
| Kebab-case names | `dev/FakeEnableBanking/` became `dev/fake-enable-banking/`; the C# project file and types keep their names; `docs/` keeps the base's upper-case file names (`BUILD-PLAN.md`, `LESSONS.md`) | the owner wants `docs/` lower-case too |
| Compose database | The minimal Compose file uses the image's user and database (`postgres`), so a development volume from before needs `docker compose down -v` once | a database with data must be kept: set `BASE_DB` for it |
| Dependabot | Monthly, one grouped pull request each for NuGet (no new major), GitHub Actions and Docker (both Dockerfiles); the base's own file is weekly | another interval |
| CI | A second workflow `test.yml` (tests against a PostgreSQL service) beside `build.yml` (build and image), both on push to `main` and pull requests | one workflow is wanted |

## Outside Finanzen (kept here so all questions are in one file)

| # | Question | Proposal |
|---|---|---|
| R1 | Jularr (public) still has the private Gmail address in AGENTS.md, scripts/verify-authorship.sh and a test, and pull request #587 holds commits with the work address (name and employer). school-notes (public) holds the school's intranet host in pull requests #2 and #3. Private, GitHub Support, or delete and recreate? | Make both private now (nothing lost); ask GitHub Support only if they must be public again |
| R2 | FullWorth is private and its current files are clean; its history still holds the real depot, IBAN, town and names. Rewrite the history? | No, private is enough |
| R3 | FullWorth's real-estate test (92.5 m², built 1998, bought 2022-05 for 200,000): real values? | Replace them anyway the next time FullWorth is touched |

## Decided without the owner, to look at (2026-11-30, design of phases C and D)

The owner's mandate of 2026-11-30: questions never stop the build. These were decided by the design of milestones 3 and 4 ([ARCHITECTURE](ARCHITECTURE.md) 13 and 14, [PAGES](PAGES.md)); the pages wait for "Seiten anschauen". Each can be turned.

| What | Decision | Turn it if |
|---|---|---|
| The menu of the whole app | Seven places: Start, Konten, Buchungen, Planung (capsule: Verträge, Budgets, Prognose), Vermögen, Analyse (capsule: Auswertung, Sammlungen), Einstellungen at the foot | he wants Kategorien, Regeln or Händler as places of their own, or fewer or more entries |
| Where Kategorien, Regeln and Händler sit | Einstellungen › Ordnen, and from where they are used (the booking's dialog, the picker) | they should be in the menu |
| Where Sammlungen sit | Einstellungen › Ordnen until Analyse exists, then in Analyse's capsule | they stay under Einstellungen |
| The default categories | FullWorth's 22 roots and their second level, about 70 keys; the grocery sub-tree is Belege's; deleted defaults never return | he wants a different or smaller set |
| Category order | "Nach oben / Nach unten" in the menu, no dragging | he wants dragging |
| The category on a phone | Not a third thing in the row: the mark is the category's symbol when there is no merchant picture; the chip is in the dialog | he wants the chip in the row |
| Order of automatic assignment | The person's rules, then learned ones, then the built-in catalogue; what he set by hand or an import brought is a gate in front, which nothing automatic passes (FullWorth's instance and cloud mappings are left behind) | a rule should be able to override what he set by hand |
| Learned corrections | They are rules too (`origin = learned`), on the merchant if there is one, else on the counterparty and direction; "Immer so zuordnen" shows how many other bookings it changes | he wants "learn" without a visible rule |
| Categories from a Finanzguru file | Matched by name; an unmatched one makes one category of his own; they count as set by hand | he wants unmatched ones left uncategorised |
| Merchants | Made by the person only; spellings match as whole words, longest first (FullWorth matched a substring: `ALDI` hit `ALDIANA`); a merchant's category is a visible rule; proposals are deterministic, "Nein" is remembered | he wants merchants made automatically or substring matching |
| The logo fetch | Only on his action; a fixed list of six icon paths on the typed website, https and port 443 only, public addresses only (checked at the connect), at most 3 redirects each re-checked, PNG, JPEG or WebP, at most 256 KB and 1 024 px, **new: at least 64 px and not wider than 1.25 : 1, at most 64 MB of pictures per person**; the page's HTML is not read; an instance setting `merchants.logo_fetch` turns it off | he wants the HTML read for the icon (better hits, a parser, a site-chosen address) or the limits changed |
| Transfers | Linked by themselves only with account evidence and mutual unique match (FullWorth's rule); pairs he confirmed link by themselves **and may be 7 days apart (new; FullWorth's window is 3)**; a rule for an account not kept here marks later bookings as transfers by itself (FullWorth only suggested); pending rows are never paired | the 7 days or the automatic marking is too much |
| Refunds | Reverse mode only: a refund reduces its original's category; a split original gets it in full on the largest line (FullWorth: in proportion); suggestions by FullWorth's scoring | he wants the other modes or the proportional split |
| Splits | The lines add up to the booking to the cent; two to 50 lines; a line may have the other sign; none on a refund | he wants a free remainder |
| Collections | A booking is in many; membership is the booking's, not a line's; sums per currency and never added across collections; dates are hints | line-level membership or one collection per booking |
| Contracts | One concept (income is `direction = income`); identity is the provider and currency, not the account; days are counted from an anchor so month ends do not drift (a change to FullWorth's stepping); the 35 % tolerance for linking is FullWorth's detection bound; **new numbers: met windows 2, 3 and 7 days, a mark 60 days before a cancellation deadline**; proposals are computed, never stored; detection also runs for incoming payments (new) | he wants income schedules apart, the account in the identity, or other windows |
| Budgets | Scope as FullWorth (AND between kinds, OR inside one); a pending row is not spent; other currencies are not counted and are named until rates exist; `near` at 80 % and `over` at 100 % fixed; **budgets of different periods are never summed** (the page groups by period); budget groups and the cadence inference are left behind | he wants groups, other thresholds or one grand total |
| The future in Buchungen | Computed, nothing stored; contracts that do not count as fixed costs are left out; a budget is one row per period on its last day, reduced by the contracts it covers; a year ahead, then one year more per request up to 10 | he wants the budget spread over days, or no limit |
| Recategorising | Runs in the request after a dry run; `dev/measure.sh` has the target 100 000 bookings under 20 s, a miss moves it to the runner | he wants a progress bar now |
| A request to the base's chief (not the owner) | A category picker as a base part, for Belege too; until then a marked stopgap in Finanzen | |

## Decided without the owner, to look at (2026-11-30, design of phases E and F)

The owner's mandate of 2026-11-30: questions never stop the build. These were decided by the design of milestones 5 and 6 ([ARCHITECTURE](ARCHITECTURE.md) 15 and 16, [PAGES](PAGES.md)); the pages wait for "Seiten anschauen". Each can be turned. FullWorth #205, #204, #201, #209 and #223 hold questions and no answers, and FullWorth's issue #223 names no proposals of its own, so every answer below is this design's.

| What | Decision | Turn it if |
|---|---|---|
| The rate source | The ECB's daily rates through Frankfurter, every currency asked for (so the provider is never told which ones a person holds), a window of 90 days per request, history back to the earliest booking (at most to 1999), the address a setting; **the live address and answer shape are unchecked** (FullWorth used the older address) | he wants another source or none |
| The report currency | A person setting; empty means derived (the currency most accounts declare), EUR only for a person without any account | he wants one fixed currency |
| Incomplete totals | A total with a missing rate or price shows its lower bound **with the words**, and a change, a percentage, a savings rate and a budget's "ok" are not shown at all then; a chart point is a gap, never a smaller number | he prefers to see the lower bound as a normal number |
| Net worth: what counts | Accounts (not hidden, not turned off, not "same money as"), loan accounts as a debt whatever their sign, depots by their positions (an entered balance only when there is no position), assets by their newest value times the share, loans without an account by their debt; nothing counted twice; negative balances count | he wants an account type left out or a different depot rule |
| The history: measured days and the back-cast | Only today is measured (every 6 hours); every other day is computed per source from the balances and bookings and **a measured day is never overwritten**; a source the measurement did not know takes the back-cast. An account whose history starts late makes a jump, **marked** on the chart, instead of cutting the chart where every account has history | he wants the chart to start where all accounts have history, or no jump |
| Balances the back-cast uses | The booked family only (not available or expected ones); all booked bookings including ignored ones and transfers; days after the newest balance are flat | he wants the available balance used |
| Assets | FullWorth's eight kinds, a valuation with two dates (the day it is true, when it was noted), an optional share for shared ownership, the currency fixed after the first value, **no growth rate and no projection**; real estate keeps area, year built, usage and a mortgage link with equity. **Left behind: FullWorth's rental units, leases, rental cashflows, improvements, energy certificates, documents and housing costs** (listed in IDEAS.md) | he wants any of them, which is a real-estate manager of its own |
| The depot: ledger and bank | Trades are the person's story, the bank's snapshots are what is held; they are joined by a pure function, the bank's figure is the truth of today, and the part the trades do not explain is shown, not stored. **A purchase found in a giro booking is only a proposal**; nothing is applied by itself (FullWorth applied the confident ones) | he wants the confident ones applied automatically |
| Depot prices | The free source of FullWorth's Yahoo preset, found by the ISIN, **only the ISIN, then the symbol and two timestamps leave the server**; on by default (his answer of 2026-11-28), switchable for the instance and for each person; the bank's own price is the second source and a typed price the third; a price older than 10 days is no price; a listing in pence is converted; the source is unofficial and **unchecked live** | he wants no outside call by default, or another source |
| Performance | Time-weighted and money-weighted return as FullWorth computed them (a money-weighted one that has two answers is "nicht verfügbar"), for the securities only (cash is not in it), a dividend as a return, windows 1 month to since the start; **no benchmark, no watchlist, no broker import** | he wants any of them |
| Loans | One concept (FullWorth had loans and liabilities); an overdraft is an account, not a loan; a loan always has a typed remaining debt, the plan is optional and rolls forward from the newest figure, **a special repayment or a rate change is a new figure, not a model**; no effective annual rate; the payment dates are counted from the first one (no drift at month ends: a change to FullWorth's stepping); the payments come from a contract, not from the loan | he wants special repayments, variable rates or the effective rate modelled |
| Analysis: what is spending | Booked rows of `counted_rows` only; spending is the net of the period (refunds reduce it) and 0 for a category with more refunds than spending; **the `savings` category tree is "Zurückgelegt", not spending**; the savings rate is (income − spending) / income and may be negative; income is every positive row that is not a refund | savings should count as spending, or a friend's repayment as a refund by itself |
| Periods | Day, week (Monday), month, quarter, year, the last 12 months, a custom range, and the pay cycle from the largest active monthly income contract (no chip without one); an unfinished period is compared with the same days of the last one | he wants a setting for the pay day |
| What the analysis leaves out | FullWorth's chart builder, saved analyses, Sankey, donut and the "forecast preview"; a view is saved as its address | he wants a Sankey or saved views |
| Every figure leads back | A figure opens Buchungen with the same filter and `counted=1`, and the list's sum equals the figure | |
| Colours | No figure is red or green for good or bad; a change is an arrow and a number | he wants tones on changes |
| The forecast (FullWorth #223's seven questions) | 1 liquid accounts (current, savings, cash, wallet), a choice of any; 2 a budget is a row at the period's end in the list and an even daily share in the curve; 3 30 days, 3 months, 1 year, "+ 1 Jahr" to 10 years, solid for 90 days and dashed beyond, thinned to weeks after a year; 4 a band between the plan and "only contracts and income", no statistics; 5 a late row counts on today, a late income only in the upper edge; 6 two scenarios, "ohne Vertrag" and "einmalige Zahlung", kept in the address and never stored; 7 Planung's capsule | he wants other accounts by default, statistics in the band or more scenarios |
| The forecast's start | The booked balance (not the available one, which already holds the pending rows); a correction to the balance in Buchungen' future, which used the current one | |
| Foreign money in the future | Converted at today's rate and labelled an estimate | he wants a forward rate |
| Insights | **Kept as a computed list of hints, not as a stored feed:** budget near or over, contract deadline, missing payment, price change, transfer candidates, a bank that needs him, the forecast going negative, spending well above its usual, incomplete data; "Ausblenden" for 30 days; no snooze choice, no feedback; the same functions feed the notices of milestone 7 | he wants the old feed with snooze and feedback |
| The start page | Five tiles (Vermögen, Verfügbar, Diesen Monat, Budgets, Als Nächstes) and a card of hints, **fixed**: FullWorth's widget editor, catalogue and per-widget settings are left behind | he wants to arrange or hide tiles |
| Base parts | A line chart with gaps and negative values, a dashed segment, a band, markers, a bar chart, a period stepper and a second line on `numberBox` are requested at the base's chief; until then marked stopgaps, the forecast page last | |
