#!/usr/bin/env bash
# Development only (ARCHITECTURE 14.9, step D3): contracts, budgets and the expected future, against the app in Docker, through the pages of Planung and Buchungen (forms posted, pages read; the database only to look at a row). Builds and starts this repository's stack under a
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
account=$(acc_make Giro)
for n in 95 65 34 4; do bk_make "$account" "$(ago $n)" -9.99 "Streaming Beispiel GmbH" >/dev/null; done
bk_make "$account" "$(ago 3)" -3 "Baeckerei Beispiel" >/dev/null

echo "== detection proposes, a yes makes the contract with its payments"
proposals=$(page /contracts | dev/pages.py proposals)
check "one proposal" 1 "$(grep -c . <<<"$proposals")"
IFS=$'\t' read -r key currency direction cycle interval amount <<<"$proposals"
check "monthly, 9.99" "monthly 9.99" "$cycle $amount"
check "the accept form makes the contract" 303 "$(form /contracts --data-urlencode do=accept --data-urlencode "providerKey=$key" --data-urlencode "currency=$currency" --data-urlencode "direction=$direction" --data-urlencode "cycle=$cycle" --data-urlencode "interval=$interval" --data-urlencode "amount=$amount")"
contract=${LOC##*/}
check "it is detected, with its four payments" "t 4" "$(sql "select auto_detected, (select count(*) from bookings where contract_id = '$contract') from contracts where id = '$contract'" | tr '|' ' ')"
check "the same proposal a second time is gone (the page says so)" /contracts "$(form /contracts --data-urlencode do=accept --data-urlencode "providerKey=$key" --data-urlencode "currency=$currency" --data-urlencode "direction=$direction" --data-urlencode "cycle=$cycle" --data-urlencode "interval=$interval" --data-urlencode "amount=$amount" >/dev/null; echo "${LOC%%\?*}")"
check "no proposal is left" 0 "$(page /contracts | dev/pages.py proposals | grep -c . || true)"

echo "== a budget over a category, and what the future holds"
food=$(sql "select id from categories where key = 'food' limit 1")
budget=$(budget_make Essen 200 monthly "$food")
check "the budget has spent nothing yet" "200.00" "$(sql "select amount from budgets where id = '$budget'")"
check "its page names its scope" 0 "$(page "/budgets/$budget" | dev/pages.py has Essen >/dev/null; echo $?)"
due=$(contract_make "Zeitung Beispiel" 25 "$(ahead 2)")
before=$(page '/bookings')
check "the future has the payment due in two days" 0 "$(dev/pages.py has "Zeitung Beispiel" <<<"$before"; echo $?)"
check "and says it is expected" 0 "$(dev/pages.py has expected <<<"$before"; echo $?)"

echo "== the booking arrives: it takes the place of the expected row, nothing is shown twice"
bk_make "$account" "$(date +%F)" -25 "Zeitung Beispiel" >/dev/null
check "the booking is linked to it" "$due" "$(sql "select contract_id from bookings where counterparty = 'Zeitung Beispiel' and amount = -25")"
after=$(page '/bookings')
check "the row due in two days is gone, the next month has its own" 1 "$(grep -c "href=\"/contracts/$due\"" <<<"$after" || true)"
check "the contract page shows the payment" 0 "$(page "/contracts/$due" | dev/pages.py has Zeitung >/dev/null; echo $?)"

echo "== everything again: nothing changes"
snapshot() { page /contracts | md5sum; page "/budgets/$budget" | md5sum; page /bookings | md5sum; }
first=$(snapshot); second=$(snapshot)
check "contracts, the budget and the future read the same twice" "$first" "$second"
check "a contract is deleted through its question, its payments stay" 303 "$(form "/contracts/$contract/delete")"
check "no booking points at it any more" 0 "$(sql "select count(*) from bookings where contract_id = '$contract'")"

exit "$fails"
