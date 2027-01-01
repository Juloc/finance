# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Shops are recognised by their name and trade, moves between your own accounts are found and no longer count as income or spending, long windows scroll on a phone
- Older bookings without a category get it in the daily run, which can be taken back as a whole; linked transfers stay untouched
- A booking's window says in one sentence why it has its category and since when
- Banks' spellings are read: "HUNDM", "H+M", a shop behind "SumUp *", "Zettle *" or "PayPal *", and the town after "//"
- The app knows some 1 500 German shop chains by name, from the Name Suggestion Index of OpenStreetMap
- A card payment at a bakery, butcher, pharmacy, restaurant, filling station, hairdresser and many more gets its category by the word in the name
- A way to tidying up again: a key on the bookings page, and the start page says how many payees have no category
- On 1 January the depot shows its return since the start of the year again; a page for people on GitHub
- On 1 January a depot shows its return since the start of the year, and what is missing for it, instead of only "nicht verfügbar"
- A page for people on GitHub, with pictures; installs from one file
- Reading a large file again asks the database once for the names, not once per unchanged row, so the accounts are held much shorter
- A contract in another currency than its budget is converted before it is taken off the budget's rest, so it no longer counts beside it
- A guest of your account learns nothing of your tax cases when splitting, their bookings do not meet your planned payments, and their AI gets no names while yours is off
- Aufräumen shows what is in the app twice: payments from a file and from the bank, per account, and two accounts that are one. You see the numbers first, one yes puts them together, and you can take it back for 30 days; Start says when there are clear doubles
- Base 2.0.1-dev.190: who loses access in JulOS loses sessions, keys and links at once; a new password can end your keys too
- AI tools that reach somebody or something outside (lowering, taking back or leaving a share, asking prices, a security's price symbol) always ask you first
- When your access ends (blocked, or ended in JulOS), your shares and invitations (both ways), bank connections with their stored secrets and bank application key, waiting uploads and the public address of your legal texts end at once, and nothing runs for you until you sign in again; accounts, bookings and settings stay, a bank is connected anew
- A payment from a file and from the bank is one booking; today follows your clock; the account page shows its bookings and whether it lasts until payday; transfe
- Base 2.0.1-dev.188: in JulOS the app opens as the account that is chosen there, also with several accounts remembered in one browser
- "Today", "this month" and "this year" are yours, by your time zone: after midnight budgets, Start, the forecast and the tax year no longer show yesterday
- A CSV file with a single quote mark keeps all its rows; a cell that opens a quote and never closes it, or a last line that is cut off, is refused. Amounts in KWD from a CSV are no longer a thousand times too large
- A category set by somebody you share an account with stays on that booking, but no longer teaches your own automatic categories
- A planned transfer with several percentages adds up to the cent
- A payment that comes from a file and from the bank is one booking, whichever came first; the bank takes over the file's booking with your category, note and split
- A later file books a pending payment of an earlier one, and says which pending ones fall away
- An account made from a file can be chosen when you connect its bank
- The head of each day with its balance stays on top while the day passes, directly under the search and its filter chips
- The page of an account opens at its card; days to come after the next 7 are folded into one row there and on a bank's page
- "Ohne Konto", "Später" and whether the account is enough are rows like the others, not loose or underlined lines
- The line until the salary always names the next salary, says what is missing after it, and that a salary is overdue
- Fixed: the list of an account's page was wider than the screen and cut its amounts; one chosen account's chip says its name
- The page of an account and of a bank show the same list as Buchungen: to come, noted and booked, with the balance per day
- What is to come belongs to an account: with accounts filtered you see theirs (of a budget their share); what names no account is counted in one line above
- An account says whether it is enough until the next salary, on its page and on Buchungen while it is the one filtered
- Fixed: a list filtered to some accounts showed no or a wrong balance at the day heads; a long account name in a line of a booking is cut with dots
- A planned transfer can leave on the account what its contracts take until the next salary, plus an amount you want to keep there; only the rest is shared out, and the preview lists the payments. New plans have it on, existing ones stay as they are. The export is version 12
- The bank's small sign stands before the account's name wherever it is named beside other facts, also in bookings on a phone, contracts, budgets and the loan; a bank without a picture shows its short name ("DKB") in its colour
- The small bank sign in a line under a title or beside a value (contract page, bank and account pages, a booking or planned payment) is no longer drawn large
- The account of a booking or planned payment has its bank's sign as its tile, so the name is not cut on a phone; a budget of one account names it beside the sign
- Konten as a list on a phone: one line a row (name, balance, tick), the whole row opens the account, the bank's sum stands at its head
- Lines of amounts such as "Zinsen 2.717 € · Tilgung 3.043 €" break after the dot only
- Wealth: a tick at every account, depot, thing and loan says whether it counts, the sums follow at once; one "+" for a new thing or loan; accounts show their bank's sign
- The page of a loan: debt-free month beside what is open, repayment blue and interest amber, chart beside costs and "Pay more" on a wide window, the plan folds the years far off, and "Counts for the wealth" is a row of its own (also on a thing)
- "What counts where": only the columns that apply, and the bank's sign at its head
- "What counts where" also has the things of value and the loans, each with a tick for the wealth; the page of a thing or a loan has the same as a switch, and what is left out stays on Wealth, quietly. The switch is no longer in the edit windows
- The page of a loan is new: what is open, when you are debt-free and how much is paid off on top; interest and repayment per year; what it costs; "Pay more" says how many months sooner and how much less interest, and plans it as a payment; the plan by years with its months is on the page
- Accounts show which bank they are by the bank's own sign: in bookings over several accounts, contracts (also in the head of an account's group), budgets, every choice of accounts, planned transfers, reserve, forecast, "Frei" and Start
- Konten can be read as a list grouped by bank, with what each bank holds ("Karten | Liste", kept per person)
- Bookings no longer stay pending after the bank booked them; planned transfers, budgets with accounts, warnings that name the account, reserve, savings tips, ind
- Fixed: bookings stayed "pending" although the bank had booked them long ago (a pending row older than a week was never asked about again, one the bank listed twice or without a day never went away, and reading kept answers again brought old ones back); rows that are stuck go by themselves with the next read of the bank
- Choosing accounts and categories on a phone: a long name is no longer broken beside its balance, "Apply" says "All accounts" when nothing is ticked, the chosen account shows its bank, and a long list scrolls
- The category field of a budget has "New category" again; the accounts of the forecast and of Analysis are ticked right in their window
- "Accounts for several budgets" shows which accounts each budget has now and starts with none ticked
- What is left of a budget goes off its accounts when the forecast looks at single ones and in "Reicht nicht": by what each had in the last three periods, shown as "62 % share"
- The window of a budget has its categories and accounts; a new one starts with the accounts most budgets have, and "Accounts for several budgets" changes many at once, with an undo
- Accounts are chosen with the same rows everywhere: bank and last digits under the name, the balance at the end; the accounts of Analysis are one field
- "Was it worth it?": say of your own purchases with one press whether they were worth it (yes, so-so, no), on their own page or on a booking, undo it, and see how much of this year's purchases was worth it and which ones were not. The export is version 11 with these answers
- Notgroschen: how many months the savings would last, what is missing to the aim and when it is reached, with an aim of your own; a row on top of the savings goals leads there; one card on top with a bar for every month, what a month costs and what is there folded under it
- New page "Savings tips": where your own bookings show money going out needlessly (a contract that got dearer, several contracts of one kind, fees, many small amounts), each with its evidence and what it is a year; "That is fine" hides one for a year
- A depot can be compared with an index: what the same money on the same days would be worth in a broad index fund you choose
- Planned transfers are quicker to set up and to read: one target to start with, the rest offered once, the preview beside the form with a bar for every target, the name made by the app, and a card a plan that shows the way of the money account by account. A transfer the bank still has as pending no longer counts twice, and the forecast of an account that is short offers to plan the money to it
- A warning about an account says which one: where the name alone does not ("Girokonto", or two of one name), the bank and the last digits stand with it
- "Reicht nicht" leads to the forecast of this one account: whose it is, what is on it, from which day how much is missing, and what goes off and comes in until then; "Alle Konten" leads back
- Settings, Warnings & notifications: says on top whether this device gets notifications and switches them on there; Start has a quiet line while the device gets none
- Start page arranged with a frame, lists search with Enter, capital income of a year, a property in detail, right figures for loan payments, own analyses
- The page of a property says what it really cost (price and side costs), what of it is yours and how that grew year by year, what it costs a month and, when it is rented, what it brings and its yield; link its contracts under "Contracts of this property". New facts: side costs, plot, rooms; the use is a choice. Export format 9
- Fixed: the overview behind a spending figure counted a whole loan payment, while Auswertung and Start count its interest only; both now count the same, and the row says what it leaves out
- Fixed: the overview of a period that is over divided its monthly average by the months up to today
- Arranging Start: a frame follows the pointer in every direction and the card takes its real size inside it; pictures, lists and figures fill the height a card is given; in "Coming up" the days and signs stand in columns
- Taxes: capital income of a year as it is recorded: dividends, interest, gains and losses of sales and the taxes the bank kept, each leading to what it is made of
- Analysis has a fifth page, "Own": put together charts of your own as on the own cards of Start, keep them by name, see them large and show one on Start
- Base 2.0.1-dev.184: a list searches with Enter or the magnifier only; the contracts load a page of their own for every filter, order and search
- One place to tidy up: Categories and Merchants are for looking things up; bookings without a category, categories that are there twice and frequent payees without a merchant are put in order under "Tidy up"
- When the key of the bank application cannot be opened (a backup without the server's own key), the app says so and asks for the key file again
- Lists that were plain white are raised rows in a tray, the base's own part; the app's rows no longer have a look of their own
- Settings, Figures: the switch for loan payments saves at once and shows on your own payment what it does; the page leads to the other places that decide what counts
- Settings, Bank access: the installation's settings are a page of their own, in three short cards; reading by itself is saved as soon as it is switched
- Choosing a bank: the search stands first, the banks are raised rows, two side by side on a wide window, and the key stays at the end of its row on a phone
- Reading several banks: a card each, side by side, and one key that leads back
- A depot from a file: the file is read as soon as it is chosen; the trades are rows whose amounts are never cut on a phone, what was not taken stands first, and "Take the new ones" is the key of the page
- A new loan and a trade ask first for what every one needs; the rest is under "More details", and a security that is already there asks for no ISIN
- Setting up: on a wide window what to do and what comes of it stand side by side
- Import, bank access, sharing and the plan of a loan are raised rows; what can be done with an earlier file stands with words behind one key, and "read again" only where the original is still kept
- Possible transfers, learned tax assignments and the settings of taxes and data are raised rows over the whole width; an answer about a possible transfer can be taken back
- Taxes: the cases of one merchant are one row and are decided at once, with an undo; the year, its sums and its keys stand on top
- Merchants, collections and rules are raised rows over the whole width; a search without a match says so; tidying categories is a window
- Windows look the same everywhere; the kinds of a new asset are a list; the sum of the filter stands over its keys
- A category, a merchant and a collection open on the result: this month, a usual month, twelve months as columns, what it was spent on and the latest bookings; the form is behind "Edit"
- An asset opens on what it is worth: its value, its gain since the purchase, the line of its value, valuations and loans; the form is behind "Edit"
- The window of a card of Start is new: the card is large and keeps its height, the choices are short, and what is counted is ticked in groups with the amounts beside it
- Free until payday, what is still owed, warnings, budget suggestions, money flow, a new wealth page, a start page to arrange and one look for every page.
- The key "Version" that switched between looks of a page is gone: every page has one look
- Wealth is new: what is owned beside what is owed, every account, depot, item and loan is a row that leads to its page, and a range changes only the line
- A depot has a page of its own: value, return, positions with their share, proposed purchases and trades
- The change of the net worth leaves out what an account that is known only from a later day brought with it: that is no gain
- Budget offers: three tiles that stay on top, no lines across the columns, subcategories fold open from the end of the row
- The history marks what was taken back with a badge and a tab of its own, and groups what is older than yesterday by month
- Warnings also for payments that are not monthly, told with the salary and again shortly before; the calendar says why each day is in it, in the colour of its warning
- "Money flow": a category opens in the picture itself, all else stays in its place, and the bands meet the bar without a gap; the window "Period" shows the accounts bank by bank
- "Tidy up": on a computer only the bookings of the open payee scroll, the keys stay in sight
- "What is owed" has a picture and colours also when everything is paid later at once, and a month opens to its payments
- "What counts where": every bank is as high as its accounts need, stacked without gaps
- Arranging Start: a card follows the pointer while it is pulled larger or smaller, in both directions, over a frame that shows the place it will take; a card made lower scrolls inside, and a new card comes in softly
- A tap on an account opens its page, where the IBAN stands covered on the card, with an eye to show it and a key to copy it
- The currency beside an amount is one small key with its sign; its list finds a currency by a country that uses it and unfolds where it is money. In a booking by hand the sign follows the account
- A transfer by hand between two currencies: what leaves and what arrives are both typed, nothing is guessed from a rate
- Every choice opens the app's own list, never the browser's
- A loan and a savings goal open with their figures and their course; the form is behind "Edit"
- "Money flow" under Analysis draws where the money of a period came from and where it went; a category opens to what it was spent on
- The whole IBAN and the BIC of an account can be kept, encrypted, and copied with one press; asked for when a bank is connected, a file is read or an account is made, and off until then
- "Free until payday" shows income that is due and not there yet
- "What is owed" draws every plan until it is paid off, with the amount of each month
- The warnings save at once and the calendar beside them follows
- The currency is chosen from a list with flags and names, found by its name or its code; a booking has the currency of its account
- "What counts where" begins with the banks that have the most accounts and leaves no empty places
- A wrong currency in the form of an account says so instead of failing
- A press right after hovering over a tab, and a press while a page changes, is no longer lost (base)

- Arranging Start: cards are dragged with the mouse or a held finger while the others move aside, stay where they are put, and get their size at the corner or by a tap; new cards are chosen from how they will look, and the content of every card opens in one window with the card beside it
- "Adjust" of "Free until payday" shows the accounts under the sign of their bank and every line with its own sign, in two sides that scroll by themselves; the whole head of a group opens it
- One window to choose a category, an account or a contract, in every form: with search, signs, groups to fold and what was used last; every category has its pen and a key for a new one under it
- Every amount is one slim field that takes figures only, with the currency to choose beside it
- The chosen looks: "Free until payday" shows all its parts open on a computer, "What is owed" shows month by month what is to pay and when it gets less, "What counts where" is a table per bank, and the other looks of these pages are gone
- The page of the warnings shows beside the settings what is to come in the next three months and when it is told, and a large debit has an amount for each currency of the accounts
- The suggested budgets show the average and the chosen amount as lines across the last months
- "Tidy up" on a phone: several payees can be ticked and get one category together
- The history of "Tidy up" has tabs by kind and stands day by day
- Cash that came with a file takes the next bookings by hand, and the form offers to make a purse when there is none
- "Select all" in "Tidy up" is quick also with hundreds of rows
- Every window opens over the page the person is on, also from a row, a card or a text, and closing it leads back to the same place
- Warnings come earlier: a cancellation is reminded of 3, 2 and 1 month before its deadline, and an account that will not hold or an instalment as soon as the salary is there and again shortly before
- Suggested budgets for every category money is spent on, a little below what is usual, by subcategory where wanted, made all at once and taken back at once
- "Tidy up" has one row of tabs, its actions in the bar, a check box in front of every row and three looks an administrator can switch; every step says what it did with the way to undo it
- The AI page in three looks: the accounts it may see are ticked bank by bank, and what is sent and what never stands as two short lists
- A history of what was done in "Tidy up", where every step can be undone later
- "Free until payday" and what is owed: new cards on Start and new pages, each in three looks an administrator can switch; a narrow card shows only its figure
- "What counts where" in three looks: figure by figure, as a small table per bank, or account by account in words; several accounts can be changed at once
- What counts as free is chosen in groups that fold open, down to the single line
- The windows for a budget and a planned payment begin with the choice that changes them
- Splitting a booking, its collections and its transfer can be saved from their pages again, and lines that do not make the amount are said at the form
- The windows for an account, a category, a collection, a merchant, a rule, a goal, an asset and a loan are wide on a computer instead of long, and a rule asks only what fits what it looks at
- Amounts in the lists to tick, in the choices and at a refund are written as everywhere else
- A booking by hand is an expense, an income or a transfer between two own accounts, and gets its category at once
- Tidy up: put together a merchant the bank writes in several ways, also with the help of the AI, and answer payments that stand twice in one list; both can be taken back
- The AI page says where the AI comes from and which model answers, with the way to change it
- One place for a bank: its page under Konten has everything about it, the old list and its runs in the settings are gone, and every step leads back to the bank
- "Free until payday" on Start is one card with a sign, a bar and the parts to unfold; it and what is owed can be moved, narrowed and removed like the other cards
- "Free until payday" counts the current accounts only and takes off what goes to savings every month; a new page says which account counts in which figure, and the kind of a bank's account can be changed

## 1.0.5-dev.77 (pre-release)

- What is owed for purchases no longer lists one that stands twice, or PayPal settling an earlier one

## 1.0.5-dev.76 (pre-release)

- An old balance no longer warns that an account will not hold; with it everything of dev.75: the monthly statement of the credit card, tidy up payee by payee, free until payday, budgets from payday to payday and for projects, warnings on the bell and the phone

## 1.0.5-dev.75 (pre-release)

- Read the monthly statement of the credit card, tidy up payee by payee, free until payday, budgets from payday to payday and for projects, warnings on the bell and the phone

## 1.0.5-dev.74 (pre-release)

- Planned payments: enter a single payment that is coming in or going out, and every figure about the future counts it once; a contract's amount can change from a day to come; "Gekündigt" takes the last day

## 1.0.5-dev.73 (pre-release)

- The newest shared base: the page stands ready with the first picture and nothing moves while it loads

## 1.0.5-dev.72 (pre-release)

- Pictures of banks and merchants also load in a window of JulOS

## 1.0.5-dev.71 (pre-release)

- Connecting a bank: a fault at the bank is told apart from a refusal, with a key to try again

## 1.0.5-dev.69 (pre-release)

- The newest shared base (2.0.1-dev.135): when JulOS refuses a permission, the page says why instead of showing the same page again.

## 1.0.5 (not released)
- Warnings on the bell and on the phone: an account will not hold, a large debit, a budget, a debit for instalments, a contract to cancel in time, a dearer contract, a bank that needs you. Each can be switched off, and no message holds a name or an amount.
- "Instalments and pay later" on Start: what is still to be paid for purchases, the next debit, and a warning when its account will not hold. A tap shows each purchase and what goes off month by month.
- Budgets for a month, from payday to payday, for a year or for a project with a first and a last day. What is left at the end is gone, is collected up to a limit, or goes to a savings goal by itself; an overspend can be taken off the next period. The form asks only what the chosen kind needs.
- "Free until payday" on top of Start: what is on the everyday accounts less everything that still goes off until the next salary, and what that is a day. A tap shows the calculation line by line; until when, which accounts and what counts can be chosen.
- "Sort with AI": the AI suggests categories for the payees that have none. Nothing changes until the person takes the suggestions, one press takes them all back, and each account can be hidden from the AI. Once a week by itself, if wanted.
- "Tidy up": one place that asks payee by payee which category fits, for all of its bookings at once or only the chosen ones. One key orders and goes on, the next bookings of the payee follow by themselves, and every step can be taken back.
- Import takes the monthly credit card statement of Ikano Bank as a PDF: a card account that is right to the cent, every purchase on the day it was made, and nothing is taken when the statement does not add up.
- The instalment purchases of such a card: how many rates are paid, what is left and when each ends, on the card's page and at the purchase. The next debit is part of what is coming on the account it is taken from.
- The newest shared base (2.0.1-dev.146): wide windows on a computer, the font no longer swaps after the first picture, and no page goes through the service worker.
- The pictures of banks and merchants also load when the app is open in a window of JulOS.
- Connecting a bank: a fault at the bank or the provider is called that, with what the bank said, and no longer "not allowed"; the page has a key to try again and nothing is cut off on a phone.
- PayPal "pay in 30 days" counts once: the purchase counts, the bank's later debit to PayPal does not, also for what was there already. The debit says which purchase it paid, the purchase says when it was taken. "Not a transfer" on the debit makes it count again for good.
- Vermögen is right before the first entry: a loan is worked back from its first figure with its interest and payment, to its beginning, and a home counts from the day it was bought; both begin together. What is computed says so. A loan asks when it began where nothing tells.
- A depot price that is old counts on instead of leaving a gap, and says from which day it is ("Kurs vom 3. Dezember").
- The own card "Vermögen" counts single accounts, depots, assets and loans; the groups stay as quick choices.
- Start: own cards. "Eigene Karte" opens a window whose picture follows every choice with your figures: what (accounts, net worth, income and spending, spending, income, budgets, contracts, savings goals, depot), how (figure, course, columns, ring, bars), which, how long, compared with what, name, target line and colour. The pencil of a ready card opens the same window. A second card of a kind can be added.
- Start: "Anpassen" arranges the page itself, with its real cards, apart for computer and phone: drag, width, remove, add, "Zurücksetzen" with "Zurück". New cards: Kontostand, Ausgegeben seit Monatsanfang, Konten, Sparziele. A page you arranged before comes over in the same order.
- The choice of a category has a search and the six used last, and leads back to where it was opened; the filter of Buchungen has a search over its categories.
- A third contract of one name is asked about after the other two were merged; the answers of a hint stand in the middle of their keys.
- Analyse fits a phone again, and its CSV file does not wait on a database that was just filled. "n Buchungen kategorisiert" is one line on a phone.
- The same payment twice (by hand, from a file, from the bank) is asked about: "Dieselbe" counts it once, nothing is deleted, and both answers can be taken back.
- Prognose: "Am wenigsten" counts today, so it is never above "Heute".
- The CSV file of the tax export can be fetched again.
- Analyse and Prognose as in their accepted drafts: the twelve months and the six months of a category are the base's columns (the same chart as on the start page); "Anders als sonst" names a merchant only when the bookings say it for certain; the shown period can be exported as a CSV file; Prognose says under each kind how many payments, the salary's day or the sum a month, shows the word and the rule of the signs, and has the draft's signs.
- Start: "n Buchungen kategorisiert" is one slim line; "Rückgängig" stands on the list it leads to.
- Start: the page as in the accepted draft "Zahlen zuerst": net worth, income, spending and what is left; "Wichtig"; budgets and spending by category; twelve months of income and spending and of the net worth; "Beträge verbergen" (kept per device). A page you arranged stays as it is, with a key "Neue Startseite übernehmen" in "Anpassen"; the earlier cards can still be added. The page asks the database far less often.
- The charts of Verträge, one contract, budgets, savings goals and one booking are the base's columns in one form, and the narrow bars of categories and a bank are the base's meter; the month window of the fixed costs goes a month back and forward.
- A merge of contracts can be taken back ("Zurück", "Rückgängig" in the changes).
- "Keine Zahlung mehr" can be answered with "Läuft jetzt woanders", which opens the merge.
- Verträge zusammenführen: from either contract, also when provider and amount changed, and with what was newly found. Amount and provider come from the newest payment; name and category are chosen (migration 063).
- Verträge: a contract has one hint about its payments. Two contracts of one provider that were paid one after the other are asked about, also with another amount; a contract without any more payments says only "Keine Zahlung mehr".
- A new contract, budget, savings goal, category, merchant or collection is entered in a window over its list, not on a page of its own.
- One contract: "Kündigung vermerken" is filled and the last day to cancel is bold, the payments' amounts are bold, a whole price change reads "+5 €", the account shows its last digits, the price has faint lines at its scale, "Mindestlaufzeit" is no longer in "Angaben" (it stays in "Bearbeiten"), and only "Bearbeiten" is filled in the bar.
- Verträge: the filters are the bar of the base ("Alle Konten", "Alle Kategorien", "Jeder Turnus", "Jeder Zustand"), one key resets them, and on a phone a tap on a category shows "n Verträge ansehen", which leads to the list. Only "Vertrag" is filled in the bar.
- Neuer Vertrag: the dialog as in the accepted draft. Examples stand in the empty fields, the rhythm reads "Monatlich", the day is "Nächste Zahlung", the account that pays the most contracts is chosen already, a phone shows one field below the other and the key says "Anlegen". Changing a contract uses the same fields, and its dialog is titled "Vertrag bearbeiten".
- The search of Händler and of adding bookings to a collection is the base's filter bar.
- The filter of Buchungen as in its draft: the sum with a plus beside the title, "… Buchungen zeigen", "Zurücksetzen" with its word on a phone, larger squared signs, "Zeitraum" open with "Von" and "Bis" filled, and the quick choices "Verträge" and "Ohne Umbuchungen".
- One booking as in its draft: the sign of a booking without a category, its name in the bar, the draft's sizes, the figures of the place beside the head as columns in the category's colour with the months written short and no currency on the axis, and the draft's sign on "Verknüpfen".
- Buchungen as in its draft: today and yesterday say their date, the filter key stands beside the search (also on a phone), no dots beside it (what one account can do is in the dots of the head), rows and days with the draft's room, a booking without a category wears a tag, and a key "Heute" leads back to today.
- Sparziele: a sign for each goal, chosen in its form (migration 062; export and restore carry it); a reached goal keeps the colour of the goal; amounts in rows are half bold.
- Budgets and one budget: the most important first (over the limit, nearly, then by how much is used); a proposal says "Neu erkannt" with small keys; "Limit vorschlagen" has the sparkle; what is over the limit sits on its column without a gap; amounts in rows are half bold.
- Kategorien: "Beide behalten" beside "Zusammenlegen" keeps two categories apart, with "Zurück" in the message; the card names the main category; a phone says how many bookings and what is left of the budget; the keys are as small as in the draft.
- The page of a bank shows what is noted in a block of its own above what was booked last, as the page of an account does; the gear on an account's card is white.
- One bank: on a phone "Jetzt abrufen" is in the card; "Von selbst abrufen" is in "Zugang"; the red key; the history says "von selbst", "06:00 Uhr", "Die Bank hat nicht geantwortet" in yellow, with the month written out.
- One account: the sign on a white tile and a pencil beside the name open the form; what is noted says its sum in its title; no bar any more, the rest is in the dots (a phone's head, beside the way back on a computer); hiding or deleting is the red key at the end.
- Konten: the cards as in the accepted draft (a pale tick where an account does not count, "TAN nötig" beside the figure on a phone, "Wert heute" on a depot); the bar on a computer has three keys, the account groups are behind "Bank oder Konto" and the menu of a phone.
- The pages follow their drafts more closely: a real minus and a plus before what came in, "Heute, 14:05" for when a bank was read, a day without its year where it is near, squared signs on the page of an account and a bank with the purpose in the line, how many bookings "Alle" opens, a plain check in a tag, and one filled key on the smooth bar.
- Prognose opens at once right after a large import; it could run out of time until the database had looked at the new rows.
- Kategorien: a budget that counts only a part of a category says which part (without its subcategories, only some accounts, with other categories), and one that is over names its limit. A wide page shows as many bookings without a category as fit beside the groups.
- Kategorien opens again when a budget is over.
- Buchungen: a bank's transaction code such as "PMNT" is no longer shown as the purpose. On a very wide screen name and purpose stand together. On a phone the bar shows the name of the page on Konten, Prognose, Start, Steuern and Vermögen too.
- Tools for the AI: each says whether it gives something to the outside (fetching a logo and the legal texts do, so they wait for your yes to exactly these values) and whether its answer holds text from banks, files or other people.
- Kategorien: the page as in the accepted draft. Kategorien, Händler and Regeln stand in one capsule; the groups are closed at first and show the amount of the month and their budget, every row has a menu; beside them the bookings without a category with a suggestion to tap, and two categories that mean the same; archived ones at the end.
- Analyse: the page as in the accepted draft. The month with what is left over, the sentence against the month before (a running month against the same days), twelve months as a picture, "Wofür" with rows that open to merchants and six months, the largest expenses, what differs from usual; "Exportieren" and "Zeitraum" are keys, the accounts and an own span are in the Zeitraum dialog.
- Budgets: a new page. On top what is left of all budgets, per day, one bar over all and the months of all budgets; one raised row per budget with the sign of its category, its last months with the line of the limit, what is left and per day. The search and the box "Stand" are gone.
- One budget: a new page. What is left large with "am Tag noch möglich" and "bisher", the spending since the month began against an even course, the bookings it counts with their sum, the last months, where the money went and what counts.
- Sparziele: a new page. On top what is saved, what a month needs, what you put aside and what is free on the savings accounts; a card per goal that says whether it is on its way, with its course over six months and what you put aside lately. A goal now keeps what it said when (migration 059); export and restore carry it (export format 3). Percents have the comma of the language.
- The page of one booking: a large head with six facts and the note written on the page, the figures and twelve months of the same place, the budget it counts toward, the latest bookings there; the whole overview is a page of its own ("Übersicht").
- Buchungen and the list of one account: every day is a card of its own with the date above it and the balance quiet at its right; planned days are flat and grey with their category and account, a line "Geplant" parts them from today; rows have the sign of their category, income a plus; the search stands on the page on a phone too; the warning about a missing balance stands once.
- A bank the app knows shows its own small picture on its plate. The running app fetches it once from the bank's website (only the websites of its own list), keeps it in its database and tries again after 30 days when there was none. The setting that switches off the logo fetch switches this off too. Migration 058; an export does not carry it.
- Konten: with more than eight accounts a very wide screen shows five or six flat cards beside each other; the check mark of a card is dark on its white disk whatever colour the person chose.
- Konten: every card and every bank has the colour of its bank, the same on all its accounts, and a sign with its short name; "Verbindungen" are raised rows; the bar has three keys with their words ("Alle abrufen", "Bank oder Konto", "Datei einlesen"); a currency with nothing in it is left out of the sum.
- One account and one bank: the parts are raised rows in a tray, the shares have the colour of the bank, the way back to Konten stands above the card on a computer. The filter of Buchungen shows the sign of the bank beside every account.
- Konten: a new page. On top the sum of the accounts you count, with what is available and what is noted; one card per account in its colour with the amount that is left after the noted bookings; a check mark on each card says whether it counts in the sum (saved at once, the net worth does not change); "Verbindungen" lists every bank with its state and one key to fetch, sign in or connect. The groups are not drawn there any more: they give the order and stand under "Gruppen" in the menu.
- One account has a page of its own (the gear on its card): what is available, the balance and what is noted, the keys to fetch and to read a file, the latest bookings, the details and how it is fetched. The list of all its bookings stays where it was.
- One bank has a page of its own ("Verbindungen" on Konten): the balances together and the share of each account, the key that fetches it, its latest bookings, what every fetch of the last 14 days brought, and the access. A tap on a fetch says when it was, what was new, and what to do after an error.
- Prognose: a new page. The picture is the page: the past filled, the future with its range, today, signs for special payments and the lowest day to come; spans from "Bis Gehalt" to two years or your own; from eleven months on it speaks of months. Beside it "Eingerechnet" says from what the figure at the end is made, kind by kind, and every contract, budget and goal can be switched off or played through with another figure. Nothing of it is saved, one key puts all back. "Was wäre wenn" and the list of moves are gone.
- Buchungen, the filter: a new dialog over the list. Quick choices on top, then a row each for period, accounts, categories and amount that opens in place (beside the rows on a wide screen). The period is tapped in columns of months: one tap is a month, a second one makes a span. Several accounts and several categories can be chosen, and an amount from and to (new). The head says the sum of what is shown, the key how many bookings there are. On a phone the filter stands in the top bar or its menu, where it was missing. A collection or a contract is no longer chosen here; links that lead to the list with one still work, and its chip takes it off.
- Verträge, the groundwork (no new look yet): a hint about a contract can be answered as done or ignored and taken back, and comes back only for a new reason; "Ist gekündigt" gives a contract its last day, and it counts as a fixed cost until then; the list can be grouped (when due, category, account, rhythm, amount, cost of a year) with a sum per group, and narrowed by state, account, category and rhythm, all in the address; the fixed costs are known month by month: the average, this month with what is still open, and twelve months ahead. Migration 058; export format version 3.
- Verträge: the page as in the accepted draft. At the right the fixed costs: the average month, this month with what is open, the next one, twelve months as columns (a tap lists that month's payments) and the categories. At the left "Braucht dich" with two plain answers for each hint and a way back, then search, order and filters, the contracts in groups with their average, the income and the ended ones folded. A phone shows the fixed costs first and filters in a sheet.
- One contract: a new page. A large head with what it costs, the next payment and by when to cancel; the cancellation with "Kündigung vermerken"; the price with its course; the payments of the year; what was entered.
- Accounts have a new field "counts in the sum" (migration 057); export and restore carry it.
- Start: fewer trips to the database with several depots (the depots and their prices are read once); nothing changes on screen.
- Start: the line under "Verfügbar" has one dot between its parts; "Ausblick" stands at its end.
- Vermögen: the notes under the chart name each account once; accounts of one name carry their last digits.
- Price changes: a fall reads "… % günstiger", a rise "… % teurer", with the German comma and no minus sign.
- Depot: on a phone every number of a position has its word (Stück, Wert, Kurs, Einstand, Gewinn), and the price is shown there too.
- Depot: the money-weighted return is the return of the chosen window, as the time-weighted one is (it was a rate per year and could read +300 % beside +3 %). Without the purchases or sales that explain the pieces there is no figure, and the page says which are missing.
- Depot: a bank's securities number in front of a name ("/DE/…") is not shown any more, anywhere a security is named; the stored name stays.
- Depot: holdings the bank names without an ISIN or WKN, or without a quantity, are no longer left out silently. They stand under "Nicht zugeordnet" with their number and the bank's value, and the depot's value and the net worth say that they are missing. The newest report of every depot is read once more after the update.
- Depot: a database that does not answer for a moment no longer makes a bank report count as unreadable.
- Bank import and reading (MT940, FinTS, Enable Banking, IBAN and account numbers) no longer break on a busy machine: every pattern that reads bank data runs in linear time, and no pattern of the app has a time limit.
- Buchungen no longer fails on a busy machine: the patterns that clean the names of the bank run in linear time and have no time limit.
- Look: paragraphs of quiet text and the small titles of blocks use the base parts (`Muted`, `BlockTitle`) instead of the classes `muted`, `rm` and `ct` named in the app; the app names fewer CSS classes of its own (ui-allow list shorter).
- Look: amounts, the category chip, contract and account columns, the balance of a day, the dense list on a PC, the Start widgets and the Konten groups use the base parts (`Money`, `Badge`, `QuietMark`, `DayBalance`, `DayList` dense, `WidgetGrid`, `MoreLink`, `DayLead`, `FoldCard` data); the app CSS for them is gone. On a PC the columns show from 1100 px, the Start day word is the short date.
- Konten and Bankverbindungen: the groups of accounts are the base's `FoldCard`, the rows, concern lines, runs and the way on are base parts (`ListRow`, `StateTag`, `Notice`, `LinkButton`); the app's own rules for them are gone.
- Einstellungen: the settings areas stand beside the section on a wide screen (the base's `SettingsLayout`, switched on with `SettingsBeside`); the frame writes the one way back, so a page's own way back into the settings is no longer drawn twice; a phone shows the list, then the section.
- Buchungen: the dialog of a booking is built on the base's form dialog pattern (`FormDialog`): the facts first, then the fields and the rows to the pages of their own in one column; "Löschen" stays at the left of the foot, the way back reads "Abbrechen" there (it read "Schließen"); a person who may only read still sees the dialog without a save.
- Buchungen (and the list of one account): the page is built on the base's list page pattern (bar, chips, menu, the one main action and the selection bar are written by the base); nothing changes on screen.
- One booking: the page is built on the base's item page pattern; "Bearbeiten" now stands in the row of actions below the facts and the overview instead of in the facts card, the rest looks as before.
- A booking made by hand shows its amount once: the amount in the head of its dialog is itself the field (base HeadField), its hint and error under the head; a bank's booking stays read-only.
- Konten: the accounts are read once for the page and for the sums of the groups, and the default group is looked up once; nothing changes on screen.
- Import: the split lines of a batch of bookings are written in one statement instead of one per line; the result is the same.
- Konten, Start and the forecast read the latest balance of each account faster (an index and one grouped query instead of one subquery per balance row); nothing changes on screen.
- An overdrawn budget is red: its hint on Start is a danger chip, and on Budgets the bar and "überzogen um …" are red (base's danger tone; the meter tone showed black before, fixed in base).
- Look: the pending mark of a booking is the base Badge, the hints of Start are the base Chips (they wrap), the notes of the edit page are `Muted`; the classes `bk-pending`, `start-chips`, `start-bar` and `start-edit-note` are gone (ui-allow list shorter). The hint chips no longer carry a title tooltip.
- Base 2.0.1-dev.65 (base dev, for the flow runner); a flow for the nightly, `flows/edit-booking.flow`: a booking by hand gets a new amount, a note and a category, seen on its page and in the list, at 375 and 1440 px.
- Buchungen: the dialog of a booking you entered by hand has a field "Betrag", so a wrong amount can be corrected; a booking from the bank has none and the server refuses one, and a booking with an "Aufteilung" keeps its amount until the split is taken back; a refund and its spending keep their sign. The dialog's "Schließen" and "Speichern" have their icons.
- Start: a long hint grows with its lines on a phone instead of running out of its chip over the next one (the base chip has a fixed height of 34 px).
- Kategorien: categories a file import made that the catalogue has already (Finanzguru's "Shopping", "Kredit", "Tanken" …) are listed on a page "Kategorien aufräumen" (a notice on Kategorien and a hint on Start lead there) and merged with one button, "Zusammenlegen"; later imports use the catalogue category and do not make them again. Its rows have the normal list spacing on a phone.
- Start: a hint wraps on a phone instead of ending in "…"; no hint about a category whose usual is under 10 (it read "üblich 2,00 €"); two accounts of one name without a balance are told apart by their last digits. Budgets: no proposal under 10 a month.
- Base 2.0.1-dev.56 (a setup check whose name wraps keeps a normal line distance); look: the app icon is the FullWorth icon everywhere (installed app, tab, the mark beside the name); a failed setup check shows a short note and folds the explanation under "Mehr dazu"; a notice's link stands as a button under its text; Start says "Mehr ausgegeben als eingenommen" instead of a percent above 100, never starts a line with "·", and its hints wrap on a phone.
- Planung, Budgets: a card "Vorschläge" at the top offers a budget for categories you spend in regularly (at least 4 of the last 6 months, no budget yet, not fixed costs of a contract): "Anlegen" makes the monthly budget with the suggested amount, "Nein" hides it for good. Only for people who may write.
- Kategorien, einmalig für ältere Buchungen: a daily job gives bookings without a category the one that is certain (your rules, a contract's category, what you chose for the same merchant at least three times, the catalogue, and Umbuchung for your own accounts) and leaves the unsure ones alone. Start and Buchungen show "n Buchungen kategorisiert" with "Ansehen" (the list), "Rückgängig" (takes back exactly those that are still unchanged) and "Ausblenden".
- Kategorien: a new category Freizeit › Glücksspiel (added for everybody who has Freizeit) for Lotto24 and other lottery and betting brands; Anthropic, OpenAI, netcup, Hetzner, Strato and IONOS go to Abonnements › Software & Cloud; Ikano Bank, Santander Consumer and Targobank Kredit go to Kredite & Darlehen.
- Umbuchungen: a booking whose counterparty's IBAN is another of your accounts in Finanzen (also one you keep for somebody else) is marked as an Umbuchung at once, so it is not counted as spending.
- Kategorien, Verträge: a booking that pays a contract with a category gets that category (source "Vertrag", shown as a guess you can confirm), after your own rules and before what the app learned.
- Kategorien: a merchant (else a counterparty) with at least three bookings that you or a file categorised, all in the same category, gives that category to its new bookings (shown as a guess you can confirm); nothing is guessed when the earlier ones disagree, and a category you set is never changed.
- Buchungen: a card text like "Beispielgrab* A-1a2b3c4d5e6f" shows the merchant ("Beispielgrab"), not Revolut's reference after the star; a file row (Revolut, Finanzguru) that is the same as a stored booking whose name is only a code gives it the file's real name as merchant (the bank's text stays, a merchant the person set stays); merchants the import named with such a code are renamed once (migration 050).
- Start: with "Kreditraten aufteilen" on (the default) the month counts only the interest of a loan payment as out, and the savings rate counts the principal as saved.
- Analyse: with "Kreditraten aufteilen" on (the default) the interest of a loan payment is spending in its category and the principal is not spending; the line "Schulden abgebaut" shows it under the figures, and the savings rate counts it as saved.
- Buchung: the details of a loan payment say "davon Zinsen X · Tilgung Y" under the amount (computed from the loan's plan at the booking's day, never stored; a reader of a shared account sees it too).
- Einstellungen › Auswertung: the switch "Kreditraten aufteilen" (on by default, per person). On, a loan payment counts as its interest (spending) and its principal (debt paid down, saved) in the analysis and on Start; off, as one spending as before.
- Einrichtung: the guided setup runs on the base's frame (`/setup/steps`): Finanzen declares its steps per person and the step bar, "Erledigt, weiter", "Überspringen", the banner on every page and the end card are the base's; the reminder on Start and Einstellungen › Einrichtung's own state are gone, and what a person marked before (done, put off, hidden) was copied, so nobody starts again; a person who used Finanzen before and never opened the old setup is not led there now either (begun and hidden). A step with a form (Wie, Datenschutz, Enable Banking, FinTS, Bank) has one button: its save reads "Speichern und weiter" and leads to the next step; the frame's own "Erledigt, weiter" stays only on steps without a form. Base 2.0.1-dev.51.
- Planung, Verträge: without a filter the list shows only running contracts; ended ones are in a closed fold "Beendet (N)" below it, and the chip "Beendet" still shows only them.
- Buchung: the details show "Bezahlt am" (the day of the payment) and, when it is another day, "Gebucht am" (the bank's value day); the lists keep showing the booking day.
- Import, pairing: a row and a stored booking are compared by their nearest days, over the booking day and the value day of both; a booking made days before its value day is found as the same by a file that has the value day. The windows are unchanged.
- Import, Revolut: a statement row is read as the bank books it: its day is the day of the payment (started), and an amount with its fee is one booking (amount minus fee, the purpose names the fee), so rows the bank connection already delivered are found as the same; a file imported before stays the same.
- Base 2.0.1-dev.41: the platform contract (Finanzen names its numbers, two links and its bank and rate settings for a hosting platform) and sign-in through any OpenID Connect provider, both off until the environment sets them.
- Import: every file goes through the same one-to-one pairing as Finanzguru; a statement of one account (CSV, MT940, CAMT, Revolut) pairs the same amount up to two days apart whatever the names, so the bank sync's bookings are not doubled (the old first-and-last-day rule is gone).
- Planung: the search for contracts no longer breaks on equal incomes spread over the month.
- Einstellungen › Rechtstexte: every person has a privacy text and a terms text for private, non-commercial use, prepared in German and English and editable (name, postal address and e-mail fill the placeholders; "Auf Vorlage zurücksetzen" puts a text back). Both are readable without signing in at `/legal/{id}/privacy` and `/legal/{id}/terms` (a random public id per person, no other data on the page), with a copy button and a preview on the settings page, so they can be named in an application at Enable Banking. `/legal/privacy` and `/legal/terms` go on to the page of the one person when the installation has only one.
- Einrichtung: a guided setup at `/einrichtung` takes a new person from nothing to synced accounts, step by step (Bevor es losgeht, Abrufweg, Datenschutz und Bedingungen, Enable Banking, FinTS, Bank verbinden, Konten prüfen, Ältere Buchungen, Fertig). Each step is checked live and is done by what exists, can be put off and resumed; Start shows "Einrichtung · N von M erledigt" while it is open, and Einstellungen › Einrichtung brings it back. The Enable Banking key file is dropped (its name is the application id) and checked with the plain fix for each error.
- Import, Doppelte: the hint lines under the tiles keep the kit's stack gap, the tiles are lighter (less padding, the line under the title in normal weight), and in the undecided list the label stands above its value everywhere.
- Import, applying: the wait shows one steady line, "Konto X von Y · N Buchungen", and a bar over the accounts that only grows; before, the rows of each account started again at 0 and the line and bar jumped between accounts. The live region is asked again by the page only when its stream has been silent for a while, so an older answer never lands on a newer one.
- Umbuchungen, PayPal: the payment a funding covers may lie from five days before to one day after it, so a debit to PayPal gets the payment's name when PayPal booked it days earlier; with no payment covered, the shop the funding row in the PayPal account names (not a provider, not an own account) is the name.
- Händler: every Amazon text of the bank (`AMZN Mktp DE*…`, `Amazon Payments Europe S.C.A.`, `Amazon.de`, `AMZN Digital`, …) is one merchant "Amazon", found or made once for the person, when no spelling of the person matches; a merchant the person chose is never replaced. A built-in list of brands makes more of these one entry each.
- Import, start page: an upload that was applied is no longer offered in "Weitermachen"; "Frühere Dateien" shows one row per upload with the sums of its accounts, and "Details" lists the accounts with their own "Zurücknehmen".
- Import, Prüfen: an account found by its bank (the Revolut statement) no longer breaks the page; a test checks that every way of finding an account has its text.
- Import, Doppelte: a tile takes effect at once, so the choices of "Dieselbe" open right away and the page keeps its place.

- Import, Doppelte: a card per pair as in the approved mockup (account, day, amount; two tiles "Dieselbe" and "Neu"; what differs listed). With "Dieselbe" you pick per field what is shown, from the file or from the bank (who: the file, day: the bank, purpose: the one that is not empty). Who from the file makes the file's name the merchant of that one booking, and, unless it is a payment provider such as PayPal or an own transfer, the bank's text is remembered as another spelling of it; the bank's data are never changed. The day and the purpose from the file are kept as what is shown (the booking page adds "Bank: …"); a merchant chosen this way is not decided again by the spellings, and rolling the import back puts the booking as it was. Without script the tiles are a form ("Auswahl übernehmen", "Weiter").
- Umbuchungen: a bank debit to PayPal and the funding row in the person's PayPal account are linked by themselves (the bank names PayPal, the other leg is in the PayPal account); the bank booking then gets the merchant of the PayPal payment it paid for, and its row says "über PayPal". The spending counts once, in the PayPal account.
- Import, Doppelte: a Finanzguru row that is plainly a booking from the bank sync is matched by itself and no longer asked about: same day or near it and the same purpose (case, spaces and punctuation ignored, or one purpose holding the other), or a similar name, or a transfer between your own accounts (the other account of the file, or an account in Finanzen, as the name). Two bookings of the same amount no longer make both unclear; rows and bookings are paired one by one, the nearest day first. Only really unclear pairs are asked. In the comparison "Konto" is not tinted when both sides are the same account, and "Wer" and "Zweck" not when they differ only in case, spaces or punctuation.
- Import, Zuordnen: a new choice "Nicht übernehmen" at the top of every list; it is proposed when the account found has another currency than the file. Its rows are left out of the plan and the apply, Prüfen says "wird nicht übernommen" with +0, and the choice is not remembered for the account.
- Finanzguru import: an account that Finanzguru names with its own id (a GUID, as for a currency pocket of a neobank) instead of an IBAN is no longer shown as "IBAN (…db68)"; the hint says Finanzguru gives no IBAN and that choosing the account once is remembered.
- Import, the start page: "Frühere Dateien" lists only files that were applied at least once; uploads never applied are not listed (the newest stays in "Weitermachen"), and the badge "ersetzt" is gone.
- Import: the account statement of the Revolut app (.xlsx, or the same columns as CSV; German or English app) is read, with each booking's real amount and currency: one account per product and currency ("Revolut EUR"), a fee as a booking of its own on the same day, reverted rows left out, pending rows pending, the Kontostand as the balance. Its account is proposed from the person's account at Revolut with the same currency ("vorgeschlagen nach Bank und Währung").
- Import: an account found in another currency than the file is no longer proposed; a new account is, and the line says why.
- Base 2.0.1-dev.31: the step bar fits one line on a phone; the import wizard's bar is the base's FootBar.
- Import, start page: "Gespeicherte Dateien" is folded into "Frühere Dateien": one row per file, with "N Mal übernommen" as its second line and "Neu einlesen" among its row actions; the second list is gone.
- Import, Prüfen: the review says "N Buchungen kommen neu dazu, M sind schon da, noch nichts gespeichert" and has one row per account (the account of Finanzen in bold, "aus „Datei“ · von T, M schon da · erkannt per IBAN", the balance only when it would change the account, "+N"); a tap shows that account's new bookings. The long list of days and the table at the foot are gone. Every step has a bar at the foot (Zurück and Weiter, or "N übernehmen") that stays in view on a phone.
- Import, Doppelte: one entry per row that is probably there already, the row of the file and the stored booking side by side (day, amount, who, purpose, account; what differs is tinted), a line "Gleich: … Anders: …" and the answers "= Dieselbe" (skip) and "+ Neu" (take in); the answer shows as the sign on the row's dot, "Alle offenen sind dieselben" answers the rest, and it all works without script. What was decided as new goes into the apply; the old tick list on the review page is gone. Dates are German there, not ISO.
- Import, Zuordnen: only the accounts of the file that Finanzen did not find for sure are asked (found by IBAN, another id, e-mail or provider, or by name with the same currency); each question shows the file's name, "N Buchungen · period", the choice list with the proposal chosen and badged "Vorschlag" and one line of why. A file account whose currency is not the chosen account's is never matched by itself and shows a warning. The found accounts still post their choice, and "Auch die erkannten Konten zeigen" lists them too.
- Import: four steps, Datei, Zuordnen, Doppelte, Prüfen; a step with nothing to ask (all accounts found, no probable doubles) is skipped and marked done.
- Import, the start page: "Weitermachen" goes on with the newest open file (its rows, accounts and next step, then "Weiter"), "Neue Datei" takes the next one, and "Frühere Dateien" lists the earlier ones; an open upload that a newer one of the same file replaced stays in the list with the badge "ersetzt" (it was hidden before).
- Import: a balance of the file is said in your number format ("209,96 €"), not as "209.96 €".
- Base 2.0.1-dev.29: on a phone the account choice opens without the keyboard covering it.
- Base 2.0.1-dev.28. Import: each account in the choice is its name with bank, kind, …1234 and balance on a second line, in the groups "Noch frei" and "Schon zugeordnet" (the latter with a badge).
- Import: the account choice is the base's list with search (a sheet on a phone), free accounts first and those already taken last.
- Import: "Bisher" lists an open upload once with its time, and its file name leads back to it (on a phone the row buttons were not shown); each choice list marks the accounts another row already goes to.
- Import: "Bisher" hides an open upload that a newer upload of the same file name or content has replaced; the accounts step says in each row what becomes of its balance (the separate card "Kontostände" is gone).
- Import: same-named accounts match their sibling in any word order ("C24 Partner PocketZINS Smart" at the bank, "C24 PocketZINS Smart Partner" in the file).
- Finanzguru import: an account of the same name without a bank connection (made by an earlier import or by hand) no longer stops "C24 PocketZINS Smart" and its "... Partner" from going to the PocketZINS of the connection of their Smartkonto; with no sibling evidence nothing is guessed.
- Finanzguru import: a bank account that is not turned on yet reads "wird beim Übernehmen eingeschaltet" instead of "Bank, noch nicht eingeschaltet".
- Finanzguru import: "Neues Konto anlegen" names the bank the new account gets (from an account of the file with the same bank code) or says "Bank unbekannt"; the account made carries that bank.
- Einstellungen › Import aus Datei: "Bisher" lists uploads that are not applied (open or expired) with a link back to their page; "Weiter" shows only when more entries exist.
- FinTS: "Neu anmelden" no longer starts with the one-step synchronisation that ING refuses (9942): a two-step connection opens its dialog from the stored data with HKTAN, so the bank asks for the approval in its app; a dialog start with nothing announced about TAN also sends HKTAN#6, and every dialog start writes one diagnostic line (TAN methods, versions, whether HKTAN goes out; no login, PIN or system id) to the log.
- FinTS: one tap on "Neu anmelden" (or a doubled submit of the PIN or connect form) reaches the bank once: the same PIN of the same connection is not sent again within a minute of the bank's answer, nor while the first call runs, and uses no second try.
- The FinTS forms say "again from H:mm" in the person's time zone, not the server's; the button is called "Neu anmelden" and fits a phone.
- Bankverbindungen is tidier: the "Aus gespeicherten Bankdaten neu einlesen" button under every bank account is gone; the menu of a connection has one "Aus gespeicherten Daten neu einlesen" for all its accounts, shown only when answers are kept. A wrong PIN or a locked access offers "Neu anmelden (in der Bank-App bestätigen)" as the button and "PIN ändern" in the menu. "Herkunft" of a booking shows its times in your time zone, not UTC.
- Originals are kept and every booking says where it came from: each uploaded import file and every answer of a bank (Enable Banking transactions and balances, FinTS statements) is kept sealed until you delete it or the account goes (a removed bank connection keeps its answers); Einstellungen › Import aus Datei has "Neu einlesen" on every earlier import and a list of the kept files (name, day, size, how many runs applied) that reads the kept file again with today's reader as a new dry run, and each bank account on Bankverbindungen has "Aus gespeicherten Bankdaten neu einlesen" (no call to the bank, a missing booking comes back, a run with the trigger "aus gespeicherten Bankdaten"). A booking's page shows "Herkunft": every source that touched it (import file, bank read, by hand, read again) with the time, the Finanzen version and the state (angelegt, ergänzt, bestätigt, bearbeitet with the names of the fields); the bookings that exist got one "angelegt" entry. The export leaves the originals out, like the raw rows.
- FinTS: a bank that answers a login with "please renew your authentication, log in at the bank's website" (ING, 9942) is no longer reported as a wrong PIN: the connection says the bank wants a login on its website and is not read again by itself until the PIN is saved again. A new button "Neu anmelden (in der Bank-App bestätigen)" makes a fresh login of an existing connection like the first connect, with the confirmation in the bank's app; the accounts and their links stay.
- Every message to a FinTS bank and every answer is in the log (the PIN, the TAN, the login and the system id are hidden), so a failed bank read says at once why.
- The FinTS dialog start sends the account list version the bank gave again, as 1.0.3 did; 1.0.4 sent 0 while an account had no account kind, and ING refused every login from then on. A new account kind comes with the next list the bank sends.
- Base 2.0.1-dev.26 (dev.25: a person signed in at the hub never sees the sign-in page of Finanzen; in the JulOS window Finanzen gets its own session with one tap. dev.26: a confirmation asks on the same page, without a round trip)
- Log: every call to Enable Banking, every account read of a bank, and every file import (read, dry run, apply; also the depot file) writes one line to the server log with its counts and, on a failure, the reason (status, provider code, short message); never a token, id, IBAN, name, amount, file name or text of a booking.
- Finanzguru import, accounts: a PayPal account (its reference is an e-mail) goes to the PayPal bank account, also one not turned on yet, which the apply then turns on with the file's currency, and every bank account not turned on can be chosen in the account step; an 18-digit reference (bank code and account number) is read as its IBAN too; two accounts of one name in two connections (two "C24 PocketZINS Smart") are told apart by the connection of the file's sibling account; an account made from the file gets its kind from its name (Tagesgeld, Bargeld, ...) and the bank of an account with the same bank code, and the dry run says so; the account choice shows bank, kind, last digits and balance.
- Base 2.0.1-dev.25: a person signed in at the hub never sees the sign-in page of Finanzen; in the JulOS window Finanzen gets its own session with one tap.
- Sicherheit: no more "confirm it is you" step before the bank key, a bank PIN, an export or restore, sharing or the tax export or deletion: the button is the confirmation, the sign-in in front is the shield. The limits that protect the bank stay (two PIN or TAN tries in 15 minutes, a refused PIN is never tried again by itself) and now count per bank (connect) and per connection (PIN, TAN), not per person. The PIN, FinTS-connect and TAN forms say before sending how many tries are left, and when none is, from when it is possible again (the button is shut); a request that still hits the limit returns to the form.
- Verträge: a salary paid in two months that follow each other is already proposed, as "wahrscheinlich" (a bank that gives 90 days holds only two or three); every other rhythm still needs three payments.
- Konten: a bank problem stands in a few words under each account it fills ("Bank lehnt die PIN ab: unter Bankverbindungen neu setzen"); the whole sentence and its button stay on Bankverbindungen.
- Übersicht: a tap on an amount no longer edits. A booking opens an overview first: its facts read only with a clear "Bearbeiten" (the form is now at `/bookings/{id}/edit`, saving returns to the overview), and below it every booking of the same provider (or of its contract), the total, the count and the average per month, the sum of each month as bars (last 12 months or all), this month against the average and against the same month a year ago in plain sentences, which accounts and categories paid it, and all bookings newest first. The same overview opens from the figures of Auswertung (income, spending, a category, a merchant, a month), the month on Start, a budget's spent amount and a contract's payments, showing exactly the bookings the figure is made of.
- Loans: a contract that pays out can be a loan ("Ist ein Kredit" on its page): the loan form opens filled from the contract (name, payment, rhythm, first day), and the loan is linked to it, so the forecast still counts its payments once. The debt is either the remaining debt on a day or the original amount with the day the loan began; with neither the form says the plan cannot run. New kinds: Dispo / Rahmenkredit (interest on the balance, no plan) and 0-%-Finanzierung (the payment is all principal); a mortgage is named Baufinanzierung / Annuitätendarlehen. The contract's page says "Kredit: Restschuld X, abbezahlt am D" and links to the loan. The loan's page shows the remaining debt to its end as a line (figures as entered, the plan lighter), interest paid, interest still to pay, total cost (interest and fees), the end and the payments left, the next payments split into interest and principal ("Mehr Raten"), and a Sondertilgung what-if (new end and interest saved; only calculated, not stored).
- Depot: "Aus Datei" also reads a broker's PDF statement (Abrechnung of Trade Republic, Scalable Capital, ING, DKB, comdirect, flatex), one PDF per upload; a digital PDF is read from its text layer, a scanned one by text recognition. It shows in the same preview (neu / schon da / not taken); a PDF of another sender is refused and names the brokers Finanzen knows.
- Contracts: a proposal is gone once a contract covers its provider, whatever the amount (a changed price brought it back); a second plan paid beside it at the same time is still offered; "Gehört zu …" adds the proposal's provider to the contract (its future payments link, no new proposal), and every "Gehört zu" and "Geändert ab" in the contract's Changes has "Rückgängig" (old amount and account back, only the payments it linked unlinked, the provider removed). A proposal opens its own page with its payments, the next day and all four answers. A monthly income whose day moves (25th to 3rd, month end) or whose amount varies by up to 15 % (a salary, with a bonus left out) is proposed too.
- Depot: a position's name from the bank loses the "/DE/WKN" prefix (it is the WKN) and a name in capitals is shown in readable case; pieces show the decimal comma in German.
- Konten: a depot shows the value of its positions (with the bank's day) instead of "Kein Stand", and its row and address lead to Vermögen; a depot is no cash, so it no longer makes the day balances of Buchungen "incomplete" (the warning icon on every day).
- Depot: "Aus Datei" on the depot card reads a broker's CSV or Excel export (Trade Republic, Parqet, Finanzfluss and plain German or English headers), shows the trades as new or already there, and writes only the new ones; the performance of the depot is then computed from them. 
- Import: the accounts of a Finanzguru file are found like Finanzguru knows them: by IBAN, PayPal e-mail, account number with bank code, depot number or another id of the bank (the banks' ids are kept from the next bank refresh on; refresh your banks once before importing); only an account that is clear is taken, and a name that fits is suggested as "vorgeschlagen nach Name" for you to confirm. The account step says in a few words why.
- Banks: an account you skipped when connecting a bank can be turned on again ("Einschalten" in Einstellungen › Bankverbindungen opens the account choice). When the bank states no currency (PayPal), the choice asks for it (EUR first), so the account can be made as new.
- Import: a Finanzguru file no longer doubles what the bank already delivered. After the exact match, a row is also compared with the bank's bookings of the same amount from 3 days before to 10 days after its day (Finanzguru gives the purchase day, the bank the booking day) and with a similar name ("PENNY" and "Penny Musterstadt"): one clear match is "same" (or adds the split lines); an unclear one, or one under another name, is shown as "probably the same" and is not imported unless you keep it.
- Import: a file whose name ends in .xls is taken (a phone sometimes saves the Finanzguru export as "….xlsx.xls"); the content decides the format, and a real old Excel file gets a plain message.
- Contracts: "Add" on a proposal adds it and stays in the list (the next proposal is right there); an existing contract, budget or goal opens without the keyboard popping up.
- Bookings: the coming days are ordinary day cards above today, like in Finanzguru: the page opens at "Heute" and scrolling up shows what is still to come (contracts, budgets, pending); the folded card "Kommt noch" is gone.
- Forecast (Planung › Prognose): now answers "how much money in x months": the line adds your past behaviour (everyday spending and other income that no contract, budget or transfer explains: the median of the last 3 times 30 days or 6 months, big one-offs left out) to contracts and budgets, with a band of typical months, a headline sentence (today, end, lowest point), horizons 30 days, 3 and 6 months, 1 and 2 years (6 months opens), one line for accounts that know only an available balance, readable names in the moves, and an "Ausblick" link on Start.
- Contracts: a proposal can be added as "Gekündigt" (already ended, on the day of its last payment or a day you pick; it shows under Ended, not in the forecast) or as "Gehört zu …" (an existing contract that changed: it takes the new amount and account, the old and new amount are kept in its history, the proposal's payments become its payments). Both sit behind the row's "⋮". A contract has "Geändert ab …" (new amount and/or account from a day) and a list of its changes; proposal and contract names read cleanly ("Netflix.com"), the stored provider text is unchanged.
- Bookings: a card payment's record (card number, date, time, ARN) reads as "Card payment" and its wallet (Google Pay); a purpose that only repeats the name is left out.
- Base 2.0.1-dev.19: on a phone the page's actions sit in the top bar ("+" and "⋮"), nothing floats over the content any more.
- Bookings read as people know them: the merchant's name when there is one, else the bank's text cleaned for reading (card prefix, city and reference, doubled words and ALL CAPS in order; the stored text is unchanged and the booking dialog shows it as "Text der Bank"). The bank's word "pending" no longer stands in a name; a pending row shows a quiet "vorgemerkt" mark.
- Start: a pending card payment that already happened is under "Letzte Buchungen", not "Als Nächstes"; the bar of the month card says "n % der Einnahmen ausgegeben" instead of standing bare.
- Start and Analysis: a savings rate below −100 % (early in a month, before the salary) is no longer shown as a number such as "-5860 %".
- Start: "1 possible transfer is waiting" in the singular.
- Base 2.0.1-dev.16: on a computer the side menu under Settings switches to the settings areas with a way back to the app; no "new version" note any more (a new version takes over on the next page load); pages load faster through navigation preload.
- Finanzen opens as a window on the JulOS desktop (only the linked hub may show it in a frame; sharing an account never shows in a frame).

## 1.0.4 (2026-12-14)

- Bank sign-in in the app: "Continue to the bank" did nothing for a bank with several ways to sign in (C24): the fields of the hidden ways were required and stopped the form without a word. C24's login field now asks for the mobile number.
- FinTS: an account that the bank link made before 1.0.3 and that still says "current account" takes the kind the bank reports (savings, loan, credit card, other) on the next read; a kind that is not "current", and an account you made yourself, is never changed.
- Bank connections: an attempt left at the bank (closed tab, refused redirect) is removed once its sign-in has run out (15 minutes), checked every hour; before, it stayed until the daily clean-up a day later. A fresh attempt is kept.
- Import: an account of the file goes to the connected account with the same IBAN on its own; before, every account of a Finanzguru export was offered as a new one. Accounts of the same name show their last digits in every account picker.
- Accounts and Bookings: the import links led to a missing page.
- Start, "Anpassen": Reset, Add a widget and Done stand in one row on a computer and on a phone (the bar had its own label that pushed "Fertig" onto a second line).
- Accounts: ONE refresh button per group for all of its bank connections (it was one identical icon per bank); after the read "Back" leads to Accounts, not to Bank connections.
- Accounts: the last digits stand once (after the name when accounts share one); the line under an account is shorter, "refreshed ..." is on Bank connections.
- Settings: every settings page of Finanzen (Bank connections, Import from a file, Sharing, Taxes, Data) is an area of its own, listed with account, look, AI and administration on the Settings page, on a phone and on a computer.
- Vermögen opened an error page in German (the server has no German number format to hand); the depot's returns now show the German comma without it.

## 1.0.3 (2026-12-14)

- Settings › Bank connections: PayPal and other banks that Enable Banking signs in on its second page can be connected (1.0.2 refused the redirect).
- Settings lists Bank connections and Taxes.
- The account choice after connecting a bank names the bank in its title.
- Connecting a bank through Enable Banking asks for the bank's own sign-in fields in Finanzen when the bank has them (with clear hints for C24: mobile number and PIN), as FullWorth did. They are sent to the bank once and kept nowhere.
- The bank list filters while you type.
- Connecting a bank no longer asks for your password again; storing a key or PIN still does.
- FinTS: savings, loan and credit card accounts get their kind from the bank instead of all being current accounts (for newly connected accounts).
- Accounts: "Bank verbinden" right on the accounts page; one fold control per group, the count next to the group name, names without underline, one refresh per bank, accounts with the same name show their last digits.
- The account choice shows one row per account, without the repeated label.
- Import: a real Finanzguru export was refused as "too strongly packed" because of its style sheet, which Finanzen never reads; only the parts it reads are held to that limit now.

## 1.0.2 (2026-12-14)

- Settings › Bank connections: the private key of your Enable Banking application can now be chosen as a .pem file as well as pasted.

## 1.0.1 (2026-12-14)

- Settings › Bank connections: saving the installation's bank settings (the return address, FinTS product id, reading pace) works again; 1.0.0 refused it with "That did not work".

## 1.0.0 (2026-12-14)

The first release: every part of Finanzen is a page of its own on phone and computer.

- **Start:** the money available, hints, the month so far, the next seven days and the latest bookings. "Anpassen" hides, moves and adds widgets, saved per person.
- **Konten and Buchungen:** accounts in groups with their balances, and one timeline that opens at today, with the future in a fold above it ("Kommt noch"). Filter, search, split, refund, transfer, note and choose several rows at once.
- **Banks and import:** connect a bank (Enable Banking or the German FinTS), or import CSV, CAMT, MT940 and the Finanzguru export. A booking already there is never added twice.
- **Ordnen:** categories, rules, merchants with pictures, collections and transfers. A transfer mark you remove by hand stays removed, and a rule never sets it again.
- **Planung:** contracts with price changes and notice dates, budgets, the forecast with "what if", and savings goals (Sparziele) that show what to put aside each month. Nothing here moves money.
- **Vermögen:** net worth over time, assets, loans and depots with positions, performance and trades.
- **Auswertung and Steuern:** spending per month, category and merchant. The tax year shows what could matter for taxes; nothing counts without your yes. Export, print view and learned assignments are there too.
- **Teilen:** share an account to read or to write with another person of the server. Invitations, taking back and leaving are under Einstellungen › Teilen.
- **For the AI app:** tools to read bookings, accounts, budgets, contracts, hints, savings goals and a spending summary, and to note and categorise. They are off until you turn them on (`/settings/ai-tools`). With your switch off, the AI of a person you share an account with sees nothing of it either.
- **Daten:** export and restore of everything (format version 2, with savings goals).
- **Updating from 0.1.0-dev.2:** install the new image; the database is brought up to date at the start (migrations up to 039). Nothing to change by hand.

## 0.1.0-dev.2 (dev release, 2026-12-11)

- On base 2.0.0-dev.68: a confirmation is one button (no password), the patched cryptography package is pinned, the build is green again.
- The first image for the store: a test copy for the server, with Konten, Buchungen, Import, Planung and Vermögen; Start, Analyse, Depot, Steuern and Teilen are still being moved.

- Added: the image is published as `ghcr.io/juloc/finance` on every version tag (dev tags too), and `store/install.json` lets the docker app's store install the app.
- Bank connections (milestone 2, B2): the person's own Enable Banking application, the client, the connect flow with its callback page and the choice of accounts.
- The background runner with its job table, the first job (expiring import plans) and the settings of the bank connections (milestone 2, B1).
- Pages of milestone 1 (Konten, Buchungen, Import, Einstellungen), the balance at the end of a day, booking filters.

## 0.1.0

- Made from base 0.4.0 with `new-app.sh`.
