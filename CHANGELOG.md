# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## 0.1.0-dev.3 (coming)

- Daten: the export (format version 2) and the restore now carry the savings goals and the AI switch; files of version 1 restore as before. A restore never leaves a transfer leg without its partner (the link is dropped and named), counts what it wrote more exactly, and refuses a damaged line instead of failing.
- Import: a CSV with more than 200 columns or a huge cell is refused with a clear message; "0,125" is an eighth, not 125; "04/13/2026" is refused instead of read month-first; dates with a zone and number cells of a workbook in float form are read; an MT940 note after the closing balance no longer sticks to the last booking; a wrong number in a rule's amount bounds marks the field; "today" of an import is the person's day.
- Teilen: Einstellungen › Teilen (invitations with Annehmen and Ablehnen, what you gave away, what was given to you) and "Teilen …" in the menu of an account (who has it, Lesen or Schreiben, invite by sign-in name). Inviting and giving the right to write ask for confirmation first; taking back, declining and leaving never do.
- Analyse: Auswertung and Steuern are server pages on base 2.0.0 (period chips and stepper, bars per month, categories and merchants as links to Buchungen; the tax year with confirmed, suggested and to-check figures, a dialog per case, the check of the year as a job, export with the second factor, print view, learned assignments, Einstellungen › Steuern).
- Review fixes (AI): the read tools over the stores are reads for the tool gate; a wrong number in the goal form saves nothing and the goal's target error names the field `target`; the spending summary keeps up to 60 groups per currency and says `truncated` when it cut; a date at the edge of the calendar is refused, not an error; bulk note, bulk order and collections tell "what my AI did" what they changed.
- Planung: savings goals (Sparziele) with a meter, the percent saved and what to put aside each month until the due day; nothing here moves money.
- For the AI app: the tools `read_savings_goals`, `add_savings_goal`, `update_savings_goal` and `read_spending_summary`.
- The AI tools are off until the person turns them on (the base's switch on `/settings/ai-tools`; while it is off a call through the tool door answers `tools_off`; the person's own pages never depend on it).
- On base 2.0.1-dev.4 (the per-app AI tool switch; before it 2.0.0, a form in a dialog posts to its own action): the actions "+ Buchung" on Start and Buchungen stand in the page head on a computer (`ActionBar.InHeadWide`).
- Vermögen: the depots show on the page as cards (value, bank, performance over a window, positions, purchases suggested by the bookings, trades); trades can be entered, changed and deleted, and "Kurse aktualisieren" shows its progress.
- Planung: savings goals (Sparziele) with a meter, the percent saved and what to put aside each month until the due day; nothing here moves money.
- For the AI app: the tools `read_savings_goals`, `add_savings_goal`, `update_savings_goal` and `read_spending_summary`.
- Einstellungen › KI: a switch "KI darf meine Finanzen lesen", off until the person turns it on. While it is off every tool answers `ai_off`; the person's own pages never depend on it.
- On base 2.0.0 (released 2026-12-13; a form in a dialog posts to its own action): the actions "+ Buchung" on Start and Buchungen stand in the page head on a computer (`ActionBar.InHeadWide`).
- Vermögen: the depots show on the page as cards (value, bank, performance over a window, positions, purchases suggested by the bookings, trades); trades can be entered, changed and deleted, and "Kurse aktualisieren" shows its progress.
- Buchungen (0.1.0-dev.3): the page opens at today and the future is one closed fold above it ("Kommt noch"); on a PC from 1100 px the days are one dense card with one line per booking.
- Start: "Anpassen" turns the page into an editor: hide a widget, move it up or down, add one from the catalogue (a kind may appear more than once), set its rows, days, title and width, or reset the page; the layout is saved per person and works without script.
- For the AI app: the tool `read_hints` (what needs attention).
- Start: the start page shows the available money, hints, the month so far, the next seven days and the latest bookings (draft B); hints link to the right pages.
- Banks (review fixes): the TAN page posts to its own connection (a typed TAN reaches the bank), a network hiccup while waiting for an approval no longer drops the attempt, a new FinTS PIN has a limit of tries, a chosen existing account must have the bank account's currency, a refresh of one account no longer counts as a success of the whole connection, a connection whose application key does not open shows a failed run, an odd answer of the provider is a refused row, starting reads is limited, and removing the Enable Banking application is no longer refused because of a FinTS bank.
- Small faults: every button in an action row has an icon (Konten, Verträge, Budgets, Prognose, Vermögen, Ordnen, Banks, Import, Data); Prognose figures wrap instead of overlapping; Vermögen fits a phone; the head of a group on Konten wraps cleanly.

- Planung and Vermögen, faults of the review of 13 December: saving a loan no longer removes its contract; the carry "ab diesem Zeitraum" now carries; an interest rate or a share with three decimals ("3,125") and a number fact ("31,103") are read as typed; the one-off payment form keeps the scenario after a wrong field; a contract made from a loan ends with the plan; fixed costs and price changes show "1.234,56 €" in German; a notice period or an interval that is no number is a wrong field; a bulk "to collection" question that comes back with a wrong field still lists the collections.
- Ordnen, faults of the review of 13 December: saving a merchant no longer deletes or rewrites a rule that marks its bookings as transfers; categories of the third and fourth level show on Kategorien; a rule preview with a wrong field returns to the rule form instead of failing; switching a rule on or off keeps the view of the switched-off rules; weekly transfers of one amount pair by the nearest day; a merger decides the target's own bookings again; the picture dialog no longer offers GIF; adding to a collection touches only the bookings that changed; a category used only by a budget says so; dead code removed.

## 0.1.0-dev.2 (dev release, 2026-12-11)

- On base 2.0.0-dev.68: a confirmation is one button (no password), the patched cryptography package is pinned, the build is green again.
- The first image for the store: a test copy for the server, with Konten, Buchungen, Import, Planung and Vermögen; Start, Analyse, Depot, Steuern and Teilen are still being moved.

- Added: the image is published as `ghcr.io/juloc/finance` on every version tag (dev tags too), and `store/install.json` lets the docker app's store install the app.
- Bank connections (milestone 2, B2): the person's own Enable Banking application, the client, the connect flow with its callback page and the choice of accounts.
- The background runner with its job table, the first job (expiring import plans) and the settings of the bank connections (milestone 2, B1).
- Pages of milestone 1 (Konten, Buchungen, Import, Einstellungen), the balance at the end of a day, booking filters.

## 0.1.0

- Made from base 0.4.0 with `new-app.sh`.
