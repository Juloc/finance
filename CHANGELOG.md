# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## 1.0.5 (not released)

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
