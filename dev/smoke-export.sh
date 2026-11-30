#!/usr/bin/env bash
# Development only (ARCHITECTURE 18.8, step H3): the export of all data and its restore, against the app in Docker. Builds and starts this repository's stack under a project name of its
# own on a free local port, makes the first account with throwaway values, makes some invented data (two accounts, bookings, a note, a category, a split, a merchant), then: the export needs a
# fresh proof, the ZIP has a manifest whose hashes are true and no secret column, the person's rows are erased (as the base's deletion of one person would), the dry run says everything is new and
# writes nothing, the restore brings it back, a second restore says everything is the same and changes nothing, a damaged file is refused, and the second export is the first (data, CSV).
# The stack is removed with its own volumes and image (nothing else is touched). Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start
password=$(sed -n 1p "$work/login")

check() { if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi; }
confirm() { api POST /api/auth/step-up "$(jq -n --arg p "$password" '{proof: $p, purpose: "export"}')" >/dev/null; }
post_file() { # route file -> body
  curl -s -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST -H 'Content-Type: application/zip' --data-binary "@$2" "$base/api/export/import/$1"
}
export_to() { # file -> http code
  curl -s -o "$1" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST -H 'Content-Type: application/json' -d '{}' "$base/api/export"
}
psql() { "${compose[@]}" exec -T db psql -U postgres -d postgres -Atq "$@" | tr -d '\r'; }

echo "== invented data"
a1=$(api POST /api/accounts '{"name": "Giro Beispiel", "kind": "current", "currency": "EUR"}' | jq -r .id)
a2=$(api POST /api/accounts '{"name": "Spar Beispiel", "kind": "savings", "currency": "EUR"}' | jq -r .id)
book() { api POST /api/bookings "$(jq -n --arg a "$1" --arg d "$2" --argjson m "$3" --arg c "$4" '{accountId: $a, day: $d, amount: $m, currency: "EUR", counterparty: $c}')" | jq -r .id; }
b1=$(book "$a1" 2026-11-01 -12.30 "Kiosk Beispiel")
b2=$(book "$a1" 2026-10-05 -10 "Einkauf Beispiel")
book "$a2" 2026-10-06 25 "Zins Beispiel" >/dev/null
food=$(api GET /api/categories | jq -r '.items[] | select(.key == "food") | .id')
api PUT "/api/bookings/$b1" '{"note": "Notiz mit Umlaut äöü", "isIgnored": false}' >/dev/null
api PUT "/api/bookings/$b1/category" "$(jq -n --arg c "$food" '{categoryId: $c}')" >/dev/null
api PUT "/api/bookings/$b2/lines" '{"lines": [{"amount": -4, "note": "Teil"}, {"amount": -6, "note": ""}]}' >/dev/null
api POST /api/merchants '{"name": "Kiosk Beispiel"}' >/dev/null
uid=$(psql -c "select id from users where name = 'smoke'")
psql -c "update bookings set raw = convert_to('CANARY-SMOKE-99', 'UTF8') where id = '$b1'"

echo "== the export needs a fresh proof"
# the first sign-in counts as a proof for a minute (the base): the export wants one of the last minute, so a minute has to pass first
sleep 62
check "no proof, no export" 403 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST -H 'Content-Type: application/json' -d '{}' "$base/api/export")"
confirm
check "the export answers the ZIP" 200 "$(export_to "$work/e1.zip")"
check "it has a manifest" finanzen-export "$(unzip -p "$work/e1.zip" manifest.json | jq -r .format)"
check "three bookings in it" 3 "$(unzip -p "$work/e1.zip" data/bookings.ndjson | wc -l)"
bad=$(python3 - "$work/e1.zip" <<'PY'
import hashlib, json, sys, zipfile
z = zipfile.ZipFile(sys.argv[1]); m = json.loads(z.read("manifest.json"))
print(sum(1 for f in m["files"] if hashlib.sha256(z.read(f["name"])).hexdigest() != f["sha256"]))
PY
)
check "every hash in the manifest is true" 0 "$bad"
check "no secret in any part" 0 "$(for n in $(unzip -Z1 "$work/e1.zip"); do unzip -p "$work/e1.zip" "$n"; done | grep -c 'CANARY-SMOKE' || true)"

echo "== erase the person's rows, then the dry run and the restore"
for t in import_effects budgets accounts securities contracts loans assets category_rules categories merchants collections account_groups category_seeds transfer_rules net_worth_parts import_runs contract_dismissals user_settings app_audit; do
  psql -c "delete from $t where user_id = '$uid'"
done
check "nothing is left" 0 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
confirm
plan=$(post_file plan "$work/e1.zip")
check "the dry run: three bookings are new" 3 "$(jq -r '[.kinds[] | select(.kind == "bookings")][0].new' <<<"$plan")"
check "the dry run writes nothing" 0 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
digest=$(jq -r .digest <<<"$plan")
check "an apply with another digest is refused" export.digest_changed "$(post_file "apply?digest=$(printf '0%.0s' $(seq 64))" "$work/e1.zip" | jq -r .error)"
check "and writes nothing" 0 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
done=$(post_file "apply?digest=$digest" "$work/e1.zip")
check "the restore brings the bookings back" 3 "$(jq -r '[.kinds[] | select(.kind == "bookings")][0].new' <<<"$done")"
check "with their ids" "$b1" "$(psql -c "select id from bookings where user_id = '$uid' and note <> ''")"
check "and their lines" 2 "$(psql -c "select count(*) from booking_lines where user_id = '$uid'")"
stamps=$(psql -c "select string_agg(updated_at::text, ',' order by id) from bookings where user_id = '$uid'")

echo "== a second restore changes nothing"
plan2=$(post_file plan "$work/e1.zip")
check "nothing is new" 0 "$(jq '[.kinds[].new] | add' <<<"$plan2")"
check "nothing differs" 0 "$(jq '[.kinds[].differs] | add' <<<"$plan2")"
post_file "apply?digest=$(jq -r .digest <<<"$plan2")" "$work/e1.zip" >/dev/null
check "no time moved" "$stamps" "$(psql -c "select string_agg(updated_at::text, ',' order by id) from bookings where user_id = '$uid'")"

echo "== a damaged file is refused"
head -c 3000 "$work/e1.zip" > "$work/cut.zip"
check "a cut ZIP" export.zip_invalid "$(post_file plan "$work/cut.zip" | jq -r .error)"
echo "not a zip, but long enough to have a size of its own" > "$work/text.zip"
check "a text file" export.zip_invalid "$(post_file plan "$work/text.zip" | jq -r .error)"

echo "== the round trip"
confirm
check "the second export answers" 200 "$(export_to "$work/e2.zip")"
same=$(python3 - "$work/e1.zip" "$work/e2.zip" <<'PY'
import sys, zipfile
a, b = zipfile.ZipFile(sys.argv[1]), zipfile.ZipFile(sys.argv[2])
keep = lambda z: sorted(n for n in z.namelist() if n.startswith(("data/", "pictures/", "csv/")))
print(int(keep(a) == keep(b) and all(a.read(n) == b.read(n) for n in keep(a))))
PY
)
check "the second export is the first (data, pictures, csv)" 1 "$same"

echo "== a client that leaves in the middle of an export leaves nothing held (a real server, a slow reader)"
psql -c "insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
  select gen_random_uuid(), '$uid', '$a1', 'file:leave#' || g, 'booked', date '2020-01-01' + (g % 900), -1.5, 'EUR', 'Laden ' || g || ' Beispielstadt mit einem recht langen Namen', 'LADEN', 'Einkauf mit einem Zweck, der auch lang ist ' || g, now(), now() from generate_series(1, 80000) g"
# the limit of three exports an hour is kept in memory: a restart of the app (sessions are in the database) starts the count again
"${compose[@]}" restart app >/dev/null 2>&1
for _ in $(seq 1 60); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
confirm
# the reader takes 20 KB a second and leaves after two seconds: the writer is blocked on a full pipe when the connection goes
curl -s -o /dev/null --limit-rate 20k --max-time 2 -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST -H 'Content-Type: application/json' -d '{}' "$base/api/export" || true
code=0
for _ in $(seq 1 30); do
  confirm
  code=$(export_to "$work/e3.zip")
  [ "$code" = 200 ] && break
  sleep 1
done
check "a second export is not told that one is running" 200 "$code"
check "no snapshot is left open" 0 "$(psql -c "select count(*) from pg_stat_activity where state = 'idle in transaction' and query like 'set transaction read only%'")"
check "the failed one is in the history with a code" 1 "$(psql -c "select count(*) from app_audit where user_id = '$uid' and action = 'export.failed' and detail ? 'code'")"

echo "== done: $fails failure(s)"
exit "$fails"
