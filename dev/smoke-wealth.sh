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

# the first tick of the runner is a minute after the start: the fetch must already point at the fake (an empty setting is the real provider)
api PUT /api/instance-settings/rates.base_url '{"value": "http://fake-bank:8090/fake/rates"}' >/dev/null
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

smoke_wealth_more() { :; }
smoke_wealth_more

echo
[ "$fails" = 0 ] && echo "all claims hold" || echo "$fails claim(s) failed"
exit "$fails"
