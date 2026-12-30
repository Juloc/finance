# Depot, rates, wealth, loans

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old section 15). Code: `src/Finance/Rates`, `Depot`, `Wealth`, `Assets`, `Loans`.

## Rates

- The European Central Bank's rates through a configurable address. Only a date range is asked for, never the currencies a person holds. The table has no gap and reaches back to the earliest booking or balance (at least 400 days, never before 1999).
- Without internet the app runs; foreign amounts are then missing and every total says so.

## Net worth

- One function adds (`NetWorth.Today`): accounts, loan accounts as a debt, depots (positions, or the entered figure of an empty depot, never both), things of value (newest valuation times the share) and loans without an account. A linked loan is counted once; a property's mortgage gives its equity, not a second debt.
- The history keeps what was measured on its day (today only) and computes other days backwards per source from booked balances; a source is absent before its first fact, never copied into the past. A day that cannot be converted or valued is unknown, never a smaller number.
- A valuation has the day it is true and the day it was learned, and never a new currency.

## Depot

- Trades are what the person says, snapshots what the bank reports; a position is computed from both: the bank is the truth of today and the trades explain the way there. A holding without a purchase is shown as such and is not an error. No trade may take a position below zero.
- The average cost is unknown, never 0 and never the price, once a purchase has no price.
- Purchases are proposed from the booking that paid them (ISIN or WKN in its text). A depot file (broker CSV or PDF) is read into trades; what was not taken is listed.
- Prices are fetched only for open positions, at most 50 securities a tick, every 12 hours. An index can be set beside a depot.

## Loans

- One concept: instalment loan, mortgage, private, other. A loan always has a figure; its payments come from the linked contract, never from reading bookings.
- The debt on a day: a linked loan account's balance counts, else the newest entered figure rolled forward by the plan. Interest is rounded each step, half away from zero.
- A payment is split into interest (a cost) and principal (saving) when the booking belongs to the loan's contract and fits a plan day; analysis, Start and the overview count the interest only (a setting can switch that off). Budgets, the forecast and taxes count the whole payment.

## Property

Contracts linked to a property give its cost and yield over the last 12 full months, from what was booked and what was entered. A figure that lacks what it needs is absent.
