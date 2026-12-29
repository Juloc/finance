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
  LOC=$(grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//') || true      # no Location is an answer too (a refused file)
  printf '%s' "$LOC" > "$work/loc"      # a call in $( ) cannot set $LOC: the file can be read after it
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


# ---- the import and the export as the pages do them (M2): a file is posted to a page, the job it starts is polled (its live part is the status), the next step is a page ----
# job_wait ID: polls the live part of a job (the markup the page's live region swaps) until it no longer runs; prints done, failed, gone or timeout
job_wait() {
  local s
  for _ in $(seq 1 6000); do
    s=$(curl -s -b "$work/jar" -H 'X-Base-Part: 1' -H 'Accept: text/html' "$base/jobs/panel?job=$1" | grep -o 'data-job="[a-z]*"' | head -1 | cut -d'"' -f2)
    if [ "$s" != running ]; then echo "${s:-gone}"; return; fi
    sleep 0.2
  done
  echo timeout
}
# post_file PATH FILE [curl args]: a file posted to a page as its drop field does; the status is printed, the Location (the page of the job it started) is in $LOC when called without $( )
post_file() {
  local path=$1 file=$2; shift 2
  local code; code=$(curl -s -o "$work/page" -D "$work/hdr" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -H 'Accept-Language: en' -F "file=@$file" "$@" "$base$path")
  LOC=$(grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//') || true      # no Location is an answer too (a refused file)
  printf '%s' "$LOC" > "$work/loc"      # a call in $( ) cannot set $LOC: the file can be read after it
  echo "$code"
}
# job_of LOC: the id of the job a redirect leads to (the job= of the address, else the last segment of the path (the upload's own id is its job's; so is an export's))
job_of() { local l=${1#*job=}; if [ "$l" = "$1" ]; then l=${1%%\?*}; l=${l##*/}; else l=${l%%&*}; fi; echo "$l"; }
# import_dry FILE [ACCOUNT]: the file to the page of the import, the job waited for; a CSV goes through its column step with the proposed roles and the account; prints the upload's id (its dry run is /settings/import/ID?step=dry)
import_dry() {
  local file=$1 account=${2:-} id state html args=()
  post_file "/settings/import${account:+?account=$account}" "$file" >/dev/null
  id=$(job_of "$LOC"); state=$(job_wait "$id")
  [ "$state" = done ] || { echo "the upload's job: $state" >&2; return 1; }
  html=$(page "/settings/import/$id")
  if grep -q 'name="role.0"' <<<"$html"; then
    while IFS= read -r line; do args+=(--data-urlencode "$line"); done < <("$(dirname "${BASH_SOURCE[0]}")/pages.py" columns <<<"$html")
    form "/settings/import/$id" --data-urlencode _form=columns "${args[@]}" --data-urlencode "account=$account" >/dev/null
    id=$(job_of "$LOC"); state=$(job_wait "$id")
    [ "$state" = done ] || { echo "the job of the columns: $state" >&2; return 1; }
  fi
  echo "$id"
}
# dry_json ID: what the dry run of an upload says, as JSON: the counts of all its runs (from the runs themselves), and per account its run, its digest (the hidden fields of the page) and the account it goes to
dry_json() {
  local id=$1 runs counts accounts
  runs=$(page "/settings/import/$id?step=dry" | "$(dirname "${BASH_SOURCE[0]}")/pages.py" runs)
  counts=$(sql "select coalesce(jsonb_build_object('new', sum((counts->>'new')::int), 'enriched', sum((counts->>'enriched')::int), 'same', sum((counts->>'same')::int), 'balances', sum((counts->>'balances')::int))::text, '{}') from import_runs where upload_id = '$id'")
  accounts=$(while IFS=$'\t' read -r run digest; do [ -n "$run" ] && jq -n --arg r "$run" --arg d "$digest" --arg a "$(sql "select coalesce(account_id::text, '') from import_runs where id = '$run'")" '{runId: $r, digest: $d, accountId: $a}'; done <<<"$runs" | jq -s .)
  jq -n --argjson c "${counts:-{\}}" --argjson a "${accounts:-[]}" '{counts: $c, accounts: $a}'
}
# apply_all ID: applies every account of a dry run as shown, waits for the job, prints the runs (one a line); an apply that did not end well says so on stderr
apply_all() {
  local id=$1 args=() i=0 run digest state
  while IFS=$'\t' read -r run digest; do args+=(--data-urlencode "run.$i=$run" --data-urlencode "digest.$i=$digest"); i=$((i + 1)); echo "$run"; done < <(page "/settings/import/$id?step=dry" | "$(dirname "${BASH_SOURCE[0]}")/pages.py" runs)
  form "/settings/import/$id?step=dry" --data-urlencode _form=apply "${args[@]}" >/dev/null
  state=$(job_wait "$(job_of "$LOC")")
  [ "$state" = done ] || echo "apply refused: job $state" >&2
}
# rollback_run RUN: takes a run back (the question's page posts a job), waits for it; prints the state of the job
rollback_run() { form "/settings/import/runs/$1/rollback" >/dev/null; job_wait "$(job_of "$LOC")"; }

# contract_make NAME AMOUNT ANCHOR [ACCOUNT_ID] [DIRECTION]: a contract through its form; prints its id (the form redirects to the contract's page)
contract_make() { form /contracts/new --data-urlencode "name=$1" --data-urlencode "amount=$2" --data-urlencode currency=EUR --data-urlencode "direction=${5:-expense}" --data-urlencode cycle=monthly --data-urlencode interval=1 --data-urlencode "anchorOn=$3" --data-urlencode cancelState=none --data-urlencode countsAsFixedCost=on --data-urlencode "accountId=${4:-}" >/dev/null; echo "${LOC##*/}"; }
# budget_make NAME AMOUNT PERIOD [CATEGORY_ID]: a budget through its form, and its category through the page of its scope; prints its id
budget_make() { form /budgets/new --data-urlencode "name=$1" --data-urlencode "amount=$2" --data-urlencode currency=EUR --data-urlencode "period=${3:-monthly}" --data-urlencode carry=off --data-urlencode carryStart=first --data-urlencode isActive=on >/dev/null; local id="${LOC##*/}"; [ -z "${4:-}" ] || form "/budgets/$id/scope/categories" --data-urlencode "ids=$4" >/dev/null; echo "$id"; }

smoke_start() {
  echo "== build and start ($project on port $port)"
  "${compose[@]}" up -d --build >"$work/up.log" 2>&1 || { cat "$work/up.log"; exit 1; }
  for _ in $(seq 1 120); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
  [ "$(curl -s "$base/api/health" | jq -r .status)" = ok ] && pass "the app answers, health ok" || { fail "health"; "${compose[@]}" logs app | tail -20; exit 1; }

  echo "== the first account, from the setup code in the log"
  code=$("${compose[@]}" logs app 2>/dev/null | grep -io 'setup code[^A-Za-z0-9]*[A-Za-z0-9-]*' | tail -1 | grep -o '[A-Za-z0-9-]*$')
  password=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  # the account step of the setup page: a name and a password; where the installation asks for a second factor its first code follows (the secret stands on the answer once)
  done_as=$(form /setup --data-urlencode step=account --data-urlencode way=password --data-urlencode "code=$code" --data-urlencode user=smoke --data-urlencode "password=$password")
  secret=$(python3 -c 'import re, sys; m = re.search(r"<code class=\"secret[^\"]*\">([^<]+)</code>", open(sys.argv[1], encoding="utf-8").read()); print(m.group(1).replace(" ", "") if m else "")' "$work/page")
  # the throwaway values of this run stay in its temporary folder (removed with the stack), so a person can sign in to a held stack in a browser
  printf '%s\n%s\n' "$password" "$secret" > "$work/login"
  if [ "$done_as" = 200 ] && [ -n "$secret" ]; then done_as=$(form /setup --data-urlencode step=totp --data-urlencode "code=$code" --data-urlencode user=smoke --data-urlencode saved=1 --data-urlencode "totp=$(totp "$secret")"); fi
  [ "$done_as" = 200 ] || [ "$done_as" = 303 ] || { fail "setup was refused: HTTP $done_as"; exit 1; }
  [ "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -H 'Accept-Language: en' "$base/accounts")" = 200 ] && pass "signed in as the throwaway first account" || { fail "setup"; exit 1; }
  # nothing real is ever called by a script: the runner's first tick is a minute after the start, so the two outbound sources are switched off before it (a script that wants them points them at the fake bank)
  sql "insert into instance_settings (key, value) values ('rates.enabled', 'false'), ('depot.price_source', '\"none\"') on conflict (key) do update set value = excluded.value" >/dev/null
}
