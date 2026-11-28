#!/usr/bin/env bash
# Development only (ARCHITECTURE 9, slice 1d): the readers against the app in Docker. Builds and starts this repository's stack under a project
# name of its own on a free local port (a throwaway Compose override in a temporary folder), makes the first account with throwaway values,
# imports every fixture of dev/fixtures twice through the API (the second run must change nothing), checks the balances, rolls every run back,
# checks again, and removes the stack with its own volumes and image (nothing else is touched, nothing is pruned).
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."

work=$(mktemp -d)
project="finance-smoke-$$"
port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
base="http://127.0.0.1:$port"
compose=(docker compose -p "$project" -f docker-compose.yml -f "$work/override.yml")
cat > "$work/override.yml" <<EOF
services:
  app:
    ports: !override
      - "127.0.0.1:$port:8080"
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

echo "== build and start ($project on port $port)"
"${compose[@]}" up -d --build >"$work/up.log" 2>&1 || { cat "$work/up.log"; exit 1; }
for _ in $(seq 1 120); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
[ "$(curl -s "$base/api/health" | jq -r .status)" = ok ] && pass "the app answers, health ok" || { fail "health"; "${compose[@]}" logs app | tail -20; exit 1; }

echo "== the first account, from the setup code in the log"
code=$("${compose[@]}" logs app 2>/dev/null | grep -o 'setup code: [A-Z0-9-]*' | tail -1 | cut -d' ' -f3)
password=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
secret=$(api POST /api/setup/begin "$(jq -n --arg c "$code" --arg p "$password" '{code: $c, user: "smoke", password: $p}')" | jq -r .secret)
api POST /api/setup/finish "$(jq -n --arg c "$code" --arg t "$(totp "$secret")" '{code: $c, user: "smoke", totp: $t}')" >/dev/null
[ "$(api GET /api/auth/me | jq -r .user)" = smoke ] && pass "signed in as the throwaway first account" || { fail "setup"; exit 1; }

# the Finanzguru export is a workbook; its sheet is kept as text (FixtureTests checks it is the test builder's sample)
python3 - "$work/finanzguru.xlsx" dev/fixtures/finanzguru.sheet1.xml <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    z.write(sys.argv[2], "xl/worksheets/sheet1.xml")
PY

# the dry run of a file; a CSV goes through its column step with the proposed roles
dry_run() { # file [account]
  local file=$1 extra=() answer
  if [ -n "${2:-}" ]; then extra=(--form-string "accountId=$2"); fi
  answer=$(upload "$file" "${extra[@]}")
  if [ "$(jq -r .step <<<"$answer")" = columns ]; then
    answer=$(upload "$file" "${extra[@]}" --form-string "roles=$(jq -r '.roles | join(",")' <<<"$answer")")
  fi
  echo "$answer"
}
# applies every account of a dry run as shown and prints the runs
apply_all() {
  jq -r '.accounts[] | "\(.runId) \(.digest)"' <<<"$1" | while read -r run digest; do
    api POST "/api/imports/$run/apply" "{\"digest\": \"$digest\"}" | jq -e 'has("new")' >/dev/null || echo "apply refused: $run" >&2
    echo "$run"
  done
}
state() { api GET "/api/bookings?accountId=$1&limit=200" | jq -c .items; api GET /api/accounts | jq -c --arg a "$1" '.items[] | select(.id == $a) | .balances'; }
headline() { api GET /api/accounts | jq -r --arg a "$1" '.items[] | select(.id == $a) | .balance.amount // "none"'; }

runs=()
checked=()
import_twice() { # file, bookings it holds, the balance it anchors ("none"), [the account a CSV goes to]
  local file=$1 rows=$2 want=$3 chosen=${4:-} first second account before
  echo "== $(basename "$file")"
  first=$(dry_run "$file" "$chosen")
  echo "      dry run: $(jq -c '.counts' <<<"$first")"
  [ "$(jq -r .counts.new <<<"$first")" = "$rows" ] && pass "first run: $rows new" || fail "first run: $first"
  mapfile -t applied < <(apply_all "$first")
  runs+=("${applied[@]}")
  account=${chosen:-$(api GET '/api/imports?limit=200' | jq -r --arg r "${applied[0]}" '.items[] | select(.id == $r) | .accountId')}
  [ "$(headline "$account")" = "$want" ] && pass "balance after the first run: $want" || fail "balance after the first run: $(headline "$account"), expected $want"
  before=$(state "$account")

  second=$(dry_run "$file" "$chosen")
  echo "      dry run again: $(jq -c '.counts' <<<"$second")"
  [ "$(jq -r '.accounts[0].accountId' <<<"$second")" = "$account" ] && pass "the account is remembered for the file's source" || fail "mapping: $(jq -c .accounts <<<"$second")"
  [ "$(jq -r '"\(.counts.new) \(.counts.same) \(.counts.balances)"' <<<"$second")" = "0 $rows 0" ] && pass "second run: nothing new, $rows the same" || fail "second run: $(jq -c .counts <<<"$second")"
  mapfile -t applied < <(apply_all "$second")
  runs+=("${applied[@]}")
  [ "$(state "$account")" = "$before" ] && pass "applying it again changed nothing" || fail "the second apply changed the account"
  checked+=("$account ${chosen:-made}")
}

new_account() { api POST /api/accounts "{\"name\": \"$1\", \"kind\": \"current\", \"currency\": \"EUR\"}" | jq -r .id; }
import_twice dev/fixtures/bookings.csv 4 none "$(new_account "Giro UTF-8")"
import_twice dev/fixtures/bookings-cp1252.csv 4 none "$(new_account "Giro Windows-1252")"
import_twice dev/fixtures/statement.mt940 2 3912.20
import_twice dev/fixtures/statement.camt053.xml 2 3912.20
import_twice "$work/finanzguru.xlsx" 4 2336.40

echo "== roll every run back, the newest first"
for ((i = ${#runs[@]} - 1; i >= 0; i--)); do
  api POST "/api/imports/${runs[i]}/rollback" | jq -e 'has("deleted")' >/dev/null || fail "rollback of ${runs[i]}"
done
for entry in "${checked[@]}"; do
  read -r account how <<<"$entry"
  if [ "$how" = made ]; then
    [ -z "$(api GET /api/accounts | jq -r --arg a "$account" '.items[] | select(.id == $a) | .id')" ] && pass "the account the import made is gone again" || fail "account $account is still there"
  else
    [ "$(state "$account")" = "[]"$'\n'"[]" ] && [ "$(headline "$account")" = none ] && pass "the chosen account is empty again, with no balance" || fail "account $account after rollback: $(state "$account")"
  fi
done

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
