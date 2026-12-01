#!/usr/bin/env bash
# The shared start of the development smoke scripts (dev/smoke.sh, dev/smoke-bank.sh): a throwaway Compose project of this repository on a free local
# port (own project name, a temporary override), the helpers that talk to it as a signed-in person, and smoke_start, which builds and starts it and makes
# the first account with throwaway values. Everything is removed by the exit trap with its own volumes and image; nothing else is touched.
# Before sourcing: SMOKE_NAME (the project's prefix), optionally SMOKE_FILES (more -f files) and SMOKE_SERVICES (more services of the override, as YAML).
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

work=$(mktemp -d)
project="finance-${SMOKE_NAME:-smoke}-$$"
port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
base="http://127.0.0.1:$port"
compose=(docker compose -p "$project" -f docker-compose.yml ${SMOKE_FILES:-} -f "$work/override.yml")
cat > "$work/override.yml" <<EOF
services:
  app:
    ports: !override
      - "127.0.0.1:$port:8080"
${SMOKE_SERVICES:-}
EOF
cleanup() { "${compose[@]}" down -v --rmi local >/dev/null 2>&1 || true; rm -rf "$work"; }
trap cleanup EXIT

fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails + 1)); }
api() {    # method path [json body]
  local args=(-s -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X "$1" "$base$2")
  if [ $# -ge 3 ]; then args+=(-H 'Content-Type: application/json' -d "$3"); fi
  curl "${args[@]}"
}
upload() { # file [more form fields as curl arguments]
  local file=$1; shift
  curl -s -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -F "file=@$file" "$@" "$base/api/imports"
}
totp() { python3 - "$1" <<'PY'
import base64, hashlib, hmac, struct, sys, time
secret = sys.argv[1].upper()
key = base64.b32decode(secret + "=" * (-len(secret) % 8))
digest = hmac.new(key, struct.pack(">Q", int(time.time()) // 30), hashlib.sha1).digest()
offset = digest[-1] & 15
print("%06d" % ((struct.unpack(">I", digest[offset:offset + 4])[0] & 0x7fffffff) % 1000000))
PY
}


# ---- base 1.0: what a person does is a form posted to a page and a page read (docs/MOVE-1.0.md); the JSON addresses of 0.x that are still mapped (api) are the areas that have not moved yet ----
# form PATH [curl args]: posts a form as the browser does (the session cookie, the app's Origin, the header that takes the form token's place); prints the status; the answer is in $work/page, the Location in $LOC
form() {
  local path=$1; shift
  local code; code=$(curl -s -o "$work/page" -D "$work/hdr" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -H 'Accept-Language: en' -X POST "$base$path" --data-urlencode _=1 "$@")
  LOC=$(grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//')
  echo "$code"
}
page() { curl -s -b "$work/jar" -H 'Accept-Language: en' "$base$1"; }
# sql QUERY: reads (or, for a script that must, sets) a row of the stack's database; one value a line
sql() { "${compose[@]}" exec -T db psql -U postgres -At -c "$1"; }
# acc_make NAME [KIND] [CURRENCY]: a manual account through its form; prints its id
acc_make() { form /accounts/new --data-urlencode "name=$1" --data-urlencode "kind=${2:-current}" --data-urlencode "currency=${3:-EUR}" --data-urlencode inNetWorth=on >/dev/null; sql "select id from accounts where name = '$1' order by created_at desc limit 1"; }
# bk_make ACCOUNT DAY AMOUNT COUNTERPARTY: a booking by hand through its form; prints its id
bk_make() { form /bookings/new --data-urlencode "accountId=$1" --data-urlencode "day=$2" --data-urlencode "amount=$3" --data-urlencode "counterparty=$4" >/dev/null; sql "select id from bookings where account_id = '$1' and counterparty = '$4' and day = '$2' order by first_seen_at desc limit 1"; }
# bk_rows ACCOUNT: id, day, amount of every row of the account's list; acc_exists ACCOUNT; headline ACCOUNT: the first balance as a number, or "none"
bk_rows() { page "/accounts/$1" | "$(dirname "${BASH_SOURCE[0]}")/pages.py" rows; }
acc_line() { page /accounts | "$(dirname "${BASH_SOURCE[0]}")/pages.py" accounts | awk -F'\t' -v a="$1" '$1 == a'; }
acc_exists() { [ -n "$(acc_line "$1")" ]; }
headline() { local v; v=$(acc_line "$1" | cut -f3); echo "${v:-none}"; }


smoke_start() {
  echo "== build and start ($project on port $port)"
  "${compose[@]}" up -d --build >"$work/up.log" 2>&1 || { cat "$work/up.log"; exit 1; }
  for _ in $(seq 1 120); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
  [ "$(curl -s "$base/api/health" | jq -r .status)" = ok ] && pass "the app answers, health ok" || { fail "health"; "${compose[@]}" logs app | tail -20; exit 1; }

  echo "== the first account, from the setup code in the log"
  code=$("${compose[@]}" logs app 2>/dev/null | grep -io 'setup code[^A-Za-z0-9]*[A-Za-z0-9-]*' | tail -1 | grep -o '[A-Za-z0-9-]*$')
  password=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  # step 1: the code, a name and a password; the answer shows the secret of the authenticator once; step 2: its first code and "I have saved the recovery codes" (the session cookie lands in the jar)
  [ "$(form /setup --data-urlencode "code=$code" --data-urlencode user=smoke --data-urlencode "password=$password")" = 200 ] || { fail "setup was refused"; exit 1; }
  secret=$(python3 -c 'import re, sys; m = re.search(r"<code class=\"secret[^\"]*\">([^<]+)</code>", open(sys.argv[1], encoding="utf-8").read()); print(m.group(1).replace(" ", "") if m else "")' "$work/page")
  # the throwaway values of this run stay in its temporary folder (removed with the stack), so a person can sign in to a held stack in a browser
  printf '%s\n%s\n' "$password" "$secret" > "$work/login"
  [ "$(form /setup --data-urlencode step=2 --data-urlencode "code=$code" --data-urlencode user=smoke --data-urlencode saved=1 --data-urlencode "totp=$(totp "$secret")")" = 303 ] || { fail "setup: the first code was refused"; exit 1; }
  [ "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -H 'Accept-Language: en' "$base/accounts")" = 200 ] && pass "signed in as the throwaway first account" || { fail "setup"; exit 1; }
  # nothing real is ever called by a script: the runner's first tick is a minute after the start, so the two outbound sources are switched off before it (a script that wants them points them at the fake bank)
  sql "insert into instance_settings (key, value) values ('rates.enabled', 'false'), ('depot.price_source', '\"none\"') on conflict (key) do update set value = excluded.value" >/dev/null
}
