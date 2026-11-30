# Questions for the owner

Collected while building ([BUILD-PLAN.md](BUILD-PLAN.md)); asked in batches, never one at a time. Each question has a proposal, so the build can go on with the proposal until he answers. An answered question moves to the decisions of the document it belongs to and leaves this file.

| # | Phase | Question | Proposal (used until answered) |
|---|---|---|---|
| 2 | F | The forecast's seven open questions in FullWorth #223 | Built with the issue's own proposals; asked when the forecast page is designed (owner, 2026-11-28) |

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

