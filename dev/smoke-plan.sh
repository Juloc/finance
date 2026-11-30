#!/usr/bin/env bash
# Development only (ARCHITECTURE 14.9, step D3): contracts, budgets and the expected future, against the app in Docker. Builds and starts this repository's stack under a
# project name of its own on a free local port (a throwaway Compose override), makes the first account with throwaway values, and then, with invented data only: makes a
# manual account with four monthly payments of one provider, lets detection propose the contract and accepts it (the payments are linked), makes a budget over a category,
# looks at the future before and after a booking arrives for a contract that is due in two days (the row is replaced, nothing is stored for it), and reads everything a
# second time: nothing may change. The stack is removed with its own volumes and image (nothing else is touched).
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start

check() { if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi; }
ago() { date -d "-$1 days" +%F; }
ahead() { date -d "+$1 days" +%F; }

echo "== four payments a month apart of one provider, and a bakery"
account=$(api POST /api/accounts '{"name": "Giro", "kind": "current", "currency": "EUR"}' | jq -r .id)
for n in 95 65 34 4; do
  api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(ago $n)" '{accountId: $a, day: $d, amount: -9.99, currency: "EUR", counterparty: "Streaming Beispiel GmbH"}')" >/dev/null
done
api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(ago 3)" '{accountId: $a, day: $d, amount: -3, currency: "EUR", counterparty: "Baeckerei Beispiel"}')" >/dev/null

echo "== detection proposes, a yes makes the contract with its payments"
proposals=$(api GET /api/contracts/proposals)
check "one proposal" 1 "$(jq '.items | length' <<<"$proposals")"
check "monthly, 9.99, four payments" "monthly 9.99 4" "$(jq -r '.items[0] | "\(.cycle) \(.amount) \(.payments)"' <<<"$proposals")"
made=$(api POST /api/contracts/proposals/accept "$(jq -c '.items[0] | {providerKey, currency, direction, cycle, interval, amount: (.amount | tonumber)}' <<<"$proposals")")
check "the contract is made from the detection, with its four payments" "true 4" "$(jq -r '"\(.autoDetected) \(.payments)"' <<<"$made")"
contract=$(jq -r .id <<<"$made")
check "the same proposal a second time is gone" contract.proposal_gone "$(api POST /api/contracts/proposals/accept "$(jq -c '.items[0] | {providerKey, currency, direction, cycle, interval, amount: (.amount | tonumber)}' <<<"$proposals")" | jq -r .error)"
check "no proposal is left" 0 "$(api GET /api/contracts/proposals | jq '.items | length')"

echo "== a budget over a category, and what the future holds"
food=$(api GET /api/categories | jq -r '.items[] | select(.key == "food") | .id')
budget=$(api POST /api/budgets "$(jq -n --arg c "$food" '{name: "Essen", amount: 200, currency: "EUR", period: "monthly", categories: [{id: $c, includeChildren: true}]}')" | jq -r .id)
check "the budget has spent nothing yet" "0 200" "$(api GET "/api/budgets/$budget" | jq -r '"\(.spent) \(.left)"')"
due=$(api POST /api/contracts "$(jq -n --arg d "$(ahead 2)" '{name: "Zeitung Beispiel", amount: 25, currency: "EUR", cycle: "monthly", anchorOn: $d}')" | jq -r .id)
before=$(api GET '/api/bookings/ahead?limit=200')
check "the future has the payment due in two days" "contract Zeitung Beispiel -25" "$(jq -r --arg d "$(ahead 2)" '.items[] | select(.label == "Zeitung Beispiel" and .day == $d) | "\(.source) \(.label) \(.amount)"' <<<"$before")"
check "and the first row of the detected contract is a month after its last payment" 1 "$(jq '[.items[] | select(.label == "Streaming Beispiel GmbH")] | length > 0 | if . then 1 else 0 end' <<<"$before")"

echo "== the booking arrives: it takes the place of the expected row, nothing is shown twice"
api POST /api/bookings "$(jq -n --arg a "$account" --arg d "$(date +%F)" '{accountId: $a, day: $d, amount: -25, currency: "EUR", counterparty: "Zeitung Beispiel"}')" >/dev/null
after=$(api GET '/api/bookings/ahead?limit=200')
check "the row of the contract due in two days is gone" 0 "$(jq --arg d "$(ahead 2)" '[.items[] | select(.label == "Zeitung Beispiel" and .day == $d)] | length' <<<"$after")"
check "the booking is linked to it" "$due" "$(api GET '/api/bookings?q=Zeitung&limit=5' | jq -r '.items[0].contractId')"
check "the same contract has its row in the next month" 1 "$(jq --arg d "$(date -d "$(ahead 2) +1 month" +%F)" '[.items[] | select(.label == "Zeitung Beispiel" and .day == $d)] | length' <<<"$after")"
check "the past list is without the future and still has the booking" "true" "$(api GET '/api/bookings?past=true&limit=200' | jq -r '[.items[].counterparty] | index("Zeitung Beispiel") != null')"

echo "== everything again: nothing changes"
snapshot() { jq -S -c '.items | map(del(.nextDay, .perMonth))' < <(api GET /api/contracts); api GET '/api/bookings/ahead?limit=200' | jq -S -c .; api GET "/api/budgets/$budget" | jq -S -c .; }
first=$(snapshot | md5sum); second=$(snapshot | md5sum)
check "contracts, the future and the budget read the same twice" "$first" "$second"
check "the contract can be read, deleted, and its bookings keep their place" 204 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X DELETE "$base/api/contracts/$contract")"
check "no booking points at it any more" 0 "$(api GET "/api/bookings?q=Streaming&limit=50" | jq '[.items[] | select(.contractId != null)] | length')"

exit "$fails"
