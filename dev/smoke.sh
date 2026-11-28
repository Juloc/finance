#!/usr/bin/env bash
# Development only (ARCHITECTURE 9, slice 1d): the readers against the app in Docker. Builds and starts this repository's stack under a project
# name of its own on a free local port (a throwaway Compose override in a temporary folder), makes the first account with throwaway values,
# imports every fixture of dev/fixtures twice through the API (the second run must change nothing), checks the balances, rolls every run back,
# checks again, and removes the stack with its own volumes and image (nothing else is touched, nothing is pruned).
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start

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
