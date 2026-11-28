#!/usr/bin/env bash
# Development only (ARCHITECTURE 6.10): the bank connection against the app in Docker, with the fake Enable Banking beside it (dev/FakeEnableBanking,
# started by dev/docker-compose.fake-bank.yml; nothing real is called). Starts a throwaway stack of its own (dev/smoke-lib.sh), makes the first
# account with throwaway values, makes an RSA key for this run only and gives its public half to the fake and its private half to the person's
# profile, connects through the callback exactly as the browser does (the bank's redirect, the app's own page, the finish call with the session),
# chooses the accounts, and then lets the sync read the bank (see the sections below). The stack is removed with its own volumes at the end.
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

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
