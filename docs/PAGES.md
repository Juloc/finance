# Pages: how Finanzen looks (owner, from 2026-11-27)

## Look: the family look of the base, with a black accent (owner, 2026-12-04)

Finanzen is built on the base's family look: flat, dense, the base's parts and fonts, a flat bottom bar. On top of it sit the accent `#121212` (the app is black and white), the FullWorth logo where the app's name sits, and the black "Heute" pill of the day list. Colour is for money coming in (green) and for categories, nowhere else. This **replaces** every earlier decision below about glass, shadow, graphite and blue (the "B2" look): where this file still describes them, the sentence is history and this section counts.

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

## Konten (`/accounts`, decided 2026-12-22)

Takes the place of the two sections below it (group cards, rows, folding), which stay as the record of how it came about.

- **The sum on top, large:** what the accounts with a check mark hold together (booked), and under it in one plain line "… verfügbar · … vorgemerkt". One such pair for each currency, never added. Nothing to fold and nothing to switch. The three figures (booked, noted, left) come from one place, `Balances/Standing.cs`: noted is the sum of the pending bookings that the bank still reports; a bank that names only an available balance has them off already, so they never count twice.
- **One card per account** in the picture colour of the account, in the order of the groups: the plate with the bank's name (no logos are shipped), the round check mark, the gear to the page of the account, the name, the amount that is **left after the noted bookings**, the line that says how it comes about ("2.431,18 € − 14,25 € vorgemerkt", "alles verfügbar", "Kartenschuld", "zählt nicht mit"), and the last four digits. A tap on the card opens the bookings of the account (a depot: Vermögen). An account without a figure shows "Stand eintragen", a depot the value of its positions.
- **The check mark** says whether the account counts in the sum (`accounts.in_sum`, migration 057) and is saved at once. It starts on for current accounts, credit cards, cash and wallets and off for everything else. It is not the net worth's own setting (`in_net_worth`) and changes nothing there.
- **A bank that needs the person** ("TAN nötig", "Nicht verbunden · Verbinden") stands as a pill on the card and leads to where it is put right.
- **"Verbindungen":** one row per bank with its state in a sign and words, and one key: fetch, sign in or connect. Banks whose accounts are kept by hand or from a file have the key to connect. Below the cards; from 2000 px on beside them, starting at the height of the first card.
- **The bar:** "Alle abrufen", "Bank oder Konto", "Datei einlesen". The account groups are a row of "Bank oder Konto" and a line of the phone's menu.
- **As many cards in a row** as leave no card alone in the last one (3, 4 or 5 from 1700 px).
- **Groups** are not drawn here any more. They stay in the data and in the forms of an account and give the cards their order; "Gruppen" (the phone's menu, "Bank oder Konto") opens the page that makes a group and lists the ones there are, to rename or delete.
- **Hidden accounts** are folded at the end, the accounts shared with the person stand in a card of their own; both count in nothing. More than fifty accounts come in pages with a plain link.

## One account (`/accounts/{id}/details`, decided 2026-12-22)

The list of its bookings stays at `/accounts/{id}`, where every link to an account already leads; the gear of the card on Konten leads here.

- **The card, large, at the left:** bank, name, what is available (a card's debt, a depot's value), the balance and what is noted, when the bank was read, the last digits. The sign of the account on a white tile and a pencil beside the name open the form. Under the card two keys: "Abrufen" (or what the bank needs first: "Anmelden", "Neu verbinden"; an account without a bank: "Stand eintragen") and "Datei einlesen".
- **Three parts:** Buchungen (the noted ones first, then the latest, a key to all), Details (name, IBAN as far as it is kept, kind and bank, group, "Zählt in der Summe mit"), Abruf (last fetch, by itself or not, until when the access holds, the last file, the way to the bank). A capsule switches between them (`?part=details`, `?part=fetch`); from 1700 px on all three are shown and every box starts on the line of the card.
- **"Zählt in der Summe mit"** is the check mark of Konten and saves at once.
- **At the end, apart:** "Konto löschen", red, where the app can delete (made by hand, no bookings); any other account has "Konto ausblenden" there, red too.
- **No bar:** "Buchung von Hand", "Konto bearbeiten", "Stand eintragen" and "Teilen" are in the dots (of the head on a phone, beside the way back on a computer).
- **Not shown, because it is not kept:** the full IBAN, the BIC, the holder, a note.

## One bank (`/accounts/banks/{id}`, decided 2026-12-23)

Reached from "Verbindungen" on Konten, from the page of an account and from the bank's name on Bankverbindungen. The question before removing, the TAN, the renewal and the sign-in stay at their addresses under `/settings/banks`.

- **The card**, of the size and at the place of an account's card: the bank, how the last fetch went, "Kontostand zusammen" with the sum, what is available and noted, a bar with the share of each account. All amounts are balances, so the accounts add up to the card; a depot stands with its value. Another currency stands beside it and is never added; then there are no shares. Whole percent, together 100; a debt has none.
- **One key** under it (on a phone inside the card): "Jetzt abrufen", or what has to be done first ("Anmelden", "Neu verbinden", "Konten wählen").
- **Konten:** balance, share, what is noted, the gear to the account's page. **Zuletzt gebucht** (from 1000 px on): one list, noted and booked, a noted row says so. **Zugang:** over what, valid until, bookings since, "Von selbst abrufen" (the person's setting for all banks, saved at once) and renew, in one list. **"Verbindung löschen"** red and apart.
- **Zuletzt gebucht** and **Verlauf, 14 Tage** beside them; at 1000 to 1699 px under each other with six bookings, on a phone only Verlauf, with a line per day. `?runs=errors` shows only what went wrong.
- **One fetch** (`/accounts/banks/{id}/runs/{run}`) opens over the page: time, how it was started, how long, what was new per account with the bookings, and after an error what happened and what to do. What the bank wrote itself is foreign text and is written escaped.

## The filter of Buchungen (`/bookings/filter`, decided 2026-12-23)

- **A dialog over the list** (with script), a page with the same card (without). Its head says the sum of what is shown (without transfers, unless only they are asked), its foot "Zurücksetzen" (the words searched stay) and "258 Buchungen zeigen" (on a phone "258 zeigen") with the number the list then has, the noted and the coming bookings among them.
- **Quick choices:** Ohne Kategorie · Über 100 € · Verträge · Ohne Umbuchungen · Kategorie prüfen · Nur Umbuchungen · Zukunft ausblenden (the draft's "Ohne Beleg" and "Mit Beleg" wait for Belege).
- **Rows with a sign:** Zeitraum, Konten, Kategorien, Betrag, each with its present value at the right. Zeitraum is open at the start. A row opens in place; from 860 px its choice stands beside the rows, and one always does. One row is open at a time.
- **Zeitraum:** quick spans, the last 13 months as columns (what went out, or what came in when only that is asked; under the other choices), "Von" and "Bis", filled with the oldest booking and today while nothing is chosen (a field left like that chooses nothing). One tap is that month, a tap on another one makes a span of the two, the same month again is every day. On a phone the columns are swiped, the newest at the right.
- **Konten, Kategorien:** tiles to tap, several at once, each with the number of bookings it would show under the other choices. A main category has those of the ones under it. On the list of one account the row Konten is left out.
- **Betrag:** Alles, Ausgänge, Eingänge; four spans; "von" and "bis". An amount is meant without its sign.
- **The state is the address:** every choice is a link to the dialog with that choice made; the fields belong to a form that only asks; the key leads to the list with the names `BookingsAddress` reads (`min`, `max`, `withContract` and `noTransfers` are the new ones). `BookingsFilterDialog.js` fetches the same addresses and puts the pieces in place, one after the other.
- What has no choice here (a merchant, a collection, a contract, "wie in der Auswertung") travels along and is taken off with its chip over the list.
- "Filter" is a key beside the search, on a phone a round one.

## Konten, earlier (decided 2026-11-27, replaced 2026-12-22)

- **Refreshing per account only:** no button for all banks. A bank account shows "aktualisiert vor …" in its second line and has its own ↻; a warning (a consent that ends) takes the place of that text. The app refreshes by itself in the background anyway.
- **The second line holds everything:** bank · kind · what the figure is and its day · refreshed. On a phone it ends in "…".
- **On a phone the ↻ sits in the ⋯ menu** ("Jetzt aktualisieren", first entry), so the row keeps its text. On a wide screen it stays in the row.
- **Own groups** ("Alltag", "Sparen" …): the person makes them and sorts accounts into them; a new account lands in the default group.
- **Every group folds**, and it is plain to see that it does: a chevron before the name and the count at the right. Each group remembers whether it is open.
- **Hidden accounts are a group of their own at the end**, "Ausgeblendet", folded at first and greyed when open, so an account can be shown again quickly.
- **An account without a figure** shows the button "Stand eintragen" where the amount would be.

### Konten in the chosen look, earlier (2026-11-28, replaced 2026-12-22)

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

- **Menu:** Konten, Buchungen; Einstellungen at the foot (Import lives there, see Import). An account on Konten opens Buchungen with that account as a chip (✕ removes it). The account's actions are in the "⋮" of the head.
- **Filters:** a search field, the account chip and one "Filter" chip that opens a dialog (see "The filter of Buchungen").
- **Built on the base's `ListPage<T>`** (decision 812): `BookingsListPage` gives a `ListSpec` (hidden heading, "+ Buchung" as the one main action, the bar with search, Filter and chips, the day list as the body, the selection also in `ListSpec.Selection`); the day list keeps its own Earlier / Later and its empty state. **One booking** (`BookingPage`) is described under "One booking" below.
- **One timeline:**
  - The page opens at today: the first day card that is not in the future is today's (it holds the anchor `#today`); with script the first page is scrolled to it before the first paint (`BookingsPage.js`), without script a link `#today` does it.
  - **The future scrolls up (the owner's order of 2026-12-14, as in Finanzguru; replaces "future folded" of 2026-12-11):** the future days are ordinary day cards above today, the farthest on top, the nearest just above "Heute"; expected rows (contract, budget) and pending ones keep their quiet mark and the head says "voraussichtlich". The link to later days is at the very top. No fold.
  - **Dense on a PC (from 1100 px, CSS only):** all days are ONE white card, a day is a thin band, a booking is one line in fixed columns (mark, Empfänger, Zweck, category, contract, account, amount). Below that the day cards with two lines stay.
- **Every day has a head** with its date at the left and the balance at the end of that day at the right ("Stand", or "Alle Konten" without an account filter; "voraussichtlich" in the future).
  - **The head of the day you are reading stays at the top:** it is sticky, as glass on the page's background, with no coloured band and no separate bar.
- **The bookings of a day are one white card** (decided 2026-12-23, the draft "Buchungen A"): the date stands above it at the left, the balance at its end quiet at the right. A row is the sign of its category, the name, the purpose, the category tag, the account and the amount (income with a plus); a phone shows the name and the amount and under it the purpose and the category, the mark "vorgemerkt" first so it is never cut. Days to come are flat and grey, not italic, their rows ("Vertrag", "Budget", "Einkommen") carry category and account too, and a line "Geplant" parts them from today. The search stands on the page on a phone as well. That not every account has a balance is said once, not at every day. Today and yesterday say their date ("Heute, 24. Dez."). "Filter" is a key beside the search, on a phone a round one; while today is out of sight a key "Heute" leads back. The actions of one account stand in the "⋮" of the head (decided 2026-12-24, the accepted draft).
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
- **The wizard (the approved design), built as it goes; where it differs from the drafts above, this holds:** four steps Datei · Zuordnen · Doppelte · Prüfen, phone first. **Datei** (`/settings/import`) is three cards: "Weitermachen" (the newest open upload that no newer upload of the same file name or content replaced: file, rows, accounts, the next step, "Weiter"), "Neue Datei" (the drop field) and "Frühere Dateien" (only files that were applied at least once: applied and rolled-back runs, and kept files with `RunsApplied > 0`; an upload that was never applied is not listed at all, there is no "ersetzt" badge and no card when nothing was applied). An upload with at least one applied run is not open: it never shows in "Weitermachen". "Frühere Dateien" has one row per upload (the page groups the runs of `ReadImportRuns`, which stays whole): file, day, the sums over its runs ("N neu, M ergänzt"); taking back is per run, so a row of several accounts has "Details" (`/settings/import/files/{id}`: one line per account with its own "Zurücknehmen"), "Neu einlesen" acts on the file. The newest open upload is in "Weitermachen" only; `ReadImportRuns` returns the applied runs and that one open entry. The rules of the steps are `ImportWizard` (pure, `Imports/ImportWizard.cs`). **The four steps** are the base's `FlowSteps` (`?step=accounts|dups|dry`; Zuordnen is "Spalten und Konto" for a CSV); an upload opens at the first step that has something to ask, a step before it is marked done: Zuordnen is skipped when no account is asked, Doppelte when no row is probably there already. **Zuordnen** asks only the accounts without a sure match (`ImportWizard.IsSure`: found by IBAN, another id, e-mail or provider, or by name with the same currency; an account that would be made from the file, a name without a currency to check and any currency that differs are asked); a notice on top says "X von Y Konten hat Finanzen selbst erkannt"; a question is the file's name, "N Buchungen · period", the base's choice list (`NamedSelect`) with the proposal chosen and badged "Vorschlag", one line of why, and for a differing currency a warning; the first choice of every list is **"Nicht übernehmen"** (value `skip`, `SourceMapping.Skip`, `SourceRows.Skipped`): it is proposed and badged "Vorschlag" when the account found keeps another currency than the file, the plan then leaves out all rows of that file account (Prüfen shows it as "wird nicht übernommen" with "+0", the bar does not count it), the apply writes nothing for it and, unlike a chosen account, does not remember it; a Finanzguru reference that is Finanzguru's own id (a GUID, e.g. a Revolut pocket) is no IBAN and shows no "…1234" (the hint says to choose the account once) (shown for the account chosen when the page is made; changing the choice shows it after the next step, there is no script of the app's own). The found accounts post their choice in hidden fields; `all=1` shows them as questions too. **Doppelte** asks only about rows the plan could not pair by itself: a Finanzguru row and a stored booking of the same amount are paired one-to-one when the day is equal or in the window (`Ingest.WindowBefore/After`) and the name is similar, or the purposes are equal or one holds the other (12 characters) after ignoring case, spaces and punctuation, or the row names an own account (another account of the file, or one in Finanzen); the nearest day first. It is one card per probably-same row (`ReadImportPairs`: the row of the file and the first stored booking of its matches, the dry run keeps only their ids; the approved mockup): the head row has the account (dot, name bold), the day under it and the amount at the right, large and green for income; below it two tiles "Dieselbe" (Nicht doppelt anlegen) and "Neu" (Zusätzlich übernehmen), real radio buttons in the kit's `.choices`/`.choice` (the base's `ChoiceTiles` has no icon, no label-less form and no plain text for a value, so the page writes the same markup; reported to the base chief). Undecided, the card lists the fields that differ (who, day, purpose: the file's value bold, "Bank: …" shortened to 46 characters) and a line "Gleich: …, Betrag, Konto" (the account is compared as an account, who and purpose without case, spaces and punctuation). With "Dieselbe" each differing field has two tiles "aus der Datei" / "von der Bank"; the defaults are who from the file, the day from the bank, the purpose the one that is not empty (the bank's when both are). The hints: who from the file at a payment provider (`Transfers/PaymentProviders`, the one list: PayPal, Klarna, SumUp, Stripe, Adyen, Amazon Payments, found in the bank's counterparty) says the file's name becomes the merchant of this one booking; an own transfer (`ImportRowDto.Transfer`, the file's own mark) says the transfer hint; otherwise a box "„Bank-Text“ immer als „Datei-Name“ zeigen" (on). The day from the bank says both days. **What is stored** (only "Dieselbe" writes anything, in the apply, on the existing booking: `ApplyRun.Same`, `ImportStore.ApplyAsync`; the bank's columns and raw are never written, and the booking's state before goes into `import_effects` as effect `named`, so the rollback puts it back): who from the file makes the merchant named like the file's counterparty (found by name or by a spelling of the same text, else made, `MerchantStore.NameBookingAsync`) the booking's merchant with `bookings.merchant_source = 'import'` (the assigner never decides it again; null or `rule` it does; `manual` and `provider` are the person's and the PayPal link's); with the box on and no provider or own transfer, the bank's text is added after the commit as a spelling of that merchant. The day and purpose from the file are `bookings.shown_day` and `shown_purpose` (only where they differ from the bank's; purpose auto = the file's when the booking has none): the list row and the booking page show them, the booking page adds "Bank: <original>"; sums, sorting and analysis keep the bank's day. All three columns are owner columns (`BookingStore.OwnerColumns`, `Untouched`) and in the export (optional columns of the kind `bookings`). Without script the tiles are one form: "Auswahl übernehmen" and "Weiter" post them (the answers land in the address), "Alle als dieselbe" decides the open ones; with script (`ImportDups.js`) a tile posts at once, the button is hidden and the page keeps its place. The decisions are `DupDecisions`: one `DupPick` per row of the list (state, who/day from the file or bank, purpose auto/file/bank, alias), one character each, in the address (`dec=`, led by six characters of the plan's digest so another plan never reads them); Prüfen turns every "new" into the `keep` and every "same" with who from the file into the `same` of the apply. Ten rows to a page (`from=`); "Weiter" past the last needs every row decided. **Prüfen** is a notice ("N kommen neu dazu, M sind schon da, noch nichts gespeichert"), one row per account (the account of Finanzen in bold, "aus „Datei“ · von T, M schon da · erkannt per …", a balance line only for an outcome "new", "+N") that links to `?step=dry&run=` (that account's new bookings as the base's `DayList`, 50 to a page, `ReadImportRunRows`), and the refused rows as a list; the long day list and the tables are gone. **The bar** at the foot of every step (Zurück, the main action) is the base's `FootBar` (base 2.0.1-dev.31, decision 768): fixed above the menu on a phone, never moved into the top bar.
- **The Revolut statement** (1.0.5): the file field also takes the account statement of the Revolut app (.xlsx, or the same columns as CSV; the format is told by the header, `RevolutReader`). One source account per product and currency, named "Revolut EUR"; the account proposed is the person's one at Revolut with that currency (only when it is one, `AccountMatching.ByBanks`, "vorgeschlagen nach Bank und Währung", marked as a suggestion); else a new account at Revolut. A fee is a second booking "Gebühr" on the same day; reverted rows are left out, pending ones stay pending. The hint under the file field names the statement.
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
| **Planung** | `#/contracts` | a capsule on top: **Verträge** (`#/contracts`), **Budgets** (`#/budgets`), **Sparziele** (`/goals`), **Prognose** (`#/forecast`) | 4, 6 |
| **Vermögen** | `#/wealth` | net worth, assets, depot, loans | 5 |
| **Analyse** | `#/analysis` | a capsule: **Auswertung**, **Sammlungen** (`#/collections`) | 6 |
| **Einstellungen** (foot) | `#/settings` | the list of the settings areas (`SettingsAreas`, the phone's view); on a wide screen the side menu switches to the same areas: group "Finanzen" (Bankverbindungen, Import aus Datei, Teilen, Steuern, Daten), then the base's (Konto, Darstellung, KI, Verwaltung). Kategorien, Regeln and Händler are reached from Buchungen, not from here | 1, 3 |

Since 1.0.5 the settings are laid out by the base (`SettingsBeside`): the areas stand beside the section on a wide screen, a phone shows the list and then the section with its one way back, which the frame writes; the pages' own `.Back("/settings")` is dropped by the frame there.

- **Seven places, in the order of how often they are used.** An entry appears when its milestone is built; until then the menu is shorter, and it is never a menu of promises.
- **Sub-places are a capsule on top of the page, not a menu entry** (the base's `capsule()`): Planung is one place with four pages, so the pill stays short and the three belong together.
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

### Kategorien (`/categories`), as built (2026-12-24)

The accepted draft replaces what is written below where they differ. One capsule with Händler and Regeln. Left (on a wide screen): up to three bookings without a category, with the category the person's other bookings of the same payee have most as a key; the first of the file import's duplicates with its main category, "Zusammenlegen" and "Beide behalten" (the question about this pair stays away, "Zurück" in the message; kept in `hint_answers` as `tidy:<source key>:<target key>`), and a link to all of them when there are more. A phone says under a group how many bookings it has and what is left of its budget. Right: the groups, closed, with the month's amount, the monthly budget and a menu (edit, add under it, bookings, merge, up, down, archive, delete); the archived ones closed at the end.

### Kategorien (`#/categories`, Einstellungen › Ordnen)

- **A page with its name and the back arrow**; no sum. A toolbar on top: search, and one chip "Archivierte zeigen".
- **Every root category is a white card** like a group of Konten: the head holds a chevron, its round mark, the name and, at the right, how many bookings it holds ("128 Buchungen"). Folded at first, remembered per root. Opened, the children are soft tiles inside the card, each with its round mark, name, count and ⋯.
- **⋯ of a category:** Bearbeiten, Unterkategorie hinzufügen, **Nach oben / Nach unten** (instead of dragging, which is a poor thing on a phone), Zusammenführen …, Archivieren, Löschen (only while nothing uses it; otherwise the entry says why).
- **The category dialog:** Name, Oberkategorie (the picker), **Farbe** (the base's ten, as round dots) and **Symbol** (the base's list as a grid of round buttons; "kein Symbol" first). A child shows the parent's colour as its default.
- **Zusammenführen:** a dialog "Alles aus 'Kaffee' nach … verschieben" with the picker, the numbers (Buchungen, Regeln, Budgets) and "Zusammenführen"; then a toast.
- **Floating bar:** "+ Kategorie".
- **First visit:** the seed is made as the page opens (ARCHITECTURE 13.2), in the person's language, and nothing says so; an empty tree cannot happen.

### Kategorien aufräumen (`/categories/tidy`, from Kategorien and a Start hint; only for people who may write)

- **Why:** a file import made categories of its own that the catalogue has already (Finanzguru's "Shopping", "Kredit", "Tanken" …, `FileCategoryMap`). Later imports map such names to the catalogue and do not make them again.
- **Page "Kategorien aufräumen"** with the back arrow: one sentence ("Diese Kategorien kamen aus einer Datei. Finanzen hat dieselben schon. Zusammenlegen verschiebt alles in die neue Kategorie; an den Buchungen ändert sich sonst nichts."), a card of rows "Shopping → Einkaufen · 732 Buchungen" (the target as its path, "Einkaufen › Kleidung"), each with a check box, **all ticked**, and one primary button **"Zusammenlegen"**. It merges the ticked rows in one step (the source categories are deleted, their bookings, lines, rules, budgets and contracts move), then goes to Kategorien with "n Kategorien zusammengelegt".
- **Nothing to do:** "Nichts aufzuräumen."
- **Entry points:** the card on Kategorien (as built, above) and a hint on Start (the same text, one more of the "data" kind).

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
- **In Buchungen:** the booking's dialog has "Sammlungen" as chips with ✕ and "+"; "Auswählen" has "Zu Sammlung …" in its bar; the list can be filtered by a Sammlung (from the collection's own page; the chip takes it off).

### Buchungen: what milestone 3 adds to the page

All in the decided look; nothing is moved.
- **Wide:** the **category chip** in its column (tinted in the category's colour, its symbol and its name), a small tick on it when the person set it; opens the picker. The merchant's picture is the round mark.
- **A bank debit to PayPal** that is linked to the PayPal account (ARCHITECTURE 13.2, "A payment provider") shows the merchant of the PayPal payment (from five days before to one day after the funding) as its name, or when none is covered the shop the funding row names and "über PayPal" first in the second line; the dialog repeats it before "Text der Bank", so the bank's own text and purpose stay visible.
- **Phone:** two lines as before; the category is not a third thing: it is the **mark** when there is no merchant picture (the symbol on the colour), and a chip in the dialog. The marks *Umbuchung*, *Aufgeteilt*, *Erstattung*, *In Sammlung* are the quiet pills of the one look.
- **The dialog**, from the top: Empfänger bearbeiten · Kategorie (chip, "Immer so zuordnen (23 weitere)") · Sammlungen · Umbuchung (the counterpart as a tile with "Verknüpfen", or the switch) · Erstattung · **Aufteilen**: a list of lines, each with an amount, a category chip and a note, a last row "Rest 12,40 €" that fills as one types, "+ Zeile", and **"Speichern" disabled until the rest is 0,00**.
- **Auswählen** gains in its bar: Kategorie, Zu Sammlung, Bestätigen (the unconfirmed categories), Ignorieren.
- **The filter dialog** (decided anew 2026-12-23, see "The filter of Buchungen") gains Kategorie (several), Sammlung, Händler, "Kategorie prüfen", "Nur Umbuchungen". A chip says "Kategorie prüfen" when it is on.
- **A review of transfers:** when candidates exist, a quiet card at the top of the list ("3 mögliche Umbuchungen") opens a dialog with the pairs as two tiles joined by a line, a word for how sure it is (sicher · wahrscheinlich · möglich) and "Verknüpfen" / "Keine Umbuchung". Without candidates there is nothing.

### Planung › Verträge (`/contracts`, accepted drafts "Verträge A" and "Vertrag A")

- **No title** (Planung's capsule is the head). A computer: the list at the left (two thirds), the fixed costs at the right (one third), staying in sight while scrolling; a phone: the fixed costs first. The floating bar: "+ Vertrag" and "Zusammenführen".
- **Fixkosten** per currency: the average month (with the sum of a year and the number of contracts), this month (with what is still open) and the next one (against the average), twelve months as columns with the line of the average (a column above it in another colour; a tap lists the payments of that month, `/contracts/month`), and the average by main category. A category narrows the list to it and takes it away again; on a phone "n Verträge ansehen" then leads down to the list. Search and order stand on one line, under them the base's filter bar (Konten, Kategorien, Turnus, Zustand; what does not fit stands behind "Filter"); a phone has the search and the filter key side by side.
- **Braucht dich:** two hints, "Alle anzeigen" for the rest. Each has exactly two answers, left "this is so", right "it is not", no icons, no cross: a deadline "Gekündigt" / "Läuft weiter"; a price "Stimmt" / "Stimmt nicht"; a missing payment "Beendet" / "Kommt noch"; a found contract "Anlegen" (the dialog of the proposal, with "Gehört zu …" and "Gekündigt") / "Kein Vertrag". Every answer that can be taken back has "Zurück" in its message; an answer about a price has none, the service keeps none.
- **Search, order** (by due day, category, account, rhythm, amount, cost of a year) **and filters** (account, category, rhythm with several choices, state), all in the address. A phone filters in a sheet with chips and shows the chosen ones as chips. Without script the form has a button; with script the list changes in place.
- **The list** in raised rows under group headings with the group's average month; a computer adds the columns account, rhythm, next payment, cancel by, price changed, a year, amount. "Keine Zahlung mehr" holds cancelled contracts with no payment ahead, "Einnahmen" stands below, "Beendet" is folded with its number.
- **One contract** (`/contracts/{id}`): a large head (sign, name, "Kostet", "Nächste Zahlung" with the days until it, "Kündigen bis" with the days left); "Kündigung" with what happens and "Kündigung vermerken" (`/contracts/{id}/cancel`, not there without a deadline); "Preis" with its course and the two last prices; the payments of the year with their sum and "Alle n Zahlungen"; "Angaben" (the account with its last digits). Actions: Bearbeiten (the one filled key), Geändert ab, Beenden, Löschen last; Zusammenführen and "Ist ein Kredit" in the menu.
- **The contract's dialog** (the draft "Neuer Vertrag"; new and changed the same fields): Name ("z. B. Internet"), Betrag ("0,00 €"), Rhythmus (Monatlich · Vierteljährlich · Jährlich · Wöchentlich), "Nächste Zahlung" (a day in the past is allowed), Konto (a new contract starts with the account that pays the most running contracts, else the first), Kategorie. "Mehr Angaben": Art, Alle, Text im Kontoauszug, Währung, Letzter Zahlungstag, Mindestlaufzeit bis, Kündigungsfrist and its unit, verlängert sich automatisch (and um … Monate), Stand der Kündigung with its dates, Kundennummer, Kontakt, Zählt als Fixkosten, Notiz. Two columns on a computer, one on a phone. The key of a new one is "Anlegen", of a change "Speichern".
- **A merge** is a dialog: choose the survivor, see "12 Buchungen ziehen um", "Zusammenführen".

### Planung › Sparziele (`/goals`)

- **No title** (the phone's bar says "Sparziele"). On top a band per currency: "Gespart" (large) "von …", "Nötig im Monat" "für n offene Ziele", "Du legst zurück" (what came onto the savings accounts a month, the average of the last three closed months; left out when nothing was booked there) with what is too little, and "Auf dem Tagesgeld frei": the balances of the active savings accounts (as their cards say them) less what the goals hold, "von …"; red when below zero, left out when no savings account has a figure.
- **The course of a goal** comes from `savings_goal_steps`: one step when a goal is made and one whenever its saved figure really changes (migration 059 gave every goal that was there one step at its last change). Nothing before the first step is known, so a month before it has no column.
- **A column per goal**, three beside each other. Its card: sign, name, "bis Aug. 2027" (a reached one "fertig"), "im Plan" / "… fehlen" / "erreicht", what is saved large, the meter with the percent (comma in German), "im Monat nötig" and beside it "legst du zurück" (the average of the closed months after the first step, at most three; without one "fehlen noch"; a reached goal "erreicht" with its month when known), and six columns of what was saved at the end of each month (the base's chart, form B), scaled to the target. Under the card "Zuletzt": the last three changes, "von dir eingetragen", with their amount; a reached goal "Fertig". "im Plan" compares the saved figure with an even way from the day the goal was made to its due day; no due day, no tag.
- **A phone:** the band, "Gespart seit <Monat>" (the base's stacked columns, form B, over all goals of a currency), "Ziele" (a short raised card each) and "Zuletzt zurückgelegt" (the changes of all goals, a row per day).
- An empty state with "+ Sparziel". The page's key "+ Sparziel" (write permission).
- `/goals/new` and `/goals/{id}` are dialog pages with the plain form: name, target, currency (only when new), saved so far (typed by the person; no link to an account), due day, the sign (the symbols a category has; none shows the piggy bank). The meter of a goal keeps its colour when it is reached. `/goals/{id}/delete` is a confirmation page. Another person's goal is "not found".
- **KI** (`/settings/ai-tools`) is the base's page ("The AI may use my tools", off until turned on); Finanzen has no page of its own for it. Browser pages never depend on it.

### Planung › Budgets (`#/budgets`)

- **No title, no search.** A computer: the list at the left, the figures at the right; a phone: the figures first. The phone's bar says "Budgets"; "+ Budget" is the page's key.
- **On top what is left of all budgets** of one period and currency (never added across them): the large figure ("110 € übrig für 10 Tage, 11 € am Tag"), one bar over all, how many are over, tight and fine; over the limit red and in words. Under it "Alle Budgets, Monat für Monat" for the monthly ones: the limit pale, what was spent in front, the part over it red; a pointer or a tap on a month says month and figures.
- **One raised row per budget** (a tray per period when there are several): the sign and colour of the first category in its scope (else a chart sign), the name, "knapp"/"drüber"/"gut", the meter "Verbraucht 298 € von 350 €" in that colour (red when over), the base's spark of the last seven periods (form B, in that colour; a tap or the arrow keys name period and sum), what is left large and what that is a day. A carry, other currencies and a missing rate are said under the name. The rows stand the most important first: over the limit, then nearly, then the rest by how much is used; paused ones last.
- **"Vorschlag" under the list** ("Vorschläge" when there are more; only with the write right): a raised row "Lebensmittel · Neu erkannt · etwa 420 € im Monat" with "Anlegen" (makes a monthly budget for that category with that amount, as `/budgets/new` would) and "Nein" (never offered again for that person). Offered are expense categories with spending in at least 4 of the last 6 closed months, that no budget counts yet, whose bookings are not linked to a contract and are no transfers; the amount is the monthly suggestion (outliers damped, rounded up); the largest first, at most 6. "Geteilt mit mir" follows.
- **A tap opens the page of the budget** (`/budgets/{id}`), to read; a computer has three columns, a phone one in this order: the head (sign, name, "1. bis 31. Dezember", "knapp"/"drüber"/"gut", what is left large, the meter, "am Tag noch möglich" and "am Tag bisher"); "Seit Monatsanfang" (the spending added up day by day against the same amount spread evenly); "Buchungen" (one flat list with the sum on top, the counted part of each booking; 50 rows, then a link to all); "Letzte Monate" (the base's stacked columns: "Ausgegeben", red "Drüber" on top, the latest limit as a line; "Alle Budgets, Monat für Monat" on the list is the same) with a sentence in words; "Wo" (the merchants with their sums, from the newest 200 bookings); "Zählt dazu" (categories, accounts, merchants, collections or "alle", carry, period if not monthly, "Gilt ohne Ende"; a row of the scope opens its choice). Keys "Bearbeiten", "Limit vorschlagen" and, red behind the three dots, "Löschen".
- **The form** (`/budgets/{id}/edit`, a dialog). Below, the fields: Name; Betrag + Währung with **"Vorschlag aus meinen Ausgaben"** (it fills the field and says which periods it used); Periode (monatlich · wöchentlich · alle 2 Wochen · vierteljährlich · jährlich · **Gehaltszyklus** (the day of the pay day; prefilled from an income contract if there is one) · eigener Zeitraum); **Gilt für**: one row each for Kategorien (the picker, with Unterkategorien), Konten, Händler, Sammlungen as chips, **"Alles, was ausgegeben wird"** when empty; **Übertrag** (Aus · Nur Guthaben · Guthaben und Überzug) and, when on, **Beginn des Übertrags** (von Anfang an · ab dieser Periode · ab Datum).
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

### What milestone 4 built, and where it differs (2026-11-30)

- **Planung is in the menu** (`#/contracts`, the capsule Verträge · Budgets; Prognose joins it with milestone 6); `#/contracts/<id>` and `#/budgets/<id>` open the page with the dialog on top, so back and a shared link work. A page of Planung marks the one place.
- **Verträge:** the numbers strip (per month and per year, per currency), the card "Vorschläge" with Anlegen and Nein (a word, "sicher" from 0.85, else "wahrscheinlich"), the card "Preisänderungen", the list as tiles with the marks *Kündigung bis*, *Zahlung fehlt*, *gekündigt*, *zählt nicht als Fixkosten*, *beendet*, the filter chips Aktiv · Beendet · Einnahmen, and the dialog in the three groups with the small line of the payments. "Zusammenführen" is in the floating bar, a dialog with the survivor, the others and the number of payments that move. The payments' "Zu diesem Vertrag" is in the **booking's dialog** ("Zu Vertrag": Automatisch, a contract, Kein Vertrag), not in the contract's list.
- **Budgets:** grouped by period, a total tile only in a group of one period and one currency with more than one budget, tiles with the meter (calm, warm from 80 %, strong from 100 %), the words, and the dialog with the figures, the small line of the last six periods, the counted bookings, the suggestion button and the scope as chips. **One switch for "mit Unterkategorien" is not offered**: a category picked with the picker brings its subtree (the picker ticks it), and the server keeps the rows as they were sent.
- **Buchungen:** the future above today in the same list (`dayList`'s newer direction): pending bookings first in their day, then contracts' expected payments (*Vertrag*, or *Einkommen* in the strong green), then the budgets' rests ("Budget Essen, noch 60,00 €", *Budget*), each quiet and italic in a dashed card; a late row says *überfällig*; a day's head says "voraussichtlich" with the balance; a tap on an expected row opens its contract or budget; the next year is asked for in the background when the list reaches the end of the one it has. The filter gains **Vertrag** and **Zukunft ausblenden**; a filter only a booking can answer (merchant, collection, review of categories, transfers) leaves the future out. A booking's row carries *Vertrag* or *Einkommen* on its second line when it is linked.
- **The booking's dialog** gains "Zu Vertrag" and the line "Zählt zu: Essen, Dezember 2026".
- **Differences from the draft:** the wide screen's own column "Vertrag / Budget" is not built (the mark is on the second line on every width); the merge is not in the selection bar.

### What these pages need from the base (milestones 3 and 4)

For the base's chief chat, by the rule "Komponenten immer in base":
- **The category picker** (above), for Belege too.
- **`meter()` tones for near and over** if they are not there already (they are named in the catalogue as `tone`).
- **A segmented control with six choices on a phone** that wraps to two rows instead of swiping (the rule dialog's "Gilt für").
- Nothing else: the rest is existing parts.

## Milestones 5 and 6: the pages, drafted without the owner (2026-11-30)

**Status: designed by the builder under the owner's mandate of 2026-11-30**, like the pages of milestones 3 and 4 above: they keep to this file, the base's parts and the decided look, the owner has not seen them, and every choice is in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) under "decided without the owner, to look at". The data and rules behind them are ARCHITECTURE 15 and 16. What holds for all of them is written at the head of the pages of milestones 3 and 4 (white cards on the soft layered shadow, black and white, colour only for incoming money and for categories, a round mark in front of every row, no title where the page speaks for itself, the actions of a page in the floating bar, soft tiles, 44 px targets, phone first). **No figure is coloured good or bad:** a change is an arrow and a number, a spending that rose is not red (#209 question 8). **A total that leaves something out says so in words next to the number** ("ohne 2 Beträge in USD: Kurs fehlt", a link to "Kurse"), and a derived number (a change, a rate) is not shown at all rather than computed from it.

### Vermögen (`#/wealth`)

- **No title.** The page is one column of white cards; on a wide screen the history and the composition sit side by side under the headline.
- **The headline card:** the net worth as the one big figure (the report currency, rounded to whole units of the currency's minor unit only in the display), under it **the change over the chart's range** as an arrow and a number ("↑ 1 240 € in 12 Monaten"; absent when either end is incomplete) and, when something is left out, the words and the link ("ohne 2 Beträge in USD · Kurse"). **"Kurse"** opens a dialog with the fixings the figure used ("1 USD = 0,9091 € · EZB · 2. März", stale ones marked) and the state of the rate fetch. A small line "in Originalwährungen" folds open to the holdings per currency (the facts under the derived number).
- **The history** is a `chart()` card with `tabs()` for the range (3 Monate · 6 Monate · 1 Jahr · 5 Jahre · Alles; the page remembers it). Days without a rate or a price are **gaps**, not zeros; a quiet line under the chart says why ("14 Tage ohne Kurs für USD"); **a day that is only back-cast is drawn lighter than a measured one**, and an account that joins late is a small tick on the line with its name ("Konto Alltag ab 12. Sept."). **There is no dashed future here**: the future is Planung › Prognose.
- **"Zusammensetzung":** a white card with a row per part, each with its round mark (Konten, Depots, Sachwerte, Schulden), the amount and its share as a `meter()`. **Schulden is a line with a minus, not a hidden subtraction**, and a negative balance in an account counts where it is. There is no donut (a donut cannot show a negative part; FullWorth's was labelled "Anlagemix" to excuse it).
- **"Sachwerte":** a `table()` grouped by kind (Immobilien, Fahrzeuge, …), each row with its round mark (the kind's symbol), the name, the value times its share and, in the second line, "bewertet am 12. Mai 2026" with the mark *älter als 12 Monate* when it is. A tap opens the asset's dialog: the figures, **the valuation history as a `spark()` and a list** (value, the day it is true for, how it was found, and "erfasst am" in small text), "Neuer Wert" (the day is a field with today as its value, never silently set), the share, the linked loans with their allocation and **the equity** for real estate, the facts of its kind, a note. Real estate shows area, year built and usage; nothing of FullWorth's rental, renovation or energy-certificate tabs. Empty: `emptyState` "Trage ein, was du besitzt, zum Beispiel eine Wohnung".
- **"Depots":** one `foldCard()` per depot account, the head with its round mark, the bank, the value (a figure with its words when a price is missing) and the day of the bank's report. Open, from the top:
  - **Performance:** `chips()` for the window (1 Monat · 3 Monate · seit Jahresbeginn · 1 Jahr · Gesamt) and a `numberStrip` with "Zeitgewichtet" and "Geldgewichtet" (a figure, or "nicht verfügbar" with the reason as a line of quiet text, never a percentage from half the data).
  - **Positionen:** a `table()` (security as a round mark with its initial and its name, pieces, price with its day and a *Kurs alt* mark when stale, value; wide: cost price and gain, only where a cost is known). A holding with no price says "Kurs fehlt" with "Kurs eintragen" and the price error as a sentence ("Die Kursquelle kennt diese ISIN nicht"). A holding the ledger does not explain shows "12 Stück ohne Kaufbeleg" with "Kaufdatum und Preis eintragen".
  - **A card "Käufe aus Kontobuchungen (3)"** (when there are any, folded): a tile per proposal with the booking's day and text, the quantity (or "Stückzahl eintragen") and **Übernehmen** / **Kein Wertpapierkauf**; "Alle sicheren übernehmen" at the foot when some are confident.
  - **Geschäfte:** the ledger as the same day cards as Buchungen (type word, pieces, price, amount), "Bearbeiten" and "Löschen" in a row's ⋯, and a "Verkauf" that would take a position below zero is refused with its reason.
  - Floating bar of the page: "+ Geschäft" while a depot is open, "Kurse aktualisieren" in its ⋯.
- **"Kredite":** one `foldCard()` per loan: the head with its round mark (the "Kredit" symbol), the name, the remaining debt and where it comes from ("laut Plan" or "eingetragen am 3. Nov."). Open: a `numberStrip` (Rate, Zins, Restschuld, Ende), **a `chart()` of the remaining debt** with the interest and principal paid per year, the schedule as a `table()` grouped by year (collapsed), "Neue Restschuld eintragen" (after a special repayment or a rate change: it re-bases the plan), "Vertrag aus der Rate anlegen" when there is no contract, and the link to the loan account or the real estate it is the mortgage of. Empty: nothing (the card is absent without loans).
- **Floating bar:** **"+ Wert"** and **"+ Kredit"**. A depot is an account: it is made on Konten (kind Depot), and a bank's depot arrives with its connection.
- **First visit without anything counted:** `emptyState` "Hier erscheint dein Vermögen, sobald du Konten oder Werte hast", linking to Konten.

**What the build decided for Vermögen (2026-11-30):** the page is built as above with these differences. The history is the stopgap line chart (`wealth-chart.js`, a gap ends the line, a quieter stretch is a back-cast, a ring marks the day an account joined); the loans show a chart of the remaining debt along the plan above the schedule by year (a folded card); the depot's floating "+ Geschäft" appears while a depot is open; the "Kurse" dialog lists the fixings and the state of the fetch; Start has the net-worth tile with its small line and Konten shows a group's sum in the report currency (marked "≈") only for a group with more than one currency.

### Analyse › Auswertung (`/analysis`), as built (2026-12-24)

The accepted draft replaces the text below where they differ. One card: the period with its arrows, what is left over (red when more went out), the sentence against the time before (a running period: the same days), Einnahmen, Ausgaben, "sonst im Schnitt", twelve months (income pale, spending in front, the part above the income red; a month opens it). "Wofür": a row per category with share and change that opens to merchants, subcategories and six months. "Größte Ausgaben", "Anders als sonst" (a change of at least 20 and a fifth) and the merchants, closed. Keys "Exportieren" (tax year file, everything) and "Zeitraum" (month, quarter, year, 12 months, salary cycle, own span, accounts).

### Analyse › Auswertung (`#/analysis`)

- **No title** (the capsule Auswertung · Sammlungen is the head, as Planung's is). **A toolbar** with the period as `chips()` (Monat · Quartal · Jahr · 12 Monate · Gehaltszyklus when the person has an income contract · Zeitraum, which opens two day fields) and, beside it, **previous and next arrows with the period's name in words** ("Dezember 2026", "1.–14. Dez. (bis heute)"); the filter dialog holds accounts and a collection, and its chips show what is on. The address holds all of it.
- **At the top a `numberStrip`:** Einnahmen, Ausgaben, **Zurückgelegt** and **Sparquote**, each a `numberBox` whose change is an arrow and the difference to the previous period ("bis zum gleichen Tag"). A figure that is incomplete says so under the strip and the change and the rate are absent. "3 vorgemerkte Buchungen nicht gezählt" is a quiet line when it applies.
- **"Einnahmen und Ausgaben":** a card with a chart of the months in the period (bars: two series per month). **Each month has two links, Einnahmen and Ausgaben, and each opens Buchungen with exactly the rows of the figure beside it** (the spending without what is set aside); a month that reaches beyond the period (a period that begins on the 16th) is cut to its days, in the label too ("16.–30. Nov. 2025").
- **"Ausgaben nach Kategorie":** a `table()` as a tree, the roots bold with their round mark, the name, the amount and the share as a `meter()`, the children indented under them, "Ohne Kategorie" last; **a tap on a row opens Buchungen with exactly that category (with its children), period and accounts**, and the list's own sum equals the row (ARCHITECTURE 16.1). A category with more refunds than spending shows 0, never a minus.
- **"Händler":** a white card of soft tiles, the ten with the most spending, each with the round picture or mark, the name, the amount and the number of bookings; "Weitere" and "Ohne Händler" as the last two; a tap opens Buchungen with that merchant.
- **Floating bar:** none (the page only reads). **Empty:** `emptyState` "Noch keine Buchungen in diesem Zeitraum" with the period chips still there.
- **Sammlungen** stay as decided above, now as the capsule's second entry.

### Planung › Prognose (`/forecast`)

Decided anew 2026-12-23 (the picture is the page); what stood here before (chips, the band "nur feste Zahlungen", "Bewegungen", "Was wäre wenn") is gone.

- **No title** (Planung's capsule is the head). **On top** the spans as a capsule: Bis Gehalt (only when a salary is known) · 3 Monate · 6 Monate (the default) · 1 Jahr · 2 Jahre · Selbst (a dialog "Von", "Bis"), short words on a phone; and **three figures**: today, the lowest day to come with its day, the end. A figure shows its place in the picture when it is tapped.
- **The picture** (`Components/ForecastChart.cs`, drawn on the server; `ForecastDrawing` works out every place): the past filled, the future lighter with a dashed line, the range as a light area, today as a line, an orange point at the lowest day to come, round signs on the line for special payments (choice: Besondere · Größte im Monat · Keine; the one-off ones always). "Spielraum" and "Bisher" in the legend switch those parts off. The pointer or a finger reads the nearest point: the day or month, the balance, its lowest and highest day, the largest payments. The picture lets a phone scroll (`touch-action: pan-y`).
- **Days and months:** below eleven months in the picture every day is a point; from eleven months on a point is **the mean of its month**, the range is its lowest to its highest day, and the orange point sits on the lower edge. The running month is one point, and two (up to today, from tomorrow) only when a day of it that is over was lower than the lowest day to come and that day lies in it. **Point, figure and line agree in every span** (`ForecastPictureTests`).
- **The past** is the walk of the balances of the counted accounts; before its first day an account counts with what it held then, so the line does not jump where an account begins to be known.
- **"Eingerechnet"** (at the right, below on a phone): from today's figure to the one at the end, one row for each kind (Vorgemerkt, Gehalt, Verträge, Budgets, Übriges, Sparen, Einmalige Zahlungen) with its sum in the span and a switch. **The rows add up exactly to the end** (whole figures, the rounding is spread). A row opens in place: every contract, budget, goal has a switch and a figure that can be changed (the dialog "Andere Zahl"). Sparen is off until it is switched on: money put aside stays the person's.
- **Only played through, nothing is saved;** the state is the address. "Alles zurück" puts all back; the thin line is the forecast without the change.
- **Keys of the page:** "Einmalige Zahlung" (what, amount, when, in or out) and "Konten wählen".
- **What is left out** is said in one quiet line each: an account without a balance, a currency without a rate, a late salary, bookings the bank has dropped.
- **Empty:** without a counted account or a balance, `emptyState` "Für eine Prognose braucht Finanzen den Stand eines Kontos" with "Konten". The dashed line that used to be on Vermögen is gone.

### Start (`#/`)

**Chosen 2026-12-11: B · Banking (owner).** One column on a phone, two below the hero on a wide screen, in this order: the hero card "Verfügbar" (the available money now, under it "Bis Monatsende voraussichtlich …" and the net worth, the net worth of 90 days as a line; the whole card opens `/forecast`, or `/wealth` when there is no forecast); the hints as chips (at most five, a chip wraps and is never cut, no dismiss on this page; an overdrawn budget is a red danger chip); the card "{Monat} bis heute" (a bar of the spending against the income, rein, raus, Sparquote, the change of the spending against the same days of the month before, the budgets that are near or over); the card "Als Nächstes · 7 Tage" (only what falls within seven days); the card "Letzte Buchungen" (the five newest booked rows, the same row parts as Buchungen); at the end the quiet line when a part could not be worked out. No account: the empty state with "Konto anlegen" and "Datei einlesen". Every figure is the answer of the function that owns it (`StartService` through `ReadStart`). The text below is the older design (draft A) and stays as history.

**The editor "Anpassen" (2026-12-13, ARCHITECTURE 16.11).** The cards above are widgets of the person's layout (the setting `start.layout`); without one stored the page is exactly the one above (hero, hints, month, next days, last bookings). Widgets built so far: `available` (the hero card), `hints` (rows 3 to 10), `month`, `upcoming` (rows 3 to 10, 7 or 30 days) and `recent` (rows 5 to 15); a kind may be added more than once, at most 20 widgets. Width 1 or 2 columns on a wide screen (a phone always one): by default the hero, the hints and the last bookings take the row, the month and the next days stand side by side. **"Anpassen"** (a quiet button beside "+ Buchung", icon sliders) opens `/?edit=1`: the same page as a card of rows, one per widget, each with up, down, settings (`/start/widget/{id}`: title where the card has a heading, width, the choices of its kind) and remove, all icon buttons that post a form; the bar of the mode (the pill) has "Zurücksetzen" (`/start/reset`, a question first), "Widget hinzufügen" (`/start/add`, the catalogue with one line per kind) and "Fertig". Everything works without script; dragging is not built. Not built yet (their areas are not): the widgets `networth` (apart from the hero), `budgets` (apart from the month card), `accounts`, `cashflow`, `categories`, `forecast`, `depot` and `tax`.

- **No title, no greeting, no arrangeable tiles.** A column of white cards on a phone and two columns on a wide screen, **in this order:** a card **"Hinweise"** when there are any (a bank that needs the person first, then over-budget, near, deadlines, the forecast going negative, data; at most five rows, each a soft tile with a round mark, one sentence, and a link; "Alle 9 ansehen" opens the whole list in a dialog with "Ausblenden" in each row's ⋯), then the five tiles:
  - **Vermögen:** a `numberBox` with the figure, its change over 30 days and a `spark()` of the last 90 days (gaps as gaps); opens `#/wealth`.
  - **Verfügbar:** the liquid accounts' booked balance and "bis Monatsende voraussichtlich …"; opens `#/forecast`.
  - **Diesen Monat:** Einnahmen, Ausgaben and the Sparquote so far, against the same days of the last month; opens `#/analysis`.
  - **Budgets:** the budgets that are near or over as soft tiles with their `meter()` (at most three), or the quiet "Alles im Rahmen"; opens `#/budgets`.
  - **Als Nächstes:** the next five expected rows (contracts, income, pending) as day-less tiles with their marks and amounts, a *Kündigung bis …* or *Zahlung fehlt* mark where one applies; opens the future of `#/bookings`.
- **A tile with something left out says so in words, and a tile with nothing to show is absent** (no "0" tiles): a new person with one account sees Vermögen, Verfügbar and Als Nächstes only as far as they have data. Before any account exists the page is `emptyState` "Verbinde ein Konto oder lies eine Datei ein" with the two buttons (Konten, Import). Floating bar: none; the page reads.
- **The start page is `#/`:** the entry "Start" appears in the menu when milestone 6 is built (a menu of what exists, never of promises, above).

### What the build decided for Analyse, Prognose and Start (2026-11-30)

The three pages are built as above with these differences. Every one is also in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md).

- **The address holds the state as one path segment**: `#/analysis/period=month&at=2026-11-15&acc=…&col=…` (the router matches the path, not a query); the forecast has had its state in the query since 2026-12-23 (`/forecast?q=…`). A figure of Auswertung opens **`#/bookings/f/<filter>`**: Buchungen shows the filter as chips and the chip "Wie in der Auswertung" says that its list is the figure's own (the past only, no future).
- **The menu has Analyse as its sixth place** (Start, Konten, Buchungen, Planung, Vermögen, Analyse, then Einstellungen); Prognose is the third entry of Planung's capsule, and Auswertung's capsule is Auswertung · Sammlungen (Sammlungen stays reachable from Einstellungen too).
- **Auswertung:** the months are rows with two meters each (income, spending; the two figures under them are the links), a day per row when the period is 62 days or shorter, until the base has a bar chart; the number strip wraps on a narrow screen instead of swiping where there is room; the right arrow is off while the period is not over; a row whose figure leaves something out says so in words.
- **Prognose:** see "Planung › Prognose" (decided anew 2026-12-23).
- **Start:** the hints card shows five rows (a round mark by kind, one sentence, "Ausblenden" in the ⋯) and "Alle N ansehen" opens the whole list; "Kategorien prüfen" stays as its own row (it is no hint: nothing about it is a threshold). The five tiles are cards in two columns on a wide screen; the tile of "Diesen Monat" holds three number boxes. Before any account exists the page is the empty state with "Konten" and "Import".

### What these pages need from the base (milestones 5 and 6)

For the base's chief chat, by the rule "Komponenten immer in base". `chart()` of 0.4.12 is a stacked area chart of positive values (a missing number is drawn as 0, there is no negative axis, no line or bar, no dashed segment, no band), so the pages above need:
- **`chart()` as a line (and area) with gaps and negative values:** a `null` is a gap and never a 0 (a net-worth point with a missing rate must not be drawn as a dip to zero: ARCHITECTURE 15.2), a zero line when the data cross it, and the existing hover box and keyboard.
- **A dashed segment and a band** on that chart: dashed from a given x on (the forecast after 90 days), and a band between two series (the forecast's range); plus **small markers on the line** with a label (an account that joins late).
- **A bar chart** (grouped, two series per period: income and spending per month, tapping a bar). Until the base has a bar chart, Finanzen shows the months as a `table()` of `meter()` rows.
- **A period stepper** (previous, a label in words, next) as a part; Auswertung needs it and Belege's analysis will too. Until then a marked stopgap in `lib.js`.
- **`numberBox` with a second line of quiet text** (the words that say a total leaves something out). Until then the line stands under the strip.

Until these exist, **Finanzen draws the history as the stacked area of one series** for the measured part (positive totals only) and says so in the card ("Verlauf, ohne negative Werte"), marked "Stopgap until base: line chart with gaps", and the forecast page is built last in step F2p so that the base's chart can land first. The stopgap never draws a gap as zero: a gap ends the layer.

## Milestones 7, 8, 10 and the tax: the pages, drafted without the owner (2026-11-30)

**Status: designed by the builder under the owner's mandate of 2026-11-30**, like the pages above: they keep to this file, the base's parts and the decided look, the owner has not seen them, and every choice is in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) under "decided without the owner, to look at". The data and rules behind them are ARCHITECTURE 17 (sharing), 18 (export), 19 (the family: capabilities, AI, inbox) and 20 (taxes). What holds for all of them is written at the head of the pages of milestones 3 and 4. **The menu keeps its seven places**: nothing here is a new entry of the pill; Steuern is a third entry of Analyse's capsule, the rest sits in Einstellungen and in dialogs.

### Where each new page sits

| Page | Where | Why there |
|---|---|---|
| **Teilen** | an account's **⋯** on Konten ("Teilen …"), and **Einstellungen › Finanzen › Teilen** for the overview | sharing is about one account; the overview is for "who can see what" |
| **Geteilt mit mir** | a card on **Konten** (and "Einladungen" above it while one is open) | what is shared with me is a thing I own none of; it must not look like my own accounts |
| **Daten** (Exportieren, Wiederherstellen) | **Einstellungen › Daten** | rare, serious, a settings page |
| **Apps** (who may ask my data, keys) | **Einstellungen › Apps** | consent is a setting |
| **KI** | **Einstellungen › KI** | consent and what leaves is a setting |
| **Mitteilungen** (switches, thresholds) | **Einstellungen › Mitteilungen** | |
| **The inbox** | a dialog from the card "Mitteilungen" on **Start**; `#/inbox` opens Start with it | notices are events, and the hints card already is the place to look |
| **The coach** | a panel opened by "Frag die KI" in the floating bar of Start and Auswertung | it is asked about the numbers on the page |
| **Vorschläge der KI** (categories) | a dialog from Kategorien's bar and from Auswertung's "Ohne Kategorie" | where an uncategorised booking is a problem |
| **Steuern** | **Analyse › Steuern**, the third entry of the capsule (Auswertung · Sammlungen · Steuern); Einstellungen › Finanzen › Steuern holds the switch | **decided: not an eighth place.** A year's tax sorting is looked at a few times a year; the pill holds seven, and tax is an analysis of the same bookings. Off (the switch), the entry is gone |

### Teilen (a dialog on Konten and a card in Einstellungen)

- **The account's ⋯** gets **"Teilen …"** (only for an account the person owns). It opens one dialog: the account's name with its round mark; **"Geteilt mit"**: a row per person, each with the person's round initial mark, the name, a **`chips()` choice "Lesen · Schreiben"** (what *Schreiben* allows is one quiet line under the list: "Buchen, aufteilen, Kategorie und Notiz. Nicht: importieren, Bank, löschen, weitergeben"), the state ("eingeladen" in quiet text until accepted) and a **⋯ with "Entfernen"**; at the foot **"Person einladen"**: one `field()` "Anmeldename" and the chips, **Einladen** (asks the second factor first, `confirmIdentity()`). An unknown name is one sentence ("Diese Person kennt Finanzen nicht. Eine Person legt die Verwaltung der Anmeldung an.") and does not say whether the name exists (17.3). When the base has the people picker (ARCHITECTURE 19.10) the field becomes the picker.
- **Einstellungen › Finanzen › Teilen** is a card with two lists: **"Von mir geteilt"** (account, person, mode, "Entfernen") and **"Mit mir geteilt"** (account, owner, mode, "Verlassen"), and above them the open invitations with **Annehmen** and **Ablehnen**. **Annehmen** sends the mode the card showed; when the owner changed it meanwhile the answer is one quiet toast ("Die Einladung wurde inzwischen geändert …") and the card is read again with the new mode (ARCHITECTURE 17.10).
- **Konten:** a card **"Einladungen"** while one is open (a tile with the owner's initial mark, "Alex lädt dich zu Konto Gemeinsam ein (Schreiben)", Annehmen, Ablehnen), then **"Geteilt mit mir"**: the accounts as the same rows as the person's own, with **the owner's round initial as the mark's corner** and the words "von Alex · Lesen" or "von Alex · Schreiben". **No balance goes into the person's own totals**; the card has its own quiet line "Zählt nicht in deine Zahlen mit".
- **Buchungen of a shared account** (the account chip is on, as for any account): the same day cards. Its **booking dialog shows only what the guest may do**: category (the *owner's* tree in the picker, no "Immer so zuordnen"), the split editor, the note; **no ⋯ with ignore, transfer, collection, delete**; for "Lesen" the dialog has none of the four and says so in one line. A booking the guest made on a manual account (the floating bar's "+ Buchung" is offered there only for a manual shared account in "Schreiben") is marked "von dir" in quiet text. When a change collides (`booking.changed`), the dialog shows the current row and "Jemand hat das gerade geändert. Neu laden."
- **Planung › Verträge and › Budgets** get a card **"Geteilt mit mir"** at the foot: a **full** one as the same row as an own one (read-only, no ⋯); a **partial** one as a row with its name and the words "Teilzugriff: Zahlen nur für geteilte Konten" and no figure. A budget or contract the guest may not see is not there at all.
- **Start, Auswertung, Prognose, Vermögen, Steuern, the export** never show a shared account's rows (17.2); a quiet line under Konten's card says so once.
- **Empty:** nothing shared: no card (a menu of what exists, never of promises).
- **Built (G1p to G3p, 2026-11-30)**, looked at on a throwaway stack with two invented people at 375 px and wide, light and dark (not every combination, see STATE): the dialog "Teilen …" (`share-ui.js`) with a `chips()` choice per person, a quiet line of what *Schreiben* allows, the invitation form that asks the second factor (`withStepUp`, purpose `share`); **Einladungen** and **Geteilt mit mir** on Konten (the invitation's two buttons stand under the text on a phone); `#/settings/sharing` (Einstellungen › Finanzen › Teilen) with "Von mir geteilt" and "Mit mir geteilt" and "Verlassen"; Buchungen of a shared account (`#/bookings/<id>`: the line "von Alex · Schreiben · Zählt nicht in deine Zahlen mit", search only, no filter, no "Auswählen", no ⋯, "+ Buchung" for an editor on a manual account, "von dir" on what he booked); its dialog (facts, the owner's category picker without "Neue Kategorie", split, note; for a reader a line and disabled fields; "Jemand hat das gerade geändert. Neu laden." on a collision, the dialog reloads); Planung › Budgets and › Verträge "Geteilt mit mir" cards (full with the owner's figures, partial as "Teilzugriff: Zahlen nur für geteilte Konten"). **Differences from the draft above:** the owner's initial is not a corner on the mark (the mark is the account's, the owner is in the second line); an account of the person's own does not show "geteilt mit" yet.

- **Built in 1.0 (M7, 2026-12-13):** **Einstellungen › Teilen** (`/settings/sharing`; the row "Teilen" under Finanzen) with the cards "Einladungen" (Annehmen, Ablehnen), "Von mir geteilt" (a menu per share: "Auf Schreiben stellen" or "Auf Lesen stellen", "Entfernen" on a confirm page) and "Mit mir geteilt" (Verlassen on a confirm page) and the quiet line "Zählt nicht in deine Zahlen mit"; empty: one empty state with the way to Konten. **"Teilen …"** is a dialog (`/accounts/{id}/share`) from the ⋯ of an account's own page (Buchungen of one account): the people with their rights and "eingeladen", the quiet line of what Schreiben allows, and "Person einladen" (name, Lesen · Schreiben as a segmented choice, Einladen). The invitation and the raise to Schreiben ask the person again (the base's confirm page, the post resumes); lowering, taking back, declining and leaving never do. **Differences from the draft above:** the account's ⋯ is the menu on the account's page, not on the rows of Konten (the rows have no ⋯ yet); the card "Einladungen" on Konten is not built (its data would need the invitation in the one trip of Konten); the rights of a person are changed in the row's menu, not by a chips choice in the row.

### Einstellungen › Daten (export and restore)

- **A card "Exportieren":** one sentence ("Alle deine Daten in einer Datei. Ohne Geheimnisse: Bankverbindungen musst du nach einer Wiederherstellung neu einrichten."), the counts from `GET /export/info` ("12 304 Buchungen · 9 Konten · 42 Regeln …") and the time of the last export, **"Exportieren"** (the second factor first; a spinner of the card while it streams; the browser's save dialog). Under it a **folded list "Was nicht enthalten ist"** (the `notExported` codes in words: Bankverbindungen, Schlüssel, Rohdaten der Bank, IBAN-Kennungen, Mitteilungen, KI-Einstellungen, Freigaben).
- **A card "Wiederherstellen":** a file field, then **the plan as a `table()`**: a row per kind (Konten, Buchungen, Regeln …) with columns **Neu · Gleich · Anders · Abgelehnt**, the first ten examples of a row in its fold, and the refusals in words ("3 Buchungen: Konto fehlt", "5 Zeilen gehören einer anderen Person"); **"Anders"** says "bleibt, wie es bei dir ist". A line "Regeln mit IBAN (2): bitte IBAN neu eingeben" links to Regeln. **Wiederherstellen** (the page sends the same file again), a result card with the same counts, and "Nochmal prüfen" which shows that a second run is all "Gleich". A file of a newer version says which version it is.
- **The floating bar** of the page: none. **Empty:** the cards are always there (an export of nothing is a valid file).
- **Built (H1p, 2026-11-30), decided by the builder, to look at:** `#/settings/data`, a row "Daten" in the Finanzen card of Einstellungen. The export card has the counts and the last export; **Exportieren** asks for the second factor every time (the base's dialog), saves the ZIP through a `Blob` and says so in a toast. The restore card has the three named steps **Datei · Probelauf · Fertig** like the file import; the dry run shows the four numbers as a strip, the plan as a table (Neu · Gleich · Anders · Abgelehnt), the refusals and "bleibt, wie es bei dir ist" in words, the first ten examples of each kind in a fold, and the coming bookings (the newest 100) as day cards like Buchungen. The button **"n wiederherstellen"** sits in the page, not in a bar. After it: a card "Wiederhergestellt" with the same table and a line about connecting the banks again. If the data changed since the dry run the new plan is shown with a toast.

### Einstellungen › Apps

- **"Apps, die meine Daten lesen dürfen":** a row per capability the installation has (Belege, Gehalt, JulOS) with the app's round mark, **what it may ask in words** ("Buchungen suchen", "Kontostand und Vermögen", "Fixkosten", "Ausgaben nach Kategorie"), **a switch** (the consent, 19.2), "zuletzt gefragt: vor 5 Minuten", and in the ⋯ "Schlüssel erneuern" and "Zugriff entziehen". A hub key without the person's switch is shown as "Wartet auf dein Ja".
- **"Schlüssel für eine App erstellen"** (the by-hand way): a dialog with the capability and the app's id, the key **shown once** with a copy button and the line "Er steht nur hier und nirgends sonst".
- **"Verbundene Apps"** (role `admin` only, until the base has its Connections page): the providers Finanzen asks (Belege, Gehalt), each an address and a key field, "Testen" (shows "erreichbar" or "nicht verfügbar"), "Entfernen".

### Einstellungen › KI (consent)

- **Off by default.** A card per feature (**"Kategorien vorschlagen"**, **"Fragen zu meinem Geld"**) with its switch. Under each a **folded card "Das verlässt Finanzen"** that lists in words what is sent and what is never sent, and **a real example from the person's own data** ("Gesendet würde: ALDI SAGT DANKE · Ausgabe · …" for the categoriser; the figures of this month for the coach), built by the same function that builds the real payload.
- **The coach's level** as `chips()`: **"Nur Zahlen"** and **"Mit Namen"**, each with its example; changing the level or a new version of what leaves asks again.
- **Usage** as quiet text ("Heute 4 von 20 Fragen"; the hub's budget in words when it is used up, with its reset time). **"Verlauf: nichts gespeichert."** Turning a feature off deletes its consent and the suggestions. Without the hub's AI the card says "KI ist nicht eingerichtet" and the switches are absent.

### Vorschläge der KI (categories) and the coach

- **The suggestions dialog:** opened by **"Vorschläge holen"** (Kategorien's bar; Auswertung's "Ohne Kategorie" card). While it asks, a spinner in the dialog and no other change. Then a **list grouped by counterparty**: the round mark of the proposed category, the counterparty's name, "→ Lebensmittel", "betrifft 14 Buchungen", and per row **Übernehmen**, **Immer so** and **Nein**; **"Alle sicheren übernehmen"** is *not* offered (a model's answer is never "safe"). A footer line: "Vorschlag der KI. Nichts wird ohne dein Ja geändert."
- **The coach panel:** on a wide screen a **docked panel on the right** (it narrows the page, does not cover it), on a phone a **full sheet** with the back arrow. **No title.** Soft tiles as the messages (the person's right-aligned, the answer's left), **a field and a send button at the foot**, above the field **three example questions as `chips()`** while it is empty ("Wofür habe ich diesen Monat am meisten ausgegeben?"), the level chip ("Nur Zahlen") at the top, and **under every answer the line "Von der KI aus diesen Zahlen formuliert · Zahlen ansehen"**, which opens a dialog with the exact context that was sent. An answer may end with up to three link chips (Budgets, Verträge, Prognose, Auswertung, Vermögen). Closing the panel ends the conversation ("Der Verlauf wird nicht gespeichert" in the empty state). **Failure states** are in the panel's own words: "KI ist nicht eingerichtet", "Heute ist das Limit erreicht", "Die KI antwortet gerade nicht", and **the rest of the page is unchanged**.

### Mitteilungen and the inbox

- **Start gets a card "Mitteilungen"** above "Hinweise" when there is an unread notice: the count and the three newest as soft tiles (a round mark of the kind, **one sentence made from live data**, "vor 2 Std."), **"Alle ansehen"** opens the inbox dialog: the same tiles, newest first, **unread in bold**, each linking to where it is handled, a ⋯ with "Gelesen", "Alle gelesen" at the foot, and **"Erledigt"** folded below (resolved ones, greyed, never alarming). A notice whose row is gone says "nicht mehr vorhanden". Without any, **no card**.
- **`#/inbox`** (a push's address) opens Start with the dialog on top.
- **Einstellungen › Mitteilungen:** a row per kind (Großer Abgang, Budget fast aufgebraucht, Budget überzogen, Vertrag wird fällig, Zahlung fehlt, Kündigungsfrist, Bankzustimmung läuft ab, Bank braucht dich, Synchronisierung schlägt fehl, Einladung) with a switch and, where there is a number, **a field with its unit** ("ab 500 €", "3 Tage vorher"); a **"Push"** switch (present only when the base can send, ARCHITECTURE 19.5) and the line "Eine Mitteilung nennt keine Beträge und keine Namen." Large debit is **off** with its field empty.
- **A badge on the menu's Start entry** needs the base (ARCHITECTURE 19.10); until then the card is the only mark.

### Beleg in the booking and in the list (when Belege is bound)

- **The booking dialog** gets a **"Beleg"** card when Belege has one: the shop, the total, the lines as a quiet `table()` (name, quantity, price) **read-only**, and **"In Belege öffnen"**; for a booking without one, nothing. **The list** shows a small round **"Beleg"** mark in a row that has one (one batch call per page); no mark and no error when Belege is silent. Nothing is filtered by it (ARCHITECTURE 19.3).
- **The booking dialog shows both days** in the second line of its facts: "Bezahlt am" (the booking day, the day of the payment) and, when the bank's value day is another one, "Gebucht am"; a booking with only a value day shows "Gebucht am"; a day the person shows instead (`shown_day`) stays as it was, with the bank's own under it. The lists show the booking day only.
- **In the booking dialog of a booking made by hand the amount in the head is itself the field "Betrag"** (base HeadField, tapped to edit; its hint and error stand under the head) (the amount with a comma, a minus for an expense, as in "+ Buchung"); a booking from a bank or a file has no such field, and a post that carries one is refused (`booking.amount_bank`). A booking with split lines keeps its amount until "Aufteilung" is taken back (`booking.amount_split`), and a refund and its spending keep their sign (`booking.amount_refund`); both are said at the field. A guest of a shared account has no amount field.

### Analyse › Steuern (`#/tax`, `#/tax/<year>`)

- **Placement decided above: the third entry of Analyse's capsule**, visible only while Einstellungen › Finanzen › Steuern is on. **No title.** The year as the **period stepper** (the base's stopgap, 16): "‹ 2026 ›", and the person's years with candidates are the only ones offered.
- **Under the stepper a quiet, permanent line:** "Möglicherweise steuerlich relevant. Keine Steuerberatung." (also at the foot of the print view and in every export).
- **A `numberStrip`:** **Bestätigt** (the eligible amount of confirmed candidates in €, with the count), **Vorgeschlagen** (apart, never added to Bestätigt) and **Zu prüfen** (the count; "davon 4 mit starkem Hinweis"). A figure that leaves out a missing rate says so in words ("ohne 2 Beträge in USD") and shows no whole-looking number.
- **"Nach Kategorie":** a `table()` as the catalogue's tree (Werbungskosten › Arbeitsmittel …), each row with its round mark, the name, the confirmed amount and a `meter()` of the confirmed share of what was suggested + confirmed; **a tap opens the list below with that code**, and the list's sum equals the row (ARCHITECTURE 20.5).
- **"Zu prüfen" and "Bestätigt":** the same day cards as Buchungen, each a candidate: the round mark of the booking's merchant or a symbol, the counterparty, the amount, **the suggested code as a chip ("Spenden")**, **the score as a word** ("starker Hinweis", "prüfen") and **the reason as a sentence** ("Der Text nennt ein Hilfswerk."), the percentage where it matters ("beruflich 50 %", a tap sets it with a small stepper), and **"Beleg vorhanden" / "Beleg fehlt"** when Belege is bound. **Per row: "Bestätigen" and "Nicht relevant"**, a ⋯ with "Kategorie ändern", "Anteil ändern", "Notiz" and "Buchung öffnen". Confirming and rejecting offer **"Immer so zuordnen"** and **"Nicht mehr vorschlagen"** as a checkbox with how many other bookings it touches. **Several can be selected** (the base's selection) for "Bestätigen" and "Nicht relevant" in the floating bar.
- **"Steuerjahr prüfen"** (the checklist, a folded card at the top): the open suggestions, confirmed ones whose share the person never looked at, missing receipts, possible doubles, a payment that changed its price, a year that is not over, each with a link.
- **Floating bar:** **"Jahr prüfen"** (runs the rules, ARCHITECTURE 20.3) and in its ⋯ **"Exportieren"** (the second factor; CSV, JSON, "Auch Vorschläge"), **"Druckansicht"** (`#/tax/<year>/print`), **"Gelernte Zuordnungen"** (a dialog listing the mappings, each deletable) and **"Manuell hinzufügen"** (a booking picker, a code, a share).
- **Empty:** `emptyState` "Noch nichts, was steuerlich relevant sein könnte. Prüfe das Jahr." with the button.
- **Einstellungen › Finanzen › Steuern:** a switch "Steuerassistent" (off: no entry, no job) with one line of what it does and does not do, a switch "Vorschläge automatisch erstellen", and "Steuerdaten löschen" (the second factor, then a confirmation that names what goes).
- **Start's hints** get **"Steuerjahr prüfen"** in December and January when suggestions are open (ARCHITECTURE 20.6).
- **The print view:** a plain page of the overview and the confirmed list, black on white, the disclaimer at the foot, a print stylesheet; the browser makes the PDF.

- **Built (J1p to J3p, 2026-11-30), decided by the builder, to look at:** `#/tax`, `#/tax/<year>` and `#/tax/<year>/print`, and `#/settings/tax` (a row "Steuern" in the Finanzen card of Einstellungen). Analyse's capsule has "Steuern" only while the switch is on (`taxState`, a stopgap). The page: the capsule, the year stepper, the quiet line "Möglicherweise steuerlich relevant. Keine Steuerberatung.", a `numberStrip` (Bestätigt, Vorgeschlagen, Zu prüfen), what an incomplete figure leaves out in words, the folded checklist, "Nach Kategorie" (the tree of the catalogue with a `meter()` of the confirmed share; a tap sets the list's code, a second tap clears it), a `chips()` choice of the list (Zu prüfen, Bestätigt, Nicht relevant) and the cases as the same day cards as Buchungen (the round mark of whom it was paid to, the category as a badge, the strength as a word, the reason as a sentence, "Anteil 50 %" with the whole amount struck through beside what counts). **Differences from the draft above:** "Bestätigen" and "Nicht relevant" are in the case's dialog (and in the selection bar for several), not on the row; the dialog holds the category, the share, the note and the checkbox "Immer so zuordnen (n weitere offene)" or "Nicht mehr vorschlagen (n weitere offene)"; the floating bar has "Mehr" (a menu: Exportieren, Druckansicht, Gelernte Zuordnungen, Manuell hinzufügen) and "Jahr prüfen"; the export dialog is a `chips()` choice of CSV or JSON and a switch "Auch Vorschläge", then the second factor. The settings page: the two switches, what it is and is not, "Steuerdaten löschen" after a confirmation that says what goes and then the second factor.

### What these pages need from the base (milestones 7, 8, 10 and the tax)

For the base's chief chat, by the rule "Komponenten immer in base". Each has a stopgap marked as such in the code until it arrives:
- **A docked side panel** (openable, on the right on a wide screen, a full sheet on a phone) for the coach. *Until then:* a dialog.
- **A badge on a menu entry** (the inbox's unread count on Start). *Until then:* the card only.
- **A people picker** (id and name of the persons with a role in the app) for sharing; ARCHITECTURE 19.10, 5.
- **A fresh-use `confirmIdentity()`** for the export, the tax export and a new share; ARCHITECTURE 19.10, 6.
- **`capsule()` with a conditional entry** (Steuern appears only while it is on). *Until then:* the page builds Analyse's capsule with or without the entry.
- **The period stepper** (as in the forecast and Auswertung, above) for the tax year.
- **A save-file helper** that streams a POST's answer to a download without holding it in memory (the export). *Until then:* a `Blob` of the answer, which is fine for the sizes of a person's data and is measured by `dev/measure.sh`.

## Feedback: what every page shows while it works (the owner's rule of 2026-11-30)

The UI always says what is going on: a part that loads holds its room with a **skeleton** (never the word "Lädt…"), a long job shows **live progress** (n of m and the step it is on), and every action ends with a visible result (a toast or a visible change) or a clear error with **"Erneut versuchen"**. The shared pieces are in `wwwroot/feedback.js` (stopgaps for base 0.5.2, marked in the code): `attempt()` (busy on the button, a toast for the result, the reason in words with a retry), `openActions()` (a menu whose actions are awaited, busy on the ⋯), `loadInto()` (skeleton, content, failure with a retry), `progress()` and `withJob()` (the live bar), and `sayUnhandled()` (a promise nobody caught is said aloud). `FeedbackGuardTests` holds what can be read from the files.

- **Buchungen:** the booking dialog opens at once with a skeleton and fills; a failure says why with a retry; its small buttons are busy; a change is drawn again in place (the dialog stays); a delete says "Buchung gelöscht"; linking a transfer in the offers dialog is busy.
- **Konten:** the ⋯ of an account is busy while "Aktualisieren" runs (also on a phone); saving or deleting a group says so.
- **Bankverbindungen:** a first load that fails shows the error with a retry, never "Noch keine Bank"; while a bank is read the row says "wird gelesen" and its line becomes the progress (connecting, account k of n); the approval in the bank's app shows a moving bar and "Versuch n"; connecting a FinTS bank says that the bank is being asked; the bank list is a skeleton with a retry.
- **Import:** the three steps stay while a file is read or planned and while it is applied; the bar shows "Datei wird gelesen", "Konten der Datei werden geprüft k von n", "Buchungen werden geschrieben n von m"; rolling back and "Mehr" are busy and say what failed.
- **Daten:** the export and the restore keep their cards; the export shows the kinds it writes (k of n), the restore its steps (reading, then the rows read of the rows the file names). The room of the export's bar is held from the start.
- **Regeln:** "Erneut anwenden" opens its dialog at once with the progress of the check (account k of n) and shows the progress of the apply in the same place; the count under a rule and the preview of the rule dialog say why when they fail and offer a retry; forgetting a transfer memory asks first, is busy and says so; saving a rule says so.
- **Vermögen:** switching the range covers the chart with a skeleton of its own size and shows a failure with a retry under it; the depot's body and the loan's plan are skeletons with a retry; the depot's performance window shows a skeleton; "Kurse aktualisieren" is busy and shows "Kurs k von n"; proposals, trades, valuations and "Vertrag anlegen" are busy and say what happened; deleting a valuation asks first. A row that opens a dialog after a read (an asset, a budget) opens a dialog with a skeleton at once and swaps in the real one.
- **Händler:** the dialog opens at once with a skeleton; a change of the picture or the spellings dims the form until the server answers.
- **Budgets:** "Vorschlag" is busy; the counted bookings are a skeleton of three lines with a retry; a tile opens its dialog with a skeleton at once.
- **Verträge:** the payments of a contract are a skeleton with a retry; the buttons of a proposal and a price change are busy and say what happened.
- **Prognose:** the moves of a day are a skeleton of three lines with a retry.
- **Sammlung:** "Buchungen hinzufügen" shows a skeleton while it searches and a failure with a retry.
- **Teilen:** the dialog opens at once with a skeleton; a rights chip that did not take goes back to the right it had; the buttons of an invitation are busy.
- **Start:** "Alle Hinweise" is busy; hiding a hint says so.
- **Steuern:** "Jahr prüfen" opens a small dialog with the progress (the year is read, cases saved k of n) that closes with the answer; the ⋯ menu is awaited; forgetting a mapping is busy and says so; a case's dialog has "Nicht mehr vorschlagen" (a rejection that also teaches an exclusion); a refund paid back in a later year is a negative case of that year (ARCHITECTURE 20.10).
- **Sharing rights** are called **Lesen** and **Schreiben** (en "Read", "Write") everywhere.

## Konten and Buchungen on base 1.0 (M1, 2026-12-01): where the built page differs from the decided look, and why

Built as server pages of base 1.0 (docs/MOVE-1.0.md, M1); the look is the owner's (black and white, graphite accent, white cards on a soft shadow, a stronger green for money in). What differs:

- **Konten: "Ausgeblendet" is folded at first and has no sum**, as decided; which groups the person folded is a setting, so it is the same on every device. A fold is remembered by a small script (`AccountsPage.js`); without script the page shows the groups as they were last saved.
- **Konten is paged by cursor (owner, 2026-12-01):** twenty accounts to a page, in the order of the groups and then of the accounts; with script the next page is added in place as the end comes near, without script a "Mehr" link opens it (`/accounts?after=…`, with "Zum Anfang" above). A group that goes on is the same card: its name shown again, quietly, and no second sum (the head of the page it started on says the sum of the whole group); "Ausgeblendet" is one card at the end and the accounts shared with the person come on the last page. The forms of an account look it up by its id, not in the list.
- **Konten: the row has no menu of its own.** A menu per row cost 1.8 kB each (67 kB for 25 accounts against the 100 kB of the page budget). What it held (edit, enter a balance, hide or show, delete, "Aktualisieren") is in the menu of the account's page (`/accounts/{id}`, the list filtered by the account, as decided). Not built yet: "aktualisiert vor ..." and the per-account refresh button on the row, which come with the bank connections (M3); `POST /accounts/{id}/refresh` exists as the entry and says so. An account without a figure says "Kein Stand" instead of the button "Stand eintragen" (a button inside a row that is a link cannot be nested).
- **The address of an account's list is `/accounts/{id}`, not `/bookings/{accountId}`**: `/bookings/{id}` is the booking's own dialog page (DIALOG-01), and the two cannot share an address. The list shows the account as an active filter chip (its ✕ leads to Buchungen), not as a title, and the filter dialog applied on it stays on it.
- **The list opens at today** with the future above: with script the first page scrolls to the head of the first day that is not in the future (`#today`); without script the links of Konten carry `#today`, and the menu entry (which cannot carry a fragment without losing its active mark) opens at the top.
- **Buchungen: "Auswählen" is the day list's own button** (the base's `DayList`: a small button above the list that appears with script), not a button in the floating bar; the floating bar holds "+ Buchung" and, in Konten, "Konto", "Gruppe" and "Datei einlesen". The actions of a selection (Kategorie, Bestätigen, Sammlung, Notiz, Ignorieren, Löschen) are the buttons under the list without script and the bar of the base's list with script. To ask the owner: should "Auswählen" move into the floating bar (a change of the base's `DayList`)?
- **Buchungen: no column head above the wide list, the page is not wider than the base's, and there is no "Heute" chip in the bar** (the list's own "Heute" pill in the day head stays). The category chip, the contract and the account stand before the amount from 820 px on, as decided; the budget a booking counts toward is on the booking's page (it costs a call of its own, so it is not in a row).
- **The future above today is the real rows only** (pending and dated after today, forty at most). What contracts and budgets expect comes with the plan (M5), and so does "voraussichtlich" in the head of a future day. The head of a past day shows the balance at its end, from the same rule as the net worth (`Logic/DayEnds`).
- **A booking without any day** (a file may bring one) has no card: the base's day list needs a day. It stays in the data and in every sum; the list shows it as the oldest day. Open with the lead: whether the list needs "Ohne Datum" as a card of its own.
- **The selection posts its rows in the body (up to 500), asks before it does what needs a choice or cannot be taken back, and answers with counts** ("12 geändert, 3 behalten, 2 nicht möglich"; deleting says that rows of a bank cannot be deleted). The category is chosen from a searchable list (`Eltern › Kind`) and not with the base's tree picker, which cannot carry the ids of the rows (stopgap for the base, CODE-07). The answer is a page, not a hint (a hint carries a text and no numbers).
- **The booking page is one dialog page (`/bookings/{id}`)** and each thing that changes has a dialog page under it: `/category` (the base's picker, "Immer so zuordnen"), `/split`, `/collections`, `/transfer`, `/refund`, `/delete`. The offers of transfers and refunds across all bookings are M4.
- **Category and merchant marks:** the merchant's picture is served by the 0.x address that stays until M4 (`/api/merchants/{id}/picture`); the category's symbol is used when the base's icon file has it.
- **Stopgap for the base (CODE-07):** `Components/FilterChips.cs` (the chips under the toolbar with a text key; `ToolbarChip` takes a text only). `Components/GroupCard.cs`, `LinkRow.cs` and `MoneyText.cs` are the app's own parts (Konten's card, a line that leads to a dialog page, an amount with a sign and a colour), not stopgaps.

## Import and Daten on base 1.0 (M2, 2026-12-01): what differs from the drafts above

- **Import** is `Einstellungen › Import aus Datei` (`/settings/import`; `?account=` for the file of an account, `?back=` where "übernehmen" leads back, a checked local address). The three steps are the base's `FlowSteps`; the step is the page's address (`/settings/import/{id}`, `?step=accounts|dry`), a done step is a link back. The file is the base's `FileDrop`; the bar of the draft is the apply button at the foot of the dry run. The dry run is `NumberStrip` (new, ergänzt, wahrscheinlich gleich, abgelehnt), a card "Abgelehnt", the card "Wahrscheinlich gleich" with a tick per row and the coming bookings as the base's `DayList` (50 rows, "Earlier days" is a link with the cursor). "Bisher" is a table with "Buchungen ansehen" and "Zurücknehmen" (a question as a page first).
- **While a job runs** the page shows the step in words and the bar (Datei wird gelesen, Konto k von n wird geprüft, Buchungen werden geschrieben n von m) and takes over by itself when it is done; a failed job says why and offers "Erneut versuchen".
- **Daten** (`/settings/data`) has the two cards of the draft; the export is a job whose page offers the file once, the restore (`/settings/data/restore`) has the steps Datei · Probelauf · Fertig and asks for the same file again to apply.
- **Einstellungen** (`/settings`) is the index: a card "Finanzen" (Import, Daten; every later step adds its row), the appearance card of the base and the way to the account.
## Bankverbindungen on base 1.0 (M3, 2026-12-02): where the built page differs from the decided look, and why

- **Every dialog of 0.x is a page of its own** (DIALOG-01): the application `/settings/banks/profile`, choosing a bank `/connect`, FinTS `/fints`, renewing `/{id}/renew`, the choice of accounts `/choose/{id}`, TAN `/{id}/tan`, PIN `/{id}/pin`, and the questions `/{id}/remove` and `/profile/delete`.
- **A step that needs a proof says so first**: a quiet notice with a link to the confirm page while the session's proof is older than five minutes; the service decides in the end.
- **The way to the bank is a page**, not a redirect (the content policy refuses a form's redirect to another server): a link, followed at once with script. A base gap.
- **The read is live without a bar on the row**: after "Jetzt aktualisieren" the person lands on a page that shows "Verbindung zur Bank", then "Konto k von n", then how it ended; it holds its room from the start. The row itself keeps its facts.
- **The approval in the bank's app is waited for by the server** (it asks every fifteen seconds) and the page follows live; without script "Jetzt prüfen" asks once.
- **Konten**: a row of an account a bank fills ends "aktualisiert {date}", warns in a line of its own, and has an icon button that refreshes it.
- **Dates read as date and time** ("gelesen 30.11.2026 14:05") where 0.x said "vor 5 Minuten": a text with a moment inside takes the base's string, not its relative element.

## Planung on base 1.0 (M5, 2026-12-03): where the built pages differ from the decided look

- **Verträge, Budgets, Prognose are server pages;** the capsule is on top of each, no title. A contract and a budget open on their own address; "Zusammenführen" is a page with a preview of how many payments move. Proposals and price changes are forms posted to `/contracts`.
- **Budgets:** what a budget counts is chosen one kind at a time on its own page (`/budgets/{id}/scope/{kind}`, check boxes, up to 500 of a kind), not in the form; "Vorschlag" is a page of its own with the periods it used and a button that takes it; the counted rows arrive after the page in a skeleton.
- **Prognose:** the state is the query `q` (`/forecast?q=h%3D365%26off%3D…`, names in `ForecastAddress`), so a switch swaps the picture and the rows in place; an address of before with the state in its path leads to the same forecast. The dialogs under `/forecast/choose/` are forms that only ask (method get) and lead to the new address; without script they are pages, and the switches have a save key.
- **Buchungen:** the future shows the nearest 40 rows of real and expected rows; the expected ones are dashed, cannot be selected and open their contract or budget; the head says "voraussichtlich" with the balance (only without filters but the account).

## Vermögen on base 1.0 (M6a, 2026-12-05): where the built pages differ from the decided look

- **`/wealth`** opens on 1 Jahr (chips 3 Monate, 6 Monate, 1 Jahr, 5 Jahre, Alles in the address, `?range=`). The headline is the net worth today; its change over the range is an arrow and an amount ("seit {Tag}" when the first point is later than the range, absent when either end is a gap). What a figure leaves out ("ohne 2 Beträge in USD (Kurs fehlt)") stands under it with a link to Kurse.
- **The history is the Planung line** (`PlanChart`, gaps end the line, an estimated stretch is faint). A day without a rate or price is a gap, never a smaller total; the words under it say how many days and why, and which account starts late (named, no tick on the line).
- **Zusammensetzung** is a row per part with its share as a bar; Schulden is its own line with a minus. The amounts per original currency are folded under it. On a wide screen the two sit side by side (`.wealth-cols`).
- **Sachwerte** is a table by kind (name, share, day of the value with "älter als 12 Monate", the value that counts); a loan is a card that folds open (rate, interest, remaining debt, end; the plan, a new remaining debt, the contract, edit).
- **The kind of an asset is chosen first** (`/wealth/assets/new?kind=`, chips), because its facts differ; the kind of an existing asset is fixed. Facts are fields named `fact_<key>`.
- **The depot card (M6b)** is built as the list above says, with these differences: the performance window is one chip row per card that sets `?pw=` for all depots (`1m`, `3m`, `ytd` first, `1y`, `all`); the trade form is a dialog page (the type first, a security of the person or an ISIN for a new one); a proposal whose booking names no pieces leads to a small page that asks for them; "Kurse aktualisieren" is `/wealth/prices`, an own page with the job's live panel, not an entry in the floating bar's menu; a price is entered by the service only (no page yet: open).
- **Not built:** the schedule of a loan is a dialog page with the line of the remaining debt and one row per year, not the full table of payments (the service has them: `ReadLoanSchedule`).

## Ordnen on base 1.0 (M4, 2026-12-03): where the built pages differ from the decided look, and why

- **No menu on a row of a list.** A row of Kategorien, Regeln, Händler or Sammlungen is a link to the thing's own page; "Bearbeiten", "Unterkategorie hinzufügen", "Nach oben/Nach unten", "Zusammenführen", "Archivieren", "Ein/Ausschalten" and "Löschen" are on that page. A ⋯ menu on every row cost about 3 kB of HTML a row and broke the 100 kB budget of a page with a hundred rows.
- **Regeln: "Vorschau" is a button**, not a count that follows the typing: it opens a result page ("Passt auf n von m Buchungen", three examples). The live count under each rule is not built. Script can add it later (PAGE-01).
- **"Erneut anwenden"** is the check first, then "Übernehmen"; both run as a job of the one job registry and the page shows its progress (the job panel, live with script, refreshed without).
- **Händler:** the "häufigen Empfänger ohne Händler" and the proposals of a merchant arrive after the page (a part), because they scan the bookings. The list is paged by cursor with a search. "Bild ändern" is two plain links (upload, logo) and "Bild entfernen", not a menu of one button.
- **Sammlungen:** the bookings of a collection are the list of Buchungen with the collection's filter (a link on the collection's page), not a second copy of the day cards. "Buchungen hinzufügen" is a search and ticks on its own page.
- **Umbuchungen** (`/bookings/transfers`): each pair is a card of two legs with "Verknüpfen" and "Keine Umbuchung"; the review of categories (`/bookings/review`) is Buchungen with "Kategorie prüfen" on.

## Analyse on base 1.0 (M6c, built 2026-12-13)

The draft is `docs/drafts/finanzen-m6-m7.html` (sections "Analyse › Auswertung" and "Analyse › Steuern"); where it offered choices the first one was taken: the period as chips (Monat first), the merchants as flat rows, the category tree always shown, the buttons of a tax case in its row, the two tax lists one under the other.

- **Auswertung** (`/analysis/{q?}`): the state is one path segment like the forecast (`p=month|quarter|year|last12|pay_cycle|custom`, `at`, `from`, `to`, `acc`, `col`); the capsule Auswertung · Sammlungen · Steuern is at the top. The chips choose the period, the stepper moves it, "Eigener Zeitraum" is a form with two days; the account chip opens a check list (`/analysis/choose/accounts`), the collection chip has a cross that takes it off. Four numbers (Einnahmen, Ausgaben, Zurückgelegt, Sparquote) each with its change against the period before; the months as a bar chart with a link to Buchungen per bar and a row per month; the categories as a tree with a meter each, children indented, every row a link to Buchungen with the counted rows of the period; the merchants as flat rows. A pay cycle without an income contract says so in words and offers the contracts.
- **Steuern** (`/tax/{year?}`): "‹ 2026 ›" (only years with rules that have begun), the permanent line "Möglicherweise steuerlich relevant. Keine Steuerberatung.", the numbers Bestätigt and Vorgeschlagen (never added; a figure that lacks a rate says so and shows no number) and Zu prüfen, the folded year checklist, the catalogue as a tree with a meter per code (a tap narrows the lists to the code, a second tap takes it off), "Zu prüfen" and "Bestätigt" one under the other (20 rows each; "Mehr" and the list of the not relevant cases open one list with a cursor). A suggested case has "Bestätigen" and "Nicht relevant" in its row; a tap on the case opens its dialog (`/tax/case/{id}`: code, share, note, "always like this" or "stop suggesting", confirm, not relevant, reopen, save). The bar: Jahr prüfen (a job, `/tax/{year}/check/{job}`), Exportieren (`/tax/{year}/export`; the button is the confirmation of the second factor, the file is fetched once at `/tax/{year}/export/{id}`), Auswählen (`/tax/{year}/bulk`), Von Hand hinzufügen (`/tax/{year}/add` search, then `/add/{booking}`), Druckansicht (`/tax/{year}/print`, plain table, the browser prints it) and Gelernte Zuordnungen (`/tax/mappings`). While the assistant is off the page says so and leads to Einstellungen › Steuern (`/settings/tax`: the two switches, what it is and is not, the years, the learned assignments and `/settings/tax/delete`).
- **What the build decided:** Steuern always stands in the capsule (the draft shows it; the page itself says "off"). The case list has no day cards (a case is one row; the booking's day is on its page). Adding by hand asks for the booking and then the line of a split booking. The print view reads 200 cases a page.

## Rechtstexte (1.0.5)

Every person has a privacy text and a terms text for private, non-commercial use, so the two addresses can be named in an application at a bank interface provider (Enable Banking). Prepared in German and English; the person edits them.

- **Einstellungen › Finanzen › Rechtstexte** (`/settings/legal`, every signed-in person, whatever the role): the card "Öffentliche Adressen" (each address with a copy button and "Vorschau", which opens the public page in a new tab), the card "Deine Angaben" (language of the prepared texts, name, postal address, e-mail; they fill `[Name]`, `[Adresse]`, `[E-Mail]`), one card per text (a textarea with the prepared text in it) with one "Speichern", and the card "Auf Vorlage zurücksetzen" with a button per text. A text that is empty or equal to the prepared one is stored as "the prepared text" and keeps following the language. Saving once marks the texts as looked at (`ReadLegalLinks.Reviewed`, for the setup flow).
- **Datenschutz** (`/legal/{id}/privacy`) and **Nutzungsbedingungen** (`/legal/{id}/terms`): public, no sign-in, no menu, no other data than the text with the entries filled in. `{id}` is a random public id of 20 characters (0-9, a-f) per person, never the e-mail or the user id; an id nobody has is "not found". An empty entry leaves its placeholder visible.
- `/legal/privacy` and `/legal/terms` go on to the page of the one person when the installation has exactly one person; with several they are "not found".

## Einrichtung (`/setup/steps`, Einstellungen › Einrichtung)

The guided setup runs on the base's frame (decisions 796 and 797); Finanzen declares the steps in `FinanzenHost.Options.Setup` (`FinanceSetup.Declared`) and keeps only the pages the steps link to. The frame is the base's: the step bar ("Schritt X von Y"), the open step as a card with "Öffnen", "Erledigt, weiter" and "Überspringen", the banner "Einrichtung: N von M erledigt" with "Weiter" and "Ausblenden" on every page while the setup is begun and not hidden or finished, the first-visit redirect, and the end card "Fertig" that lists what was put off.

- **Steps (all Person steps for the permission `finance.write`, one list per person):** `hi` Bevor es losgeht (confirmed by a press; its page shows what is needed and the installation checks), `way` Wie Finanzen deine Bank abruft (done once a way is chosen), `legal` Datenschutz und Bedingungen and `eb` Enable Banking einrichten (shown unless the way is FinTS only), `fints` FinTS einrichten (shown for FinTS or both), `bank` Bank verbinden, `accounts` Konten prüfen (confirmed by a press; links to `/accounts`), `import` Ältere Buchungen (optional: can be skipped; links to `/settings/import`).
- **Done is a check, not a click:** way (a way is saved), legal (texts saved once), eb (application saved and active), fints (a FinTS connection exists), bank (a connection with at least one chosen account), import (an applied run). Only Bevor es losgeht and Konten prüfen are done by the person's "Erledigt, weiter".
- **Pages:** `/einrichtung/{step}` for `hi`, `way`, `legal`, `eb`, `fints`, `bank` keep their content and forms and have no step bar or navigation of their own; opened from the frame (`?setup=key`) they carry the base's banner with "Erledigt, weiter". A form that succeeded (the choice of the way, the key file) goes on to the frame (`SetupFrame.AfterStep`), which asks the check again and shows the next step. The Enable Banking page: numbered sub-steps with every field and a Copy; the key file is dropped, its name `UUID.pem` is the application id, saved as Production; the checks list the key, that the provider knows the application, that the return address is registered and that it is active, each failure with its plain fix; the page asks again every ten seconds. The FinTS page: an administrator sees the field for the product id (an installation setting), others read whom to ask. After choosing the accounts of a new bank connection a person in the setup lands in the frame.
- **One button per step:** where a step has a form, its save is the step's "weiter": opened from the frame (`?setup=key`) the button reads "Speichern und weiter" and a successful save goes to `SetupFrame.AfterStep(key)` (`way`, `legal` at `/settings/legal` which is the step's page, `eb` key file, `fints` connection and `bank`: the choice of accounts that ends both connect flows); without `?setup` every page behaves as before. The product id form of the FinTS page is an administrator sub-form and stays on its page. `hi`, `accounts` and `import` use the frame's "Erledigt, weiter".
- **Old addresses:** `/einrichtung` and `/einrichtung/end` lead to `/setup/steps`; the settings entry and the platform action "Einrichten" point there too. Start has no reminder of its own (the base banner replaces it); a person with no accounts gets the empty state with "Einrichtung starten" (the manual account and the import stay beside it).
- **Without script** every step works (forms post, the key file is a multipart post); the script only asks the Enable Banking checks again and keeps the place.

## Kreditraten aufteilen (1.0.5)

A loan payment is its interest (spending) and its principal (the debt falls: saving), not one spending (ARCHITECTURE 15.12, DECISIONS 2026-12-16).

- **Einstellungen › Finanzen › Auswertung** (`/settings/figures`, every person who may read, theirs alone): the switch "Kreditraten aufteilen" with a one-line explanation, on by default; one Save button. It is the person's setting `loans.split`. The area is in the settings list and the side menu beside Steuern.
- **The booking's edit dialog** is the base's `FormDialog<BookingView>` (large): the facts and, for a booking by hand, the amount field first, then note, "ignorieren" and the rows to the pages of their own (category, split, collections, transfer, refund, contract, budgets) inside the one form; "Löschen" is its `Start`, "Abbrechen" and "Speichern" its foot; "Kategorie bestätigen" is a button of the form that posts `do=confirm` (the post then only confirms). Someone who may only read has a plain dialog card without a save.
- **Buchung** (`/bookings/{id}` and its edit dialog): under the amount of a booking that pays a loan's contract, "davon Zinsen X · Tilgung Y" (muted), always, also with the switch off. A reader of a shared account sees the same line; a booking with no loan, a plan that cannot run or a day before the first figure has none.
- **Analyse › Auswertung** (switch on): the interest of a loan payment is spending in the booking's category (the bars, the categories, the merchants); the principal is not spending, and a line "Schulden abgebaut X" stands under the four figures. With the switch off nothing changes and the line is gone.
- **Start** (the month tile, switch on): "Ausgaben" counts the interest of a loan payment only, and the savings rate counts the principal as saved; the same cells as the analysis, so the two agree. Off: the payment is one spending.
## The notice "n Buchungen kategorisiert" on Start (2026-12-16)

After the daily fill of old bookings without a category (ARCHITECTURE 13.3) has changed something, Start (above the widgets) shows one quiet notice: "{n} Buchungen kategorisiert", with its three buttons on a row under the text. Buchungen shows none, so it keeps opening at today. **Ansehen** opens `/bookings/filled/{id}`: the bookings it changed, newest first (at most 500), each a row to its booking page with the day, the amount and the category it got (or "Umbuchung"), and a tag "geändert" where the person changed it since. **Rückgängig** asks once (`/bookings/filled/{id}/undo`) and then sets exactly the bookings that are still as the fill left them back to no category; a booking changed since keeps its change, and a booking taken back is never filled again. **Ausblenden** asks once, then hides the notice and keeps what was done (Rückgängig is then gone). A person who may only read sees the count and the list. One open notice per person: a later fill adds to it until it is hidden or taken back. Works without script.

## Pages redrawn (2026-12-23)

- **Buchungen:** "Buchung", "Datei einlesen" and "Auswählen" stand in the action bar; no button stands loose in the list.
- **One booking** (decided 2026-12-23, the draft "Buchung A"): a large head (sign, name, the amount very large, the day; the bar of a phone says the name, not "Buchung"), six facts with coloured signs (category, account with its last digits, purpose, contract, collection, the balance after it; an empty one says "Keiner" or "Keine"; on a day with more rows of the account the balance reads "Stand am Tagesende", and without a known balance it is left out) and the note, written on the page and saved when the field is left (a key without script). Beside it (on a phone under it): the budget the booking counts toward (bar, "noch …", at most per day), what the person pays with that provider or contract (how often this year, the sum, the average and twelve months as an area in the category's colour), the latest bookings there with "Alle N", and where the row came from; split lines, a transfer and a refund are rows under the head. "Alle N" and "Übersicht" (menu) open `/bookings/{id}/overview`, the whole overview with range, comparison, accounts and categories. The bar: "Bearbeiten", "Aufteilen", "Verknüpfen", red "Löschen" where it can be deleted; the rest behind the menu. The receipt card of the draft comes when Belege is connected.
- **Verträge, the address:** `?group=due|category|account|cycle|amount|year` shows the list in groups, each a fold with its name and its sum; `state`, `q`, `accountIds`, `categoryIds`, `cycles` narrow it. There is no control for the grouping yet (its look is being agreed), and "Ist gekündigt", "Erledigt", "Ignorieren" and "Rückgängig" are services without a button (ARCHITECTURE 14.12).
- **Verträge:** what needs the person with two answers each, the list in the order asked for, the fixed costs month by month. **A contract** (`/contracts/{id}`) is read; `/contracts/{id}/edit` is its form.
- **The dialogs** of a new booking and of a contract show the few fields that are needed; the rest is folded under "Mehr Angaben".
- **A budget** (`/budgets/{id}`) is read; `/budgets/{id}/edit` is its form. **Budgets** and **Sparziele** are described under "Planung › Budgets" and "Planung › Sparziele".
- **Auswertung:** the figures over the whole width, then three columns on a wide screen (months, categories, merchants).
- **Kategorien:** a main category without children is a plain row, not a card that folds over one line.
