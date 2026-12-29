#!/usr/bin/env bash
# Development only (ARCHITECTURE 9, BUILD-PLAN A1): the fixed targets, measured on a throwaway stack with invented data. Prints PASS or FAIL per target
# and exits with the number of failures.
#   1. idle CPU of the app below 0.1 % of one core      2. idle memory of the app, ANONYMOUS, below 80 MB      3. PostgreSQL, idle, below 100 MB
#   4. an import of 100 000 Finanzguru rows (the page of the import: the file posted, the job of its dry run polled, the apply posted and polled) under 60 s, with the peak anonymous memory of the app at most 256 MB
#   5. the first page of Buchungen (the page /bookings: the rows, the future above, the balance of each day) over those rows under 100 ms (with their categories and merchants)
#   6. recategorising those 100 000 bookings (the dry run and the apply of "Erneut anwenden") under 20 s
#   7. the first page of the future (the page Buchungen, with the expected rows) with 40 contracts and 20 budgets over those bookings under 100 ms
#   8. the status of those 20 budgets (the page Budgets) under 200 ms
#   9. the worst case of a plan: 180 more budgets of one-day periods since 2000 with a carry (200 in all, the cap): the status and the future each under 2 s
#  13. the export of all of that person's data (every kind, the pictures, the CSVs) under 30 s, then, with their rows erased, the dry run and the restore of that file under 60 s
#      each (ARCHITECTURE 18.8), the peak anonymous memory of the app at most 256 MB through all three, and the second export the same as the first (the round trip)
#  14. the tax run over one year of those bookings (POST /api/tax/years/2026/analyse, ARCHITECTURE 20.10): under 30 s with a sixth of them matching the rules, the peak anonymous memory of the app
#      at most 256 MB, and a second run that changes nothing
# ONLY_PLAN=1 runs the import (it makes the data) and the plan targets 7, 7b, 8 and 9 alone.
# ONLY_EXPORT=1 leaves out the idle samples (1-3) and targets 5 to 12, which is the way to measure target 13 alone (the import of target 4 stays: it makes the data).
# HEAP_LIMIT=0x0A000000 starts the app with that DOTNET_GCHeapHardLimit instead of the image's, and ONLY_IMPORT=1 stops after target 4: together they are the margin
# run the full script ends with (the import of target 4 at 160 MB, which must read, plan and apply all rows with no OutOfMemoryException in the app's log; the
# peak line above stays judged at the image's ceiling of 224 MB). Neither is set in the first run.
# Like dev/smoke.sh it builds and starts this repository's stack under a project name of its own on a free local port (a Compose override in a temporary
# folder), makes the first account with throwaway values, and at the end removes that stack with its own volumes and image (nothing else is touched).
# CPU and memory come from /proc of the processes inside the containers, never from the app: asking the app would be work for it and would spoil exactly
# the idle numbers. Environment (this script only): IDLE=seconds of idle sampling (default 300: the clock ticks of 10 ms are the granularity of /proc, so 120 s read exactly 0.100 % where the threshold is "below 0.1 %"; 60 is the least that means
# anything), SETTLE=seconds to wait after the sign-in before sampling (default 150: the base gives the memory of the sign-in back once the app is quiet), ROWS (default 100000), LIST_CALLS (default 15).
# Memory is anonymous memory (RssAnon): the .NET runtime's files are pages the kernel can drop and share, RSS counts them; both are printed, the target
# is judged on RssAnon (as the base states it). PostgreSQL is judged on its processes counted without double counting (see dbmem), idle, before the import:
# after a bulk import its cache holds what it read, which is what a cache is for and no fault, so that figure is only printed.
# The peak of the import is the largest RssAnon of a sample every 0.25 s from the upload to the end of the apply, read inside the container.
# Needs docker, curl, jq and python3.
set -uo pipefail
cd "$(dirname "$0")/.."
IDLE=${IDLE:-300}; SETTLE=${SETTLE:-150}; ROWS=${ROWS:-100000}; LIST_CALLS=${LIST_CALLS:-15}

work=$(mktemp -d)
project="finance-measure-$$"
port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
base="http://127.0.0.1:$port"
compose=(docker compose -p "$project" -f docker-compose.yml -f "$work/override.yml")
cat > "$work/override.yml" <<EOF
services:
  app:
    ports: !override
      - "127.0.0.1:$port:8080"
EOF
if [ -n "${HEAP_LIMIT:-}" ]; then printf '    environment:\n      DOTNET_GCHeapHardLimit: "%s"\n' "$HEAP_LIMIT" >> "$work/override.yml"; fi
cleanup() { "${compose[@]}" down -v --rmi local >/dev/null 2>&1 || true; rm -rf "$work"; }
trap cleanup EXIT

fails=0
verdict() { # label, ok (1 or 0), text
  if [ "$2" = 1 ]; then echo "PASS  $1: $3"; else echo "FAIL  $1: $3"; fails=$((fails + 1)); fi
}
api() { # method path [json body]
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
now_ms() { python3 -c 'import time; print(int(time.time() * 1000))'; }
mb() { python3 -c "print('%.0f' % (${1:-0} / 1048576))"; }

# --- /proc, read inside the containers (the images have no ps): the .NET host is the process named dotnet
inapp() { "${compose[@]}" exec -T app sh -c "$1" 2>/dev/null | tr -d '\r'; }
APP_FIND='for p in /proc/[0-9]*; do [ "$(cat $p/comm 2>/dev/null)" = dotnet ] && break; done'
# user + system time of the app in ms (fields 14 and 15 of /proc/<pid>/stat, clock ticks; "dotnet" has no space in it)
cpu() { inapp "$APP_FIND; awk -v hz=\$(getconf CLK_TCK) '{print int((\$14+\$15)*1000/hz)}' \$p/stat"; }
anon() { inapp "$APP_FIND; awk '/^RssAnon/{print \$2*1024}' \$p/status"; }
rss() { inapp "$APP_FIND; awk '/^VmRSS/{print \$2*1024}' \$p/status"; }
# PostgreSQL: prints "real naive" in bytes. naive = the sum of VmRSS (counts the shared buffers and the binary once per process).
# real = the sum of RssAnon + the largest RssShmem (shared buffers, once) + the largest RssFile (the binary and libraries, once).
dbmem() { "${compose[@]}" exec -T db sh -c 'for p in /proc/[0-9]*; do awk "/^(Name|VmRSS|RssAnon|RssFile|RssShmem):/{printf \"%s \", \$2} END{print \"\"}" $p/status; done' 2>/dev/null | tr -d '\r' |
  awk '$1=="postgres"{n+=$2;a+=$3;if($4>f)f=$4;if($5>s)s=$5} END{printf "%d %d\n", (a+f+s)*1024, n*1024}'; }

echo "== build and start ($project on port $port)"
"${compose[@]}" up -d --build >"$work/up.log" 2>&1 || { cat "$work/up.log"; exit 1; }
for _ in $(seq 1 120); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
[ "$(curl -s "$base/api/health" | jq -r .status)" = ok ] || { echo "FAIL  the app does not answer"; "${compose[@]}" logs app | tail -20; exit 1; }

echo "== the first account (throwaway values; base 1.0: the setup page's own forms, as the browser posts them)"
form() { # path [curl args]: a form post as the browser sends it; prints the status, the answer is in $work/page and the Location (read after the call: a call in $( ) cannot set a variable) in $work/loc
  local path=$1; shift
  local code; code=$(curl -s -o "$work/page" -D "$work/hdr" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -H 'Accept-Language: en' -X POST "$base$path" --data-urlencode _=1 "$@")
  grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//' > "$work/loc"
  echo "$code"
}
# a failure is never quiet: the HTTP status, the start of the body and the count of OutOfMemoryException in the app's log (diag STATUS BODYFILE-or-text)
diag() {
  local body; if [ -f "$2" ]; then body=$(head -c 300 "$2" | tr '\r\n' '  '); else body=$(printf '%s' "$2" | head -c 300 | tr '\r\n' '  '); fi
  echo "      HTTP $1, body: ${body:-(empty)} | OutOfMemoryException in the app's log: $("${compose[@]}" logs app 2>/dev/null | grep -c 'OutOfMemoryException')"
}
sql() { "${compose[@]}" exec -T db psql -U postgres -d postgres -At -c "$1" | tr -d '\r'; }
# job_wait ID: polls the live part of a job (the markup the page's live region swaps; the status of a job is nothing else than that) until it no longer runs; prints done, failed, gone or timeout
job_wait() {
  local s
  for _ in $(seq 1 6000); do
    s=$(curl -s -b "$work/jar" -H 'X-Base-Part: 1' -H 'Accept: text/html' "$base/jobs/panel?job=$1" | grep -o 'data-job="[a-z]*"' | head -1 | cut -d'"' -f2)
    if [ "$s" != running ]; then echo "${s:-gone}"; return; fi
    sleep 0.2
  done
  echo timeout
}
# post_file PATH FILE [curl args]: a file posted to a page as its drop field does; the status is printed, the Location (the page of the job it started) is in $work/loc
post_file() {
  local path=$1 file=$2; shift 2
  local code; code=$(curl -s -o "$work/page" -D "$work/hdr" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -H 'Accept-Language: en' -F "file=@$file" "$@" "$base$path")
  grep -i '^location:' "$work/hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//' > "$work/loc"
  echo "$code"
}
# job_of LOC: the id of the job a redirect leads to (the job= of the address, else the last segment of the path (the upload's own id is its job's; so is an export's))
job_of() { local l=${1#*job=}; if [ "$l" = "$1" ]; then l=${1%%\?*}; l=${l##*/}; else l=${l%%&*}; fi; echo "$l"; }
# acc_make NAME: a manual account through its form (base 1.0: the JSON address of 0.x is gone); prints its id
acc_make() {
  local c; c=$(form /accounts/new --data-urlencode "name=$1" --data-urlencode kind=current --data-urlencode currency=EUR --data-urlencode inNetWorth=on)
  case "$c" in 2*|3*) ;; *) diag "$c" "$work/page" >&2;; esac
  sql "select id from accounts where name = '$1' order by created_at desc limit 1"
}
code=$("${compose[@]}" logs app 2>/dev/null | grep -io 'setup code[^A-Za-z0-9]*[A-Za-z0-9-]*' | tail -1 | grep -o '[A-Za-z0-9-]*$')
password=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
# the account step of the setup page: a name and a password; where the installation asks for a second factor its first code follows (the secret stands on the answer once)
done_as=$(form /setup --data-urlencode step=account --data-urlencode way=password --data-urlencode "code=$code" --data-urlencode user=measure --data-urlencode "password=$password")
secret=$(python3 -c 'import re, sys; m = re.search(r"<code class=\"secret[^\"]*\">([^<]+)</code>", open(sys.argv[1], encoding="utf-8").read()); print(m.group(1).replace(" ", "") if m else "")' "$work/page")
if [ "$done_as" = 200 ] && [ -n "$secret" ]; then done_as=$(form /setup --data-urlencode step=totp --data-urlencode "code=$code" --data-urlencode user=measure --data-urlencode saved=1 --data-urlencode "totp=$(totp "$secret")"); fi
[ "$done_as" = 200 ] || [ "$done_as" = 303 ] || { echo "FAIL  setup: HTTP $done_as"; exit 1; }
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" "$base/accounts")" = 200 ] || { echo "FAIL  not signed in"; exit 1; }
# nothing real is ever called by a script: the runner's first tick is a minute after the start, so the two outbound sources are switched off before it (a script that wants them points them at the fake bank)
"${compose[@]}" exec -T db psql -U postgres -qAt -c "insert into instance_settings (key, value) values ('rates.enabled', 'false'), ('depot.price_source', '\"none\"') on conflict (key) do update set value = excluded.value" >/dev/null

if [ -z "${ONLY_EXPORT:-}" ] && [ -z "${ONLY_IMPORT:-}" ] && [ -z "${ONLY_PLAN:-}" ]; then
echo "== 1-3. idle: ${SETTLE} s to settle, then ${IDLE} s of sampling with nothing happening"
sleep "$SETTLE"
c0=$(cpu); t0=$(now_ms); sleep "$IDLE"; c1=$(cpu); t1=$(now_ms)
a=$(anon); r=$(rss)
share=$(python3 -c "print('%.3f' % (($c1 - $c0) / ($t1 - $t0) * 100))")
verdict "idle CPU of the app below 0.1 % of one core" "$(python3 -c "print(int($share < 0.1))")" "$share % over $(((t1 - t0) / 1000)) s ($((c1 - c0)) ms of CPU)"
verdict "idle memory of the app below 80 MB (anonymous)" "$(python3 -c "print(int($a < 80 * 1048576))")" "anonymous $(mb "$a") MB | RSS $(mb "$r") MB (runtime files included, not judged)"
read -r db dbn <<<"$(dbmem)"
verdict "PostgreSQL memory below 100 MB, idle (shared parts counted once)" "$(python3 -c "print(int($db < 100 * 1048576))")" "$(mb "$db") MB | plain sum of RSS $(mb "$dbn") MB"

fi
echo "== 4. import of $ROWS Finanzguru rows (generated, invented)"
# The workbook as Finanzguru writes it: header, one account, newest row first, repeated texts as shared strings, amounts as number cells, a consistent
# running balance in "Kontostand". Everything here is made up: the IBAN is the public sample one, the names are invented.
python3 - "$work/big.xlsx" "$ROWS" <<'PY'
import datetime, random, sys, zipfile
from xml.sax.saxutils import escape
path, rows = sys.argv[1], int(sys.argv[2])
rnd = random.Random(7)
headers = ["Buchungstag", "Referenzkonto", "Name Referenzkonto", "Betrag", "Waehrung", "Beguenstigter/Auftraggeber", "Verwendungszweck", "E-Ref",
           "Analyse-Hauptkategorie", "Analyse-Unterkategorie", "Analyse-Umbuchung", "Buchungs-ID", "Referenz-Original-ID", "Split-Typ", "Kontostand"]
shared, index = [], {}
def s(text):
    if text not in index: index[text] = len(shared); shared.append(text)
    return index[text]
names = ["Laden %d Beispielstadt" % i for i in range(300)]
purposes = ["Einkauf", "Miete", "Abo %d" % 1, "Bestellung", "Gehalt", "Strom", "Versicherung", "Tankstelle", "Bahnticket", "Restaurant"]
cats = [("Lebensmittel", "Supermarkt"), ("Wohnen", "Miete"), ("Lifestyle", "Shopping"), ("Mobilitaet", "Auto"), ("Freizeit", "Essen gehen")]
iban, today = "DE89370400440532013000", datetime.date.today()
def text_cell(ref, value): return '<c r="%s" t="s"><v>%d</v></c>' % (ref, s(value))
amounts, days = [], []
for i in range(rows):
    amounts.append(rnd.randint(-30000, -100) if rnd.random() < 0.9 else rnd.randint(10000, 300000))
    days.append(today - datetime.timedelta(days=i * 3650 // rows))   # newest first, about ten years
balance = 500000     # cents after the newest row; each older row's balance is the one after it minus that row's amount
out = ['<?xml version="1.0" encoding="utf-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>']
out.append('<row r="1">' + "".join(text_cell("%s1" % chr(65 + c), h) for c, h in enumerate(headers)) + '</row>')
for i in range(rows):
    n = i + 2
    cat = cats[rnd.randrange(len(cats))]
    cells = [text_cell("A%d" % n, days[i].strftime("%d.%m.%Y")), text_cell("B%d" % n, iban), text_cell("C%d" % n, "Girokonto"),
             '<c r="D%d"><v>%s</v></c>' % (n, "%.2f" % (amounts[i] / 100)), text_cell("E%d" % n, "EUR"),
             text_cell("F%d" % n, rnd.choice(names)), text_cell("G%d" % n, rnd.choice(purposes)),
             text_cell("I%d" % n, cat[0]), text_cell("J%d" % n, cat[1]), text_cell("K%d" % n, "nein"),
             '<c r="L%d" t="inlineStr"><is><t>fg-%07d</t></is></c>' % (n, i),
             '<c r="O%d"><v>%s</v></c>' % (n, "%.2f" % (balance / 100))]
    out.append('<row r="%d">%s</row>' % (n, "".join(cells)))
    balance -= amounts[i]
out.append('</sheetData></worksheet>')
sst = '<?xml version="1.0" encoding="utf-8"?><sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">' + \
      "".join("<si><t>%s</t></si>" % escape(t) for t in shared) + '</sst>'
with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("xl/worksheets/sheet1.xml", "".join(out)); z.writestr("xl/sharedStrings.xml", sst)
PY
echo "      file: $(du -h "$work/big.xlsx" | cut -f1)"
rm -f "$work/peak"; "${compose[@]}" exec -T app sh -c "rm -f /tmp/stop; $APP_FIND; while [ ! -e /tmp/stop ]; do awk '/^RssAnon/{print \$2*1024}' \$p/status; sleep 0.25; done" >"$work/peak" 2>/dev/null &
sampler=$!
t0=$(now_ms)
code=$(post_file /settings/import "$work/big.xlsx")
LOC=$(cat "$work/loc"); upload=$(job_of "$LOC"); state=$(job_wait "$upload")
t1=$(now_ms)
html=$(curl -s -b "$work/jar" -H 'Accept-Language: en' "$base/settings/import/$upload?step=dry")
run=$(grep -o 'name="run.0" value="[^"]*"' <<<"$html" | head -1 | sed 's/.*value="//;s/"$//'); digest=$(grep -o 'name="digest.0" value="[^"]*"' <<<"$html" | head -1 | sed 's/.*value="//;s/"$//')
dry_new=$(grep -o 'number-value">[0-9]*' <<<"$html" | head -1 | grep -o '[0-9]*$')
if [ "$state" != done ] || [ -z "$run" ]; then
  verdict "import of $ROWS Finanzguru rows under 60 s" 0 "the dry run failed: job $state, upload HTTP $code, $(sed 's/<[^>]*>/ /g' <<<"$html" | tr -s ' \n' ' ' | cut -c1-300)"; diag "$code" "$work/page"
else
  # the lists of the dry run page by page: the second page at once (kept for a minute), and again after that minute, when it is made again from the stored plan
  next=$(grep -o 'href="[^"]*show=coming[^"]*"' <<<"$html" | head -1 | sed 's/^href="//;s/"$//;s/&amp;/\&/g')
  if [ -z "${ONLY_IMPORT:-}" ]; then
  p0=$(now_ms); page2=$(curl -s -b "$work/jar" "$base$next"); p1=$(now_ms)
  sleep 65
  p2=$(now_ms); page3=$(curl -s -b "$work/jar" "$base$next"); p3=$(now_ms)
  rows2=$(grep -o 'class="day-item' <<<"$page2" | wc -l)
  [ "$rows2" -ge 40 ] && [ "$(grep -o 'class="money [^"]*">[^<]*' <<<"$page2" | md5sum)" = "$(grep -o 'class="money [^"]*">[^<]*' <<<"$page3" | md5sum)" ]; pages=$?
  verdict "second page of the dry run's list, kept and made again from the stored plan (under 10 s)" "$(python3 -c "print(int($pages == 0 and $p3 - $p2 < 10000))")" "$((p1 - p0)) ms kept, $((p3 - p2)) ms made again, $rows2 rows on the page, amounts equal: $([ "$(grep -o 'class="money [^"]*">[^<]*' <<<"$page2" | md5sum)" = "$(grep -o 'class="money [^"]*">[^<]*' <<<"$page3" | md5sum)" ] && echo yes || echo no) (next: ${next:0:90})"
  fi
  a0=$(now_ms)
  post_apply=$(form "/settings/import/$upload?back=%2Fsettings&step=dry" --data-urlencode _form=apply --data-urlencode "run.0=$run" --data-urlencode "digest.0=$digest"); LOC=$(cat "$work/loc"); applying=$(job_of "$LOC")
  applied=$(job_wait "$applying")
  t2=$(now_ms)
  new=$(sql "select count(*) from bookings where user_id = (select id from users where name = 'measure')")
  [ "$applied" = done ] || echo "      the apply: HTTP $post_apply, job $applied"

  # a failed apply is never put down to the machine's load before its log has been read (a quiet rerun that passes is what makes it load)
  [ "$new" = "$ROWS" ] || { echo "      the app's log, last 25 lines:"; "${compose[@]}" logs app 2>/dev/null | tail -25 | cut -c1-400; }
  inapp "touch /tmp/stop"; wait "$sampler" 2>/dev/null
  peak=$(sort -n "$work/peak" | tail -1)
  total_ms=$((t1 - t0 + t2 - a0))
  oom=$("${compose[@]}" logs app 2>/dev/null | grep -c 'OutOfMemory')
  if [ -n "${HEAP_LIMIT:-}" ]; then
    verdict "import of $ROWS Finanzguru rows at a heap ceiling of $((HEAP_LIMIT / 1048576)) MB: all rows, no OutOfMemoryException in the app's log" "$(python3 -c "print(int('$new' == '$ROWS' and $oom == 0))")" "$new new rows, $oom OutOfMemory lines, peak anonymous $(mb "${peak:-0}") MB"
  else
  ok=$(python3 -c "print(int($total_ms < 60000 and '$new' == '$ROWS' and ${peak:-0} <= 256 * 1048576))")
  verdict "import of $ROWS Finanzguru rows under 60 s, peak memory at most 256 MB" "$ok" "$((total_ms / 1000)).$((total_ms % 1000 / 100)) s in all (upload and dry run $((t1 - t0)) ms, apply $((t2 - a0)) ms), $new new rows; peak anonymous $(mb "${peak:-0}") MB ($(wc -l <"$work/peak") samples, the pages of the list included)"
  fi
fi
[ -z "$run" ] && { inapp "touch /tmp/stop"; wait "$sampler" 2>/dev/null; }

if [ -n "${ONLY_IMPORT:-}" ]; then exit "$fails"; fi
if [ -z "${ONLY_EXPORT:-}" ]; then
total=${dry_new:-0}
if [ -z "${ONLY_PLAN:-}" ]; then
echo "== 5. first page of the booking list over the imported bookings ($LIST_CALLS calls)"
times=()
for _ in $(seq 1 "$LIST_CALLS"); do
  # the page of Buchungen as a person opens it: the future above, the past below, the balance at the end of each day (two trips)
  times+=("$(curl -s -o "$work/page.html" -w '%{time_total}' -b "$work/jar" -H 'Accept-Language: en' "$base/bookings")")
done
items=$(dev/pages.py rows < "$work/page.html" | wc -l)
median=$(python3 -c "import statistics, sys; print('%.1f' % (statistics.median(float(x) for x in sys.argv[1:]) * 1000))" "${times[@]}")
verdict "first page of the booking list under 100 ms (median)" "$(python3 -c "print(int($median < 100 and 0 < $items <= 100))")" "median $median ms of $LIST_CALLS calls (slowest $(python3 -c "print('%.1f' % (max(float(x) for x in '${times[*]}'.split()) * 1000))") ms), $items items, $total bookings"
echo "== 6. recategorising $total bookings (the categories a file brought are the person's; here they are made the app's again, so the work is real)"
if [ "${total:-0}" -gt 0 ]; then
  "${compose[@]}" exec -T db psql -U postgres -c "update bookings set category_id = null, category_source = null" >/dev/null 2>&1
  api POST /api/rules "{\"matchField\": \"counterparty\", \"pattern\": \"Laden 1\", \"categoryId\": $(api GET /api/categories | jq '.items[] | select(.key == "shopping") | .id')}" >/dev/null
  r0=$(now_ms); dry=$(api POST /api/rules/reapply '{"dryRun": true}'); r1=$(now_ms)
  applied=$(api POST /api/rules/reapply '{"dryRun": false}'); r2=$(now_ms)
  changes=$(jq -r '.changes // 0' <<<"$applied")
  verdict "recategorising $total bookings under 20 s (dry run, then apply)" "$(python3 -c "print(int($r2 - $r0 < 20000 and $changes > 0))")" "dry run $((r1 - r0)) ms ($(jq -r '.changes // "?"' <<<"$dry") would change), apply $((r2 - r1)) ms ($changes changed)"
fi
fi
# the median of N timed GETs of a page, in ms (a page of the app, signed in; the answer is kept in $work/out.html)
median_of() { local n=$1 path=$2 times=(); for _ in $(seq 1 "$n"); do times+=("$(curl -s -o "$work/out.html" -w '%{time_total}' -b "$work/jar" -H 'Accept-Language: en' "$base$path")"); done; python3 -c "import statistics, sys; print('%.1f' % (statistics.median(float(x) for x in sys.argv[1:]) * 1000))" "${times[@]}"; }
# a budget through its form: NAME AMOUNT PERIOD CATEGORY [extra curl form fields]; the category through the page of its scope
budget_full() { local name=$1 amount=$2 period=$3 cat=$4; shift 4; form /budgets/new --data-urlencode "name=$name" --data-urlencode "amount=$amount" --data-urlencode currency=EUR --data-urlencode "period=$period" --data-urlencode carry=full --data-urlencode isActive=on "$@" >/dev/null; [ -z "$cat" ] || form "/budgets/$(sed 's|.*/||' "$work/loc")/scope/categories" --data-urlencode "ids=$cat" >/dev/null; }
# a contract through its form: NAME AMOUNT ANCHOR
contract_make() { form /contracts/new --data-urlencode "name=$1" --data-urlencode "amount=$2" --data-urlencode currency=EUR --data-urlencode direction=expense --data-urlencode cycle="${4:-monthly}" --data-urlencode interval=1 --data-urlencode "anchorOn=$3" --data-urlencode cancelState=none --data-urlencode countsAsFixedCost=on >/dev/null; sed 's|.*/||' "$work/loc"; }
echo "== 7 and 8. 40 contracts and 20 budgets over the $total bookings: the first page of the future (Buchungen), and the status of the budgets"
if [ "${total:-0}" -gt 0 ]; then
  cats=$(sql "select id from categories where parent_id is null order by sort, name limit 6" | tr '\n' ' ')
  for i in $(seq 1 40); do
    contract_make "Laden $i Beispielstadt" "$((i + 5)).99" "$(date -d "+$((i % 25)) days" +%F)" "$([ $((i % 3)) = 0 ] && echo weekly || echo monthly)" >/dev/null
  done
  n=0
  for c in $cats $cats $cats $cats; do
    n=$((n + 1)); [ "$n" -gt 20 ] && break
    budget_full "Budget $n" 500 monthly "$c" --data-urlencode carryStart=from_date --data-urlencode carryFrom=2025-01-01
  done
  contracts=$(sql "select count(*) from contracts"); budgets=$(sql "select count(*) from budgets")
  median=$(median_of 10 /bookings)
  verdict "the first page of Buchungen with its future (contracts and budgets expected) under its declared 200 ms (median)" "$(python3 -c "print(int($median < 200 and $contracts == 40 and $budgets == 20))")" "median $median ms of 10 calls, $contracts contracts, $budgets budgets, $total bookings"
  median=$(median_of 10 /budgets)
  verdict "the status of $budgets budgets (the page Budgets) under 200 ms (median)" "$(python3 -c "print(int($median < 200 and $contracts == 40 and $budgets == 20))")" "median $median ms of 10 calls"
  median=$(median_of 10 /contracts)
  verdict "the page Verträge with its proposals under 200 ms (median)" "$(python3 -c "print(int($median < 200))")" "median $median ms of 10 calls"
fi
echo "== 7b. the forecast over the 40 contracts and 20 budgets: three months and ten years (the page Prognose declares 150 ms)"
if [ "${total:-0}" -gt 0 ]; then
  for span in 90 3650; do
    median=$(median_of 5 "/forecast/h%3D$span")
    points=$(grep -c 'class="pc-line' "$work/out.html" || true)
    if [ "$span" = 90 ]; then limit=150; label="the forecast of three months under 150 ms (median)"; else limit=400; label="the forecast of ten years under 400 ms (median)"; fi
    verdict "$label" "$(python3 -c "print(int($median < $limit and $points > 0 and $contracts == 40 and $budgets == 20))")" "median $median ms of 5 calls, $contracts contracts, $budgets budgets"
  done
fi
if [ -z "${ONLY_PLAN:-}" ]; then
echo "== 12. the analysis of a year and of everything over the $total imported bookings (and the 43 000 more of the accounts above)"
if [ "${total:-0}" -gt 0 ]; then
  for what in "/api/analysis?period=year&at=$(date -d '1 year ago' +%F)" "/api/analysis?period=all"; do
    times=()
    for _ in $(seq 1 5); do times+=("$(curl -s -o "$work/out.json" -w '%{time_total}' -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" "$base$what")"); done
    median=$(python3 -c "import statistics, sys; print('%.1f' % (statistics.median(float(x) for x in sys.argv[1:]) * 1000))" "${times[@]}")
    if [ "$what" = "/api/analysis?period=all" ]; then limit=800; label="the analysis of everything under 800 ms (median)"; else limit=300; label="the analysis of a year under 300 ms (median)"; fi
    cats=$(jq '.categories | length' "$work/out.json" 2>/dev/null || echo 0)
    verdict "$label" "$(python3 -c "print(int($median < $limit and $cats > 0))")" "median $median ms of 5 calls, $cats category rows in the answer"
  done
  times=()
  for _ in $(seq 1 5); do times+=("$(curl -s -o "$work/out.json" -w '%{time_total}' -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" "$base/api/start")"); done
  median=$(python3 -c "import statistics, sys; print('%.1f' % (statistics.median(float(x) for x in sys.argv[1:]) * 1000))" "${times[@]}")
  for part in /api/hints "/api/analysis?period=month" /api/wealth; do
    t=$(curl -s -o /dev/null -w '%{time_total}' -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" "$base$part"); echo "      for the start page's parts: $part $(python3 -c "print('%.0f' % ($t * 1000))") ms"
  done
  verdict "the start page (five tiles and the hints, one call) under 300 ms (median)" "$(python3 -c "print(int($median < 300 and '$(jq -r '.hasAccounts' "$work/out.json" 2>/dev/null)' == 'true'))")" "median $median ms of 5 calls"
fi
fi
echo "== 9. 200 budgets, 180 of them one-day periods since 2000 with a carry (about 9 700 periods each): the page Budgets and the future of Buchungen"
if [ "${total:-0}" -gt 0 ]; then
  cat1=$(sql "select id from categories where parent_id is null order by sort, name limit 1")
  for n in $(seq 1 180); do
    budget_full "Tag $n" 5 custom "$cat1" --data-urlencode lengthDays=1 --data-urlencode anchorOn=2000-01-01 --data-urlencode startsOn=2000-01-01 --data-urlencode carryStart=first
  done
  budgets=$(sql "select count(*) from budgets")
  for what in /budgets /bookings; do
    median=$(median_of 5 "$what")
    verdict "$what with $budgets budgets of one-day periods under 2 s (median)" "$(python3 -c "print(int($median < 2000 and $budgets == 200))")" "median $median ms of 5 calls, $budgets budgets, $total bookings"
  done
fi
if [ -n "${ONLY_PLAN:-}" ]; then echo "== done: $fails target(s) failed; removing the stack and its volumes"; exit "$fails"; fi
echo "== 10 and 11. the net worth: 25 accounts with 5 years of bookings (about 45 000 rows), today's figure and the whole history"
if [ "${total:-0}" -gt 0 ]; then
  for n in $(seq 1 24); do acc_make "Konto $n" >/dev/null; done
  # the rows are written straight into the database (45 000 calls of the API would be the measurement); one entered balance each anchors the walk
  "${compose[@]}" exec -T db psql -U postgres -q -c "
    insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
    select gen_random_uuid(), a.user_id, a.id, 'm' || g, 'booked', current_date - (g % 1825), ((g * 37) % 20000 - 10000) / 100.0, 'EUR', 'Posten', 'POSTEN', '', now(), now()
    from accounts a, generate_series(1, 1800) g where a.name like 'Konto %';
    insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, note, captured_at)
    select gen_random_uuid(), user_id, id, 1000, 'EUR', 'entered', 'manual', current_date, '', now() from accounts where name like 'Konto %';" >"$work/seed.log" 2>&1 || cat "$work/seed.log"
  accounts=$("${compose[@]}" exec -T db psql -U postgres -qAt -c "select count(*) from accounts" | tr -d '\r')
  for what in "/api/wealth" "/api/wealth/history?from=$(date -d '5 years ago' +%F)&parts=1"; do
    times=()
    for _ in $(seq 1 5); do times+=("$(curl -s -o "$work/out.json" -w '%{time_total}' -b "$work/jar" -H 'X-Base: 1' -H "Origin: $base" "$base$what")"); done
    median=$(python3 -c "import statistics, sys; print('%.1f' % (statistics.median(float(x) for x in sys.argv[1:]) * 1000))" "${times[@]}")
    points=$(jq '(.points // .parts // []) | length' "$work/out.json" 2>/dev/null || echo 0)
    if [ "$what" = "/api/wealth" ]; then limit=100; label="today's net worth under 100 ms (median)"; else limit=300; label="the whole history of the net worth under 300 ms (median)"; fi
    verdict "$label" "$(python3 -c "print(int($median < $limit and $accounts >= 25 and $points > 0))")" "median $median ms of 5 calls, $accounts accounts, $points points or parts in the answer"
  done
fi
fi
echo "== 13. the export of all data, its dry run and its restore ($ROWS bookings and what the sections above made)"
confirm() { # base 1.0's step-up is the page /confirm (a form, 303 on success): the answer is looked at, a refusal is printed with its body
  local code; code=$(form /confirm --data-urlencode "proof=$password" --data-urlencode purpose=export --data-urlencode next=/)
  [ "$code" = 303 ] || { echo "      the step-up did not answer 303"; diag "$code" "$work/page"; }
}
# the import above left the heap as large as it grew (the runtime gives it back only when the app has been quiet for a while): the app restarts first, so that the peak is the export's and the restore's own
"${compose[@]}" restart app >/dev/null 2>&1
for _ in $(seq 1 60); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
rm -f "$work/peak13"; "${compose[@]}" exec -T app sh -c "rm -f /tmp/stop; $APP_FIND; while [ ! -e /tmp/stop ]; do awk '/^RssAnon/{print \$2*1024}' \$p/status; sleep 0.25; done" >"$work/peak13" 2>/dev/null &
sampler=$!
# the data of target 13 must not depend on the import above: when it left fewer than ROWS bookings, an account is made and filled up to ROWS by SQL (invented texts, a key of its own)
uid=$("${compose[@]}" exec -T db psql -U postgres -d postgres -Atc "select id from users where name = 'measure'" | tr -d '\r')
have=$("${compose[@]}" exec -T db psql -U postgres -d postgres -Atc "select count(*) from bookings where user_id = '$uid'" | tr -d '\r')
if [ "${have:-0}" -lt "$ROWS" ]; then
  seed=$(acc_make "Messkonto Beispiel")
  "${compose[@]}" exec -T db psql -U postgres -d postgres -qc "insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
    select gen_random_uuid(), '$uid', '$seed', 'file:seed#' || g, 'booked', date '2016-01-01' + (g % 3650), -((g % 9000) + 100) / 100.0, 'EUR', 'Laden ' || (g % 300) || ' Beispielstadt', 'LADEN ' || (g % 300) || ' BEISPIELSTADT',
           'Einkauf ' || (g % 10), now(), now() from generate_series(1, $ROWS) g" >/dev/null
fi
confirm
e0=$(now_ms)
# the export as a person gets it: the page's form posts, the job is polled, the file is loaded once from its one address
export_zip() { # file: prints the HTTP status of the download ("failed" when the job did)
  local c id state
  c=$(form /settings/data)
  [ "$c" = 303 ] || { diag "$c" "$work/page" >&2; echo "$c"; return; }
  id=$(job_of "$(cat "$work/loc")"); state=$(job_wait "$id")
  [ "$state" = done ] || { echo "      the export job: $state" >&2; echo failed; return; }
  curl -s -o "$1" -w '%{http_code}' -b "$work/jar" -c "$work/jar" "$base/settings/data/export/$id/file"
}
code1=$(export_zip "$work/export1.zip")
e1=$(now_ms)
[ "$code1" = 200 ] && [ "$(head -c 2 "$work/export1.zip")" = PK ] || { echo "      the export did not answer a ZIP"; diag "$code1" "$work/export1.zip"; code1=000; }
bookings1=$(python3 -c "import sys, zipfile; z = zipfile.ZipFile(sys.argv[1]); print(sum(1 for _ in z.open('data/bookings.ndjson')))" "$work/export1.zip" 2>/dev/null || echo 0)
verdict "export of all data under 30 s" "$(python3 -c "print(int('$code1' == '200' and $e1 - $e0 < 30000 and $bookings1 >= $ROWS))")" "$((e1 - e0)) ms, HTTP $code1, $(du -h "$work/export1.zip" | cut -f1), $bookings1 bookings"
# the person's rows are erased, as the base's deletion of the data of one person would do (the pointers that restrict go first; the effects of the import before all, since their pointer to a booking has no index and the cascade of 140 000 bookings would take minutes)
# one session with the pointers' triggers off (a superuser may): the cascade of 140 000 bookings by the pointers that have no index (a refund's original, a pending row's successor, an import's effects) is
# quadratic and takes many minutes; what is measured here is the restore, not the erasing
# every table that holds the person's rows, but not the sign-in (sessions, recovery codes, invitations) or the person
"${compose[@]}" exec -T db psql -U postgres -d postgres -q -v ON_ERROR_STOP=1 <<SQL
set session_replication_role = replica;
do \$\$ declare r record; begin
  for r in select c.table_name from information_schema.columns c join information_schema.tables t using (table_schema, table_name) where table_schema = 'public' and column_name = 'user_id' and t.table_type = 'BASE TABLE'
           and c.table_name not in ('sessions', 'recovery_codes', 'invites', 'hub_flows', 'hub_logout_tokens', 'account_audit') loop
    execute format('delete from %I where user_id = %L', r.table_name, '$uid');
  end loop;
end \$\$;
SQL
left=$("${compose[@]}" exec -T db psql -U postgres -d postgres -Atc "select count(*) from bookings where user_id = '$uid'" | tr -d '\r')
[ "$left" = 0 ] || echo "      the erase left $left bookings of $uid"
confirm
r0=$(now_ms)
c=$(post_file /settings/data/restore "$work/export1.zip"); LOC=$(cat "$work/loc"); rstate=$(job_wait "$(job_of "$LOC")")
r1=$(now_ms)
plan=$(curl -s -b "$work/jar" -H 'Accept-Language: en' "$base$LOC")
digest=$(grep -o 'digest=[0-9a-f]\{64\}' <<<"$plan" | head -1 | cut -d= -f2); planned=$(grep -o 'number-value">[0-9]*' <<<"$plan" | head -1 | grep -o '[0-9]*$'); planned=${planned:-0}
[ -n "$digest" ] || { echo "      the dry run gave no digest (HTTP $c, job $rstate)"; diag "$c" "$work/page"; }
verdict "dry run of the restore under 60 s, writes nothing" "$(python3 -c "print(int('$digest' != '' and $r1 - $r0 < 60000 and $planned >= $ROWS))")" "$((r1 - r0)) ms, $planned bookings new"
confirm
a0=$(now_ms)
c13=$(post_file "/settings/data/restore?digest=$digest" "$work/export1.zip"); LOC=$(cat "$work/loc"); rstate=$(job_wait "$(job_of "$LOC")")
a1=$(now_ms)
restored=$(sql "select count(*) from bookings where user_id = '$uid'")
[ "$restored" -ge "$ROWS" ] 2>/dev/null || { echo "      the restore did not restore (HTTP $c13, job $rstate)"; diag "$c13" "$work/page"; }
verdict "restore of all data under 60 s" "$(python3 -c "print(int($a1 - $a0 < 60000 and $restored >= $ROWS))")" "$((a1 - a0)) ms, $restored bookings restored"
confirm
code2=$(export_zip "$work/export2.zip")
[ "$code2" = 200 ] && [ "$(head -c 2 "$work/export2.zip")" = PK ] || { echo "      the second export did not answer a ZIP"; diag "$code2" "$work/export2.zip"; }
inapp "touch /tmp/stop"; wait "$sampler" 2>/dev/null
peak13=$(sort -n "$work/peak13" | tail -1)
verdict "peak memory of the app through export, dry run, restore and export at most 256 MB" "$(python3 -c "print(int(${peak13:-0} <= 256 * 1048576))")" "peak anonymous $(mb "${peak13:-0}") MB"
same=$(python3 - "$work/export1.zip" "$work/export2.zip" <<'PY'
import sys, zipfile
a, b = zipfile.ZipFile(sys.argv[1]), zipfile.ZipFile(sys.argv[2])
names = [n for n in a.namelist() if n.startswith(("data/", "pictures/", "csv/"))]
print(int(sorted(names) == sorted(n for n in b.namelist() if n.startswith(("data/", "pictures/", "csv/"))) and all(a.read(n) == b.read(n) for n in names)))
PY
)
verdict "the second export is the first (data, pictures, csv)" "$same" "round trip"
echo "== 14. the tax run over a year of $ROWS bookings (a sixth of them name a donation)"
rm -f "$work/peak14"
"${compose[@]}" exec -T app sh -c "rm -f /tmp/stop; $APP_FIND; while [ ! -e /tmp/stop ]; do awk '/^RssAnon/{print \$2*1024}' \$p/status; sleep 0.25; done" >"$work/peak14" 2>/dev/null &
sampler=$!
# its own account of ROWS bookings, all in 2026 (the only year the rules know that is not over in the tests' clock), made by SQL like the account of target 13 (invented texts, a key of its own)
seed14=$(acc_make "Steuerkonto Beispiel")
"${compose[@]}" exec -T db psql -U postgres -d postgres -qc "insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
  select gen_random_uuid(), '$uid', '$seed14', 'file:tax#' || g, 'booked', date '2026-01-01' + (g % 360), -((g % 9000) + 100) / 100.0, 'EUR',
         case when g % 6 = 0 then 'Hilfswerk Spende ' || (g % 300) || ' Beispielstadt' else 'Laden ' || (g % 300) || ' Beispielstadt' end,
         case when g % 6 = 0 then 'HILFSWERK SPENDE ' || (g % 300) || ' BEISPIELSTADT' else 'LADEN ' || (g % 300) || ' BEISPIELSTADT' end, 'Einkauf ' || (g % 10), now(), now() from generate_series(1, $ROWS) g" >/dev/null
# a table that was just filled has no statistics until autovacuum has been round (about a minute): the planner then reads the year by a plan made for an empty table and the first run is cut by the 30 s of a statement
"${compose[@]}" exec -T db psql -U postgres -d postgres -qc "analyze bookings" >/dev/null
t0=$(now_ms)
run14=$(api POST /api/tax/years/2026/analyse)
t1=$(now_ms)
run14b=$(api POST /api/tax/years/2026/analyse)
inapp "touch /tmp/stop"; wait "$sampler" 2>/dev/null
peak14=$(sort -n "$work/peak14" | tail -1)
new14=$(jq -r '.new // 0' <<<"$run14")
[ -n "$new14" ] && [ "$new14" != 0 ] || { echo "      the tax run made no suggestions"; diag "?" "$run14"; }
verdict "the tax run over $ROWS bookings under 30 s" "$(python3 -c "print(int($t1 - $t0 < 30000 and $new14 >= $ROWS // 7))")" "$((t1 - t0)) ms, $new14 suggestions made, capped=$(jq -r '.capped' <<<"$run14")"
verdict "peak memory of the app through the tax run at most 256 MB" "$(python3 -c "print(int(${peak14:-0} <= 256 * 1048576))")" "peak anonymous $(mb "${peak14:-0}") MB"
verdict "a second tax run changes nothing" "$(jq -r '((.new // -1) == 0 and (.refreshed // -1) == 0 and (.removed // -1) == 0) | if . then 1 else 0 end' <<<"$run14b")" "$run14b"
echo "== afterwards, with ${total:-the bookings above} in the database"
read -r db dbn <<<"$(dbmem)"
echo "      PostgreSQL after the import (not judged, its cache holds what it read): $(mb "$db") MB | plain sum of RSS $(mb "$dbn") MB"
echo "      app right after the import (not judged, the burst is over but IdleTrim runs only after a quiet minute): anonymous $(mb "$(anon)") MB, RSS $(mb "$(rss)") MB"

# the margin: the same import on a second app with a ceiling of 160 MB (this stack goes first: one app at a time)
if [ -z "${HEAP_LIMIT:-}${ONLY_IMPORT:-}${ONLY_EXPORT:-}" ]; then
  echo "== 4b. the same import at a heap ceiling of 160 MB (a second app)"
  cleanup
  HEAP_LIMIT=0x0A000000 ONLY_IMPORT=1 bash "$0"; fails=$((fails + $?))
fi

echo "== done: $fails target(s) failed; removing the stack and its volumes"
exit "$fails"
