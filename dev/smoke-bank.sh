#!/usr/bin/env bash
# Development only (ARCHITECTURE 6.10): the bank connection against the app in Docker, with the fake Enable Banking beside it (dev/fake-enable-banking,
# started by dev/docker-compose.fake-bank.yml; nothing real is called). Starts a throwaway stack of its own (dev/smoke-lib.sh), makes the first
# account with throwaway values, makes an RSA key for this run only and gives its public half to the fake and its private half to the person's
# profile, connects through the callback exactly as the browser does (the bank's redirect, the app's own page, the finish call with the session),
# chooses the accounts, and then lets the sync read the bank: the runner's first read, a second read that changes nothing, pending rows that book (in
# place, under a new key, and one the bank keeps reporting), one that vanishes, a reference that appears later, a 503 that recovers, a consent that ends,
# a renewal that keeps the accounts and does not read the history again, and a rate limit that rests. The stack is removed with its own volumes at the end.
# Needs docker, curl, jq, openssl and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."

fake_port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
fake="http://127.0.0.1:$fake_port"
SMOKE_NAME=bank
SMOKE_FILES="-f dev/docker-compose.fake-bank.yml"
SMOKE_SERVICES="  fake-bank:
    ports: !override
      - \"127.0.0.1:$fake_port:8090\""
source dev/smoke-lib.sh
smoke_start

fakeapi() { # method path [json body]: the control calls and the log of the fake (not part of the provider's API)
  curl -s -H 'Content-Type: application/json' -X "$1" "$fake$2" ${3:+-d "$3"}
}
for _ in $(seq 1 60); do [ "$(curl -s -o /dev/null -w '%{http_code}' "$fake/fake/log")" = 200 ] && break; sleep 1; done
[ "$(curl -s -o /dev/null -w '%{http_code}' "$fake/fake/log")" = 200 ] && pass "the fake provider answers" || { fail "the fake provider does not answer"; exit 1; }

echo "== a key for this run only: public half to the fake, private half to the profile"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$work/key.pem" 2>/dev/null
openssl pkey -in "$work/key.pem" -pubout -out "$work/pub.pem"
app_id="smoke-$(openssl rand -hex 6)"
redirect="http://localhost:$port/bank/callback"
[ "$(fakeapi POST /fake/setup "$(jq -n --rawfile k "$work/pub.pem" --arg a "$app_id" --arg r "$redirect" --arg u "$fake" '{publicKey: $k, appId: $a, redirectUrl: $r, publicUrl: $u}')" | jq -r .accounts)" = 2 ] \
  && pass "the fake knows the public key and holds two invented accounts" || fail "setup of the fake"
api PUT /api/instance-settings/bank.redirect_url "$(jq -n --arg v "$redirect" '{value: $v}')" >/dev/null
api PUT /api/instance-settings/bank.base_url '{"value": "http://fake-bank:8090"}' >/dev/null
profile=$(api PUT /api/bank/profile "$(jq -n --rawfile k "$work/key.pem" --arg a "$app_id" --arg p "$password" '{appId: $a, privateKey: $k, environment: "sandbox", current: $p}')")
[ "$(jq -r .appId <<<"$profile")" = "$app_id" ] && [ "$(jq -r .active <<<"$profile")" = true ] && pass "the profile is set: the fake checked the signature and the redirect address" || fail "profile: $profile"
grep -q 'BEGIN' <<<"$profile" && fail "the profile answer holds a key" || pass "the profile answer holds no key"

echo "== connect through the callback"
auth=$(api POST /api/bank/connect '{"institution": "Beispielbank", "country": "DE"}')
location=$(curl -s -o /dev/null -D - "$(jq -r .url <<<"$auth")" | tr -d '\r' | sed -n 's/^[Ll]ocation: //p')
[[ "$location" == "$redirect?code="* ]] && pass "the bank's page sends the browser back to the callback address" || { fail "authorize: $auth $location"; exit 1; }
[ "$(curl -s -o "$work/callback.html" -w '%{http_code}' "$location")" = 200 ] && grep -q callback.js "$work/callback.html" && pass "the callback page is served without a session, and changes nothing" || fail "callback page"
grep -q '/api/bank/connect/finish' <(curl -s "$base/bank/callback.js") && pass "the page posts the state and the code to the finish call" || fail "callback.js"
state=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["state"][0])' "$location")
code=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["code"][0])' "$location")
connection=$(api POST /api/bank/connect/finish "$(jq -n --arg s "$state" --arg c "$code" '{state: $s, code: $c}')")
connection_id=$(jq -r .id <<<"$connection")
[ "$(jq -r '"\(.state) \(.accounts | length)"' <<<"$connection")" = "active 2" ] && [ "$(jq -r .nextRunAt <<<"$connection")" = null ] && pass "connected: two bank accounts, nothing due before the choice" || fail "finish: $connection"
[ "$(api POST /api/bank/connect/finish "$(jq -n --arg s "$state" --arg c "$code" '{state: $s, code: $c}')" | jq -r .error)" = bank.state_invalid ] && pass "the state works once" || fail "the state was used twice"
grep -qi 'session' <<<"$connection" && fail "the connection answer names a session" || pass "the connection answer holds no session"

echo "== choose the accounts"
choice=$(jq '[.accounts[] | {bankAccountId: .id, choice: "new"}] | {accounts: .}' <<<"$connection")
chosen=$(api PUT "/api/bank/connections/$connection_id/accounts" "$choice")
[ "$(jq '[.accounts[] | select(.accountId != null)] | length' <<<"$chosen")" = 2 ] && [ "$(jq -r .nextRunAt <<<"$chosen")" != null ] && pass "both accounts are made and the first read is due" || fail "choice: $chosen"
[ "$(api GET /api/accounts | jq '[.items[] | select(.source == "enable_banking")] | length')" = 2 ] && pass "two accounts of the source enable_banking" || fail "accounts"

giro=$(api GET /api/accounts | jq -r '.items[] | select(.name == "Girokonto Beispiel") | .id')
sync() { api POST "/api/bank/connections/$connection_id/sync"; }          # "Jetzt aktualisieren"
bookings() { api GET "/api/bookings?accountId=$giro&limit=200"; }
statuses() { bookings | jq -c '[.items | group_by(.status)[] | {(.[0].status): length}] | add'; }
fake_calls() { fakeapi GET /fake/log | jq -r '.[]' | grep -c "$1" || true; }
count() { jq -r ".counts.$1 // 0"; }

echo "== the runner reads the bank by itself (its first tick is a minute after the start)"
for _ in $(seq 1 200); do [ "$(api GET "/api/bank/connections/$connection_id" | jq -r .lastOkAt)" != null ] && break; sleep 1; done
read_one=$(api GET "/api/bank/connections/$connection_id")
[ "$(jq -r .lastOkAt <<<"$read_one")" != null ] && pass "the first read happened without anyone pressing anything" || { fail "the runner did not read: $read_one"; exit 1; }
runs=$(api GET "/api/bank/connections/$connection_id/runs")
[ "$(jq -r '.items[0] | "\(.trigger) \(.result)"' <<<"$runs")" = "connect success" ] && pass "the run says: first read, success" || fail "runs: $runs"
[ "$(jq -r '.items[0].counts.new' <<<"$runs")" = 71 ] && pass "71 rows stored (60 + 2 + 3 + 6 booked, pending) and no row refused" || fail "counts: $(jq -c '.items[0].counts' <<<"$runs")"
[ "$(bookings | jq '.items | length')" = 65 ] && [ "$(statuses)" = '{"booked":62,"pending":3}' ] && pass "the giro has 62 booked and 3 pending rows, the pending ones marked" || fail "giro: $(statuses)"
total=$(bookings | jq '[.items[].amount | tonumber] | add')
headline=$(api GET /api/accounts | jq -r --arg a "$giro" '.items[] | select(.id == $a) | .balance.amount')
python3 -c "import sys; sys.exit(0 if abs(1000 + float(sys.argv[1]) - float(sys.argv[2])) < 0.005 else 1)" "$total" "$headline" && pass "the balance is the bank's figure (available: the booked rows and the pending ones)" || fail "balance $headline against rows $total"
first_window=$(fakeapi GET /fake/log | jq -r '.[]' | grep transactions | head -1)
[[ "$first_window" == *"strategy=longest"* && "$first_window" != *date_from* ]] && pass "the first read asked for the whole history, no dates" || fail "first window: $first_window"

echo "== a second read changes nothing"
before=$(bookings | jq -S -c .items)
second=$(sync)
[ "$(count new <<<"$second")/$(count updated <<<"$second")/$(count upgraded <<<"$second")/$(count balances <<<"$second")" = "0/0/0/0" ] && [ "$(count same <<<"$second")" -gt 0 ] \
  && pass "the window's $(count same <<<"$second") rows are the same, nothing new, nothing updated, no balance appended" || fail "second read: $second"
[ "$(bookings | jq -S -c .items)" = "$before" ] && pass "the rows are as they were" || fail "the second read changed rows"
last_window=$(fakeapi GET /fake/log | jq -r '.[]' | grep transactions | tail -1)
[[ "$last_window" == *"strategy=default"* && "$last_window" == *date_from=* ]] && pass "and it asked only for the window behind the newest booked day" || fail "window: $last_window"

echo "== pending rows"
fakeapi POST /fake/scenario '{"name": "book_pending", "ref": "ER-P2"}' >/dev/null
r=$(sync)
[ "$(count updated <<<"$r")" = 1 ] && [ "$(statuses)" = '{"booked":63,"pending":2}' ] && pass "a pending row that books under its key is updated in place" || fail "book_pending: $r $(statuses)"
fakeapi POST /fake/scenario '{"name": "book_pending_ghost", "ref": "ER-P1"}' >/dev/null
r=$(sync)
[ "$(count superseded <<<"$r")/$(count new <<<"$r")" = "1/1" ] && [ "$(statuses)" = '{"booked":64,"pending":1}' ] && pass "a pending row the bank keeps reporting after it booked is paired with its booking and goes" || fail "ghost: $r $(statuses)"
r=$(sync)
[ "$(count skipped <<<"$r")/$(count new <<<"$r")" = "1/0" ] && pass "the next read hands it over again and it is skipped" || fail "skipped: $r"
fakeapi POST /fake/scenario '{"name": "pending_vanishes", "ref": "ER-P3"}' >/dev/null
r=$(sync)
[ "$(count resolved <<<"$r")" = 1 ] && [ "$(bookings | jq '.items | length')" = 64 ] && pass "a pending row the bank drops after a complete read is resolved" || fail "vanish: $r"

echo "== a reference that appears later: the keys are upgraded in place"
ids=$(bookings | jq -S -c '[.items[].id] | sort')
fakeapi POST /fake/scenario '{"name": "entry_reference_appears"}' >/dev/null
r=$(sync)
[ "$(count upgraded <<<"$r")" -gt 0 ] && [ "$(count new <<<"$r")" = 0 ] && [ "$(bookings | jq -S -c '[.items[].id] | sort')" = "$ids" ] && pass "$(count upgraded <<<"$r") rows of the window got their reference, no row was made, the ids stayed" || fail "upgrade: $r"

echo "== a provider that fails once recovers"
fakeapi POST /fake/scenario '{"name": "fail_next", "status": 503, "count": 1}' >/dev/null
sessions=$(fake_calls "GET /sessions/")
r=$(sync)
[ "$(jq -r .result <<<"$r")" = success ] && [ "$(($(fake_calls "GET /sessions/") - sessions))" = 2 ] && pass "a 503 was retried after the bank's own Retry-After, and the read went through" || fail "503: $r"

echo "== the consent ends"
fakeapi POST /fake/scenario '{"name": "end_consent"}' >/dev/null
r=$(sync)
[ "$(jq -r '.errorCode' <<<"$r")" = bank.consent_ended ] && [ "$(api GET "/api/bank/connections/$connection_id" | jq -r .state)" = consent_ended ] && pass "the connection says its consent ended, nothing is due" || fail "consent: $r"
[ "$(sync | jq -r .error)" = bank.consent_ended ] && pass "a refresh by hand says so before it asks anything" || fail "refresh after the end"

echo "== a renewal keeps the accounts and does not read the history again"
old_connection=$connection_id
auth=$(api POST /api/bank/connect "$(jq -n --arg r "$old_connection" '{renews: $r}')")
location=$(curl -s -o /dev/null -D - "$(jq -r .url <<<"$auth")" | tr -d '\r' | sed -n 's/^[Ll]ocation: //p')
state=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["state"][0])' "$location")
code=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["code"][0])' "$location")
renewed=$(api POST /api/bank/connect/finish "$(jq -n --arg s "$state" --arg c "$code" '{state: $s, code: $c}')")
connection_id=$(jq -r .id <<<"$renewed")
[ "$connection_id" != "$old_connection" ] && [ "$(jq '[.accounts[] | select(.accountId != null)] | length' <<<"$renewed")" = 2 ] && [ "$(jq -r .nextRunAt <<<"$renewed")" != null ] && pass "the new connection has both accounts already linked and is due, with no choice" || fail "renewal: $renewed"
[ "$(api GET "/api/bank/connections/$old_connection" | jq -r .error)" = not_found ] && [ "$(api GET /api/accounts | jq '[.items[] | select(.source == "enable_banking")] | length')" = 2 ] && pass "the old connection is gone, and no account was made twice" || fail "old connection or accounts"
r=$(sync)
[ "$(count same <<<"$r")" -gt 0 ] && [ "$(count new <<<"$r")" = 0 ] && pass "the renewed connection read the window and found every row it had" || fail "after renewal: $r"
last_window=$(fakeapi GET /fake/log | jq -r '.[]' | grep transactions | tail -1)
[[ "$last_window" == *"strategy=default"* ]] && pass "and asked for the window, not the whole history" || fail "renewal window: $last_window"

echo "== a rate limit rests the connection"
fakeapi POST /fake/scenario '{"name": "rate_limit_next"}' >/dev/null
r=$(sync)
[ "$(jq -r '.errorCode' <<<"$r")" = bank.rate_limited ] && pass "the bank said 429" || fail "429: $r"
r=$(sync)
[ "$(jq -r '.error' <<<"$r")" = bank.resting ] && pass "a refresh by hand is refused while it rests, and the bank was not asked" || fail "resting: $r"
[ "$(api GET "/api/bank/connections/$connection_id" | jq -r '.restUntil != null and .failures == 0')" = true ] && pass "it rests until a time, and no failure was counted" || fail "rest_until"

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
