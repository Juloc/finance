#!/usr/bin/env bash
# Development only (ARCHITECTURE 15.9): the rates, the net worth, the depot and the loans against the app in Docker, with the fake provider of dev/fake-enable-banking
# beside it (it also serves the exchange-rate table; nothing real is called). Starts a throwaway stack of its own (dev/smoke-lib.sh), makes the first account with throwaway
# values, points the rate fetch at the fake, waits for the runner's first tick (a minute after the start), and checks the claims of each step below, each of them twice
# where a second run must change nothing. The stack is removed with its own volumes at the end.
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."

SMOKE_NAME=wealth
SMOKE_FILES="-f dev/docker-compose.fake-bank.yml"
SMOKE_SERVICES="  fake-bank:
    ports: !override
      - \"127.0.0.1:0:8090\""
source dev/smoke-lib.sh
smoke_start

# the first tick of the runner is a minute after the start: the fetch must point at the fake before it is switched on (both are off by default in development, and an empty address is the real provider)
api PUT /api/instance-settings/rates.base_url '{"value": "http://fake-bank:8090/fake/rates"}' >/dev/null
api PUT /api/instance-settings/depot.price_base_url '{"value": "http://fake-bank:8090/fake/prices"}' >/dev/null
api PUT /api/instance-settings/rates.enabled '{"value": true}' >/dev/null
api PUT /api/instance-settings/depot.price_source '{"value": "yahoo"}' >/dev/null
[ "$(api GET /api/instance-settings | jq -r '.settings["rates.base_url"]')" = "http://fake-bank:8090/fake/rates" ] && pass "the rate fetch points at the fake" || { fail "rates.base_url"; exit 1; }

echo "== accounts in two currencies, before any rate is there"
eur=$(api POST /api/accounts '{"name": "Giro Beispiel", "kind": "current", "currency": "EUR"}' | jq -r .id)
usd=$(api POST /api/accounts '{"name": "Dollar Beispiel", "kind": "current", "currency": "USD"}' | jq -r .id)
today=$(date +%F)
api POST "/api/accounts/$eur/balances" "{\"amount\": 100.00, \"currency\": \"EUR\", \"asOf\": \"$today\"}" >/dev/null
api POST "/api/accounts/$usd/balances" "{\"amount\": 110.00, \"currency\": \"USD\", \"asOf\": \"$today\"}" >/dev/null
totals=$(api GET '/api/accounts/totals?currency=EUR')
[ "$(jq -r '.total.complete' <<<"$totals")" = false ] && [ "$(jq -r '.total.missing.USD' <<<"$totals")" = 1 ] && pass "without a rate the sum says what it leaves out" || fail "totals without rates: $totals"

echo "== the runner fills the rate table from the fake"
for _ in $(seq 1 200); do [ "$(api GET /api/rates/status | jq -r .newest)" != null ] && break; sleep 1; done
status=$(api GET /api/rates/status)
[ "$(jq -r .newest <<<"$status")" != null ] && [ "$(jq -r .failing <<<"$status")" = false ] && pass "the table holds rates: $(jq -c '{oldest, newest}' <<<"$status")" || { fail "rates status: $status"; exit 1; }
totals=$(api GET '/api/accounts/totals?currency=EUR')
[ "$(jq -r '.total.complete' <<<"$totals")" = true ] && pass "with a rate the sum is complete: $(jq -r '.total.amount' <<<"$totals") EUR" || fail "totals with rates: $totals"
[ "$(api GET '/api/rates?currencies=USD,JPY' | jq -r '.items[0].found')" = true ] && pass "the fixings the app would use are shown" || fail "rates fixings"

ago() { date -d "$1 days ago" +%F; }
num() { jq -r "$1" <<<"$2"; }

echo "== assets, loans and the net worth (everything of invented data)"
loan_account=$(api POST /api/accounts '{"name": "Darlehenskonto Beispiel", "kind": "loan", "currency": "EUR"}' | jq -r .id)
api POST "/api/accounts/$loan_account/balances" "{\"amount\": 20000.00, \"currency\": \"EUR\", \"asOf\": \"$today\"}" >/dev/null
for d in 40 30 20 10 5; do api POST /api/bookings "{\"accountId\": \"$eur\", \"day\": \"$(ago $d)\", \"amount\": -$((d + 20)).50, \"currency\": \"EUR\", \"counterparty\": \"Markthalle Beispiel\"}" >/dev/null; done
flat=$(api POST /api/assets "{\"name\": \"Wohnung Beispiel\", \"kind\": \"real_estate\", \"currency\": \"EUR\", \"sharePercent\": 50, \"amount\": 300000, \"valuedOn\": \"$(ago 200)\", \"facts\": {\"areaM2\": 92.5, \"builtYear\": 1998, \"usage\": \"own\"}}" | jq -r .id)
api POST "/api/assets/$flat/valuations" "{\"amount\": 320000, \"valuedOn\": \"$(ago 20)\", \"method\": \"estimate\"}" >/dev/null
api POST /api/assets "{\"name\": \"Auto Beispiel\", \"kind\": \"vehicle\", \"currency\": \"EUR\", \"amount\": 9000, \"valuedOn\": \"$(ago 500)\"}" >/dev/null
mortgage=$(api POST /api/loans "{\"name\": \"Hypothek Beispiel\", \"kind\": \"mortgage\", \"currency\": \"EUR\", \"accountId\": \"$loan_account\"}" | jq -r .id)
api PUT "/api/assets/$flat/debts" "{\"debts\": [{\"loanId\": \"$mortgage\", \"allocationPercent\": 50}]}" >/dev/null
rate_loan=$(api POST /api/loans "{\"name\": \"Ratenkredit Beispiel\", \"kind\": \"installment\", \"currency\": \"EUR\", \"amount\": 6000, \"asOf\": \"$(ago 90)\", \"interestRate\": 6, \"payment\": 250, \"cycle\": \"monthly\", \"firstPaymentOn\": \"$(ago 60)\"}")
[ "$(num '.debt.source' "$rate_loan")" = plan ] && pass "a loan with a plan rolls from its figure: $(num '.debt.amount' "$rate_loan") left" || fail "loan: $rate_loan"
[ "$(api GET "/api/loans/$(num .id "$rate_loan")/schedule" | jq '.rows | length')" -gt 5 ] && pass "its schedule has rows" || fail "schedule"
wealth=$(api GET '/api/wealth?currency=EUR')
[ "$(num '.total.complete' "$wealth")" = true ] && pass "the net worth is complete: $(num '.total.amount' "$wealth") EUR in $(jq -r '[.parts[].group] | join(",")' <<<"$wealth")" || fail "wealth: $wealth"
[ "$(api GET "/api/wealth/history?from=$(ago 60)&currency=EUR" | jq '.points | length')" -gt 30 ] && pass "the history has a point a day" || fail "history"

echo "== a depot: trades by hand and prices typed"
depot=$(api POST /api/accounts '{"name": "Depot Beispiel", "kind": "depot", "currency": "EUR", "institution": "Beispielbank"}' | jq -r .id)
etf=XS0000000017
api POST "/api/depots/$depot/trades" "{\"type\": \"buy\", \"day\": \"$(ago 120)\", \"quantity\": 10, \"amount\": 1000, \"fees\": 5, \"currency\": \"EUR\", \"isin\": \"$etf\", \"name\": \"Beispiel-Welt-ETF\"}" >/dev/null
api POST "/api/depots/$depot/trades" "{\"type\": \"buy\", \"day\": \"$(ago 60)\", \"quantity\": 5, \"amount\": 540, \"currency\": \"EUR\", \"isin\": \"$etf\"}" >/dev/null
[ "$(api POST "/api/depots/$depot/trades" "{\"type\": \"sell\", \"day\": \"$(ago 10)\", \"quantity\": 99, \"currency\": \"EUR\", \"isin\": \"$etf\"}" | jq -r .error)" = depot.oversell ] && pass "a sale beyond the pieces is refused" || fail "oversell"
security=$(api GET /api/securities | jq -r '.items[0].id')
api POST "/api/securities/$security/prices" "{\"day\": \"$(ago 1)\", \"price\": 112.40, \"currency\": \"EUR\"}" >/dev/null
position=$(api GET "/api/depots/$depot" | jq -c '.positions[0]')
[ "$(num .value "$position")" = 1686 ] && pass "15 pieces at 112.40 are 1686: the position is replayed, the value computed here" || fail "position: $position"
before=$(api GET '/api/wealth?currency=EUR' | jq -r .total.amount)
curl -s -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST "$base/api/depots/$depot/trades" -H 'Content-Type: application/json' -d "{\"type\": \"dividend\", \"day\": \"$(ago 5)\", \"amount\": 12, \"currency\": \"EUR\", \"isin\": \"$etf\"}" >/dev/null
[ "$(api GET '/api/wealth?currency=EUR' | jq -r .total.amount)" = "$before" ] && pass "a dividend is a return: it does not change the value of the positions" || fail "dividend moved the net worth"
[ "$(api POST /api/depots/prices/refresh | jq -r .asked)" = 1 ] && pass "the price refresh asked the fake once for the one open position" || fail "price refresh"
[ "$(api GET /api/securities | jq -r '.items[0].priceSymbol')" = BSPL.AS ] && [ "$(api GET "/api/depots/$depot" | jq -r '.positions[0].price.source')" = manual ] && pass "the symbol was found by the ISIN; the typed price of yesterday still wins" || fail "symbol or price source"

echo "== everything twice: the second run of every read changes nothing"
[ "$(api GET '/api/wealth?currency=EUR' | jq -S -c .)" = "$(api GET '/api/wealth?currency=EUR' | jq -S -c .)" ] && pass "the net worth is the same twice" || fail "net worth not stable"

[ -n "${HOLD:-}" ] && { echo "holding the stack at $base until the file $work/release is made"; while [ ! -e "$work/release" ]; do sleep 2; done; }

echo
[ "$fails" = 0 ] && echo "all claims hold" || echo "$fails claim(s) failed"
exit "$fails"
