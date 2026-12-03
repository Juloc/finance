#!/usr/bin/env bash
# Development only (ARCHITECTURE 13.9, step C3): what a booking is assigned, against the app in Docker. Builds and starts this repository's stack under a
# project name of its own on a free local port (a throwaway Compose override), makes the first account with throwaway values, and then, with invented data
# only: imports the Finanzguru fixture (its categories and its transfer mark come with it), makes a rule and a merchant with a picture, links a pair of
# transfers across two accounts and lets the next pair link by itself, links a refund, splits a booking, makes a collection, and checks the counts at every
# step. Everything is then done a second time: nothing may change. The stack is removed with its own volumes and image (nothing else is touched).
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start

python3 - "$work/finanzguru.xlsx" dev/fixtures/finanzguru.sheet1.xml "$work/logo.png" <<'PY'
import struct, sys, zipfile, zlib
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    z.write(sys.argv[2], "xl/worksheets/sheet1.xml")
# a flat 96 x 96 PNG, made here: no logo of a company is in this repository
side = 96
raw = b"".join(b"\x00" + bytes([40, 120, 200]) * side for _ in range(side))
def chunk(kind, data):
    body = kind + data
    return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)
png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", side, side, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")
open(sys.argv[3], "wb").write(png)
PY

check() { # label, jq-free expectation (the two words are compared as text)
  if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi
}
cat_id() { sql "select id from categories where key = '$1' limit 1"; }
# what is assigned to the bookings, read from the database (the list page does not show the sources): the same four fields of every booking, in the order of their ids
snapshot() { sql "select coalesce(jsonb_agg(jsonb_build_object('id', id, 'categoryId', category_id, 'categorySource', category_source, 'merchantId', merchant_id, 'isTransfer', is_transfer, 'transferId', transfer_id) order by id)::text, '[]') from bookings"; }

echo "== the Finanzguru fixture: its categories and its transfer mark are the person's"
up1=$(import_dry "$work/finanzguru.xlsx")
apply_all "$up1" >/dev/null && pass "applied" || fail "apply"
check "four bookings from the file" 4 "$(sql 'select count(*) from bookings')"
check "all categorised, by the file (import)" 4 "$(sql "select count(*) from bookings where category_source = 'import'")"
check "the transfer row is marked as one, by the file" 1 "$(sql "select count(*) from bookings where is_transfer and transfer_source = 'import'")"
dry2=$(dry_json "$(import_dry "$work/finanzguru.xlsx")")
check "the file again: nothing new, four the same" "0 4" "$(jq -r '"\(.counts.new) \(.counts.same)"' <<<"$dry2")"

echo "== a rule, its preview, and recategorising with the gate (the pages of Regeln)"
shopping=$(cat_id shopping)
form /rules/preview --data-urlencode matchField=counterparty --data-urlencode matchMode=contains --data-urlencode pattern=Wochenmarkt --data-urlencode direction=any >/dev/null
grep -q "Matches 1 of 4 bookings" "$work/page" && pass "the rule would match one of four" || fail "preview: $(sed 's/<[^>]*>/ /g' "$work/page" | tr -s ' \n' ' ' | cut -c1-200)"
form /rules/new --data-urlencode matchField=counterparty --data-urlencode matchMode=contains --data-urlencode pattern=Wochenmarkt --data-urlencode direction=any --data-urlencode "categoryId=$shopping" --data-urlencode isEnabled=on >/dev/null
check "the rule is made" 1 "$(sql "select count(*) from category_rules where origin = 'own' and pattern = 'Wochenmarkt'")"
reapply() { form /rules/reapply --data-urlencode "do=$1" >/dev/null; local job; job=$(job_of "$LOC"); [ "$(job_wait "$job")" = done ] || return 1; page "/rules/reapply/$job"; }
dry=$(reapply check | sed 's/<[^>]*>/ /g' | tr -s ' \n' ' ')
grep -q "0 bookings would get another category" <<<"$dry" && pass "a file's category is the person's: the rule would change nothing" || fail "reapply check: $dry"
grep -qE "[1-9][0-9]* stay because you set them yourself" <<<"$dry" && pass "and says how many it left alone, because the person's" || fail "protected: $dry"

echo "== a merchant and its picture"
form /merchants/new --data-urlencode "name=Wochenmarkt Beispielstadt" >/dev/null
merchant=${LOC##*/}
[ -n "$merchant" ] && pass "the merchant is made" || fail "merchant"
check "its booking has it" 1 "$(sql "select count(*) from bookings where merchant_id = '$merchant'")"
check "and the list of Buchungen can be asked for it" 1 "$(page "/bookings?merchantId=$merchant" | "$(dirname "$0")/pages.py" rows | wc -l)"
upload() { curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -F "picture=@$1" "$base/merchants/$merchant/picture"; }
upload "$work/logo.png" >/dev/null
check "the picture is accepted" 1 "$(sql "select count(*) from merchant_pictures where merchant_id = '$merchant'")"
headers=$(curl -s -D - -o "$work/served.png" -b "$work/jar" "$base/api/merchants/$merchant/picture")
check "served with the exact type" "image/png" "$(grep -i '^content-type:' <<<"$headers" | tr -d '\r' | awk '{print tolower($2)}')"
grep -qi '^x-content-type-options: nosniff' <<<"$headers" && pass "served with nosniff" || fail "no nosniff"
grep -qi "^content-security-policy: default-src 'none'; sandbox" <<<"$headers" && pass "served with a policy that lets nothing run" || fail "no csp"
cmp -s "$work/logo.png" "$work/served.png" && pass "served as it was kept" || fail "the bytes differ"
printf '<svg xmlns="http://www.w3.org/2000/svg"/>' > "$work/x.svg"
before_pic=$(sql "select encode(sha256, 'hex') from merchant_pictures where merchant_id = '$merchant'")
upload "$work/x.svg" >/dev/null
check "an svg is refused, whatever it is called: the picture is the same" "$before_pic" "$(sql "select encode(sha256, 'hex') from merchant_pictures where merchant_id = '$merchant'")"
form "/merchants/$merchant/logo" --data-urlencode domain=127.0.0.1 >/dev/null
grep -q "public\|website\|address" "$work/page" && pass "a website that is no website is refused before anything is asked" || fail "logo fetch: $(sed 's/<[^>]*>/ /g' "$work/page" | tr -s ' \n' ' ' | cut -c1-200)"
check "and nothing was kept" "$before_pic" "$(sql "select encode(sha256, 'hex') from merchant_pictures where merchant_id = '$merchant'")"

echo "== a transfer across two accounts: linked by hand once, the next one by itself"
giro=$(acc_make "Giro Smoke" current)
sparen=$(acc_make "Sparen Smoke" savings)
book() { bk_make "$1" "$2" "$3" "$4"; }
o1=$(book "$giro" 2026-10-01 -150 "Dauerauftrag Sparen"); i1=$(book "$sparen" 2026-10-02 150 "Von Giro")
check "one pair is offered" yes "$(page /bookings/transfers | grep -q "value=\"$o1\"" && echo yes || echo no)"
form /bookings/transfers --data-urlencode do=link --data-urlencode "first=$o1" --data-urlencode "second=$i1" >/dev/null
check "linked: both legs are transfers" 2 "$(sql "select count(*) from bookings where is_transfer and id in ('$o1', '$i1')")"
o2=$(book "$giro" 2026-11-01 -150 "Dauerauftrag Sparen"); i2=$(book "$sparen" 2026-11-06 150 "Von Giro")
t2=$(sql "select coalesce(transfer_id::text, 'null') from bookings where id = '$o2'")
[ "$t2" != null ] && [ "$t2" = "$(sql "select coalesce(transfer_id::text, 'null') from bookings where id = '$i2'")" ] && pass "the next pair, five days apart, linked by itself" || fail "the second pair: $t2"

echo "== a refund, a split and a collection"
spend=$(book "$giro" 2026-11-10 -50 "Versandhandel"); refund=$(book "$giro" 2026-11-12 20 "Versandhandel Gutschrift")
check "the page of the refund offers the purchase" yes "$(page "/bookings/$refund/refund" | grep -q "action=\"/bookings/$refund/refund\"" && page "/bookings/$refund/refund" | grep -q "value=\"$spend\"" && echo yes || echo no)"
form "/bookings/$refund/refund" --data-urlencode do=link --data-urlencode "original=$spend" >/dev/null
check "the purchase knows its refund" "$refund" "$(sql "select id from bookings where refund_of_id = '$spend'")"
lunch=$(book "$giro" 2026-11-13 -30 "Restaurant")
check "lines that do not add up are refused (the page says so, 409)" 409 "$(form "/bookings/$lunch/split" --data-urlencode currency=EUR --data-urlencode lines.0.amount=-10 --data-urlencode lines.1.amount=-10)"
form "/bookings/$lunch/split" --data-urlencode currency=EUR --data-urlencode lines.0.amount=-20 --data-urlencode lines.0.note=Essen --data-urlencode lines.1.amount=-10 --data-urlencode lines.1.note=Trinkgeld >/dev/null
check "the split is kept" 2 "$(sql "select count(*) from booking_lines where booking_id = '$lunch'")"
form /collections/new --data-urlencode "name=Smoke-Reise" >/dev/null
trip=${LOC##*/}
form "/collections/$trip/add" --data-urlencode "ids=$spend" --data-urlencode "ids=$lunch" --data-urlencode "ids=$o1" >/dev/null
trip_out() { sql "select coalesce(sum(t), 0) from (select sum(cr.amount) t from booking_collections m join counted_rows cr on cr.user_id = m.user_id and cr.booking_id = m.booking_id where m.collection_id = '$trip' and cr.status = 'booked' group by cr.booking_id) x where t < 0"; }
check "its sum: the transfer is not counted, the split booking counts whole" "-80" "$(trip_out)"
echo "== \"Keine Umbuchung\": a pair that is no transfer is not offered again; linking it by hand still works"
o3=$(book "$giro" 2026-12-01 -77 "Zahlung Unbekannt"); i3=$(book "$sparen" 2026-12-02 77 "Eingang Unbekannt")
check "the pair is offered" yes "$(page /bookings/transfers | grep -q "value=\"$o3\"" && echo yes || echo no)"
form /bookings/transfers --data-urlencode do=dismiss --data-urlencode "first=$o3" --data-urlencode "second=$i3" >/dev/null
check "it is kept as no transfer" 1 "$(sql "select count(*) from transfer_dismissals where a_booking_id in ('$o3', '$i3') and b_booking_id in ('$o3', '$i3')")"
check "and it is not offered again" no "$(page /bookings/transfers | grep -q "value=\"$o3\"" && echo yes || echo no)"
form /bookings/transfers --data-urlencode do=link --data-urlencode "first=$o3" --data-urlencode "second=$i3" >/dev/null
check "linking it by hand still works" 2 "$(sql "select count(*) from bookings where is_transfer and id in ('$o3', '$i3')")"

echo "== everything again: nothing changes"
before=$(snapshot)
reapply apply >/dev/null
[ "$before" = "$(snapshot)" ] && pass "recategorising again changes nothing" || fail "recategorising changed a booking"
check "importing the file again changes nothing" "0" "$(dry_json "$(import_dry "$work/finanzguru.xlsx")" | jq -r .counts.new)"
check "the collection's sum is the same" "-80" "$(trip_out)"

if [ -n "${HOLD:-}" ]; then
  # for looking at the pages: one more pair that is only offered, then the stack waits (the throwaway sign-in is in $work/login: password, then the secret of the one-time code)
  o4=$(book "$giro" 2026-12-02 -42 "Ueberweisung Beispiel"); i4=$(book "$sparen" 2026-12-03 42 "Gutschrift Beispiel")
  echo "holding the stack at $base (sign-in in $work/login) until the file $work/release is made"
  while [ ! -e "$work/release" ]; do sleep 2; done
fi

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
