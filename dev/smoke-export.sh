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
confirm() { form /confirm --data-urlencode "proof=$password" --data-urlencode purpose=export --data-urlencode next=/ >/dev/null; }
psql() { "${compose[@]}" exec -T db psql -U postgres -d postgres -Atq "$@" | tr -d '\r'; }
# the export as a person gets it: the page's form posts and leads to the page of the job, the job is polled, the file is loaded once from its one address; prints the HTTP status of the download ("job failed" when the job did)
export_to() { # file
  local c id; c=$(form /settings/data)
  [ "$c" = 303 ] || { echo "$c"; return; }
  id=$(job_of "$(cat "$work/loc")")
  [ "$(job_wait "$id")" = done ] || { echo "job failed"; return; }
  printf %s "$id" > "$work/export_id"      # export_to runs in $( ): the id is read from the file
  curl -s -o "$1" -w '%{http_code}' -b "$work/jar" -c "$work/jar" "$base/settings/data/export/$id/file"
}
# restore_file ROUTE-QUERY FILE: the file posted to the page of the restore (the dry run, or with ?digest= the apply); prints the state of its job; the page of the job is in $work/restore.html
restore_file() {
  post_file "/settings/data/restore${1:+?$1}" "$2" >/dev/null
  local state; state=$(job_wait "$(job_of "$(cat "$work/loc")")")
  page "$(cat "$work/loc")" > "$work/restore.html"
  echo "$state"
}
plan_numbers() { "$(dirname "$0")/pages.py" plan < "$work/restore.html"; }

echo "== invented data"
a1=$(acc_make "Giro Beispiel")
a2=$(acc_make "Spar Beispiel" savings)
b1=$(bk_make "$a1" 2026-11-01 -12.30 "Kiosk Beispiel")
b2=$(bk_make "$a1" 2026-10-05 -10 "Einkauf Beispiel")
bk_make "$a2" 2026-10-06 25 "Zins Beispiel" >/dev/null
food=$(api GET /api/categories | jq -r '.items[] | select(.key == "food") | .id')
form "/bookings/$b1" --data-urlencode note="Notiz mit Umlaut äöü" >/dev/null
form "/bookings/$b1/category" --data-urlencode "category=$food" >/dev/null
form "/bookings/$b2/split" --data-urlencode currency=EUR --data-urlencode lines.0.amount=-4 --data-urlencode lines.0.note=Teil --data-urlencode lines.1.amount=-6 --data-urlencode lines.1.note= >/dev/null
api POST /api/merchants '{"name": "Kiosk Beispiel"}' >/dev/null
uid=$(psql -c "select id from users where name = 'smoke'")
psql -c "update bookings set raw = convert_to('CANARY-SMOKE-99', 'UTF8') where id = '$b1'"

echo "== the export needs the proof of the base (five minutes: the confirm page leads on while one stands)"
psql -c "update sessions set confirmed_at = null where user_id = '$uid'"
code=$(form /settings/data); check "no proof, no export: the post leads to the confirm page" "yes" "$(case "$(cat "$work/loc")" in /confirm\?*) echo yes;; *) echo "$code $(cat "$work/loc")";; esac)"
check "and nothing was made" 0 "$(psql -c "select count(*) from app_audit where user_id = '$uid' and action like 'export.%'")"
confirm
check "the export answers the ZIP" 200 "$(export_to "$work/e1.zip")"
check "the page of the job offered it once: a second try finds nothing" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" "$base/settings/data/export/$(cat "$work/export_id")/file")"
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
check "the dry run is a job that ends" done "$(restore_file "" "$work/e1.zip")"
check "the dry run: the rows of the file are new (accounts, bookings, ...)" "yes" "$([ "$(plan_numbers | cut -f1)" -ge 3 ] && echo yes || echo no)"
check "the dry run writes nothing" 0 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
digest=$(grep -o 'digest=[0-9a-f]\{64\}' "$work/restore.html" | head -1 | cut -d= -f2)
[ -n "$digest" ] && pass "the page of the dry run names its digest, for the apply" || fail "no digest on the page of the dry run"
check "an apply with another digest writes nothing and shows the new dry run" "yes" "$(restore_file "digest=$(printf '0%.0s' $(seq 64))" "$work/e1.zip" >/dev/null; grep -q 'no longer what the dry run saw' "$work/restore.html" && [ "$(psql -c "select count(*) from bookings where user_id = '$uid'")" = 0 ] && echo yes || echo no)"
confirm
check "the restore is a job that ends" done "$(restore_file "digest=$digest" "$work/e1.zip")"
check "the restore brings the bookings back" 3 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
check "with their ids" "$b1" "$(psql -c "select id from bookings where user_id = '$uid' and note <> ''")"
check "and their lines" 2 "$(psql -c "select count(*) from booking_lines where user_id = '$uid'")"
stamps=$(psql -c "select string_agg(updated_at::text, ',' order by id) from bookings where user_id = '$uid'")

echo "== a second restore changes nothing"
confirm
restore_file "" "$work/e1.zip" >/dev/null
check "nothing is new, nothing differs" "0 0" "$(plan_numbers | awk -F'\t' '{print $1 " " $3}')"
# a restore that has nothing new offers no apply; asking for one with the first dry run's digest writes nothing either
confirm
restore_file "digest=$digest" "$work/e1.zip" >/dev/null
check "no time moved" "$stamps" "$(psql -c "select string_agg(updated_at::text, ',' order by id) from bookings where user_id = '$uid'")"

echo "== a damaged file is refused"
head -c 3000 "$work/e1.zip" > "$work/cut.zip"
confirm
# the guard of the ZIP runs while the file is received: a refused file is answered by the page itself (422, in words), no job is made
post_file /settings/data/restore "$work/cut.zip" > "$work/code"
check "a cut ZIP is refused by the page" 422 "$(cat "$work/code")"
check "and says why" yes "$(grep -q 'not a readable export' "$work/page" && echo yes || echo no)"
echo "not a zip, but long enough to have a size of its own" > "$work/text.zip"
post_file /settings/data/restore "$work/text.zip" > "$work/code"
check "a text file is refused by the page" 422 "$(cat "$work/code")"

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

echo "== a client that leaves in the middle of the download leaves nothing held (a real server, a slow reader)"
psql -c "insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
  select gen_random_uuid(), '$uid', '$a1', 'file:leave#' || g, 'booked', date '2020-01-01' + (g % 900), -1.5, 'EUR', 'Laden ' || g || ' Beispielstadt mit einem recht langen Namen', 'LADEN', 'Einkauf mit einem Zweck, der auch lang ist ' || g, now(), now() from generate_series(1, 80000) g"
# the limit of three exports an hour is kept in memory: a restart of the app (sessions are in the database) starts the count again
"${compose[@]}" restart app >/dev/null 2>&1
for _ in $(seq 1 60); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
confirm
c=$(form /settings/data); id=$(job_of "$(cat "$work/loc")"); check "the job of the big export ends" done "$(job_wait "$id")"
# the reader takes 20 KB a second and leaves after two seconds
curl -s -o /dev/null --limit-rate 20k --max-time 2 -b "$work/jar" "$base/settings/data/export/$id/file" || true
sleep 2
check "the file is gone from the disk (it is sent once, also to a client that left)" 0 "$("${compose[@]}" exec -T app sh -c 'ls /tmp/finanzen-export-* 2>/dev/null | wc -l' | tr -d '\r')"
confirm
check "a second export is not told that one is running" 200 "$(export_to "$work/e3.zip")"
check "no snapshot is left open" 0 "$(psql -c "select count(*) from pg_stat_activity where state = 'idle in transaction' and query like 'set transaction read only%'")"

echo "== done: $fails failure(s)"
exit "$fails"
