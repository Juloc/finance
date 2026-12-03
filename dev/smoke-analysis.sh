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
rent=$(contract_make "Miete Beispiel" 400 "$(ahead 5)" "$account")
budget_make Essen 45 monthly "$food" >/dev/null

read_all() {
  analysis=$(api GET '/api/analysis?period=month')
  forecast=$(page "/forecast/h%3D30" | dev/pages.py forecast)
  scenario=$(page "/forecast/$(python3 -c "import urllib.parse,sys; print(urllib.parse.quote('h=30&skip=$rent', safe=''))")" | dev/pages.py forecast)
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
# the line of the plan has the rent in it and the budget's share: the end figure is below the balance of 1000 less the rent, and without the rent it is above it
end() { cut -f2 <<<"$1" | head -1; }
check "the plan after the rent is below 600" true "$(python3 -c "print(str(float('$(end "$forecast")') <= 600).lower())")"
check "without the rent it is above that" true "$(python3 -c "print(str(float('$(end "$scenario")') > float('$(end "$forecast")')).lower())")"
check "the plain forecast is unchanged afterwards" "$(end "$forecast")" "$(end "$(page '/forecast/h%3D30' | dev/pages.py forecast)")"
check "the first day with a move lists a move" 0 "$(page '/forecast/h%3D30' | dev/pages.py forecast | tail -n +2 | grep -c . | python3 -c "print(0 if int(input()) > 0 else 1)")"
check "the move of the rent's day names its contract" "$rent" "$(page "/forecast/$(python3 -c "import urllib.parse; print(urllib.parse.quote('h=30&day=$(ahead 5)', safe=''))")" | dev/pages.py forecast | awk -F'\t' '$1 == "contracts" {print $2}')"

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
check "the forecast" "$(sha256sum <<<"$first_forecast" | cut -c1-12)" "$(sha256sum <<<"$forecast" | cut -c1-12)"

if [ -n "${HOLD:-}" ]; then
  echo "== HOLD: more invented history for looking at the pages (five months, a dollar account without a rate)"
  groceries=$(api GET /api/categories | jq -r '.items[] | select(.key == "food.groceries") | .id')
  for m in 1 2 3 4 5; do
    spend "$(date -d "-$m month" +%F)" "-$((60 + m * 7))" "$groceries" "Markt Beispiel"
    spend "$(date -d "-$m month -3 days" +%F)" "-$((20 + m * 3))" "$leisure" "Kino Beispiel"
    api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(date -d "-$m month -1 days" +%F)" '{accountId: $a, day: $d, amount: 500, currency: "EUR", counterparty: "Gehalt Beispiel"}')" >/dev/null
  done
  usd=$(api POST /api/accounts '{"name": "Dollar", "kind": "current", "currency": "USD"}' | jq -r .id)
  api POST /api/bookings "$(jq -n --arg a "$usd" --arg d "$(date +%F)" '{accountId: $a, day: $d, amount: -30, currency: "USD", counterparty: "Shop Beispiel"}')" >/dev/null
  contract_make "Gehalt Beispiel" 500 "$(ahead 12)" "$account" income >/dev/null
  # phase E's dialogs need something to open: a loan with a plan, a depot with two trades, a bank debit that looks like a purchase (a proposal)
  api POST /api/loans "$(jq -n --arg d "$(ago 60)" --arg f "$(ago 30)" '{name: "Kredit Beispiel", kind: "installment", currency: "EUR", amount: 5000, asOf: $d, interestRate: 6, payment: 200, cycle: "monthly", firstPaymentOn: $f}')" >/dev/null
  depot=$(api POST /api/accounts '{"name": "Depot Beispiel", "kind": "depot", "currency": "EUR"}' | jq -r .id)
  for n in 40 20; do api POST "/api/depots/$depot/trades" "$(jq -n --arg d "$(ago $n)" '{type: "buy", day: $d, quantity: 10, amount: 1000, fees: 0, currency: "EUR", isin: "XS0000000017", name: "Beispiel-ETF"}')" >/dev/null; done
  api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(ago 9)" '{accountId: $a, day: $d, amount: -500, currency: "EUR", counterparty: "Wertpapierabrechnung Beispiel", purpose: "Kauf ISIN XS0000000017 Ausfuehrung"}')" >/dev/null
  echo "holding the stack at $base (the throwaway sign-in is in $work/login: password, then the secret of the one-time code) until the file $work/release is made"
  while [ ! -e "$work/release" ]; do sleep 2; done
fi
echo "== done: $fails claim(s) failed; removing the stack"
exit "$fails"
