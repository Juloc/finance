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
cat_id() { api GET /api/categories | jq -r --arg k "$1" '.items[] | select(.key == $k) | .id'; }
snapshot() { api GET '/api/bookings?limit=200' | jq -S -c '[.items[] | {id, categoryId, categorySource, merchantId, isTransfer, transferId}] | sort_by(.id)'; }

echo "== the Finanzguru fixture: its categories and its transfer mark are the person's"
dry=$(upload "$work/finanzguru.xlsx")
run=$(jq -r '.accounts[0].runId' <<<"$dry"); digest=$(jq -r '.accounts[0].digest' <<<"$dry")
api POST "/api/imports/$run/apply" "{\"digest\": \"$digest\"}" | jq -e 'has("new")' >/dev/null && pass "applied" || fail "apply"
fg=$(api GET '/api/bookings?limit=200')
check "four bookings from the file" 4 "$(jq '.items | length' <<<"$fg")"
check "all categorised, by the file (import)" 4 "$(jq '[.items[] | select(.categorySource == "import")] | length' <<<"$fg")"
check "the transfer row is marked as one, by the file" 1 "$(jq '[.items[] | select(.isTransfer and .transferSource == "import")] | length' <<<"$fg")"
dry2=$(upload "$work/finanzguru.xlsx")
check "the file again: nothing new, four the same" "0 4" "$(jq -r '"\(.counts.new) \(.counts.same)"' <<<"$dry2")"

echo "== a rule, its preview, and recategorising with the gate"
shopping=$(cat_id shopping)
preview=$(api POST /api/rules/preview '{"matchField": "counterparty", "pattern": "Wochenmarkt"}')
check "the rule would match one of four" "1 4" "$(jq -r '"\(.matches) \(.total)"' <<<"$preview")"
api POST /api/rules "{\"matchField\": \"counterparty\", \"pattern\": \"Wochenmarkt\", \"categoryId\": \"$shopping\"}" | jq -e '.id' >/dev/null && pass "the rule is made" || fail "rule"
dry=$(api POST /api/rules/reapply '{"dryRun": true}')
check "a file's category is the person's: the rule would change nothing" 0 "$(jq -r .changes <<<"$dry")"
[ "$(jq -r .protected <<<"$dry")" -ge 1 ] && pass "and says how many it left alone, because the person's" || fail "protected: $dry"

echo "== a merchant and its picture"
merchant=$(api POST /api/merchants '{"name": "Wochenmarkt Beispielstadt"}' | jq -r .merchant.id)
[ -n "$merchant" ] && pass "the merchant is made" || fail "merchant"
check "its booking has it" 1 "$(api GET "/api/bookings?merchantId=$merchant" | jq '.items | length')"
png_status=$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X PUT -H 'Content-Type: image/png' --data-binary "@$work/logo.png" "$base/api/merchants/$merchant/picture")
check "the picture is accepted" 200 "$png_status"
headers=$(curl -s -D - -o "$work/served.png" -b "$work/jar" "$base/api/merchants/$merchant/picture")
check "served with the exact type" "image/png" "$(grep -i '^content-type:' <<<"$headers" | tr -d '\r' | awk '{print tolower($2)}')"
grep -qi '^x-content-type-options: nosniff' <<<"$headers" && pass "served with nosniff" || fail "no nosniff"
cmp -s "$work/logo.png" "$work/served.png" && pass "served as it was kept" || fail "the bytes differ"
svg=$(printf '<svg xmlns="http://www.w3.org/2000/svg"/>' | curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X PUT -H 'Content-Type: image/png' --data-binary @- "$base/api/merchants/$merchant/picture")
check "an svg is refused, whatever it is called" 400 "$svg"
check "a website that is no website is refused before anything is asked" "picture.domain_invalid" "$(api POST "/api/merchants/$merchant/picture/fetch" '{"domain": "127.0.0.1"}' | jq -r .error)"

echo "== a transfer across two accounts: linked by hand once, the next one by itself"
giro=$(api POST /api/accounts '{"name": "Giro Smoke", "kind": "current", "currency": "EUR"}' | jq -r .id)
sparen=$(api POST /api/accounts '{"name": "Sparen Smoke", "kind": "savings", "currency": "EUR"}' | jq -r .id)
book() { api POST /api/bookings "{\"accountId\": \"$1\", \"day\": \"$2\", \"amount\": $3, \"currency\": \"EUR\", \"counterparty\": \"$4\"}" | jq -r .id; }
o1=$(book "$giro" 2026-10-01 -150 "Dauerauftrag Sparen"); i1=$(book "$sparen" 2026-10-02 150 "Von Giro")
check "one pair is offered" 1 "$(api GET /api/transfers/candidates | jq '[.items[] | select(.first.id == "'"$o1"'" or .first.id == "'"$i1"'")] | length')"
api POST /api/transfers/link "{\"firstId\": \"$o1\", \"secondId\": \"$i1\"}" >/dev/null
check "linked: both legs are transfers" 2 "$(api GET '/api/bookings?transfers=true&limit=200' | jq '[.items[] | select(.id == "'"$o1"'" or .id == "'"$i1"'")] | length')"
o2=$(book "$giro" 2026-11-01 -150 "Dauerauftrag Sparen"); i2=$(book "$sparen" 2026-11-06 150 "Von Giro")
t2=$(api GET "/api/bookings/$o2" | jq -r .booking.transferId)
[ "$t2" != null ] && [ "$t2" = "$(api GET "/api/bookings/$i2" | jq -r .booking.transferId)" ] && pass "the next pair, five days apart, linked by itself" || fail "the second pair: $t2"

echo "== a refund, a split and a collection"
spend=$(book "$giro" 2026-11-10 -50 "Versandhandel"); refund=$(book "$giro" 2026-11-12 20 "Versandhandel Gutschrift")
check "the refund is offered the purchase" "$spend" "$(api GET "/api/bookings/$refund/refund-candidates" | jq -r '.items[0].id')"
api PUT "/api/bookings/$refund/refund-of" "{\"id\": \"$spend\"}" >/dev/null
check "the purchase knows its refund" "$refund" "$(api GET "/api/bookings/$spend" | jq -r '.refunds[0].id')"
lunch=$(book "$giro" 2026-11-13 -30 "Restaurant")
check "lines that do not add up are refused" "split.sum_mismatch" "$(api PUT "/api/bookings/$lunch/lines" '{"lines": [{"amount": -10}, {"amount": -10}]}' | jq -r .error)"
api PUT "/api/bookings/$lunch/lines" '{"lines": [{"amount": -20, "note": "Essen"}, {"amount": -10, "note": "Trinkgeld"}]}' >/dev/null
check "the split is kept" 2 "$(api GET "/api/bookings/$lunch" | jq '.lines | length')"
trip=$(api POST /api/collections '{"name": "Smoke-Reise"}' | jq -r .id)
api POST "/api/collections/$trip/bookings" "{\"ids\": [\"$spend\", \"$lunch\", \"$o1\"]}" >/dev/null
check "its sum: the transfer is not counted, the split booking counts whole" "-80" "$(api GET "/api/collections/$trip" | jq -r '.sums[0].out')"

echo "== everything again: nothing changes"
before=$(snapshot)
api POST /api/rules/reapply '{"dryRun": false}' >/dev/null
[ "$before" = "$(snapshot)" ] && pass "recategorising again changes nothing" || fail "recategorising changed a booking"
check "looking for transfers again links nothing" 0 "$(api POST /api/transfers/detect '{"apply": true}' | jq -r .linked)"
check "importing the file again changes nothing" "0" "$(upload "$work/finanzguru.xlsx" | jq -r .counts.new)"
check "the collection's sum is the same" "-80" "$(api GET "/api/collections/$trip" | jq -r '.sums[0].out')"

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
