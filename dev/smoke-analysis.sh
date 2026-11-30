#!/usr/bin/env bash
# Development only (ARCHITECTURE 16.8, step F3): the analysis, the forecast, the hints and the start page, against the app in Docker. Builds and starts this repository's stack
# under a project name of its own on a free local port, makes the first account with throwaway values and then, with invented data only: a current account with a balance,
# spending in two categories, a salary, a rent contract and a budget; reads the analysis of the month (and the list its figure opens, which must sum to it), the forecast
# (a hand sum, and the same with a scenario in the address), the hints and the start page (equal to the single functions), hides a hint and reads everything a second time:
# nothing may change. Nothing real is called (the rates and the price source are switched off by smoke_start). The stack is removed with its own volumes and image.
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
SMOKE_NAME=analysis
source dev/smoke-lib.sh
smoke_start

check() { if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi; }
ago() { date -d "-$1 days" +%F; }
ahead() { date -d "+$1 days" +%F; }

echo "== invented data: a balance, spending, a salary, a rent contract and a budget"
account=$(api POST /api/accounts '{"name": "Giro", "kind": "current", "currency": "EUR"}' | jq -r .id)
api POST "/api/accounts/$account/balances" "$(jq -n --arg d "$(date +%F)" '{amount: 1000, currency: "EUR", asOf: $d}')" >/dev/null
food=$(api GET /api/categories | jq -r '.items[] | select(.key == "food") | .id')
leisure=$(api GET /api/categories | jq -r '.items[] | select(.key == "leisure") | .id')
spend() { # day amount category counterparty
  id=$(api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$1" --argjson m "$2" --arg c "$4" '{accountId: $a, day: $d, amount: $m, currency: "EUR", counterparty: $c}')" | jq -r .id)
  api PUT "/api/bookings/$id/category" "$(jq -n --arg c "$3" '{categoryId: $c}')" >/dev/null
}
spend "$(date +%F)" -40 "$food" "Markt Beispiel"
spend "$(date +%F)" -25 "$leisure" "Kino Beispiel"
api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(date +%F)" '{accountId: $a, day: $d, amount: 500, currency: "EUR", counterparty: "Gehalt Beispiel"}')" >/dev/null
rent=$(api POST /api/contracts "$(jq -n --arg d "$(ahead 5)" --arg a "$account" '{name: "Miete Beispiel", amount: 400, currency: "EUR", cycle: "monthly", anchorOn: $d, accountId: $a}')" | jq -r .id)
api POST /api/budgets "$(jq -n --arg c "$food" '{name: "Essen", amount: 45, currency: "EUR", period: "monthly", carry: "off", categories: [{id: $c, includeChildren: true}]}')" >/dev/null

read_all() {
  analysis=$(api GET '/api/analysis?period=month')
  forecast=$(api GET "/api/forecast?to=$(ahead 20)")
  scenario=$(api GET "/api/forecast?to=$(ahead 20)&skip=$rent")
  hints=$(api GET /api/hints)
  start=$(api GET /api/start)
}

echo "== the analysis of the month"
read_all
check "spending 65, income 500" "65 500" "$(jq -r '"\(.figures.spending.amount) \(.figures.income.amount)"' <<<"$analysis")"
check "the savings rate" "0.87" "$(jq -r '.figures.savingsRate' <<<"$analysis")"
check "the list a figure opens sums to it" "-65" "$(api GET "/api/bookings?counted=1&direction=out&from=$(date +%Y-%m-01)&to=$(date +%F)&limit=100" | jq '[.items[].amount | tonumber] | add')"
check "food is the bigger row" "$food" "$(jq -r '.categories[0].id' <<<"$analysis")"

echo "== the forecast is a hand sum, and a scenario is only in the address"
# the fixed line has no budget in it: 1000 less one rent. The plan line also spreads what is left of the budget, so it is only below it
check "the fixed line after the rent" 600 "$(jq -r '.points[-1].fixed | tonumber | floor' <<<"$forecast")"
check "the plan is not above the fixed line" true "$(jq -r '.points[-1] | (.plan | tonumber) <= (.fixed | tonumber)' <<<"$forecast")"
check "without the rent" 1000 "$(jq -r '.points[-1].fixed | tonumber | floor' <<<"$scenario")"
check "the plain forecast is unchanged afterwards" "$(jq -r '.points[-1].plan' <<<"$forecast")" "$(api GET "/api/forecast?to=$(ahead 20)" | jq -r '.points[-1].plan')"
check "the move of the rent's day names its contract" "$rent" "$(api GET "/api/forecast/day?day=$(ahead 5)" | jq -r '.items[] | select(.source == "contract") | .refId')"

echo "== the hints and the start page"
check "the budget is a hint (near: 40 of 45)" hint.budget.near "$(jq -r '.items[] | select(.code | startswith("hint.budget")) | .code' <<<"$hints")"
check "the start page's spending is the analysis' own" "$(jq -r '.figures.spending.amount' <<<"$analysis")" "$(jq -r '.thisMonth.figures.spending.amount' <<<"$start")"
check "the start page's wealth is the wealth's own" "$(api GET /api/wealth | jq -r '.total.amount')" "$(jq -r '.wealth.today.total.amount' <<<"$start")"
key=$(jq -r '.items[0].key' <<<"$hints")
api POST /api/hints/dismiss "$(jq -n --arg k "$key" '{key: $k}')" >/dev/null
check "a hidden hint is gone" 0 "$(api GET /api/hints | jq --arg k "$key" '[.items[] | select(.key == $k)] | length')"

echo "== everything a second time: nothing changes (the hidden hint apart)"
first_analysis=$analysis; first_forecast=$forecast
read_all
check "the analysis" "$(jq -S -c . <<<"$first_analysis" | sha256sum | cut -c1-12)" "$(jq -S -c . <<<"$analysis" | sha256sum | cut -c1-12)"
check "the forecast" "$(jq -S -c . <<<"$first_forecast" | sha256sum | cut -c1-12)" "$(jq -S -c . <<<"$forecast" | sha256sum | cut -c1-12)"

echo "== done: $fails claim(s) failed; removing the stack"
exit "$fails"
