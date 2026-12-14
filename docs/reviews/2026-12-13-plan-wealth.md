# Review 2026-12-13: Planung and Vermögen (without the depot)

Scope (read, nothing run): `src/Finance/Budgets/`, `Contracts/`, `Expected/`, `Forecast/`, `Loans/`, `Rates/`, `Wealth/`, `Service/PlanServices.cs`, `AssetServices.cs`, `LoanServices.cs`, `WealthServices.cs`, `Pages/Plan/`, `Pages/Wealth/` (no Depot), `Pages/FormAmount.cs`, the migrations 018 to 022 for the keys; for the extra pattern every page class with a `Post` under `src/Finance/Pages/` (88 classes, by script and then by hand for each hit).

Not checked: nothing was built, started or looked at in a browser, so every finding is from reading the code. `Shares/SharedPlanning.cs`, the depot, the start page's shared forecast snapshot and the savings-goal store are outside this area.

Overall: ownership is clean. Every statement in the area names the owner, scope ids and linked rows are checked before a write and held by composite keys, the only owner-less table is `fx_rates` (by design), the one outbound call goes through the guarded fetch with a bounded body, and no SQL is built from input (the interpolated table and column names are constants). No high finding. The findings are wrong behaviour in forms and two calculation gaps.

## Findings

### PW-1: saving a loan's form removes its link to the contract (medium, sure)
`Pages/Wealth/LoanPages.cs:51` (`LoanForm.Read` passes `null` for `ContractId`) with `Loans/LoanStore.cs:145` (`UpdateAsync` writes `contract_id = $6`).
State: a loan whose contract was made with "Vertrag aus der Rate anlegen". The person opens the loan and presses Save (any change, or none). Result: `contract_id` becomes null. The loan page then offers "make contract" again and no longer links to the contract; a second press makes a second contract for the same payment, which the expected future and the forecast count twice. The same form also always sends `Fees = null` (stored as 0), `IsActive = true` and `Interval = 1`; today no other page sets those, so only the contract link is lost in practice.

### PW-2: carry-over "ab diesem Zeitraum" never carries anything (medium, likely)
`Budgets/BudgetCarryOver.cs:38`, used by `Budgets/BudgetStore.cs:238`.
`ActiveFrom("this_period", …)` returns the start of the period that holds the day asked for (`reference` is today), every time it is asked. So the carry always starts "now", `PriorPeriods` is always empty and `CarriedIn` is 0 in every later period too: the option behaves exactly like "off", for ever. The form offers it (`Pages/Plan/BudgetPages.cs`, `BudgetCarryOver.Starts`) and PAGES.md promises "ab dieser Periode". The tests only assert 0 for the period the budget was made in (`BudgetTests.cs:146`, `BudgetApiTests.cs:211`), never the period after. Likely fix direction: store the period's start when the choice is saved (as `from_date` does), not recompute it per read. "Likely" and not "sure" only because the ported original was not read.

### PW-3: percent, rate and number fields are read with the money rule for three digits (medium, sure)
`Pages/Wealth/LoanPages.cs:52` (interest rate), `Pages/Wealth/AssetPages.cs:59` (number facts), `:63` (share percent), `:231` (allocation percent of a loan). All call `FormAmount.Read(text, "XXX", …)`; `Money.Digits("XXX")` is 2, so a single separator followed by exactly three digits is read as grouping (`Pages/FormAmount.cs:16`).
- Interest rate "3,125" or "0,875" becomes 3125 or 875 and is refused as out of range: a rate with three decimals cannot be entered at all.
- Share "33,333" becomes 33333 and is refused.
- A number fact is not range-checked, so it is stored wrong without a word: weight "31,103" g is saved as 31103, area "85,125" as 85125.
- The fields show stored values with a point and all their digits (`l.Rate`, `a.SharePercent` are `MoneyJson.Text`), so a value with three decimals that got in another way comes back as a wrong field on a save that did not touch it.
These fields are quantities, not money: they need `ThreeDigitTail.Decimal`.

### PW-4: the one-off payment form loses the whole scenario after a wrong field (low, likely)
`Pages/Plan/ForecastChoosePages.cs:104-141` (`ForecastOncePage`).
The scenario travels in the hidden field `q`, which `Define` fills from `_address`, and `_address` is set only by `Load` from the query `?q=`. The form posts to `/forecast/choose/once` without a query. On a wrong day or amount `Post` answers `PageResult.From(error)`, the base loads the page again (no `q` in the address), and the form is shown with an empty `q`. The second, correct submit redirects to a forecast that has lost the horizon, the chosen accounts, the skipped contracts and the earlier one-off payments. Same family as the extra pattern below (state that only `Load` has). Also: the amount is read with the digits of EUR whatever the report currency is (line 121).

### PW-5: a loan's contract is expected for ever after the plan's payoff (low, likely)
`Loans/LoanService.cs:18`.
The contract made from a loan takes `EndsOn` from the loan's `ends_on` ("what the lender says", optional) and not from the schedule's `PayoffOn`. With no lender date the contract never ends, so the expected future and the forecast keep subtracting the payment after the day the schedule itself says the debt is 0. A new figure (special repayment) moves the payoff but never the contract.

### PW-6: money written as raw server text or with fixed English format (low, sure)
- `Pages/Plan/ContractPages.cs:86-87`: the fixed-cost strip shows `s.PerMonth + " " + sign`, i.e. "1234.56 €" with a point and no grouping, in a German page.
- `Pages/Plan/ContractPages.cs:140` and `Pages/Plan/ContractFormPages.cs:158`: the price change "from … to …" the same way ("9.99 €").
- `Pages/Plan/ForecastPage.cs:71`: `Fmt` formats with the invariant culture, so lowest and end figures read "1,234.56 €" in German while every other figure of the page uses `PlanText.Money` ("1.234,56 €").

### PW-7: the contract dialog is one flat form of 22 fields (low, sure)
`Pages/Plan/ContractFormPages.cs:15-50`.
PAGES.md ("The contract's dialog in three groups: Allgemein, Laufzeit und Kündigung, Zahlungen") and the page's own comment ("the form in its groups") promise groups; `ContractForm.Fields` returns one list of 22 controls with the cancellation dates, customer number, contact and note all open. On a phone that is a very long dialog before the payments and the foot. The budget form likewise always shows `lengthDays`, `carryStart` and `carryFrom`, which PAGES.md shows only "when on".

### PW-8: dates without a range check end in an unhandled exception (low, sure)
- `Loans/LoanInput.cs:60-78`: `firstPaymentOn` and `endsOn` are taken as typed, and a figure's `asOf` has no lower bound. `Amortization.Build` (`Loans/Amortization.cs:35-47`) then calls `ContractCycle.Occurrence`, whose `AddMonths`/`AddYears`/`AddDays` throw `ArgumentOutOfRangeException` for a first payment near the year 9999 (second payment overflows) or near the year 1. The person gets a 500 instead of a field error. Every other day of the plan goes through `PlanDates.Check`.
- `Service/WealthServices.cs:93` (`ReadRates`, an AI tool): `On` is unchecked and `RateStore.LoadAsync` does `from.AddDays(-14)`; a day in the first two weeks of the year 1 throws.
- `Contracts/ContractInput.cs`: `minTermEndsOn`, `cancelSentOn`, `cancelConfirmedOn` are also unchecked; no crash was found for them, only inconsistency.

### PW-9: "first negative day" is decided on the unrounded figure (low, likely)
`Forecast/ForecastSeries.cs:62` (`series.FirstOrDefault(p => p.Plan < 0)`), shown by `Forecast/ForecastService.cs:203`.
A budget's rest is spread as `amount / days` per day; the shares do not add back to the amount exactly (100 / 3). A balance that ends at exactly 0 can be −0.0000…1 inside, so the page warns "goes below zero" with an amount that is shown as 0,00. The lowest point has the same source. Compare after rounding to the currency's minor unit.

### PW-10: a pending booking without a day can count beside its contract's expected payment (low, unsure)
`Expected/ExpectedStore.cs:44` reads a contract's payments with `day >= $2`, so a linked booking whose `day` is null never meets an occurrence; `Forecast/ForecastService.cs:66-75` and `:156` do take pending rows with a null day (counted on today). If the bank delivers pending rows without a day, the forecast has the pending row and the contract's row for the same payment. Unsure because it depends on whether such rows exist in practice.

### PW-11: silent defaults and an error with no place to show (low, likely / unsure)
- `Pages/Plan/ContractFormPages.cs:58` and `:61`: a notice period or an interval that is no whole number is read as "none" and as 1, without a wrong-field message (the comment above says "text that is no number is a wrong field, never a missing one"). Likely.
- `Pages/Plan/BudgetPages.cs:286-300` with `Budgets/BudgetInput.cs:14-19`: the scope page offers up to 500 check boxes, the service allows 50 of a kind and names the field `categories`/`accounts`/…, while the form's only field is `ids`; the form comes back with no visible reason. Unsure (not run).
- `Forecast/ForecastService.cs:66-75`: the coming rows are cut at `BookingStore.AheadLimit` (2000) with no assumption line, so a forecast over more rows is short without saying so. Likely, far from normal use.

### PW-12: dead code and duplicated logic (low, sure)
- `Contracts/ContractStore.cs:194` `CountOwnedAsync`: no caller. `:495` `MonthlyFixedCostsAsync`: only tests call it (kept for a later milestone, and it runs the three per-contract subqueries of `Columns` for one sum).
- `Contracts/ContractStore.cs:355-374`: `AddDetection` and `FindAsync` hold the same three statements twice (batch and transaction form).
- `Forecast/ForecastService.cs:165-172` `ReportOf` repeats `Rates/ReportCurrency.cs` `DerivedAsync` line for line.
- `Loans/LoanStore.cs:133` `PlanOf` repeats `LoanStore.Raw.Plan` (`:39`).
- `Budgets/BudgetStore.cs:546`: `periods.Count < 400` can never decide (the window is at most 12).
- `Pages/Plan/BudgetPages.cs:267-268`: `BudgetScopePage._id` and `_kind` are set in both `Load` and `Post`; harmless, see the pattern below.

## Extra pattern: a Post that reads what only Load sets

The base makes a fresh page object for a POST and calls `Post` without `Load` (`base/src/Base.Ui/PageHost.cs:384-391`); `Load` runs afterwards only for `ShowAgain`, and not at all for `Render`. All 88 page classes with a `Post` under `src/Finance/Pages/` were checked for fields that `Load` assigns and `Post` reads without assigning them first (also through helper methods). All fields in the tree are underscore-named, which the check relied on.

### POST-1: BankTanPage reads `_id` (known; confirmed)
`Pages/Banks/BankFinTsPages.cs:96-110`. `_id` is set in `Load` only; `Post` uses it for poll, cancel, submit and the redirect address, so it is `Guid.Empty` there. Listed for completeness, already known.

### POST-2: RulesPage reads `_showOff` (low, sure)
`Pages/Ordnen/RulePages.cs:49` (set in `Load` from `?off`), `:65` (read in `Post`). After switching a rule on or off the page always redirects to `/rules`, never back to `/rules?off=1`: a person working through the switched-off rules is thrown out of that view after every press. The `do=toggle` form would have to carry the flag, or `Post` read the query itself.

### Related, same cause (state a later render needs is missing)
- **POST-3 (= PW-4)** `Pages/Plan/ForecastChoosePages.cs` `ForecastOncePage`: `Load` gets `q` from a query the POST address does not have.
- **POST-4 (low, unsure)** `Pages/Bookings/BookingsBulkPage.cs:69`: when a confirmed "category" or "collection" bulk change comes back with wrong fields, `_step = Ask` and `PageResult.From` show the question again, but `_choices` is only read on the unconfirmed path (`:49-54`) and `Load` is empty. The select then holds only "none", or the page says there are no collections. Unsure whether the service ever answers these two actions with field errors.
- **POST-5 (low, unsure)** `Pages/Ordnen/CategoryPages.cs:219-229`: on `category.in_use` `Post` renders without `Load` and sets `_category` only if its own re-read succeeds; if that read fails, `Define` dereferences null (`:241`). Needs a failing read right after a successful one, so unlikely.

No other hit: every other `Post` takes its id from the route (`c.RouteGuid`), re-reads what it needs, or assigns the fields itself before use (`BudgetScopePage`, `ContractMergePage`, `BookingsBulkPage`, `BankCallbackPage`, `RulePreviewPage`).

## Verification

Read only, nothing run. The framework claim holds: `base/src/Base.Ui/PageHost.cs:388-391` makes a fresh page and calls `Post` with no `Load`; `Load` runs afterwards only for `ShowAgain` (`:453`), never for `Show` (`:448`); `PageResult.From` is `ShowAgain` when the error has fields (`Forms.cs:261`).

- **PW-1: CONFIRMED.** `LoanForm.Read` always passes `null` as `ContractId`, `LoanInput.Fields` copies it (`LoanInput.cs:77`), `UpdateLoan.Run` hands it on unchanged (`LoanServices.cs:74`) and `UpdateAsync` writes `contract_id = $6`; nothing re-reads the old link. Test: create a loan with a plan, call make-contract, POST the loan's edit form unchanged, read the loan: `ContractId` is expected to be the contract, is null; a second make-contract succeeds instead of `loan.has_contract`.
- **PW-2: CONFIRMED.** `FrameOf` passes `at` as `reference`, so `ActiveFrom("this_period")` is `cycle.Current(at).Start`, which is never before `current.Start`; `PriorPeriods` returns empty at its first line. No place stores a start for this choice (`this_period` occurs only in `BudgetCarryOver.cs`; `BudgetInput.cs:43` only checks the word). Test: monthly budget 300, carry `full`, start `this_period`, no spend; status on a day one period later: `carriedIn` expected 300, is 0.
- **PW-3: CONFIRMED.** `Money.Digits("XXX")` falls to the default 2 (`Money.cs:49`), so the tail rule is `Grouping`; in `ImportNumber.cs:105` one separator, a three-digit tail and a lead of 1 to 3 digits (also "0") are joined. Test: `FormAmount.Read("0,875", "XXX", …)` expected 0.875, is 875; loan form with rate "3,125" is refused `interestRate` out of range; asset form with number fact "31,103" stores 31103. The same holds with a point ("3.125"), which is how the field shows a stored value.
- **PW-4 / POST-3: CONFIRMED.** `Post` answers `From(error with fields)`, the host runs `Load`, which reads `c.Query("q")` of an address without a query; `HiddenField` takes its value from the page only, never from the posted form (`Components.cs:161-167`). Test: POST `/forecast/choose/once` with a filled `q` and an empty `day`: the answer's hidden `q` is expected to be the posted segment, is the empty address's.
- **PW-5: CONFIRMED** (by reading). `LoanService.cs:18` passes `raw.Fields.EndsOn` as the contract's end; the schedule's payoff is not used. Test: loan with a plan and no `endsOn`, make-contract: the contract's `EndsOn` is null though the schedule has a `PayoffOn`.
- **PW-6: CONFIRMED** (by reading). `ContractPages.cs:86-87` joins the server text `PerMonth` with the sign; `ForecastPage.cs:71` formats with the invariant culture. The two "from … to …" places were not opened.
- **PW-7: UNSURE.** Not traced; a grep for a group component in `ContractFormPages.cs` finds none, which fits the claim.
- **PW-8: UNSURE.** Confirmed that `LoanInput.Fields` has no date check for `firstPaymentOn`, `endsOn` (no `PlanDates` in the file); the throw inside `ContractCycle.Occurrence` was not traced.
- **PW-9: UNSURE.** The comparison is on the unrounded running sum as said; whether a visible wrong warning results needs a run.
- **PW-10: UNSURE.** `ExpectedStore.cs:50` has `day >= $2` as said (line 50, not 44); depends on data that was not looked at.
- **PW-11: CONFIRMED for the first bullet only** (`ContractFormPages.cs:58` and `:61`: `int.TryParse` failing gives null and 1, no wrong field; test: POST the contract form with `interval=abc`, it saves with interval 1). The other two bullets: UNSURE, not traced.
- **PW-12: CONFIRMED for the first bullet** (`ContractStore.CountOwnedAsync` has no caller, `MonthlyFixedCostsAsync` only `ContractApiTests.cs:332-333`). The other bullets were not opened.
- **POST-1: CONFIRMED.** `BankTanPage._id` is assigned only in `Load` (`:89`); `Post` uses it in all three branches and never reads the route. Test: POST a TAN to `/settings/banks/{id}/tan`: the service is called with `Guid.Empty`.
- **POST-2: CONFIRMED.** `_showOff` is assigned only in `Load`; in `Post` it is always false, so `:65` always redirects to `/rules`. Note: the only form that sends `do=toggle` is the button in `RuleEditPage` (`:195`), which posts to `/rules` without the flag. Test: POST `/rules?off=1` with `do=toggle`: redirect is expected to `/rules?off=1`, is `/rules`.
- **POST-4: CONFIRMED, narrower.** Only for "collection" and only with a post a browser does not send: `BulkOrder.Validate` fails `collectionId` as a field when it is missing or no id; `Post` sets `Ask` and returns `From`, `Load` is empty, `_choices` stays empty and `Define` shows "no collections". For "category" `Validate` has no field error that can be reached (ids are checked by the page first); `BookingOrder.BulkAsync` and `ChangeMembersAsync` were not read. Test: POST `do=collection`, `confirm=1`, one id, no `collectionId`, for a person with collections: the answer says there are none.
- **POST-5: UNSURE.** The code path is as described (`_category` stays null when the re-read fails, `Define` reads `_category.Id`), but it needs a read that fails right after a write that worked; no test without an injected fault.

Counts: 11 confirmed (PW-11, PW-12 and POST-4 only in part), 0 refuted, 5 unsure, 0 new.
