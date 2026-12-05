# Questions for the owner

Collected while building ([BUILD-PLAN.md](BUILD-PLAN.md)); asked in batches, never one at a time. Each question has a proposal, so the build can go on with the proposal until he answers. An answered question moves to the decisions of the document it belongs to and leaves this file.

| # | Phase | Question | Proposal (used until answered) |
|---|---|---|---|
| 2 | F | The forecast's seven open questions in FullWorth #223 | Decided in the design of milestone 6 (below); #223 had no proposal of its own, so they are this design's |

## Answered (2026-12-04, form round via the JulOS chief)

- **Stack:** Finanzen 1.0 runs as its own stack on a new subdomain; FullWorth's finance pages stay read-only until the owner's yes.
- **After 1.0 (IDEAS.md):** FullWorth's real-estate extras, the depot extras (benchmark, watchlist, broker import) and the analysis extras (Sankey, saved views, chart builder).
- **AI category suggestions and the coach are in 1.0**, each off until the person turns it on.
- **The AI rule applies:** the AI may do everything, but always with a log or archive, restorable, a history, and a notice when it did something. The base builds a shared "AI changes" part; Finanzen uses it once it is on base dev.
- **Taxes are in 1.0**, off by default.
- **Notices:** amounts and names only in the in-app inbox; push goes without them.
- **Delivery:** the in-app inbox plus the hub's push, no e-mail.
- **No bank-statement PDF readers in 1.0.**
- **Every row below "decided without the owner" stands for 1.0;** the owner changes them when he sees the pages live.

## Answered (2026-11-30, in chat)

- **Contract detection:** one proposal per amount (two plans of one provider are two proposals), as built.
- **Menu:** seven places as built; Kategorien, Regeln and Händler stay under Einstellungen › Ordnen.
- **Start page:** a **full editor** (arrange, hide, add, configure widgets), designed in ARCHITECTURE 16.11.
- **Colours:** no red or green for good or bad; a change is an arrow and a number, as built.
- **Transfer offers:** get "Keine Umbuchung", which hides the pair for good (16.11).
- **UI feedback (the owner's rule):** every load shows a skeleton or progress, long jobs show live progress (n of m, the step), every action ends with a visible result; showing nothing is wrong.
- **A test copy** with the owner's own Finanzguru export on this machine comes after phase I, before the first release.
- **The ~150 choices decided without the owner** are asked later, all of them, in forms; until then they stand.

- **The names of the two sharing rights:** **Lesen** (`viewer`, en "Read") and **Schreiben** (`editor`, en "Write"), in the dialog, the chips, the invitations, the settings and the texts. This replaces "Nur lesen" and "Mitbearbeiten".
- **Where Finanzen's work goes (agent rules 1.2, C-04):** every phase is pushed to `dev`, with a dev pre-release (`v0.1.0-dev.N`) after each finished and reviewed phase; `main` gets the first real release only after phase K, with the owner's yes in this chat. This replaces "commit to main" of the mandate.
- **Capabilities between family apps (I):** yes, the owner's rule. The admin binds two apps once; a pair key then opens the data of all people of both apps, with no yes per person. **What makes it safe, in the owner's words: every person automatically sees their own linked data and no other.** So the protection is the consumer's: a consumer asks with `person=<hub sub>` of the signed-in person and shows a row only when its `person` is that person; a row with another person or none is dropped. Finanzen as provider marks every row with its `person`, never answers a share's data, and keeps the narrow field lists of ARCHITECTURE 19.2; Finanzen as consumer (Belege, Gehalt) filters as above, with a test that person B never sees a row of A even when the provider sends it.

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

## Decided without the owner, to look at (2026-11-30, B-pages)

| What | Decision | Turn it if |
|---|---|---|
| Where the bank pages live | One page `Einstellungen › Bankverbindungen` holds connections, the Enable Banking application and the sync switch; the callback leads into it | the owner wants the application on its own page |
| FinTS entry | "Per FinTS" is always in the bar, even where the installation has no product id (the error says so) | it should be hidden without a product id (needs an answer of the server) |
| Warning on Konten | A bank account's warning is a line of its own under the second line, not in place of "aktualisiert vor" | the original rule (replace the text, ellipsis on a phone) is wanted |
| Choosing accounts | New account, one of the person's own empty manual accounts, or not this one; done in the app after the callback, not on the callback page | only new or skip |
| "Heute" in the bar | Always in the bar, visible only when needed, so the bar keeps its height (a small permanent gap under the search) | the chip may push the list, or the base offers a slot |
| Countries in the bank choice | A fixed list of 18 European countries, Germany first | other countries or the provider's own list |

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
| "Keine Kategorie" | Sets no category and no source, so a recategorising may give one again (a protected "none" would need a source without a category) | he wants "none" to stay |
| A file's category text | The sub category is matched to his categories by name first, then the main one; a name none has makes one category of his own; they count as set by him | he wants unmatched ones left alone |
| Reapply and transfers | A rule that only marks a transfer leaves the category to the learned rules and the catalogue; a recategorising also marks and unmarks transfers that a rule made | transfers should only be marked on arrival |
| Own rules | At most 500 per person | he needs more |
| Pictures | At most 64 MB of pictures per person; a fetched logo must be at least 64 px and at most 1.25 : 1; his own upload only the size and 1 024 px | he wants other limits |
| Review of transfers | An offered pair has "Verknüpfen" only; no "Keine Umbuchung", since a "no" would need a table of its own | he wants offers to be dismissable |
| Start | Lists what waits (categories to check, transfers offered) until the overview of milestone 6 | he wants it empty or different |
| Menu highlight | Kategorien, Regeln, Händler and Sammlungen mark Einstellungen as the current place | they should have places of their own |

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

## Decided without the owner, to look at (2026-11-30, design of phases G, H, I and J)

The owner's mandate of 2026-11-30: questions never stop the build. These were decided by the design of milestones 8, 10, 7 and the tax ([ARCHITECTURE](ARCHITECTURE.md) 17 to 20, [PAGES](PAGES.md)); the pages wait for "Seiten anschauen". FullWorth #212, #213, #214, #208 and #215 hold questions and no answers; each of their questions is answered by these rows. Each can be turned.

| What | Decision | Turn it if |
|---|---|---|
| A shared account in the guest's own figures | **No.** The guest sees it on Konten and in Buchungen under its own filter; his net worth, analysis, forecast, budgets, hints, start page, export, tax overview and capabilities are his own rows only, so no figure mixes rows of two people. An idea with a per-share switch is in IDEAS | he wants a shared joint account in his own analysis |
| What a guest who may change can do | The four of the scope: book (a manual booking on a manual account), split, categorise (no "always like this"), note. **Not** delete, **not even a booking he made himself**; "ignore", transfer, refund, collections, rules and merchants are the owner's | he wants the guest to delete his own manual bookings |
| Two people editing one booking | One note and one category; a change carries what the person read, and a booking changed meanwhile is refused with the current row (`booking.changed`) | he wants last-write-wins |
| Inviting a person | By the person's **exact sign-in name**, a second step that the invited person accepts; nothing is readable before; the person must have signed in once; an unknown name is not told apart from the owner's own; step-up for giving access; 5 people per account, 14 days for an invitation. A **people picker** is asked of the base | he wants a share without the invitee's yes, or a link |
| Budgets and contracts of a shared account | **Full** only when every account they count is shared (the guest sees the owner's figure), **partial** (name and period, no figure) when some are, **nothing** otherwise (a budget over all accounts is not shown); always read-only | he wants a partial budget with the figure of the shared part |
| The export's format | One ZIP: `manifest.json` (version, sha256 per file), one NDJSON file per kind, the merchants' pictures, two CSVs **for people only**, a README; ids kept; sorted, so two exports of the same data are equal | he wants a single JSON file or XLSX |
| What an export leaves out | `raw`, every IBAN token, every bank table, the plans of imports, notices, AI and capability data, **the shares**, other people's rows; a `ExportCoverageTests` fails for a column that is neither exported nor excluded with a reason | he wants shares or a person's IBANs in it |
| A restore | **Adds what is missing, never changes what exists** (so it is idempotent and safe on a non-empty database), ids kept (a row whose id belongs to another person is refused), bank accounts come back as file accounts without a connection, a rule on an IBAN comes back disabled, import history and audit are exported as records and not restored | he wants "make it equal" (overwrite), or new ids so a file can be copied to another person |
| The export's second factor | **Fresh every time** (a step-up the base is asked to consume), 3 per hour, the file is never kept, so "offered once" is "the answer is the file" | the five-minute window of the last confirmation is enough |
| Pair keys and whose data | The contract's key belongs to a pair of apps, the data to a **person**: the consumer sends the person's hub `sub`; Finanzen answers only for a person who said **yes** in Einstellungen › Apps (a key made by hand is its own yes); nothing of a share is ever answered. The base is asked to write this into CONTRACT 4 | he wants an installation-wide yes by the administrator |
| What the booking search returns | id, day, amount, currency, counterparty, **purpose**, status, direction, account (name only with a `detail` grant); not the note, the category, IBANs, `raw` or the contract link. The purpose is in because invoice numbers are in it | he wants no purpose, or the category too |
| The lookup of a booking by id | Always an answer for an id that once existed: the booking, `replaced` with the new id, or `gone`; an id that never existed or is another person's is the same JSON 404 | |
| The salary from Gehalt | Used **only when the person has no income contract**, as the pay day and one monthly row; an income contract the person has wins; gross and net shown as a quiet line beside the savings rate, never inside it | Gehalt should win over a contract |
| Receipts from Belege | Read-only card in the booking and a mark in the list; **nothing stored**; no "with receipt" filter (it would need the link here) | he wants the filter, with the link kept in Finanzen |
| The category suggestions through the hub's AI | **Only on his action**, never scheduled; only the bank's counterparty text (normalised), the direction and the MCC leave, with the default categories' keys as the only allowed answers; never an amount, a day, a purpose, a note, an IBAN or a count; answers are proposals, shown grouped, accepted by him through the normal route; a "no" is remembered | he wants it automatic after each sync |
| The coach | A side panel for questions about his own figures. **Level 1 "Nur Zahlen"** (period totals, per category, savings rate, net worth as one figure, counts of budgets and contracts) and **level 2 "Mit Namen"** (top merchants by his own merchant names, contract and budget names, custom categories); **never** a booking, purpose, note, counterparty text, IBAN, account or bank name, his name. No tools, no stored conversation (the panel's history lives in the page), 20 questions a day, "Zahlen ansehen" shows the exact context; FullWorth's reviews and ratings of single bookings are left behind | he wants a stored history, or the coach to see single bookings |
| AI consent | Off until he turns each feature on; the card shows what leaves with **a real example from his own data**; a change of what leaves asks again | |
| Which events notify | Large debit (**off**, with his own threshold, bank-synced rows of the last 7 days only), budget near (80 %) and over, contract due in 3 days, payment missing, notice deadline within 14 days, bank consent ending within 7 days, a bank that needs him, three failed syncs in a row, a share invitation. **Not**: new bookings, a forecast going negative, data hints | he wants more, or fewer |
| What a notice says | **No amount and no name**, in the inbox as in a push; the words and figures are made when it is read, so a notice stores only its kind and the row it is about | he wants amounts in the inbox |
| Where the inbox sits | A dialog from a card on Start (and `#/inbox` for a push), not a place of its own; a menu badge is asked of the base | he wants a bell in the head or a place in the menu |
| Push | The in-app inbox is complete first; push is one more delivery behind an interface, **on only when the base and the hub can send** (the hub's `notify` does not exist yet) | he wants e-mail |
| The hub's start card | Built by JulOS as a consumer of `finance.balances` (net worth, change over 30 days, a series), only for a person who said yes. **The hub's state for the app holds nothing private** (last sync, a count of connections needing action, launchers, an export link) | he wants figures in the hub's own state |
| Taxes: where | **Analyse › Steuern**, the third entry of the capsule, switchable off in Einstellungen; not an eighth place of the pill | he wants a place of its own |
| Taxes: what it is | A cautious sorter of his own booked expenses into FullWorth's 14 tax codes for one year with a summary and exports; **no calculation, no saving figure, no filing, no income, no capital gains, no receipts of its own**; "möglicherweise steuerlich relevant, keine Steuerberatung" everywhere | he wants an estimate of the refund or Anlage KAP |
| Tax years | The rules are written for **2025 and 2026** (`DE-2026-v1`); other years answer "nicht unterstützt" | he wants earlier years, with the same list |
| Tax rules | FullWorth's keyword families and scores, the 0.40 floor, the 0.95 cap, the bonuses, **plus a table from Finanzen's category keys**; the single words `dock` and `office` only as phrases until measured; a suggestion is never confirmed by itself; "Immer so" / "Nicht mehr vorschlagen" are visible mappings that never touch a decided row | he wants the single words back, or AI refinement (an idea) |
| Tax exports | CSV (`;`, UTF-8 with mark, **confirmed only** unless he ticks suggestions), JSON, and a **print view** for the browser's PDF (no PDF writer: CODE-02); the second factor; a receipt bundle is an idea | he wants a PDF or a ZIP of receipts |
| Tax notices | None; a hint "Steuerjahr prüfen" in December and January on Start | he wants a push |
| A booking's percentage for business use | His figure, never invented; the eligible amount is computed (half away from zero, once per candidate), not stored | |
| Taxes: the build's own choices (J, 2026-11-30) | **Words are whole words, German compounds by their last part** where the list says so ("Haftpflichtversicherung" is an insurance, "Versicherungsmakler" is not); the daily job has **no cursor** (a run is idempotent); **"Steuerdaten löschen" keeps the two switches**; the checklist asks about arbeitsmittel and software **while they stand at 100 %** (nothing stored for "looked at"); a manual case turns an existing suggestion or rejection into the confirmed one; the CSV for the tax return is **German whatever the language** and has **no disclaimer line** (the JSON and the print view have it); the cases of a year are reached from **a list with three states** (Zu prüfen, Bestätigt, Nicht relevant) | he wants the words of the file in his language, the disclaimer in the CSV, or a button on every row |
| Taxes: the row's buttons | **"Bestätigen" and "Nicht relevant" are in the case's dialog and in the selection bar**, not on every row (the base's list row is one button) | he wants them on the row (a part the base would have to make) |
| Taxes: years offered | The years that have rules (2025, 2026) up to this year, also when nothing was found yet, so a person can press "Jahr prüfen" | he wants earlier years |
| What the base, JulOS, Belege and Gehalt must provide | The list at the end of ARCHITECTURE 19 (people picker, `HubAi`, `notify`, the capability store and the rule for the person, a fresh-use step-up, a menu badge, a side panel; JulOS's card and pair keys; Belege's `receipts.documents`; Gehalt's `compensation.salary`). Each has a marked stopgap in Finanzen until then | |

## Decided without the owner, to look at (2026-11-30, review fixes of milestone 3)

| Question | Decided | Change it if |
|---|---|---|
| Caps per person | 500 own rules (merchant rules count), 1 000 categories, 20 000 merchants, 500 collections; a file past the category cap leaves the rest uncategorised | he has more, or wants the import refused |
| Paging | The category, merchant and collection lists stay unpaged at these sizes; **20 000 merchants in one list is heavy for a phone**: paging or a search-first merchant list is the next step if anyone gets near it | a list gets slow |
| In-request scans | One preview or recategorising per person; the second gets 429 `rules.busy`; 30 s per statement | a rule check on a huge account needs longer |
| Rollback and transfers | An import's rollback frees the partner of an auto-linked leg (it becomes an ordinary booking), or keeps the mark a file or the person gave it | he wants the pair kept and re-detected |
| Manual link of a pending row | Refused (`transfer.pending`): a pair is two settled legs | he wants to pair pending rows |
| Test addresses for SEC-06 | `PictureTests` use 8.8.8.8, 1.1.1.1 and 2606:4700:4700::1111 because the documentation ranges are refused by design. **Question for the base's chief:** may SEC-06 allow well-known public resolver literals in tests? | the base says no |

## Decided without the owner, to look at (2026-11-30, built phase D)

| What | Decision | Turn it if |
|---|---|---|
| One provider with two plans | Detection judges each size for itself, so Apple-like providers give two proposals | he wants one proposal per provider |
| A merge | The moved payments become the person's own links (`manual`); contracts of another currency or direction cannot be merged | he wants them recomputed |
| A deadline that has passed | For a contract that renews itself the page shows the next deadline that is still ahead; without renewal the one deadline stays as it is | he wants the missed one named |
| "Zahlung fehlt" | An occurrence past its window (2, 3 or 7 days) with no linked booking, not before the day the contract was made or its anchor, up to 120 days back | he wants other windows |
| Budgets: spending | Outgoing bookings and refunds only; an incoming booking that is no refund never reduces a budget | he wants income to count |
| The expected remainder of a budget | One row on the last day of each period (a late one is dated its own day); a contract inside its scope is never counted twice | he wants a daily share |
| The future in Buchungen | Above today, dashed and quiet, a year at a time up to ten years; hidden by "Zukunft ausblenden" and by filters a booking alone can answer | he wants it folded away |
| "Voraussichtlich" balance | Today's booked day end plus the rows of the future, per day; no figure when the rows hold another currency | he wants a figure by rates later (milestone 5) |
| Caps | 500 contracts, 200 budgets | anyone gets near it |

## Decided without the owner, to look at (2026-11-30, built phase E)

| What | Decision | Turn it if |
|---|---|---|
| Rates: the fill | 90 days a request, ten requests a tick, one second apart: 400 days arrive in the first tick, a long history (a booking from 2015) in a few ticks | he wants a faster first fill |
| Rates: Konten's sums | A group's sum in the report currency is shown (marked "≈") only when the group holds more than one currency; the figures per currency are in its tip | he wants it always |
| Budgets and rates | A booking of another currency counts at the rate of its own day in the budget's currency; without a rate it is named, and the budget is "unbekannt" (or "über" when the counted part is over) | he wants foreign bookings never counted |

## Decided without the owner, to look at (2026-11-30, review of phase D)

| What | Decision | Turn it if |
|---|---|---|
| Budgets: a deleted account (decided, changed after review) | The first build let a deleted account leave a budget's scope, so the budget then counted every account. The review's reason: that widened a scope silently. Now an account, a merchant or a collection in any budget's scope cannot be deleted (`*.in_use`), a merchant merge moves the scope, and an import rollback keeps an empty account a budget names | he would rather the budget lost the account and said so |
| The text a contract is found by | A field of its own, "Text im Kontoauszug", set from the proposal or the first name; renaming never relinks | he wants it to follow the name as before |
| Dates of contracts and budgets | From 2000-01-01 to ten years ahead; outside, a clear refusal | he has a contract older than 2000 or a plan further ahead |
| A confirmed cancellation | Needs the last payment day | he wants a confirmed cancellation without a day |
| A day with more than 2 000 real rows of the future | The answer ends before that day and says so; the page asks on | he wants a higher limit |
| The history's walk after the newest figure | An account's balance goes on with the booked rows after its newest measured figure (ARCHITECTURE 15.3 said "flat") | he wants the old flat line |
| A depot with positions | Its value is the positions at the newest prices; an entered balance only counts for a depot with no trade and no report, never both | he wants the entered balance to win |
| Prices | A person's typed price beats the bank's and the source's on that day; a price older than 10 days is no price (the position is then unvalued and the total says so) | he wants a longer carry |
| The price source | Yahoo is the default (his answer of 2026-11-28), switched off by `depot.price_source` = none or a person's `depot.prices`; the live endpoint was never called by the build | the source refuses a server |
| Performance of a depot with a part the bank held before the ledger | The window starts the day after the first report; before it nothing is computed | he wants it started at the first purchase he types |
| Real estate and the rest | Eight kinds with a fixed list of facts each; a loan against a flat shows the equity and is a debt once; nothing of FullWorth's rental, lease or energy-certificate stack | he asks for any of it |
| Loans | A plan is a model and a typed remaining debt re-bases it (special repayments, rate changes, fees are not modelled); a payment below one period's interest is refused | he wants variable rates modelled |
| A depot report with no holding (review of milestone 5) | It makes no snapshot and the net worth says "Depotauszug von …" is missing until a later report has holdings; **a statement that says itself that the depot holds nothing (MT535 `:17B::ACTI//N`, and no holding in it) is a genuinely empty depot: its empty snapshot is written and the value is 0 and complete** (the lead's decision, 2026-11-30); one that says `Y` or has no flag and gives nothing stays missing | he wants every empty statement to be missing, or none |
| The price is the plain close (review of milestone 5) | Split-adjusted, not dividend-adjusted, with the splits taken back; a dividend is a trade | he wants total-return prices |
| A loan nobody can state (review of milestone 5) | A loan with no figure, or whose account has no balance in its currency, makes the total incomplete and is named | he wants it counted as 0 |


## Decided without the owner, to look at (2026-11-30, built phase F)

| Question | Decision | He turns it if |
|---|---|---|
| The forecast question of #223 (open question 2 of the table above) | Answered with the forecast page: the seven decisions of ARCHITECTURE 16.3 are built as written (liquid accounts by default, a budget as an even daily share, 30 days to 10 years, solid 90 days then dashed, a band between "budgets used up" and "only the fixed payments", a late salary only in the upper edge, two scenarios kept in the address) | he wants other accounts by default, a different band or other scenarios |
| Spending "well above its usual" | Only with at least three of the six closed months with spending (a category begun this month is not unusual); 150 % of the median and at least 50 more | he wants a hint for a new category too |
| Analysis periods | Month, quarter, year, 12 months, pay cycle (only with a monthly income contract), a range, everything; a period in progress is compared with the same days of the one before; days as the unit up to 62 days | he wants weeks, or other units |
| A split booking in a drilldown | The list shows the booking whole under each category its lines are in; the figure counts the line (the equality holds for every other cell, to the cent) | he wants the list to show the line only |
| The forecast starts on | The booked balance, never an available one; a skipped contract is removed before the budgets are worked out (so a budget that covers it still spends it); a one-off payment is in the report currency | he wants a skipped contract to free its budget |
| The start page | Hints (five, the rest in a dialog), Vermögen, Verfügbar, Diesen Monat, Budgets (near or over), Als Nächstes; "Kategorien prüfen" stays as a row of its own; nothing to arrange | he wants tiles to hide or move |
| Where Analyse sits | The sixth place of the menu (Start, Konten, Buchungen, Planung, Vermögen, Analyse); Sammlungen is the second entry of its capsule and still reachable from Einstellungen | he wants Sammlungen only in one place |
| The months of Auswertung | Rows with two meters each, until the base has a bar chart | he wants to wait for the chart |
| The stopgap chart | `wealth-chart.js` now draws the forecast too (band, dashed stretch, a chosen day); it goes when the base's chart has the same | |

## Decided without the owner, to look at (2026-11-30, phase G built)

| What | Decision | Turn it if |
|---|---|---|
| What an editor sees of the owner's categories | **The whole tree** (without archived ones), so he can choose one; a reader sees only the categories the shared bookings use and their parents | he does not want the whole tree of categories shown to an editor |
| A guest's change must name the version he read | Yes: 400 without it, 409 with the current row when somebody changed the booking meanwhile; the owner is not asked | he wants last-write-wins for the guest |
| What a guest sees of the owner's other rows | Nothing of the account's links: no contract, no collections, no rules, no transfer partner; a merchant by its name and picture only | he wants the contract of a booking shown |
| What the owner's own rows say about sharing | Nothing yet (no "geteilt mit 2" on his Konten row); the dialog under ⋯ shows it | he wants a mark on the row |

## Decided without the owner, to look at (2026-11-30, review of phase F)

| Question | Decision | He turns it if |
|---|---|---|
| Targets for the start page and the forecast of three months | **Answered by the lead; restored.** Under 300 ms and under 100 ms (they had been moved to 700 and 150 after the first measurement; both are met again, ARCHITECTURE 16.10) | |
| How far back an offer of a transfer reaches | Six months, for the hint and for the card in Buchungen alike; older pairs are linked by hand, "Erneut suchen" looks at everything | he wants old offers on the card again (a slower hint) |
| A contract without an account and a budget for other accounts in the forecast | They stay in under any choice of accounts and the page says so quietly under the chart ("Verträge ohne Konto zählen bei jeder Kontoauswahl mit", "Das Budget … gilt auch für andere Konten") | he wants them left out under a choice |
| A hint when a currency has no rate | None for "the balance falls below 0" (the forecast says it itself, as a lower bound); a month with no rate is left out of "above the usual" | he wants the hint with a warning instead |
| A part of the start page that fails | Its tile is left out and one quiet line says "Nicht alles konnte berechnet werden"; the same for the hints ("Hinweise unvollständig"); the log has the kind of failure only | he wants an error page |
| A one-off payment in the past in the forecast | Refused (400); the dialog does not offer one | he wants to see what a past payment would have done |
| PostgreSQL without JIT | `-c jit=off` in the compose file (DECISIONS) | he runs another database or finds a query that needs it |

## Decided without the owner, to look at (2026-11-30, review of phase G)

| Question | Decision | He turns it if |
|---|---|---|
| What a guest's booking gets from the owner's rules | Nothing: no merchant, category, transfer mark or contract link at its making. The owner sees it in the offers of transfers and "Regeln anwenden" and links a contract by hand (ARCHITECTURE 17.10) | he wants his guests' bookings sorted by his rules at once (that lets a guest probe his rules) |
| A guest's row as a contract proposal | Not offered (it carries "not a payment of any contract"); the owner links it by hand | he wants such rows to count as evidence for a contract |
| Does a guest's own history record what he changed on someone else's account | Yes: kind of change, account name and day, no amount or text (`shared.changed`) | he does not want the guest's history to name the account |
| The yes to an invitation | Carries the mode the person saw; a changed mode is "Die Einladung wurde inzwischen geändert" and the card shows the new one | he wants the person to accept any mode |



## Decided without the owner, to look at (2026-11-30, phase H built)

| Question | Decision | He turns it if |
|---|---|---|
| What the dry run of a restore costs | It runs the whole restore in a transaction and rolls it back: exact, but as long as the apply (about the time of the import) and it holds the person's locks meanwhile | he prefers a quick, approximate dry run |
| A restore onto a person who already has the default categories | The file's rows that the person has by key (categories, merchants, collections, securities, the default group) are mapped onto theirs, and the rest is compared | he wants duplicates instead, or a refusal |
| The fresh proof for an export | The proof must be younger than 60 s (the base has only five minutes; a stopgap, the base is told); the restore uses the five minutes | he wants five minutes for the export too |
| Who booked on a shared account | Left out of the owner's export (`made_by`) and the names in the audit history are removed; a restore sets none | he wants a pseudonym ("person 1") kept |
| Hidden hints | Not exported (a view setting) | he wants them in the file |
| An IBAN rule | Comes back switched off with its last four characters as text, and the page links to the rules | he wants it refused instead |
| The saved file | A `Blob` in the page, no streaming save helper yet | he exports more than a phone's browser holds |

## Decided without the owner, to look at (2026-11-30, review of phase H)

| Question | Decision | He turns it if |
|---|---|---|
| A file that would give a person more than a cap allows (500 rules, 1 000 categories ...) | Refused whole with the kind named, nothing written; the dry run shows it | he wants the rest restored and the excess cut |
| A row whose id is another person's | It gets an id of its own here and is shown as new, never as refused: a refusal told whether an id existed elsewhere | he wants restores onto another person to refuse such rows |
| How often a person may restore | 10 an hour, dry runs included; an export 3 | he restores more often |

## Decided without the owner, to look at (2026-11-30, review of phase J)

| Question | Decision | He turns it if |
|---|---|---|
| A refund paid in a later year than its expense | It counts in the year of the refund, never in the earlier, possibly filed, year; the later year gets a negative case that lowers its sum (decided by the lead, 2026-11-30) | he does not want a negative line |
| A confirmed case whose booking is ignored or marked a transfer later | It stays counted; the checklist names it | he wants it to drop out |
| The switch of the tax assistant | It is exported and restored with the rest | he wants it left to the defaults |
| The tax CSV | Amounts with a decimal comma (German spreadsheets read a point as a date); the data export keeps the point | he opens it in a program that wants the point |
| "Do not suggest again" on the case's dialog | Gone: "Nicht relevant" never writes a mapping; learning belongs to Bestätigen | he wants both kinds of learning on the page |
| A plain reopening of a case | Hands it back to the sorter and lets its booking be split again | he wants a reopened case to keep its protection |
