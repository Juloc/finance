# Pages: how Finanzen looks (owner, from 2026-11-27)

The owner goes through the pages of a milestone before it is built. For each page there are three clickable drafts with invented data, and the owner chooses one. **The chosen draft is the base**; its parts are then discussed one by one, and only what is written here counts. The drafts themselves are throw-away files outside the repository.

The drafts use the base's own look and parts (`shell()`, lists, `tabs()`, `chips()`, `openDialog()`, `actionBar()`), so what is chosen is what can be built.

## Milestone 1

| Page | Chosen (2026-11-27) | In short |
|---|---|---|
| Konten | **A · Liste** | flat rows per group; name, bank and kind, what the figure is (booked, entered) and its day; the amount at the right |
| Konto | **A · Tage** | the big balance at the top with what it is; search and filters; the bookings by day (Heute, Gestern …) with the day's sum; pending, transfer and split stand in the row; a booking opens a dialog |
| Import | **A · Schritte** | three steps on the page: choose the file; match the accounts and see which balances recompute; the dry run in tabs (new, enriched, probably the same, refused); a bar "Übernehmen" at the bottom; earlier imports with "Zurücknehmen" below the file field |

Not chosen: Konten B (table) and C (tiles); Konto B (table with running balance) and C (months); Import B (history with a dialog) and C (summary with folding cards).

## For every page (owner, 2026-11-27)

- **The look of FullWorth:** graphite instead of a colour (`--accent-color: light-dark(#2d3235, #dfe2e5)`, so the surfaces of the base come out neutral), and FullWorth's mark: three rising bars and the W. The owner: "ich mochte FullWorth sein Logo und Style sehr".
- **No title where the page speaks for itself** (Konten has none, and so no sum above the list). A page that is one thing (an account) keeps its name with the back arrow.
- **No buttons at the top.** The actions of a page sit in the floating bar at the bottom (`actionBar()`), on every page in the same place; on a phone above the menu.
- **Drafts:** what is still open sits in a small panel fixed at the bottom left, outside the page's layout; what is decided disappears from it.

## Konten (decided 2026-11-27)

- **Refreshing per account only:** no button for all banks. A bank account shows "aktualisiert vor …" in its second line and has its own ↻; a warning (a consent that ends) takes the place of that text. The app refreshes by itself in the background anyway.
- **The second line holds everything:** bank · kind · what the figure is and its day · refreshed. On a phone it ends in "…".
- **On a phone the ↻ sits in the ⋯ menu** ("Jetzt aktualisieren", first entry), so the row keeps its text. On a wide screen it stays in the row.
- **Own groups** ("Alltag", "Sparen" …): the person makes them and sorts accounts into them; a new account lands in the default group.
- **Every group folds**, and it is plain to see that it does: a chevron before the name and the count at the right. Each group remembers whether it is open.
- **Hidden accounts are a group of their own at the end**, "Ausgeblendet", folded at first and greyed when open, so an account can be shown again quickly.
- **An account without a figure** shows the button "Stand eintragen" where the amount would be.

## Konto becomes "Buchungen" with an account filter (owner, 2026-11-27)

The owner: the page of an account is really the booking list, filtered. So:
- **One page "Buchungen"**; opening an account on Konten opens it with that account as an **active filter** (a chip), not as a title.
- **Compact:** the drafted day headings waste space. Look first at what FullWorth's booking page does (day bar with the running balance, filter sheet, detail dialog) and keep what makes sense.
- **The balance at the day you are scrolling at**, as FullWorth and Finanzguru show it: a small sticky line with the date and the account's balance at that day. **No day sum.** On a wide screen it may be a little richer.
- **Incoming money is green**, friendlier and stronger than the base's green.
- **Pending bookings are sorted by their pending or planned debit day**, and merged properly: never shown twice once booked, nor beside the contract they stand for.

### Redrawn (2026-11-27), after FullWorth's booking page and the owner's verdict on the first redraw

The first redraw had a separate sticky bar, coloured day bands and columns on a PC. The owner: "sieht komplett kacke aus, nicht übersichtlich, aber auch nicht schön". Now:

- **Menu:** Konten, Buchungen, Import. An account on Konten opens Buchungen with that account as a chip (✕ removes it). Its ⋯ next to the chip holds the account's actions.
- **Filters:** a search field, the account chip and one "Filter" chip that opens a dialog (account, direction, pending only, transfers, from–to, amount).
- **One timeline:**
  - The future is on top, today has a green dot, the past is below. The page opens at today.
  - **The future is part of the list, not something to fold away:** pending debits, then what contracts, budgets, the usual income and later the AI expect, sorted by day. It goes a year ahead, endless if it can be done.
- **Every day has a head** with its date at the left and the balance at the end of that day at the right ("Stand", or "Alle Konten" without an account filter; "voraussichtlich" in the future).
  - **The head of the day you are reading stays at the top:** it is sticky, as glass on the page's background, with no coloured band and no separate bar.
- **The bookings of a day are one white card** with two lines per booking: who, and below it what, from where ("Vertrag", "Budget", "Einkommen") and its marks; the amount at the right. Expected rows are quieter, in italics. The same on a phone and a PC.
- **One payment shows once:** a debit the bank has announced replaces the contract's expected payment of the same counterparty within a week, and a booking that arrives replaces its pending or expected row.
- **Incoming money is a stronger, friendlier green** with a "+".
- **No curve** on this page; the curve belongs to wealth and analysis.

### Owner's verdict on the redraw, and three new drafts (2026-11-27)

The owner:
- **The bar with search and filters stays at the top at all times**, because the list goes on endlessly.
- **The list opens at today and loads more in both directions** as you scroll: the future (from contracts, budgets, income, later the AI) and the past.
- **The day heads must stand out from the page**; in the redraw they were nearly the colour of the background.
- **No word "Stand"** before the balance.
- **Pending, contract and the other marks must look alike**; their different looks were odd.
- He asked for three bold, better drafts on these lines, with ideas of their own.

Common to all three:
- the fixed bar (search, account chip, Filter, "Heute" when today is out of sight);
- endless loading both ways;
- the end-of-day balance in every day head;
- one look for every mark (a small symbol and a word in a quiet pill);
- the future quieter, with dashed cards.

The three drafts:
- **A · Band:** the day's card begins with a solid band (date, balance) that stays at the top while the day is read; today's band is dark.
- **B · Kalender:** a date block at the left (weekday, big day number, month, the balance under it) that stays while its day is read; the bookings in a card beside it.
- **C · Zeitstrahl:** a line through all days with a node per day; the day's head is a pill that stays at the top; today's node is green, the future dashed.

**Still to discuss:** which of A, B, C, then the Import page in detail.
