# Pages

What each area is for, and the rules that the code does not show by itself. How a page looks is the base's: flat, dense, the base's parts, black and white with the accent `#121212`; colour is for money coming in and for categories. The long history of drafts and choices is in git.

## For every page

- No title where the page speaks for itself; a page that is one thing keeps its name with the way back.
- No buttons at the top: the page's actions sit in the bar at the bottom (on a computer the pill).
- No page offers two looks. While a page is being decided it may show several on the test server; one is chosen before it goes to the real app.
- Every page says what is going on: a part that loads holds its room as a skeleton (never "Lädt…"), a long job shows progress (n of m, the step), every action ends in a visible result, a message, or an error with a way to try again. A change that can be taken back says so ("Rückgängig"); deleting something asks first.
- A list that is cut shows that there is more. An empty, a full and a failed state each say what to do.
- Money: each currency by itself, never added without a rate; a figure that leaves something out says it in words, a figure with nothing to show is absent.
- Sharing rights are called "Lesen" and "Schreiben".
- Where an account or bank is named beside other facts, its small sign stands before the name (`AccountMark`): the bank's picture, else its short name, else a letter, in its colour.
- A line of amounts joined by "·" breaks after a "·" only.
- Every address is a page of its own, so back and a shared link work.

## The menu

Start, Konten, Buchungen, Planung, Vermögen, Analyse, and Einstellungen at the foot. Planung holds Verträge, Budgets, Sparziele, Prognose and planned transfers as tabs; Analyse holds Auswertung, Geldfluss, Sammlungen, Steuern and own analyses; Buchungen leads to the sorting pages (Aufräumen, Kategorien, Regeln, Händler). Einstellungen: Bankzugang, Einrichtung, Import aus Datei, Teilen, Steuern, Warnungen & Mitteilungen, Auswertung, Daten, Rechtstexte.

## Start (`/`)

The person arranges a board of cards, computer and phone each with its own arrangement; without one the default shows. A card with nothing to show is left out (and stays while arranging). A new person sees only what has data; before any account the page says what to do. "Wichtig" first: a bank that needs the person, then budgets, deadlines, the forecast; the questions "same payment?" and "the planned payment?" stand here. A slim line says how many bookings were categorised since (with the list and undo).

`/free` ("Frei bis zum Gehalt"): the figure, what is there and still to come against what goes off, every part folding open; what is due and not there is shown and not counted. "Anpassen" says until when, what always stays, which accounts and lines. `/owed` ("Raten und später bezahlen"): shown only while something is owed; per month and per purchase. `/tips` (Spartipps): facts from the own bookings, a year's cost, no advice and no provider names; "Passt so" hides one for a year, with undo.

## Konten (`/accounts`)

- On top the sum of the ticked accounts (booked), with "verfügbar" and "vorgemerkt", one pair per currency. The tick is saved at once, starts on for current accounts, cards, cash and wallets and has nothing to do with the net worth.
- Cards or a list by bank, the choice kept per person. A card shows what is left after the noted bookings and how that comes about; a bank that needs the person says so on its card. Hidden and shared accounts stand apart and count in nothing.
- "Verbindungen": one row per bank, its state in words and one key (fetch, sign in, connect). Banks kept by hand or file can be connected.
- "Was zählt wo" (`/accounts/counting`): per bank a table of accounts against Frei, Prognose, Ausgaben, Vermögen, Summe, saved at once; an account not in the net worth counts in neither Frei nor the forecast. Things of value and loans have the net worth tick only. A column that applies to no account is empty.

## One account, one bank

`/accounts/{id}/details` and `/accounts/banks/{id}`: the same list as Buchungen (to come, noted, booked, with the balance per day). Of the days to come only the next 7 stand open; later ones are folded into one row with their sum.

## Buchungen (`/bookings`)

- The timeline with the future in it: the same list, never folded away, "voraussichtlich" where it is expected. The head of a day stays on top while its day passes, with the balance at its end.
- With accounts filtered, what is to come is theirs (of a budget their share); what names no account is counted in one row that leads to `/bookings/unassigned`. The balance of several accounts is their sum, only if all have one in one currency.
- The filter opens as a window; a chip says what is filtered. A list searches on Enter or the magnifier only.
- A booking opens with its facts, then note and "ignorieren", then rows to category, split, collections, transfer, refund, contract. A booking by hand has its amount; a bank's booking keeps what the bank said. Under a loan payment: "davon Zinsen X · Tilgung Y".

## Choosing a category, an account or a contract

One window: search (from eight entries), recently used, the list in a tray; categories fold under their parent, accounts under their bank. "Neue Kategorie" and rename, move, merge, archive, delete are reached from it. Where the choice is the only question, a press sends it.

## Sorting (`/tidy`, Kategorien, Regeln, Händler)

One row of tabs: Ohne Kategorie, Vorschläge, Zu prüfen, Händler, Duplikate. Nothing is ticked at first; "Alle übernehmen" takes all shown, ticking takes only those. A payee offers up to eight categories as keys and "remember for future bookings" (on). Every step answers with a message and "Rückgängig"; "Verlauf" keeps the last hundred steps with undo. Categories, merchants and collections open on the result (this month, a usual month, twelve months, the latest bookings); the form is behind "Bearbeiten".

Duplikate shows on top a card for two accounts that look like one (two rows with the bank's sign, a table Jetzt/Danach, one line of older bookings, a line if a transfer rule will stop) and a card per account with clear pairs; "Ansehen" lists them by foldable month, all ticked, the key counting along, then asks once with three numbers. Every merge has "Rückgängig" for 30 days.

## Planung

- **Verträge:** proposals to take or refuse, price changes to confirm, deadlines, "gekündigt"; a contract's page with its payments by month and "Geändert ab" for a day to come.
- **Budgets:** grouped by period, never summed across periods; near and over; a suggestion for the amount; what a period leaves (gone, carried, to a goal).
- **Sparziele:** what is saved and what still goes off this month.
- **Prognose:** the line with its band (plan against fixed payments only), which accounts, how far; a row "if I leave this out" or "one payment" is in the address, not saved until "Merken".
- **Überweisungen:** the plan and a preview for the next run; the app never moves money.

## Vermögen (`/wealth`)

What is owned beside what is owed; every account, depot, thing and loan is a row to its page, each with a tick for whether it counts, and the sums follow at once. A range changes only the line of the history. A thing of value opens on its value and gain; a property with what it cost, what of it is the person's, what it brings and yields, and its contracts. A loan: what is open and when debt-free, interest and repayment per year, what it costs, "Pay more" (a payment planned), the schedule by year. A depot: positions, trades, a compare with an index, reading a broker's file.

## Analyse

Auswertung: where the money went, by period, account and category; the principal of a loan payment is not spending (switchable). Geldfluss: the picture of the flow. "Hat es sich gelohnt?" (`/worth`): yes, so-so, no, for own purchases, with undo. Own charts are kept by name. Every figure leads to the bookings it counts (`/overview`), and says what it leaves out. Steuern: the year's cases decided one by one or by merchant with an undo, receipts when Belege is bound, export of the year.

## Import and Daten

Import: the file is read as soon as it is chosen; a dry run first, with what is new, the same, probably the same (unticked) and refused with its reason; the accounts of the file are mapped once; an import can be taken back, an earlier file read again only while it is kept. Daten: export a ZIP; restore it with a dry run that adds what is missing and changes nothing.

## Bankzugang, Teilen, Warnungen, Rechtstexte, Einrichtung

- **Bankzugang:** the access of the installation (reading by itself saved at once) and the banks of the person; an approval in the bank's app and a TAN are followed live; a connection that needs the person says how.
- **Teilen:** an invitation names the sign-in name and is accepted by the other; "Lesen" or "Schreiben"; leaving and ending ask once.
- **Warnungen & Mitteilungen:** first this device (on, off, blocked, not possible and why), then the kinds with their times, and a calendar of the next three months. A message holds no name and no amount. Start says once that this device gets none.
- **Rechtstexte:** the person's privacy and terms texts with two public addresses under a random id; with exactly one person `/legal/privacy` and `/legal/terms` lead to theirs.
- **Einrichtung:** the base's guided setup; each step is done when a fact says so, not by a click (except "before you start"); one button per step saves and goes on; it works without script.

## Names that comments use

"Verträge A", "Vertrag A", "Budgets A" and "the accepted draft" are the drafts the owner chose for Planung; what they looked like is in git history. "Einrichtung" and "Import" are the sections above.
