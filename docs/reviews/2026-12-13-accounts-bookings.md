# Review 2026-12-13: accounts and bookings

Scope (read only, nothing run): `src/Finance/Accounts/*`, `src/Finance/Bookings/{BookingStore,BookingCursor,BookingWriter,SplitStore}.cs`, `src/Finance/Service/{AccountServices,BookingServices,ChoiceServices}.cs`, `src/Finance/Pages/Accounts/*`, `src/Finance/Pages/Bookings/*`, `src/Finance/Logic/{AccountsRead,AccountsWrite,BookingsRead,BookingsWrite,BookingOrder,DayEnds,WriteDb}.cs`, `src/Finance/Data/BookingData.cs`, `src/Finance/Components/{AccountList,GroupCard}.cs`, the `bk-*` rules of `Assets/app.css`, the base's `DayList.cs` (markup only), migrations 003/016 (keys), PAGES.md (Buchungen), ARCHITECTURE 14.4. `Counterparty.cs` and `RefundScoring.cs` were not read.

Result: no high finding. Ownership holds: every statement read names `user_id` (or `person_id` on the shared views), ids of the bulk selection come from the body, are bounded at 500 and other people's ids are only counted; split lines are checked against the booking's amount under the account's lock. No SQL is built from input. What follows is behaviour, concept and upkeep.

Severity: high / medium / low. Sureness: sure / likely / unsure. Nothing here was run; "sure" means the code path is unambiguous.

## Medium

### AB-1 The future fold is cut at about 40 rows, has no way on, and its summary describes the cut
- `src/Finance/Logic/BookingsRead.cs:17` (`AheadRows = 40`), `:138-142`; `src/Finance/Pages/Bookings/BookingsPage.cs:102-104, 116`; `src/Finance/Pages/Bookings/BookingsFuture.cs:20, 35-40`.
- State: a person whose pending rows plus expected rows of contracts and budgets within 364 days are more than 40 (twelve monthly contracts already give 144).
- Result: the fold holds only the nearest 40 rows (whole days). On the first page `Newer` is null and the address has no cursor, so `newer` is null and the fold gets no "later" link: the rest of the year cannot be reached from Buchungen. The summary says "Kommt noch · 40 Buchungen", "bis {month}" of the 40th row and the expected balance of that day, as if this were the whole future. PAGES.md ("loads more in both directions", "bis {Monat Jahr} and the balance expected at its end") and ARCHITECTURE 14.4 ("later requests continue after the cursor") promise more.
- Severity medium, sure (code), the intended limit unsure.

### AB-2 "Today" is the UTC day
- `src/Finance/Service/BookingServices.cs:41, 50, 54`, `src/Finance/Service/AccountServices.cs:156, 170`, `src/Finance/Pages/Bookings/BookingsPage.cs:66`, `BookingsDaysPart.cs:21`, `BookingFormPages.cs:49`, `Pages/Accounts/AccountPages.cs:138`: `DateOnly.FromDateTime(time.GetLocalNow().DateTime)` with `TimeProvider.System` (`base/src/Base.Web/BaseApp.cs:84`); the image and the Compose file set no time zone.
- State: a person in Germany between 00:00 and 01:00 (02:00 in summer).
- Result: today is still yesterday. A booking by hand or a balance for the new day is refused (`booking.future`, `balance.future`), rows booked today stand in the future fold, the anchor `#today` and the "Heute" pill sit on yesterday, the past/future split of the list is off by a day. The base's `DayList` documents `Today` as "in the person's zone". App-wide (82 uses); reported here because "opens at today" depends on it.
- Severity medium, likely (sure unless the deployment sets a zone outside the repository).

### AB-3 A booking without a day is listed under the day 01.01.0001
- `src/Finance/Pages/Bookings/BookingRows.cs:11` (`Day => B.Day ?? DateOnly.MinValue`), `:26-36` (`BookingRows.List` never sets `Undated`); base `DayList.cs:77-83, 139`.
- State: a booking whose `booking_day` and `value_day` are both null (the schema allows it, `003_bookings.sql:8-9, 24`; the store sorts such rows last; the booking page has the text `bookings.no_day` for it).
- Result: the list has no "no date" group: the row gets a day head for the year 1 (`data-day="0001-01-01"`, a date label of that day) at the end of the list, and in the future ordering of `BookingsPage.Rows` it counts as the oldest day.
- Severity medium, sure (code path), the exact label not looked at.

### AB-4 The expected balance leaves out pending rows dated before today
- `src/Finance/Bookings/BookingStore.cs:125-126` (`ahead`: `day >= $18 and (status = 'pending' or day > $18)`), `src/Finance/Logic/BookingsRead.cs:143-166`.
- State: a pending card payment dated yesterday (the usual case of a pre-authorisation), or a pending row without a day.
- Result: the row is in the "past" part of the list, so it is not among the rows `Moves` adds; the booked balance of today does not hold it either (DayEnds sums `status = 'booked'`). Every "voraussichtlich" balance of the fold is too high by these rows. ARCHITECTURE 14.4 counts every pending row as future, and the forecast does (`BookingStore.ComingAsync`: every pending row whatever its day), so Buchungen and the forecast disagree.
- Severity medium, likely.

## Low

### AB-5 Deleting a booking by hand that is one leg of a transfer leaves the other leg linked to nothing
- `src/Finance/Logic/BookingsWrite.cs:27-47` (`DeleteAsync`).
- State: a manual booking paired with a booking of another account (`transfer_id` shared), deleted singly or in bulk.
- Result: the partner keeps its `transfer_id` and `is_transfer` (there is no foreign key; a refund link is set null by its key). It stays out of the sums, and transfer detection never pairs it again (it only looks at `transfer_id is null`), so deleting a wrong manual leg and booking it again does not restore the pair. The import rollback handles exactly this case (`Imports/ImportStore.cs:376-385`); the person's delete does not.
- Severity low, sure.

### AB-6 Saving the account form clears "counts as"
- `src/Finance/Pages/Accounts/AccountPages.cs:34-35` (`AccountForm.Read` always passes `CountsAsId: null`), `src/Finance/Accounts/AccountStore.cs:86` (`counts_as_id = $6`).
- State: an account whose `counts_as_id` is set (by 0.x or a restore; `Wealth/WealthSources.cs:17` reads it), then any edit, even of the name.
- Result: the link is gone and the account counts toward the net worth a second time. The form has no field for it, so it cannot be set again either. `UpdateAccount.Validate` only refuses an account that counts as itself; a ring of two is not refused.
- Severity low, sure.

### AB-7 Bulk "Kategorie": saving without choosing removes the category of every chosen row
- `src/Finance/Pages/Bookings/BookingsBulkPage.cs:62, 100-102`; `src/Finance/Logic/BookingOrder.cs:21-23`.
- State: up to 500 rows chosen, action "Kategorie", "Speichern" pressed with the select untouched (its start value is "" = `picker.none`).
- Result: `category_id` and `category_source` become null on all of them, the person's own manual categories included; the answer only says "n geändert". Nothing asks first, nothing takes it back.
- Severity low, sure (whether "none" as the start value is wanted: unsure).

### AB-8 The balance of a day ignores the list's filters and other currencies without saying so
- `src/Finance/Logic/BookingsRead.cs:110-118`, `src/Finance/Logic/DayEnds.cs:18, 53-79`.
- State (a): the list without an account in the path but narrowed (several accounts through `accountIds`, a category, a search). Result: the head of each past day still shows the balance of all shown accounts, beside rows of a few.
- State (b): shown accounts in two currencies. Result: the head shows the sum of the accounts in the most frequent currency; `Complete` only tells whether those accounts have a figure, so the accounts in the other currency are left out without the "incomplete" mark (14.4: "with several currencies and no rates it shows none").
- Severity low, sure for the code, intent unsure.

### AB-9 Amounts written as raw decimal text
- `src/Finance/Pages/Bookings/BookingLinkPages.cs:73` (`booking.split_total` gets `b.Amount`, the invariant JSON text), `src/Finance/Pages/Bookings/BookingPage.cs:91` ("Erstattet durch": `x.Amount`).
- Result: "Die Zeilen ergeben zusammen -45.9 €" above fields that show and expect "45,90"; the refund line likewise. Every other amount goes through `MoneyText` or `FormAmount.Show`.
- Severity low, sure.

### AB-10 An id that was replaced or deleted answers "not found"; the resolver is never called
- `src/Finance/Bookings/BookingStore.cs:290-303` (`ResolveAsync`: "never an empty 404 for an id that once was", ARCHITECTURE 3.2) has no caller in `src/` (tests only); `src/Finance/Service/BookingServices.cs:120-121` returns `Error.NotFound()`.
- State: an open tab or a link to a pending row that the bank's booked row replaced.
- Result: a plain 404 instead of the booking that replaced it.
- Severity low, sure.

### AB-11 More than 50 ids, or one bad id, in `categoryIds` / `accountIds` gives 404
- `src/Finance/Pages/Bookings/BookingsAddress.cs:19` (`v.Split(',', 50)`: the 50th piece is the whole rest; a piece that is no id becomes `Guid.Empty` and stays in the array), `src/Finance/Logic/BookingsRead.cs:92-93`.
- Result: the count of owned rows never matches, so the page is "not found" instead of a cut or a cleaned list. Reached by a link of the analysis with many categories or accounts.
- Severity low, sure (how often such links occur: unsure).

### AB-12 Two services trust the page for what they should check themselves
- `CreateBooking` (`src/Finance/Service/BookingServices.cs:48-57`, `BookingStore.cs:239-258`): the currency of a booking by hand is any valid code, not the account's. Only `BookingNewPage` calls it and takes the account's currency, so nothing is wrong today; a second caller could put USD rows on a EUR account, which every balance (`(account_id, currency) in scope`) silently leaves out.
- `UpdateBooking` (`:62-73`): a missing `Note` becomes "" and a missing `IsIgnored` becomes false, so a caller that sends one field erases the other. The page always sends both.
- Severity low, sure.

### AB-13 Phone and script faults around the fold
- `src/Finance/Assets/app.css:39, 41`: `.bk-future-end` is `display: none` below 600 px, so on a phone the fold's summary shows neither "bis {Monat}" nor the expected balance that PAGES.md puts there.
- `src/Finance/Pages/Bookings/AccountBookingsPage.js` still scrolls to `#today` when a `.day.future` exists; the future days inside the closed fold match that selector, so on an account's list the fold is scrolled out of sight on load, while `BookingsPage.js` (comment only) says no scroll is needed. Konten links to `/accounts/{id}#today` (`Components/GroupCard.cs:67, 105`), which does the same without script.
- `src/Finance/Assets/app.css:108` hides the check box of an expected row; in the dense table (from 1100 px, `:51`) such a row of today then starts one check box further left than the bookings around it while rows are being chosen.
- Severity low; the first sure, the other two likely (not looked at in a browser).

### AB-14 A dialog of a booking closes to `/bookings`, whatever list it was opened from
- `src/Finance/Pages/Bookings/BookingPage.cs:98-100`, `BookingFormPages.cs:41` (after a new booking), `BookingPage.cs:136` (after a delete).
- State: a booking opened from an account's list, a filtered list or a page behind a cursor.
- Result: "Schließen" leads to the unfiltered first page. Whether the base's dialog goes back in history with script was not checked.
- Severity low, unsure.

### AB-15 Dead code
- No caller in `src/` or `tests/`: `BookingStore.RelatedAsync` (the same three statements live in `ReadBooking`), `BookingStore.AheadAsync` with `AheadLimit`'s "Truncated" contract, `BookingStore.ListAsync`, `BookingStore.AddManualAsync`, `AccountStore.ScopeAsync`, `AccountGroupStore.ListAsync`.
- Callers in tests only: `BookingStore.ResolveAsync` (see AB-10), `SplitStore.SetAsync` and `SplitStore.LinesAsync`, `AccountTotals` (its own comment says no page asks for it), the request records `BookingUpdateRequest`, `LinesRequest`, `NoteRequest`, `CollectionsRequest`, `TransferMarkRequest`, `RefundOfRequest` in `Data/BookingData.cs`.
- Severity low, sure (grep over `src` and `tests`).

### AB-16 Duplicated logic
- "The locks of the accounts these bookings are on, in the order of their ids" is written six times: `AccountLock.TakeForBookingsAsync` (two overloads), `CollectionsLogic.TakeLocksAsync`, `BookingCategories.LockAccountsAsync`, and inline in `BookingsWrite.DeleteAsync` and `BookingsWrite.SetNotesAsync`.
- The default group is made in `AccountGroupStore.DefaultAsync` and in `AccountsWrite.DefaultGroupAsync` (same statement).
- The "Parent › child" category options are built in `BookingsFilterDialog`, `BookingsBulkPage` and `BookingSplitPage`; the older-rows cursor condition stands in `BookingStore.ListAsync` and again as `BookingsRead.CursorOlder`.
- `AccountsPage.Post` ("fold") runs the whole `ReadAccounts` batch (eight statements) only to read the folded set.
- Severity low, sure.

## Verification

Read only, nothing run (no build, test or browser). CONFIRMED means the path was traced in the code from the input to the result.

- AB-1 CONFIRMED. `BookingsRead.LoadAsync` keeps `AheadRows = 40` merged rows (whole days), `Newer` is null on the first page (`afterId is null`), so `BookingsPage.Define` hands the fold no "later" link, and `BookingsFuture` writes the count, "bis {month}" and the expected balance of the kept rows only. Beyond the known open low of `docs/STATE.md` ("shows the nearest 40 rows, no year-by-year loading") the review adds two things: the summary states the cut as if it were the whole future, and PAGES.md:77 / ARCHITECTURE 14.4 (horizon) still promise loading on. Test: seed 12 monthly contracts, GET `/bookings`; expect a link to later days in the fold or a summary that says it is cut; today the fold has about 40 rows, no `day-later` link, and "bis" names the month of the last kept row.
- AB-2 CONFIRMED. Every "today" is `time.GetLocalNow()` of `TimeProvider.System`; neither `Dockerfile` nor `docker-compose.yml` sets a zone, and Finance never asks the base's `Zones` (the person's zone). Test: clock at 22:30 UTC on 1 June (00:30 on 2 June in Berlin), POST a booking by hand dated 2 June; it is refused with `booking.future`.
- AB-3 CONFIRMED. `BRow.Day` gives `DateOnly.MinValue`, `BookingRows.List` sets no `Undated`, so `DayList.WriteDay` writes a dated group `data-day="0001-01-01"` instead of the `undated` group with `day.none`. Test: a booking with `booking_day` and `value_day` null (by SQL), GET `/bookings`; the page holds `data-day="0001-01-01"` and no `data-day="none"`.
- AB-4 CONFIRMED. The `ahead` part needs `day >= today`, the `past` part takes every row before today whatever its status, `DayEnds` sums `status = 'booked'` only, and `Moves` adds only the kept ahead rows; a pending row dated before today (or without a day) is in neither. ARCHITECTURE 14.4 names every pending row as future and `ComingAsync` takes them all. Test: a measured balance of 100 today, one pending row of -30 dated yesterday, one contract payment of -10 tomorrow; the expected balance of tomorrow reads 90, the forecast starts from 60.
- AB-5 CONFIRMED. `BookingsWrite.DeleteAsync` deletes and remembers the ids, nothing else; `transfer_id` has no foreign key and no trigger, and `TransferCandidates` only looks at `transfer_id is null`. Test: pair a manual booking with a booking of another account, DELETE the manual one; the other row still has `transfer_id` and `is_transfer = true`.
- AB-6 CONFIRMED. `AccountForm.Read` passes `CountsAsId: null`, `AccountStore.UpdateAsync` writes `counts_as_id = $6` without a condition. Test: set `counts_as_id` by SQL, POST `/accounts/{id}/edit` with only the name changed; the column is null afterwards. (The ring of two: `Validate` refuses only the account itself; true, but no page can send the field.)
- AB-7 CONFIRMED. The select starts at `""`, `Guid.TryParse` fails, `BulkChange(ids, "category", null, null)` passes `BulkOrder.Validate` (no category needed) and `BookingOrder.BulkAsync` sets `category_id` and `category_source` to null. Test: two rows with a manual category, POST `/bookings/bulk` with `do=category`, `confirm=1`, the ids and `category=`; both rows have no category.
- AB-8 CONFIRMED. `DayEnds.AddTo` gets only the person, the account of the path and one currency, never the filter, and `EndOfDay` writes the figure on every past day; the scope is `is_active and currency = $3`, so `Complete` says nothing about accounts in another currency. Tests: (a) two accounts with balances, GET `/bookings?accountIds=<one>`; the day head shows the sum of both. (b) one EUR and one USD account, each with a balance; the head shows the EUR figure without the incomplete mark.
- AB-9 CONFIRMED, with one correction: the text is the stored decimal in invariant form ("-45.90" or "-45.9", depending on the stored scale), in both places a point and no `MoneyText`. Test: a booking of -45.90, GET `/bookings/{id}/split`; the notice holds "-45.90", not "45,90".
- AB-10 CONFIRMED. `BookingStore.ResolveAsync` is called only in `tests/Finance.Tests/BankSyncTests.cs`; `ReadBooking` answers `Error.NotFound()` when neither the own nor the shared row exists. Test: a pending row that a booked row replaced (`booking_successors.new_id` set), GET `/bookings/{old id}`; 404 instead of the new booking.
- AB-11 CONFIRMED. `Split(',', 50)` leaves the rest in the 50th piece, a piece that is no id becomes `Guid.Empty`, `BookingsQuery.Check` does not look at the ids, and the count of owned rows then differs. Test: GET `/bookings?categoryIds=<own id>,x`, or 51 own ids; 404. (That one unknown id answers "not found" may be wanted, DATA-03; the 51st id is the fault.)
- AB-12 CONFIRMED as a latent fault (no wrong result through the pages today). `BookingRequest.Check`, `SharedWrites.BookAsync` and `AddManualInAsync` never compare the currency with the account's; `UpdateBooking.Run` writes `Note ?? ""` and `IsIgnored ?? false`. Both services have one caller each (`BookingNewPage`, `BookingPage`), which send the right values. Test at the service: `CreateBooking` with "USD" on a manual EUR account is accepted; `UpdateBooking` with only `IsIgnored = true` empties the note.
- AB-13 first point CONFIRMED, the other two UNSURE. `.bk-future-end` is `display: none` and becomes `flex` only from 600 px (app.css), so at 375 px the summary has neither "bis" nor the balance. The scroll of `AccountBookingsPage.js` does run when a `.day.future` exists (the days inside the closed fold carry that class), but whether the fold leaves the view and whether the hidden check box shifts a dense row can only be settled in a browser.
- AB-14 CONFIRMED. The rows of the list link to `/bookings/{id}` without `data-dialog`, so the booking is a page of its own and `DialogHost.js` closes in place only inside a dialog it opened itself; the close link, the redirect after a new booking and after a delete are the fixed `/bookings`. Test: GET `/bookings/{id}` reached from `/accounts/{account}`; the close link's `href` is `/bookings`.
- AB-15 CONFIRMED by grep over `src` and `tests`, with one correction: `BookingStore.AheadAsync` has no caller, but the constant `AheadLimit` is used (`PlanServices`, `ComingAsync`).
- AB-16 CONFIRMED on the points looked at: the default group statement stands in `AccountGroupStore.DefaultAsync` and `AccountsWrite.DefaultGroupAsync`, the account locks are taken inline in `BookingsWrite.DeleteAsync` and `SetNotesAsync` beside the helpers, and `AccountsPage.Post` ("fold") runs `ReadAccounts` for the folded set. The three category option lists and the count of eight statements were not compared line by line.

No NEW finding.
