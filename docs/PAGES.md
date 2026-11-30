# Pages: how Finanzen looks (owner, from 2026-11-27)

The owner goes through the pages of a milestone before it is built. For each page there are three clickable drafts with invented data, and the owner chooses one. **The chosen draft is the base**; its parts are then discussed one by one, and only what is written here counts. The drafts themselves are throw-away files outside the repository.

The drafts use the base's own look and parts (`shell()`, lists, `tabs()`, `chips()`, `openDialog()`, `actionBar()`), so what is chosen is what can be built.

## Milestone 1

**Status: the pages of milestone 1 are decided** (owner, 2026-11-28: "Seiten fertig"). Some of what they show belongs to later milestones and is built then: categories and merchants with their pictures (3), contracts, budgets and the expected future (4, 6), bank refresh and pending bookings (2), sharing (8). Milestone 1 builds the same pages with what it has; the places for the rest are kept.

| Page | Chosen (2026-11-27) | In short |
|---|---|---|
| Konten | **A · Liste** | flat rows per group; name, bank and kind, what the figure is (booked, entered) and its day; the amount at the right |
| Konto | **A · Tage** | the big balance at the top with what it is; search and filters; the bookings by day (Heute, Gestern …) with the day's sum; pending, transfer and split stand in the row; a booking opens a dialog |
| Import | **A · Schritte** | three steps on the page: choose the file; match the accounts and see which balances recompute; the dry run in tabs (new, enriched, probably the same, refused); a bar "Übernehmen" at the bottom; earlier imports with "Zurücknehmen" below the file field |

Not chosen: Konten B (table) and C (tiles); Konto B (table with running balance) and C (months); Import B (history with a dialog) and C (summary with folding cards).

## For every page (owner, 2026-11-27)

- **The look of FullWorth:** black and white with contrasts instead of a colour (see Buchungen below for the exact values), and FullWorth's mark: three rising bars and the W. The owner: "ich mochte FullWorth sein Logo und Style sehr".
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

### Konten in the chosen look (2026-11-28)

- **Every group is a white card** on the same soft shadow as a day in Buchungen. Its head sits inside: chevron, name, "3 Konten" and, **the group's sum per currency** at the right (proposed, kept by the owner 2026-11-28) (no sum across currencies before rates exist; a group without any figure shows none).
- "Ausgeblendet" is a card exactly like every other group (owner, 2026-11-28), folded at first and without a sum.
- **Every account has a round mark:** the kind's symbol in its colour (bank, card, coins, safe, wallet; stand-ins until base 0.4.4).
- Rows are soft tiles inside the card, as in Buchungen.

## Konto becomes "Buchungen" with an account filter (owner, 2026-11-27)

The owner: the page of an account is really the booking list, filtered. So:
- **One page "Buchungen"**; opening an account on Konten opens it with that account as an **active filter** (a chip), not as a title.
- **Compact:** the drafted day headings waste space. Look first at what FullWorth's booking page does (day bar with the running balance, filter sheet, detail dialog) and keep what makes sense.
- **The balance at the day you are scrolling at**, as FullWorth and Finanzguru show it: a small sticky line with the date and the account's balance at that day. **No day sum.** On a wide screen it may be a little richer.
- **Incoming money is green**, friendlier and stronger than the base's green.
- **Pending bookings are sorted by their pending or planned debit day**, and merged properly: never shown twice once booked, nor beside the contract they stand for.

### Redrawn (2026-11-27), after FullWorth's booking page and the owner's verdict on the first redraw

The first redraw had a separate sticky bar, coloured day bands and columns on a PC. The owner: "sieht komplett kacke aus, nicht übersichtlich, aber auch nicht schön". Now:

- **Menu:** Konten, Buchungen; Einstellungen at the foot (Import lives there, see Import). An account on Konten opens Buchungen with that account as a chip (✕ removes it). Its ⋯ next to the chip holds the account's actions.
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

### Chosen: A · Band, black and white (owner, 2026-11-27)

- **The band** is chosen.
- **Black and white like FullWorth.** The owner: FullWorth was black and white, "only contrasts", which is why it looked cooler.
  - The accent is `light-dark(#272727, #e8e8e8)`, and the surfaces are neutral greys without any tint.
  - Colour only for incoming money.
  - **Wish for the base:** a colour without chroma must give surfaces without a tint. Today the base adds a fixed chroma with the hue, so pure grey comes out pink, and the drafts had to override the surface tokens.
- **One continuous white list** with grey day bands (small capitals: the date left, the end-of-day balance right). Today's band is black. Future rows are quieter.
- **The band of the day you are reading sits flush under the bar** and pushes the previous one away. The bar is solid (no glass), so nothing shows through or overlaps while scrolling; in the first version it did.
- **A round initial per booking**, like FullWorth's merchant circles (real logos once merchants exist, milestone 3).
- **Marks** are an outlined pill with a symbol and a word, all alike.

- **A wide screen shows the details**, as FullWorth did. The owner: "im Desktop darf man ruhig was sehen".
  - Each row has these columns: check box, initial, who and the full purpose (up to two lines, with its marks), the category as a chip that opens the choice, the contract or budget it belongs to, the account, the amount, and an arrow.
  - A column head sits above the list.
  - The page is wider than the base's 920 px here (up to 1360 px).
- **A phone keeps two lines:** who; then purpose, account and marks; and the amount.
- **Choosing several only after "Auswählen"** (owner, 2026-11-27):
  - Without it there are no check boxes.
  - With it, a round tick of the base's kind (circle, then a filled check) takes the place of the initial, a tap on the row toggles it, and the base's selection bar replaces the floating bar.
  - **Wish for the base:** a check box of its own (today only the browser's, coloured).
- **Rounder and darker** (owner):
  - The list has the base's large radius, and rows are soft tiles with a fine line between them.
  - The second line is a darker grey (`oklch(0.38 0 0)` light).
- **Day heads look like the chosen place of the side menu:** a grey pill inside the list (date left, balance right, normal case); today's pill is black; future pills lighter.
- **The bar at the top (decided: T1, refined):**
  - It is exactly as wide as the list.
  - A big search field, and at the far right "Filter" and the ⋯ of the account.
  - Below the search, the active filters as chips you can remove ("Girokonto ✕"), and "Heute" when today is out of sight.
  - **"Auswählen" is in the floating bar** beside "+ Buchung", not at the top.

- **A little colour** (owner, 2026-11-28): the page stays black and white, but **categories have a colour and a symbol** (the chip is tinted in its colour), and **every booking shows who it is** in this order:
  1. a picture the person chose for that merchant;
  2. the merchant's logo, fetched from its website;
  3. the category's symbol in its colour;
  4. the initial.
- **A merchant is edited from a booking** ("Empfänger bearbeiten" at the top of the booking's dialog).
  - Its dialog holds the name, the picture and the spellings.
  - **Picture:** "Foto oder Datei" (on a phone the camera), "Symbol und Farbe", or **"Logo holen"** from the merchant's website.
    - The logo fetch follows FullWorth's `BrandLogoFetcher`: the app builds the address itself from the domain, https only, public addresses only, no redirects, small, and the image is checked before it is kept.
    - **No search in Google Images:** there is no free, permitted way to do it, and it would send the person's merchant names to Google.
  - **Spellings:** every bank text that means this merchant ("SUPERMARKT NORD SAGT DANKE", "… 0815", "… GmbH"). The picture and the category hold for all of them. Similar new spellings are proposed ("gehört vielleicht dazu": Dazunehmen / Nein).
- **The top bar has padding all round;** nothing touches its edge.

- **No mid greys** (owner, 2026-11-28: "mir gefällt das Grau nicht … eher dunkel oder hell", "etwas Schatten, coole CSS-Effekte"). Six answers were drafted (black and white, shadow, dark heads, glass, lines, a tint); **chosen: Schatten**:
  - **every day is a white card of its own** that floats on a soft, layered shadow; nothing is filled grey;
  - the day's head is white inside its card. **Today is a white card too** (owner, 2026-11-28: the black head with its square bottom edge was ugly): a black pill "Heute" in its head and a slightly deeper shadow, no ring (owner: "ohne schwarzen Rahmen");
  - **while it rides along at the top, the head lifts off:** it becomes a floating pill of frosted glass with a deeper shadow, slightly inset, and the rows slide under it; it settles back into its card when the next day pushes it away;
  - the bar at the top is frosted glass too;
  - the main button is black with a shadow.
- **An Apple-style draft was compared and not taken** (owner, 2026-11-28: "Schatten bleibt"): inset grouped lists on the system grey, the header small and grey above each group, hairlines inset to the text, vibrancy on the sticky parts, the system font, a blue main button. (Its blue and its greys are outside the base's tokens; it is only a comparison.)

## Import in the chosen look (drafted 2026-11-28)

- **Three named steps** as a row of pills at the top (the current one dark, done ones with a green tick): Datei · Konten und Stände (Finanzguru) or Spalten und Konto (CSV) · Probelauf.
- **Datei:** a white card with a drop field (dashed), the formats as quiet marks, "Datei wählen". Below it the card **"Bisher"**: every import with a round mark of its format, what it did, and in its ⋯ "Buchungen ansehen" and "Zurücknehmen".
- **Konten und Stände (Finanzguru):** two cards.
  - "Welches Konto ist welches?" has a row per account in the file, with the round mark of the account it goes to and a choice; it is remembered for the next file.
  - "Kontostände" says per account whether the balance recomputes (green tick and the amount) or not (warning and "Stand eintragen").
- **Spalten und Konto (CSV):** the first rows of the file as a small table with a choice above every column (Buchungstag, Valuta, Empfänger, Zweck, Betrag, Währung, nicht nutzen). Above it, what was recognised (Windows-1252, separated by semicolons) and that it is remembered for that bank. Then the account.
- **Probelauf:**
  - four number cards (neu, ergänzt, wahrscheinlich gleich, abgelehnt);
  - a card "Abgelehnt" with the row and its reason;
  - a card "Wahrscheinlich gleich" in which a tap ticks a row as new anyway;
  - then the bookings that come **as day cards like Buchungen** (owner, 2026-11-28), each with "neu" or "ergänzt" and what is added.
- **The floating bar** carries the step's action: "Probelauf ansehen", then "Zurück" and "412 übernehmen".
- **Where Import lives** (owner, 2026-11-28):
  - not in the menu, but as a page of the **Einstellungen** ("Import aus Datei", with its history);
  - also opened from **Konten** ("Datei einlesen" in the floating bar) and from an account's ⋯.
  - The page has a title and a back arrow to where it was opened from.
- **After "übernehmen" the person is back where they came from:** Konten, Buchungen or the settings. Taking an import back is done under Einstellungen › Import aus Datei.
- **Einstellungen** is a page of white cards:
  - "Finanzen": Import aus Datei, Bankverbindungen (milestone 2), Teilen (milestone 8);
  - "Allgemein": the base's parts (Aussehen, Sicherheit).

## Bankverbindungen (built 2026-11-30, decided without the owner, to look at)

Einstellungen › Bankverbindungen, `#/settings/banks`, a page with a title and a back arrow to Einstellungen. White cards, no buttons at the top; the actions are in the floating bar ("Per FinTS" ghost, "Bank verbinden" main).

- **Verbundene Banken:** one row per connection with its round bank mark. Line one: the bank and its state as a badge in words (Verbunden, TAN nötig, Zugriff beendet, Abruf gestört, Wird getrennt). Line two: provider, number of accounts, "gelesen vor …", "Zugriff bis …", the rest after a rate limit, failures in a row. Line three, only when something is wrong: the one warning in words, in the tone of the problem. The button that fixes it stands in the row (Zugriff erneuern, TAN eingeben, Konten wählen, PIN ändern); everything else is in the ⋯ (Jetzt aktualisieren, Zugriff erneuern, PIN ändern, Verbindung trennen with a confirm). The consent warns from 14 days before its end.
- **Anwendung bei Enable Banking:** one row with the application id and environment (Sandbox, Produktiv) and when it was checked; "Eintragen" or "Ändern" opens a dialog that explains the three steps and shows the exact redirect address in a box with a copy button, then id, key (a field to paste, or "Schlüsseldatei wählen") and environment. Saving asks the base's "confirm it is you". ⋯: Erneut prüfen, Anwendung entfernen. A production application that is not active yet says so in the row.
- **Abgleich:** the person's switch "Automatisch abgleichen" (setting `bank.auto_sync`).
- **Bank verbinden:** without an application it opens the application dialog first. Otherwise a dialog: country, Privat or Geschäftlich, a search field, the banks of the provider as rows; an empty list says why (no bank for that country, or a production application not yet linked to the person's own accounts). A bank sends the browser to the bank's page.
- **Back from the bank:** the callback page is a base card ("Die Bank wird verbunden") that finishes the connect and leads on to `#/settings/banks/choose/<id>`. There a dialog asks per account: new account, one of the person's own empty manual accounts (same currency), or not this one. A renewed connection has its accounts and only says "Der Zugriff ist erneuert."
- **FinTS:** "Per FinTS" opens a dialog (login, PIN, TAN medium when the bank asks), confirmed with the password. A TAN is a dialog with the bank's text and a field; for an approval in the bank's app it shows "Warte auf die Bestätigung" and asks the server by itself at the pace the bank announced, with "Jetzt prüfen". "Verwerfen" gives the challenge up. A connection in `tan_needed` has "TAN eingeben" (a refresh makes a new challenge when none is parked).

## Konten and Buchungen with banks (built 2026-11-30)

- A bank account shows "aktualisiert vor …" at the end of its second line. What is wrong takes a line of its own below it (not the place of the text, as first decided: on a phone the second line ends in "…" and a warning must not be cut off).
- ↻ sits in the row on a wide screen and is the first entry of the ⋯ on a phone; the same entry is in the ⋯ of Buchungen when an account is the filter. The answer is a toast ("Aktualisiert: 3 neue Buchungen", or why not).
- Buchungen: a pending row has the mark "vorgemerkt"; a pending row the bank no longer reports (only a row the person touched stays) has the warning mark "Bank meldet nicht mehr", explains it in its dialog and can be deleted there.
- **The bar of Buchungen:** the day bands stick exactly under the bar on a phone and on a wide screen (they hid under it on a wide screen before). "Heute" is always in the bar and only becomes visible when today is out of sight, so the bar never changes its height and the list never jumps.

## What these pages need from the base

**The owner, 2026-11-28: "Komponenten immer in base".** A part of the interface is built in the base from the start, not first in Finanzen; Finanzen only uses it. (The base's earlier rule, "built in a real app first, moved when a second app uses it", no longer holds for parts of the interface.) So these go into the base before milestone 1's pages are built:

| Part | Into the base |
|---|---|
| The endless timeline list: day bands with a value, sticky under the bar, loading in both directions | yes |
| Choosing several with a round tick after "Auswählen" | yes (with the base's own check box, 0.4.4) |
| Columns that depend on the list's width (container query), not the window's | yes, in `table()` |
| A merchant's picture or logo as a round image with fallbacks (symbol, initial) | yes, as an avatar part |
| A merchant's picture or logo itself | no: it is the person's data |

**The base's answer** (2026-11-28, its decision 88, CODE-07 in 0.4.4): parts of the interface are made in the base; server parts still wait for two apps. The four parts above come with **base 0.4.5**, and Finanzen does not build them itself; the drafts' stand-ins do until then.

**Round symbols** (owner, 2026-11-28): every symbol and logo in front of a row in Finanzen is a circle, also logos and own pictures. The owner to the base: the shape may differ per app and part, but never mixed in one place, so no round mark beside a square one in the same list.

**Wishes for the base**, now and not later:
- a colour without chroma must give surfaces without a tint;
- a check box of its own, **a palette for categories** and **category symbols**: all three come with base 0.4.3 (the base's chief, 2026-11-28; the palette is shown to the owner first). The list of symbols Finanzen asked for: cart, fork, coffee, flame, drop, wifi, car, fuel, plug, parking, bus, plane, bag, shirt, pill, heart, paw, child, school, ticket, bank, receipt, gift, piggy, coins, debt, briefcase, arrows, refund, tag; for accounts wallet, card, safe, chart, house-loan. Until then the drafts draw stand-ins.

**Still to discuss:** the Import page in detail.

## Milestones 3 and 4: the pages, drafted without the owner (2026-11-30)

**Status: designed by the builder under the owner's mandate of 2026-11-30** (BUILD-PLAN: pages are no longer held back; they keep to this file, the base's parts and the decided look). The owner has not seen them. Every choice is in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) under "decided without the owner, to look at", so he can turn it when he looks ("Seiten anschauen"). The data and rules behind them are ARCHITECTURE 13 and 14.

What holds for all of them (the decided look, above): white cards on the soft layered shadow, black and white, colour only for incoming money and for categories, a **round mark in front of every row**, no title where the page speaks for itself, the actions of a page in the floating bar at the bottom (on a phone above the menu), the bar of search and filters on top of every long list (`toolbar()`), soft tiles inside a card, 44 px targets, phone first. A page that is one thing (one collection, one contract) keeps its name with the back arrow. The base's parts are used as they are: `table()` with its tree of groups, `foldCard()`, `chips()`, `tabs()`, `capsule()`, `avatar()`, `meter()`, `spark()`, `numberStrip()`, `toolbar()`, `dayList()`, `selectionBar()`, `flowSteps()`, `fileDrop()`, `openDialog()`, `dropdown()`. Routes are hash routes like the rest (`#/categories`).

### The menu of the whole app (decided 2026-11-30)

The app is growing from two entries to a dozen places; a phone's pill can hold about seven. So:

| Place | Address | Holds | From milestone |
|---|---|---|---|
| **Start** | `#/` | the overview: balances, what is due, budgets at a glance | 6 |
| **Konten** | `#/accounts` | the accounts (today's Konten) | 1 |
| **Buchungen** | `#/bookings` | the timeline with the future in it | 1, 3, 4 |
| **Planung** | `#/contracts` | a capsule on top: **Verträge** (`#/contracts`), **Budgets** (`#/budgets`), **Prognose** (`#/forecast`) | 4, 6 |
| **Vermögen** | `#/wealth` | net worth, assets, depot, loans | 5 |
| **Analyse** | `#/analysis` | a capsule: **Auswertung**, **Sammlungen** (`#/collections`) | 6 |
| **Einstellungen** (foot) | `#/settings` | a card "Ordnen": **Kategorien**, **Regeln**, **Händler**; a card "Finanzen": Import aus Datei, Bankverbindungen, Teilen; a card "Allgemein": the base's parts | 1, 3 |

- **Seven places, in the order of how often they are used.** An entry appears when its milestone is built; until then the menu is shorter, and it is never a menu of promises.
- **Sub-places are a capsule on top of the page, not a menu entry** (the base's `capsule()`): Planung is one place with three pages, so the pill stays short and the three belong together.
- **Where the sorting pages sit:** Kategorien, Regeln and Händler are *how the data is kept in order*, visited rarely, so they live under Einstellungen › Ordnen, each a page with its name and the back arrow to Einstellungen. They are also reached **from where they are used**: the booking's dialog ("Kategorie", "Empfänger bearbeiten"), the category picker ("Kategorien bearbeiten") and a rule's category. **Sammlungen** are looked at, not just kept: until Analyse exists (milestone 6) they are reached from Einstellungen › Ordnen and from the filter of Buchungen, and then they move into Analyse's capsule; the address `#/collections` does not change.
- **Not in the menu:** Import (Einstellungen), Bankverbindungen (Einstellungen), the callback page.
- **Every address is a page of its own** and a detail has an address (`#/collections/<id>`, `#/contracts/<id>`), so back and a shared link work.

### The category picker (a part used in six places)

One picker, opened from the chip of a booking, from "Auswählen › Kategorie", from the filter dialog, from a rule, from a budget's scope and from a contract. Built as one part, `categoryPicker({multiple, withChildren})`:
- **A sheet from below on a phone, a popover on a wide screen** (the base's dialog rules): a search field first (typing narrows the tree and shows the matches with their parent in grey: "Lebensmittel › Bäckerei"), then **"Zuletzt benutzt"**, the person's six latest categories as chips, then the tree.
- **The tree:** roots are bold rows with their round mark (the category's symbol on its colour), children indented under them; a root folds. A tap on a row chooses it and closes the sheet. "Keine Kategorie" is the first row of a single choice.
- **Several (filters, budgets):** each row has a round tick, a root's tick ticks its whole subtree ("mit Unterkategorien" is its default, switchable), and a bar at the bottom says "3 gewählt · Fertig".
- **"Neue Kategorie …"** is the last row; it opens the category dialog with the typed text as the name and returns the new category as the choice.
- A category the app guessed is not marked in the picker; the picker is only about choosing.
- **Wish for the base** (the rule "Komponenten immer in base"): a part that Belege needs too, for its own categories. Until the base has it, Finanzen builds it in `lib.js` with a mark ("Stopgap until base: picker"), and replaces it when the part arrives.

### Kategorien (`#/categories`, Einstellungen › Ordnen)

- **A page with its name and the back arrow**; no sum. A toolbar on top: search, and one chip "Archivierte zeigen".
- **Every root category is a white card** like a group of Konten: the head holds a chevron, its round mark, the name and, at the right, how many bookings it holds ("128 Buchungen"). Folded at first, remembered per root. Opened, the children are soft tiles inside the card, each with its round mark, name, count and ⋯.
- **⋯ of a category:** Bearbeiten, Unterkategorie hinzufügen, **Nach oben / Nach unten** (instead of dragging, which is a poor thing on a phone), Zusammenführen …, Archivieren, Löschen (only while nothing uses it; otherwise the entry says why).
- **The category dialog:** Name, Oberkategorie (the picker), **Farbe** (the base's ten, as round dots) and **Symbol** (the base's list as a grid of round buttons; "kein Symbol" first). A child shows the parent's colour as its default.
- **Zusammenführen:** a dialog "Alles aus 'Kaffee' nach … verschieben" with the picker, the numbers (Buchungen, Regeln, Budgets) and "Zusammenführen"; then a toast.
- **Floating bar:** "+ Kategorie".
- **First visit:** the seed is made as the page opens (ARCHITECTURE 13.2), in the person's language, and nothing says so; an empty tree cannot happen.

### Regeln (`#/rules`, Einstellungen › Ordnen)

- **A page with its name and the back arrow.** A toolbar: search and a chip "Aus", to show disabled rules.
- **Card "Meine Regeln"**, ordered as they are applied: each row is a soft tile with the round mark of its target (the category, or the "Umbuchung" symbol), **one sentence in words** ("Wenn Empfänger „supermarkt“ enthält und der Betrag ab 5 € ist → Lebensmittel"), at the right a switch and ⋯ (Bearbeiten, Nach oben / Nach unten, Löschen). The live count "passt auf 128 Buchungen" sits under the sentence, filled in as the tile comes into view. A rule that stops further ones shows nothing; one that does not stop says "danach weitere Regeln".
- **Card "Gelernt"** (folded, with its count): what "Immer so zuordnen" and a confirmed transfer taught: "Supermarkt Nord (Ausgaben) → Lebensmittel", "Konto A, Spar-Dauerauftrag, Ausgaben → Konto Sparen"; each with ⋯ Löschen. Same tiles.
- **The rule's dialog:** *Gilt für* (a segmented choice: Empfänger · Verwendungszweck · Alles · Händler · IBAN · Kategorie-Code), *Vergleich* (enthält · ist gleich · beginnt mit · endet mit), the text (or a merchant picker, or an IBAN field that shows only its last four characters when read back), *Richtung* (alle · Einnahmen · Ausgaben), *Betrag von – bis*, then **Ziel**: the category picker, or the switch "Ist eine Umbuchung", and "Danach weitere Regeln prüfen". **Under the fields a live preview** ("Passt auf 23 von 1 840 Buchungen" and three examples), debounced as the person types.
- **Floating bar:** "+ Regel" and **"Erneut anwenden"**. That opens a dialog with the dry run, "412 Buchungen würden eine andere Kategorie bekommen, 63 bleiben, weil du sie selbst gesetzt hast", the first rows as day cards with before and after, and "Übernehmen". The words "von dir gesetzt" are the whole explanation of the gate.
- **Umbuchungs-Gedächtnis** (the transfer rules) is a third folded card with the same tiles.

### Händler (`#/merchants`, Einstellungen › Ordnen)

- **A page with its name and the back arrow.** A toolbar: search. A floating bar: "+ Händler".
- **The list:** a white card of soft tiles, each with the **round picture** (the person's own or the fetched logo, else the category's symbol on its colour, else the initial), the name, "3 Schreibweisen · Lebensmittel" and the number of bookings at the right. A tap opens the merchant's dialog.
- **A card "Häufige Empfänger ohne Händler"** above the list, folded, with its count: a row per counterparty ("SUPERMARKT NORD SAGT DANKE", 42 Buchungen) and a button "Anlegen", which opens the dialog with that text as the first spelling. It is how a new person gets started without a blank page.
- **The merchant's dialog, as drafted** (it opens from here and from "Empfänger bearbeiten" at the top of a booking's dialog):
  - the big round mark at the top with **"Bild ändern"**, a menu of: **Foto oder Datei** (on a phone the camera), **Symbol und Farbe** (the colour dots and the symbol grid), **Logo holen**, **Bild entfernen**;
  - **Name**; **Kategorie** (the picker; "gilt für alle Schreibweisen", and it writes a rule you can see on Regeln);
  - **Schreibweisen:** every bank text that means this merchant as chips with ✕, and a field "Schreibweise hinzufügen"; under them **"Gehört vielleicht dazu"** with each proposal and the two buttons *Dazunehmen* and *Nein*;
  - **Zusammenführen mit …** and **Löschen** at the foot (the bookings stay and lose only the merchant; a confirm says so).
- **"Logo holen":** a small step inside the dialog: a field "Website des Händlers" (placeholder `supermarkt-nord.example`), one line of what happens ("Finanzen ruft einmal bekannte Symbol-Adressen dieser Website ab. Die Website sieht die Adresse deines Servers, sonst nichts."), and the button. It shows a spinner for at most 20 seconds, then the picture appears as the merchant's mark with "Behalten" being the dialog's normal "Speichern"; an error is a sentence at the field ("Auf dieser Website wurde kein passendes Bild gefunden. Du kannst eines hochladen."). If a picture is there already, the line says it will be replaced. No search in an image service (decided).

### Sammlungen (`#/collections`, then `#/collections/<id>`)

- **List:** a toolbar (search; `chips()` Alle · Aktiv · Abgeschlossen · Archiviert). Each collection is a white card tile with its round mark, its name, its dates in words ("12.–20. Juli 2026"), the number of bookings and, at the right, **its sum per currency** (outgoing; the incoming one as a second line when there is one). A line at the foot of the list, in quiet text: "Sammlungen überschneiden sich. Ihre Summen werden nie zusammengezählt." Floating bar: "+ Sammlung".
- **One collection** (a page with its name and the back arrow): a `numberStrip` (Ausgaben, Einnahmen, Netto, Buchungen) **per currency**, a note when a currency is missing from a sum later ("ohne Buchungen in USD: Kurs fehlt"), then its bookings as the same day cards as Buchungen, with "Aus Sammlung entfernen" in the row's ⋯ and in the selection bar. Floating bar: **"Buchungen hinzufügen"**, which opens a dialog with the toolbar (search, account, category, dates preset to the collection's) and the bookings with round ticks, "12 hinzufügen"; and "Bearbeiten".
- **The collection's dialog:** Name, Von – bis (optional), Status (Aktiv · Abgeschlossen · Archiviert), Farbe, Symbol, Notiz; Löschen at the foot ("Die Buchungen bleiben").
- **In Buchungen:** the booking's dialog has "Sammlungen" as chips with ✕ and "+"; "Auswählen" has "Zu Sammlung …" in its bar; the filter has Sammlung.

### Buchungen: what milestone 3 adds to the page

All in the decided look; nothing is moved.
- **Wide:** the **category chip** in its column (tinted in the category's colour, its symbol and its name), a small tick on it when the person set it; opens the picker. The merchant's picture is the round mark.
- **Phone:** two lines as before; the category is not a third thing: it is the **mark** when there is no merchant picture (the symbol on the colour), and a chip in the dialog. The marks *Umbuchung*, *Aufgeteilt*, *Erstattung*, *In Sammlung* are the quiet pills of the one look.
- **The dialog**, from the top: Empfänger bearbeiten · Kategorie (chip, "Immer so zuordnen (23 weitere)") · Sammlungen · Umbuchung (the counterpart as a tile with "Verknüpfen", or the switch) · Erstattung · **Aufteilen**: a list of lines, each with an amount, a category chip and a note, a last row "Rest 12,40 €" that fills as one types, "+ Zeile", and **"Speichern" disabled until the rest is 0,00**.
- **Auswählen** gains in its bar: Kategorie, Zu Sammlung, Bestätigen (the unconfirmed categories), Ignorieren.
- **The filter dialog** gains Kategorie (several), Sammlung, Händler, "Kategorie prüfen", "Nur Umbuchungen". A chip says "Kategorie prüfen" when it is on.
- **A review of transfers:** when candidates exist, a quiet card at the top of the list ("3 mögliche Umbuchungen") opens a dialog with the pairs as two tiles joined by a line, a word for how sure it is (sicher · wahrscheinlich · möglich) and "Verknüpfen" / "Keine Umbuchung". Without candidates there is nothing.

### Planung › Verträge (`#/contracts`)

- **No title** (Planung's capsule is the head). A toolbar: search and `chips()` Aktiv · Beendet · Einnahmen. A floating bar: "+ Vertrag", and "Zusammenführen" in the selection bar.
- **At the top a `numberStrip`:** "Pro Monat" and "Pro Jahr" **per currency**, the active expense contracts that count as fixed costs (a missing figure says why).
- **A card "Vorschläge"** (when there are any; folded with its count): a tile per detected contract with the provider's round mark, "Streaming Beispiel · monatlich · 9,99 € · 14 Zahlungen", and **Anlegen** / **Nein**. No percentage: a word, "sicher" (0.85 and above) or "wahrscheinlich".
- **A card "Preisänderungen"** (when there are any): "Streaming Beispiel: 9,99 € → 11,99 € (+20 %)" with **Übernehmen** / **Ignorieren**.
- **The list:** a white card of soft tiles. Each: the round mark (the merchant's picture, else the category's symbol, else the initial), the name, a second line "monatlich · nächste Zahlung 3. Dez." and at the right the amount per payment (incoming in the strong green with "+"). **Marks** in the one look: *Kündigung bis 15. Jan.* (from 60 days before), *Zahlung fehlt*, *gekündigt*, *zählt nicht als Fixkosten*. A tap opens the dialog.
- **The contract's dialog** in three groups: **Allgemein** (Name, Ausgabe/Einnahme, Betrag, Rhythmus "alle [1] [Monate]", "Letzte oder nächste Zahlung am", Konto, Kategorie, "Zählt als Fixkosten"); **Laufzeit und Kündigung** (Mindestlaufzeit bis, Kündigungsfrist "[3] [Monate]", verlängert sich automatisch, Stand: nicht geplant · geplant · gesendet · bestätigt with their dates, Kundennummer, Kontakt, Notiz; the line "Zu kündigen bis 15. Jan. 2027" computed); **Zahlungen** (the linked bookings as a small list with a `spark()` of the amounts, "Zu diesem Vertrag" / "Nicht zu diesem Vertrag" in their ⋯). Beendet/Reaktivieren and Löschen at the foot.
- **A merge** is a dialog: choose the survivor, see "12 Buchungen ziehen um", "Zusammenführen".

### Planung › Budgets (`#/budgets`)

- **No title.** A toolbar: search; a floating bar "+ Budget".
- **The list is grouped by period** (Monatlich, Wöchentlich, … as small headings between cards): budgets of different periods are never added up. Within a group of one period and one currency a **total tile** ("Budgetiert 1 200 € · Ausgegeben 842 € · Übrig 358 €") stands at the top of its group; where there is only one budget it is not repeated.
- **A budget is a white card tile:** the round mark (its category's symbol, or a "budget" symbol for a wide scope), the name, the period in words ("Dezember 2026"), a **`meter()`** of spent against the effective budget (the base's tones: calm below 80 %, warm from 80, strong from 100), and the line "noch 120,00 € · 12 Tage" or "überzogen um 20,00 €". A carry-in is written in the line ("inkl. 25,00 € Übertrag"); other currencies in quiet text ("ohne 3 Buchungen in USD").
- **A tap opens the budget's dialog** (wide: the base's two-column dialog). Top: the figures and the **last six periods as a `spark()`**, with the bookings of the current period as the same small day list ("Ansehen"). Below, the fields: Name; Betrag + Währung with **"Vorschlag aus meinen Ausgaben"** (it fills the field and says which periods it used); Periode (monatlich · wöchentlich · alle 2 Wochen · vierteljährlich · jährlich · **Gehaltszyklus** (the day of the pay day; prefilled from an income contract if there is one) · eigener Zeitraum); **Gilt für**: one row each for Kategorien (the picker, with Unterkategorien), Konten, Händler, Sammlungen as chips, **"Alles, was ausgegeben wird"** when empty; **Übertrag** (Aus · Nur Guthaben · Guthaben und Überzug) and, when on, **Beginn des Übertrags** (von Anfang an · ab dieser Periode · ab Datum).
- **Empty:** `emptyState` "Lege ein Budget an, zum Beispiel für Lebensmittel" with the one button.

### Buchungen: what milestone 4 adds to the page

- **The future** is on top and part of the list (decided above), now with its real contents: dashed, quieter cards with the pending bookings, the contracts' expected payments ("Streaming Beispiel", the mark *Vertrag*), the budgets' remainders ("Budget Lebensmittel · noch 120,00 €", the mark *Budget*) and the usual income (the mark *Einkommen*, in the green). A late one says "überfällig".
- **A day's head** in the future says its balance as "voraussichtlich 2 140,00 €" per account (without an account filter and with several currencies, no balance).
- **A booking that comes replaces its expected row** and stands in its place; nothing is shown twice. Tapping an expected row opens its contract or budget.
- **The booking's dialog** gains "Zu Vertrag" (the matching contract, or "Kein Vertrag") and the line "Zählt zu: Lebensmittel, Dezember 2026" for each budget it counts toward.
- **The filter** gains Vertrag and "Zukunft ausblenden".
- **The list loads the future in years:** scrolling up beyond the first year asks for the next one, quietly.

### What milestone 3 built, and where it differs (2026-11-30)

- The menu is Start, Konten (`#/accounts`), Buchungen, Einstellungen; Planung, Vermögen and Analyse appear with their milestones. Start is not an empty page: it lists what waits (categories to check, transfers offered) and leads to Konten and Buchungen. `#/bookings/review` and `#/bookings/transfers` are the two addresses it leads to.
- The picker is a stopgap in `assign.js`; it is a dialog (a sheet on a phone), one for one choice and several.
- The review of transfers has "Verknüpfen" only: the server keeps no "no" for an offered pair (an offer is computed again each time), so "Keine Umbuchung" would not last. Said in OWNER-QUESTIONS.
- A rule's count ("passt auf n Buchungen") is asked per tile as it comes into view; an IBAN rule shows none (its preview needs the typed IBAN).
- "Logo holen" stores the logo at once (the server keeps it when it is fetched); "Abbrechen" does not take it back, "Bild entfernen" does.
- Collections: adding and taking out are two routes; the bookings of a collection are the list of bookings with its filter.

### What these pages need from the base (milestones 3 and 4)

For the base's chief chat, by the rule "Komponenten immer in base":
- **The category picker** (above), for Belege too.
- **`meter()` tones for near and over** if they are not there already (they are named in the catalogue as `tone`).
- **A segmented control with six choices on a phone** that wraps to two rows instead of swiping (the rule dialog's "Gilt für").
- Nothing else: the rest is existing parts.
