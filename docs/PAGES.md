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
