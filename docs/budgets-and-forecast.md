# Budgets, what is to come, forecast, Start

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old sections 14.3, 14.4, 14.17, 16). Code: `src/Finance/Budgets`, `Expected`, `Forecast`, `Free`, `Transfers`, `Hints`, `Tips`, `Worth`.

## Budgets

- A budget counts booked rows of `counted_rows` in its currency that match its scope: AND between kinds (category, account, merchant, collection), OR inside one; no scope means all spending. Other currencies are not counted and are named.
- Periods: weekly, two-weekly, monthly, quarterly, yearly, custom, pay cycle, or a project (once, no carry). A pay day of 31 falls on the month's last day.
- Carry-over is computed, never stored. What a period leaves is gone, carried (with a cap), or goes to a savings goal three days after the period closed, once per period and reversible. No money moves.
- Near from 80 %, over from 100 %. Budgets of different periods are never added up.

## What is to come (`Expected`)

One source for the list of Buchungen, the forecast and the budgets; nothing of it is stored except pending bookings. Rows: pending bookings, contracts, planned payments, card debits, budgets. A budget gives one row on the last day of its period, for what is left after the contracts inside its scope, so a contract and its budget are never counted twice. A booking that arrives makes its row disappear. The future runs up to 10 years.

## Planned transfers

- The app moves no money. A plan is between own accounts of one currency, after the salary, on a day of the month, weekly or once; fixed, a percentage or the rest, after what stays.
- "Contracts stay" keeps on the account what its contracts and planned payments take until the next salary.
- One calculation (`TransferOutlook`) feeds forecast, shortfalls, "Frei" and the page. A transfer adds up to zero over all accounts. A booked transfer between the two accounts settles a run; a pending one counts it meanwhile.

## Forecast

- Liquid accounts by default, in the person's choice. A budget's row is spread over the days left of its period.
- A band: the lower edge is the plan with budgets used up, the upper edge only the fixed payments. The person's recent behaviour can be added (median of the last blocks, one-offs left out); a budget or contract replaces what it covers.
- A late expense counts in both edges, a late income only in the upper one. A pending row older than 14 days is left out. What-if inputs live in the address, not in the database.

## "Free until payday"

Worked out from one forecast plan, so it counts as the forecast does: what lies on the accounts meant for spending, minus what goes off until the day before the next salary (or the end of the month, or a day the person chose), plus income before then. A salary that is due and missing never counts. Saving by a regular transfer to an account that does not count is not spending. Each line is rounded to the cent and the figure is their sum.

## Which account counts where

Per figure a column on the account (`in_free`, `in_forecast`, `in_spending`, `in_net_worth`, `in_sum`). `counted_rows` leaves out accounts not in spending; only the taxes read `all_counted_rows`.

## Start, hints, tips, "was it worth it"

- Start is a board the person arranges; its figures come from the same functions as their pages.
- Hints are computed when the page asks and are never a stored feed; hiding one is remembered.
- Savings tips come from the own bookings, with thresholds as constants in `TipRules`.
- "Was it worth it?" stores one answer for a booking; nothing else is stored.
