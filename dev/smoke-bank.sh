#!/usr/bin/env bash
# Development only (ARCHITECTURE 6.10): the bank connection against the app in Docker, with the fake Enable Banking beside it (dev/fake-enable-banking,
# started by dev/docker-compose.fake-bank.yml; nothing real is called). Starts a throwaway stack of its own (dev/smoke-lib.sh), makes the first
# account with throwaway values, makes an RSA key for this run only and gives its public half to the fake and its private half to the person's
# profile (the page of the application, after the proof the step asks for), connects through the pages exactly as the browser does (the list of banks, the bank's
# redirect, the callback page of the app and the form it shows, the choice of accounts), and then lets the read of the bank run beside the request and be found
# again by its id (the page after "Jetzt aktualisieren"): the runner's first read, a second read that changes nothing, pending rows that book (in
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

loc() { grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//'; }      # the Location of the last form (form runs in a subshell, so it cannot set a variable)

# SMOKE_HOLD=<after-connect|after-choose|after-read|after-consent|after-rate> keeps the stack there until $work/held is removed, so a person can look at it in a browser (the sign-in values are in $work/login)
hold() { if [ "${SMOKE_HOLD:-}" = "$1" ]; then echo "HELD at $1: $base (sign-in values in $work/login, release by removing $work/held)"; : > "$work/held"; while [ -e "$work/held" ]; do sleep 2; done; fi; }

echo "== a key for this run only: public half to the fake, private half to the profile"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$work/key.pem" 2>/dev/null
openssl pkey -in "$work/key.pem" -pubout -out "$work/pub.pem"
app_id="smoke-$(openssl rand -hex 6)"
redirect="http://localhost:$port/bank/callback"
[ "$(fakeapi POST /fake/setup "$(jq -n --rawfile k "$work/pub.pem" --arg a "$app_id" --arg r "$redirect" --arg u "$fake" '{publicKey: $k, appId: $a, redirectUrl: $r, publicUrl: $u}')" | jq -r .accounts)" = 2 ] \
  && pass "the fake knows the public key and holds two invented accounts" || fail "setup of the fake"
# the installation's two addresses, through the form of the administrator (the card the page shows); what stays empty is the rule's default
[ "$(form /settings/banks --data-urlencode _form=instance --data-urlencode do=instance --data-urlencode "bank.redirect_url=$redirect" --data-urlencode "bank.base_url=http://fake-bank:8090")" = 303 ] \
  && pass "the installation's settings are saved by their form" || fail "instance settings: $(cat "$work/page" | head -c 300)"
confirm() { # the proof a step asks for: the confirm page, as a person sends it (a stale proof leads there from the step itself)
  local code; code=$(form /confirm --data-urlencode "proof=$password" --data-urlencode "purpose=${1:-bank.key}" --data-urlencode next=/)
  [ "$code" = 303 ] || { fail "the proof was refused ($code)"; exit 1; }
}
# a form with no proof is led to the confirm page, and nothing happens
sql "update sessions set confirmed_at = null" >/dev/null
[ "$(form /settings/banks/profile --data-urlencode "appId=$app_id" --data-urlencode "privateKey@$work/key.pem" --data-urlencode environment=sandbox)" = 303 ] && [[ "$(loc)" == /confirm\?purpose=bank.key* ]] \
  && [ "$(sql "select count(*) from bank_profiles")" = 0 ] && pass "the key without a proof leads to the confirm page and stores nothing" || fail "profile without proof: $(loc)"
confirm
[ "$(form /settings/banks/profile --data-urlencode "appId=$app_id" --data-urlencode "privateKey@$work/key.pem" --data-urlencode environment=sandbox)" = 303 ] && [ "$(loc)" = /settings/banks ] \
  && [ "$(sql "select active from bank_profiles")" = t ] && pass "the profile is set: the fake checked the signature and the redirect address" || fail "profile: $(loc) $(head -c 300 "$work/page")"
page /settings/banks | grep -q 'BEGIN' && fail "the list of banks holds a key" || pass "no page holds the key"
[ "$(sql "select position('BEGIN' in encode(private_key, 'escape')) from bank_profiles")" = 0 ] && pass "the key is sealed in its row" || fail "the key is not sealed"

echo "== connect through the pages"
confirm bank.connect
code=$(form /settings/banks/connect --data-urlencode institution=Beispielbank --data-urlencode country=DE --data-urlencode psuType=personal)
authorize=$(python3 -c 'import html, re, sys; m = re.search(r"class=\"bank-go\"[^>]*>\s*<a[^>]*href=\"([^\"]+)\"", open(sys.argv[1], encoding="utf-8").read()); print(html.unescape(m.group(1)) if m else "")' "$work/page")
[ "$code" = 200 ] && [[ "$authorize" == "$fake/fake/authorize?state="* ]] && pass "choosing the bank makes the connection and answers the way on, a link to the bank's page" || { fail "connect: $code $authorize"; exit 1; }
[ "$(sql "select count(*) from bank_connections where state = 'connecting'")" = 1 ] && pass "the connection is only being made, nothing is read" || fail "connecting rows"
location=$(curl -s -o /dev/null -D - "$authorize" | tr -d '\r' | sed -n 's/^[Ll]ocation: //p')
[[ "$location" == "$redirect?code="* ]] && pass "the bank's page sends the browser back to the callback address" || { fail "authorize: $location"; exit 1; }
state=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["state"][0])' "$location")
bank_code=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["code"][0])' "$location")
callback="/bank/callback?state=$(python3 -c 'import sys, urllib.parse as u; print(u.quote(sys.argv[1]))' "$state")&code=$(python3 -c 'import sys, urllib.parse as u; print(u.quote(sys.argv[1]))' "$bank_code")"
[ "$(curl -s -o "$work/callback.html" -w '%{http_code}' -b "$work/jar" "$base$callback")" = 200 ] && grep -q 'name="state"' "$work/callback.html" && grep -q 'form="callback"' "$work/callback.html" \
  && [ "$(sql "select count(*) from bank_callbacks where used_at is not null")" = 0 ] && pass "the callback page shows what the bank said as a form and changes nothing" || fail "callback page"
[ "$(form /bank/callback --data-urlencode "state=not-the-state" --data-urlencode "code=$bank_code" --data-urlencode error=)" = 400 ] || fail "a wrong state was not refused"
[ "$(sql "select count(*) from bank_callbacks where used_at is not null")" = 0 ] && pass "a wrong state is refused and leaves the real one untouched" || fail "wrong state used the real one"
code=$(form /bank/callback --data-urlencode "state=$state" --data-urlencode "code=$bank_code" --data-urlencode error=)
connection_id=$(sql "select id from bank_connections where state = 'active'")
[ "$code" = 303 ] && [ "$(loc)" = "/settings/banks/choose/$connection_id" ] && [ "$(sql "select count(*) from bank_accounts where connection_id = '$connection_id'")" = 2 ] && [ "$(sql "select next_run_at is null from bank_connections where id = '$connection_id'")" = t ] \
  && pass "connected: two bank accounts, nothing due before the choice" || fail "finish: $code $(loc)"
[ "$(form /bank/callback --data-urlencode "state=$state" --data-urlencode "code=$bank_code" --data-urlencode error=)" != 303 ] && pass "the state works once" || fail "the state was used twice"
grep -q "$bank_code" "$work/page" && fail "the page after the second try shows the code" || pass "no answer shows the code or the session"

hold after-connect
echo "== choose the accounts"
choice=(); for b in $(sql "select replace(id::text, '-', '') from bank_accounts where connection_id = '$connection_id'"); do choice+=(--data-urlencode "a.$b=new"); done
[ "$(page "/settings/banks/choose/$connection_id" | grep -o 'name="a\.' | wc -l)" = 2 ] && pass "the choice page offers both bank accounts" || fail "choice page"
code=$(form "/settings/banks/choose/$connection_id" "${choice[@]}")
[ "$code" = 303 ] && [ "$(sql "select count(*) from bank_accounts where connection_id = '$connection_id' and account_id is not null")" = 2 ] && [ "$(sql "select next_run_at is not null from bank_connections where id = '$connection_id'")" = t ] \
  && pass "both accounts are made and the first read is due" || fail "choice: $code $(loc)"
[ "$(sql "select count(*) from accounts where source = 'enable_banking'")" = 2 ] && pass "two accounts of the source enable_banking" || fail "accounts"

hold after-choose
giro=$(sql "select id from accounts where name = 'Girokonto Beispiel'")
runs() { sql "select count(*) from bank_sync_runs where connection_id = '$connection_id'"; }
sync() {   # "Jetzt aktualisieren": the post answers at once with the page that follows the read; the page is asked until it ends; the answer is the run it wrote, or the page's words
  local before; before=$(runs)
  local code; code=$(form "/settings/banks/$connection_id/refresh")
  [ "$code" = 303 ] && [[ "$(loc)" == /settings/banks/read/* ]] || { echo "{\"error\": \"post $code\"}"; return; }
  local read=$(loc)
  for _ in $(seq 1 120); do page "$read" > "$work/read.html"; grep -q 'bank-reading' "$work/read.html" || break; sleep 0.5; done
  if [ "$(runs)" -gt "$before" ]; then sql "select json_build_object('result', result, 'errorCode', error_code, 'counts', counts)::text from bank_sync_runs where connection_id = '$connection_id' order by started_at desc, id desc limit 1"
  else echo '{"error": "no run"}'; fi
}
sync_says() { "$(dirname "${BASH_SOURCE[0]}")/pages.py" has "$1" < "$work/read.html"; }
statuses() { sql "select coalesce(json_object_agg(status, n), '{}') from (select status, count(*) n from bookings where account_id = '$giro' group by status) x" | jq -S -c .; }
rowdump() { sql "select coalesce(json_agg(b order by id), '[]') from (select id, key, status, amount, counterparty, day from bookings where account_id = '$giro') b" | jq -S -c .; }
fake_calls() { fakeapi GET /fake/log | jq -r '.[]' | grep -c "$1" || true; }
count() { jq -r ".counts.$1 // 0"; }

echo "== the runner reads the bank by itself (its first tick is a minute after the start)"
for _ in $(seq 1 200); do [ "$(sql "select last_ok_at is not null from bank_connections where id = '$connection_id'")" = t ] && break; sleep 1; done
[ "$(sql "select last_ok_at is not null from bank_connections where id = '$connection_id'")" = t ] && pass "the first read happened without anyone pressing anything" || { fail "the runner did not read"; exit 1; }
[ "$(sql "select trigger || ' ' || result from bank_sync_runs where connection_id = '$connection_id' order by started_at limit 1")" = "connect success" ] && pass "the run says: first read, success" || fail "first run"
[ "$(sql "select counts->>'new' from bank_sync_runs where connection_id = '$connection_id' order by started_at limit 1")" = 71 ] && pass "71 rows stored (60 + 2 + 3 + 6 booked, pending) and no row refused" || fail "counts"
[ "$(sql "select count(*) from bookings where account_id = '$giro'")" = 65 ] && [ "$(statuses)" = '{"booked":62,"pending":3}' ] && pass "the giro has 62 booked and 3 pending rows, the pending ones marked" || fail "giro: $(statuses)"
total=$(sql "select sum(amount) from bookings where account_id = '$giro'")
headline=$(headline "$giro")
python3 -c "import sys; sys.exit(0 if abs(1000 + float(sys.argv[1]) - float(sys.argv[2])) < 0.005 else 1)" "$total" "$headline" && pass "the balance is the bank's figure (available: the booked rows and the pending ones)" || fail "balance $headline against rows $total"
page "/settings/banks" > "$work/list.html"
grep -q 'Beispielbank' "$work/list.html" && grep -q 'Connected' "$work/list.html" && grep -q 'Last reads' "$work/list.html" && pass "the list of banks shows the connection, its state and its last runs" || fail "the list"
grep -q "/accounts/$giro/refresh" <(page /accounts) && pass "Konten has the refresh of an account a bank fills" || fail "Konten refresh button"
first_window=$(fakeapi GET /fake/log | jq -r '.[]' | grep transactions | head -1)
[[ "$first_window" == *"strategy=longest"* && "$first_window" != *date_from* ]] && pass "the first read asked for the whole history, no dates" || fail "first window: $first_window"

hold after-read
echo "== a read by hand runs beside the request and is found again by its id"
code=$(form "/settings/banks/$connection_id/refresh"); read_page=$(loc)
[ "$code" = 303 ] && [[ "$read_page" == /settings/banks/read/* ]] && pass "the post answers at once with the page of the read" || fail "refresh post: $code $(loc)"
for _ in $(seq 1 120); do page "$read_page" > "$work/read.html"; grep -q 'bank-reading' "$work/read.html" || break; sleep 0.5; done
sync_says "Refreshed" && pass "the page says how the read ended" || fail "read page: $(head -c 400 "$work/read.html")"
grep -q 'data-stream="/api/live/bank/read/' "$work/read.html" && pass "the page holds a live region with its stream, so with script it follows the read by itself" || fail "live region"
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" "$base${read_page}/state")" = 200 ] && pass "the part the region asks again answers" || fail "part"

echo "== a second read changes nothing"
before=$(rowdump)
second=$(sync)
[ "$(count new <<<"$second")/$(count updated <<<"$second")/$(count upgraded <<<"$second")/$(count balances <<<"$second")" = "0/0/0/0" ] && [ "$(count same <<<"$second")" -gt 0 ] \
  && pass "the window's $(count same <<<"$second") rows are the same, nothing new, nothing updated, no balance appended" || fail "second read: $second"
[ "$(rowdump)" = "$before" ] && pass "the rows are as they were" || fail "the second read changed rows"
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
# the pending row that is left is marked in Buchungen
page "/accounts/$giro" | grep -qi 'pending' && pass "Buchungen marks the pending row" || fail "pending mark"
fakeapi POST /fake/scenario '{"name": "pending_vanishes", "ref": "ER-P3"}' >/dev/null
r=$(sync)
[ "$(count resolved <<<"$r")" = 1 ] && [ "$(sql "select count(*) from bookings where account_id = '$giro'")" = 64 ] && pass "a pending row the bank drops after a complete read is resolved" || fail "vanish: $r"

echo "== a reference that appears later: the keys are upgraded in place"
ids=$(sql "select json_agg(id order by id) from bookings where account_id = '$giro'")
fakeapi POST /fake/scenario '{"name": "entry_reference_appears"}' >/dev/null
r=$(sync)
[ "$(count upgraded <<<"$r")" -gt 0 ] && [ "$(count new <<<"$r")" = 0 ] && [ "$(sql "select json_agg(id order by id) from bookings where account_id = '$giro'")" = "$ids" ] && pass "$(count upgraded <<<"$r") rows of the window got their reference, no row was made, the ids stayed" || fail "upgrade: $r"

echo "== a provider that fails once recovers"
fakeapi POST /fake/scenario '{"name": "fail_next", "status": 503, "count": 1}' >/dev/null
sessions=$(fake_calls "GET /sessions/")
r=$(sync)
[ "$(jq -r .result <<<"$r")" = success ] && [ "$(($(fake_calls "GET /sessions/") - sessions))" = 2 ] && pass "a 503 was retried after the bank's own Retry-After, and the read went through" || fail "503: $r"

echo "== the consent ends"
fakeapi POST /fake/scenario '{"name": "end_consent"}' >/dev/null
r=$(sync)
[ "$(jq -r '.errorCode' <<<"$r")" = bank.consent_ended ] && [ "$(sql "select state from bank_connections where id = '$connection_id'")" = consent_ended ] && pass "the connection says its consent ended, nothing is due" || fail "consent: $r"
page /settings/banks | grep -q 'Renew access' && pass "the list says so in one line and offers the renewal" || fail "renew button"
r=$(sync)
[ "$(jq -r '.error' <<<"$r")" = "no run" ] && sync_says "access to this bank has ended" && pass "a refresh by hand says so before it asks anything" || fail "refresh after the end: $r"

hold after-consent
echo "== a renewal keeps the accounts and does not read the history again"
old_connection=$connection_id
confirm bank.connect
code=$(form "/settings/banks/$old_connection/renew")
authorize=$(python3 -c 'import html, re, sys; m = re.search(r"class=\"bank-go\"[^>]*>\s*<a[^>]*href=\"([^\"]+)\"", open(sys.argv[1], encoding="utf-8").read()); print(html.unescape(m.group(1)) if m else "")' "$work/page")
[ "$code" = 200 ] && [[ "$authorize" == "$fake/fake/authorize?state="* ]] && pass "renewing makes a new attempt for the same bank" || { fail "renew: $code"; exit 1; }
location=$(curl -s -o /dev/null -D - "$authorize" | tr -d '\r' | sed -n 's/^[Ll]ocation: //p')
state=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["state"][0])' "$location")
bank_code=$(python3 -c 'import sys, urllib.parse as u; print(u.parse_qs(u.urlparse(sys.argv[1]).query)["code"][0])' "$location")
code=$(form /bank/callback --data-urlencode "state=$state" --data-urlencode "code=$bank_code" --data-urlencode error=)
connection_id=$(sql "select id from bank_connections where state = 'active'")
[ "$code" = 303 ] && [ "$(loc)" = /settings/banks ] && [ "$connection_id" != "$old_connection" ] && [ "$(sql "select count(*) from bank_accounts where connection_id = '$connection_id' and account_id is not null")" = 2 ] && [ "$(sql "select next_run_at is not null from bank_connections where id = '$connection_id'")" = t ] \
  && pass "the new connection has both accounts already linked and is due, with no choice" || fail "renewal: $code $(loc)"
[ "$(sql "select count(*) from bank_connections where id = '$old_connection'")" = 0 ] && [ "$(sql "select count(*) from accounts where source = 'enable_banking'")" = 2 ] && pass "the old connection is gone, and no account was made twice" || fail "old connection or accounts"
r=$(sync)
[ "$(count same <<<"$r")" -gt 0 ] && [ "$(count new <<<"$r")" = 0 ] && pass "the renewed connection read the window and found every row it had" || fail "after renewal: $r"
last_window=$(fakeapi GET /fake/log | jq -r '.[]' | grep transactions | tail -1)
[[ "$last_window" == *"strategy=default"* ]] && pass "and asked for the window, not the whole history" || fail "renewal window: $last_window"

echo "== a rate limit rests the connection"
fakeapi POST /fake/scenario '{"name": "rate_limit_next"}' >/dev/null
r=$(sync)
[ "$(jq -r '.errorCode' <<<"$r")" = bank.rate_limited ] && pass "the bank said 429" || fail "429: $r"
asked=$(fake_calls "")
r=$(sync)
[ "$(jq -r '.error' <<<"$r")" = "no run" ] && sync_says "left alone for a while" && [ "$(fake_calls "")" = "$asked" ] && pass "a refresh by hand is refused while it rests, and the bank was not asked" || fail "resting: $r"
[ "$(sql "select rest_until is not null and failures = 0 from bank_connections where id = '$connection_id'")" = t ] && pass "it rests until a time, and no failure was counted" || fail "rest_until"

hold after-rate
echo "== the application can be taken away once nothing lives by it, and a connection is removed by its question"
[ "$(form /settings/banks/profile/delete)" = 303 ] && [ "$(sql "select count(*) from bank_profiles")" = 1 ] && pass "the application stays while a bank is connected through it" || fail "profile removed too early"
code=$(form "/settings/banks/$connection_id/remove")
[ "$code" = 303 ] && [ "$(sql "select state from bank_connections where id = '$connection_id'")" = removed ] && [ "$(sql "select count(*) from accounts where source = 'enable_banking'")" = 2 ] && pass "the connection is marked removed; the accounts and their bookings stay" || fail "remove: $code"

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
