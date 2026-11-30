#!/usr/bin/env bash
# Development only (ARCHITECTURE 20.8, step J3): the tax sorter against the app in Docker. Builds and starts this repository's stack under a project name of its own on a free local port, makes the
# first account with throwaway values, makes invented bookings (a donation, an insurance, a software subscription, a bakery, an income), then, twice (the second round starts from nothing again): "Jahr prüfen" suggests
# three cases and a second run changes nothing; a confirmation with a share, a rejection that is learned, the overview's figure equal to its list; a run never touches a decided case; the export needs the second
# factor and holds only the confirmed rows (CSV and JSON); the switch answers 404 while it is off; "Steuerdaten löschen" takes the cases and the mappings and nothing else.
# HOLD=<seconds> keeps the stack after the second round, with more invented history, for looking at the pages. The stack is removed with its own volumes and image. Needs docker, curl, jq and python3.
# Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start
password=$(sed -n 1p "$work/login")

check() { if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi; }
confirm() { api POST /api/auth/step-up "$(jq -n --arg p "$password" '{proof: $p, purpose: "tax"}')" >/dev/null; }
status_of() { curl -s -o /dev/null -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X "$1" -H 'Content-Type: application/json' -d "${3:-{\}}" "$base$2"; }
export_to() { # file json -> http code
  curl -s -o "$1" -w '%{http_code}' -b "$work/jar" -c "$work/jar" -H 'X-Base: 1' -H "Origin: $base" -X POST -H 'Content-Type: application/json' -d "$2" "$base/api/tax/years/2026/export"
}
psql() { "${compose[@]}" exec -T db psql -U postgres -d postgres -Atq "$@" | tr -d '\r'; }
book() { api POST /api/bookings "$(jq -n --arg a "$1" --arg d "$2" --argjson m "$3" --arg c "$4" --arg p "${5:-}" '{accountId: $a, day: $d, amount: $m, currency: "EUR", counterparty: $c, purpose: $p}')" | jq -r .id; }
uid=$(psql -c "select id from users where name = 'smoke'")
sum_of() { jq -r '[.items[] | .eligible | tonumber] | add // 0' <<<"$1"; }

echo "== invented data"
a1=$(api POST /api/accounts '{"name": "Giro Beispiel", "kind": "current", "currency": "EUR"}' | jq -r .id)
donation=$(book "$a1" 2026-03-04 -50 "Hilfswerk Beispiel e.V." "Spende Dezember")
insurance=$(book "$a1" 2026-05-02 -120.50 "Schutz Beispiel AG" "Haftpflichtversicherung Beitrag")
software=$(book "$a1" 2026-06-01 -20 "JetBrains Beispiel" "Lizenz")
book "$a1" 2026-06-02 -3.20 "Baeckerei Beispiel" "Broetchen" >/dev/null
book "$a1" 2026-06-03 80 "Spende Verein" "Einnahme" >/dev/null

round() {
  echo "== round $1: Jahr prüfen"
  first=$(api POST /api/tax/years/2026/analyse)
  check "three cases are suggested" "3 0 0" "$(jq -r '[.new, .refreshed, .removed] | join(" ")' <<<"$first")"
  before=$(psql -c "select string_agg(id::text || status || tax_code || eligible_percent || updated_at::text, ',' order by id) from tax_candidates where user_id = '$uid'")
  check "a second run changes nothing" "0 0 0" "$(api POST /api/tax/years/2026/analyse | jq -r '[.new, .refreshed, .removed] | join(" ")')"
  check "and moves no row" "$before" "$(psql -c "select string_agg(id::text || status || tax_code || eligible_percent || updated_at::text, ',' order by id) from tax_candidates where user_id = '$uid'")"
  list=$(api GET "/api/tax/candidates?year=2026")
  check "the list has three, all suggested" "3 suggested" "$(jq -r '[(.items | length), (.items | map(.status) | unique | join(","))] | join(" ")' <<<"$list")"
  id_of() { jq -r --arg b "$1" '.items[] | select(.bookingId == $b) | .id' <<<"$list"; }
  check "the insurance is named by its text" sonderausgaben.versicherungen "$(jq -r --arg b "$insurance" '.items[] | select(.bookingId == $b) | .code' <<<"$list")"
  check "nothing is confirmed by itself" 0 "$(psql -c "select count(*) from tax_candidates where user_id = '$uid' and status <> 'suggested'")"

  echo "== round $1: confirm with a share, reject and learn"
  c1=$(api PUT "/api/tax/candidates/$(id_of "$donation")" '{"status": "confirmed", "eligiblePercent": 50}')
  check "the donation is confirmed at half" "confirmed 25" "$(jq -r '[.candidate.status, .candidate.eligible] | join(" ")' <<<"$c1")"
  api PUT "/api/tax/candidates/$(id_of "$insurance")" '{"status": "confirmed"}' >/dev/null
  r1=$(api PUT "/api/tax/candidates/$(id_of "$software")" '{"status": "rejected", "learn": true}')
  check "the rejection is learned" true "$(jq -r .learned <<<"$r1")"
  check "as an exclude" "exclude" "$(api GET /api/tax/mappings | jq -r '.items[0].action')"
  overview=$(api GET /api/tax/years/2026)
  check "the overview: two confirmed" 2 "$(jq -r .confirmed.count <<<"$overview")"
  check "their eligible sum" 145.50 "$(jq -r .confirmed.total.amount <<<"$overview")"
  check "nothing is left to check" 0 "$(jq -r '.toCheck + .strong' <<<"$overview")"
  confirmed=$(api GET "/api/tax/candidates?year=2026&status=confirmed")
  check "the list's sum equals the figure" 145.5 "$(sum_of "$confirmed")"
  state=$(psql -c "select string_agg(id::text || status || tax_code || eligible_percent || coalesce(reviewed_at::text, '') || updated_at::text, ',' order by id) from tax_candidates where user_id = '$uid'")
  check "a new run leaves the decided cases as they are" "0 0 0" "$(api POST /api/tax/years/2026/analyse | jq -r '[.new, .refreshed, .removed] | join(" ")')"
  check "byte for byte" "$state" "$(psql -c "select string_agg(id::text || status || tax_code || eligible_percent || coalesce(reviewed_at::text, '') || updated_at::text, ',' order by id) from tax_candidates where user_id = '$uid'")"
  check "a year without rules is said so" tax.year_unsupported "$(api POST /api/tax/years/2019/analyse | jq -r .error)"

  echo "== round $1: the exports"
  # the first sign-in counts as a proof for the base's five minutes; the tax export asks for the step-up like any other, so ask for it fresh
  confirm
  check "the CSV answers" 200 "$(export_to "$work/t.csv" '{"format": "csv"}')"
  check "one header and two rows" 3 "$(tr -d '\r' < "$work/t.csv" | sed '/^$/d' | wc -l)"
  check "UTF-8 with a mark" "efbbbf" "$(head -c 3 "$work/t.csv" | od -An -tx1 | tr -d ' \n')"
  check "no suggestion in it" 0 "$(grep -c 'vorgeschlagen' "$work/t.csv" || true)"
  check "the share is in" 1 "$(grep -c ';50;50;25;EUR;' "$work/t.csv" || true)"
  check "the JSON answers" 200 "$(export_to "$work/t.json" '{"format": "json"}')"
  check "with its rule version" DE-2026-v1 "$(jq -r .ruleVersion "$work/t.json")"
  check "and the same two rows" 2 "$(jq '.rows | length' "$work/t.json")"
  check "a format that is not one is refused" 400 "$(export_to "$work/x" '{"format": "pdf"}')"
  check "the audit has the export and no amount" 0 "$(psql -c "select count(*) from app_audit where user_id = '$uid' and action like 'tax.%' and detail::text ~ '[0-9]+[.][0-9]{2}'")"

  echo "== round $1: switched off"
  api PUT /api/tax/settings '{"enabled": false}' >/dev/null
  check "the overview answers 404" 404 "$(status_of GET /api/tax/years/2026)"
  check "with its code" tax.disabled "$(api GET /api/tax/years/2026 | jq -r .error)"
  check "a run is refused" 404 "$(status_of POST /api/tax/years/2026/analyse)"
  check "the rows stay" 3 "$(psql -c "select count(*) from tax_candidates where user_id = '$uid'")"
  api PUT /api/tax/settings '{"enabled": true}' >/dev/null
  check "on again, they are there" 2 "$(api GET '/api/tax/candidates?year=2026&status=confirmed' | jq '.items | length')"
}

round 1
if [ -z "${HOLD:-}" ] || [ "${1:-}" = once ]; then
  echo "== Steuerdaten löschen takes the cases and the mappings"
  confirm      # the second factor without it is the xunit test's claim: the base's five minutes of the earlier proof still stand here
  check "the data is deleted" "3 1" "$(api DELETE /api/tax/data | jq -r '[.candidates, .mappings] | join(" ")')"
  check "the bookings stay" 5 "$(psql -c "select count(*) from bookings where user_id = '$uid'")"
  check "the switch stays" true "$(api GET /api/tax/settings | jq -r .enabled)"
  round 2
fi

if [ -n "${HOLD:-}" ]; then
  echo "== HOLD: more invented history for looking at the pages (a split booking, a contract's payment, a dollar booking without a rate, a share, a double)"
  usd=$(api POST /api/accounts '{"name": "Dollar Beispiel", "kind": "current", "currency": "USD"}' | jq -r .id)
  api POST /api/bookings "$(jq -n --arg a "$usd" '{accountId: $a, day: "2026-07-10", amount: -100, currency: "USD", counterparty: "Spende Fonds Beispiel"}')" >/dev/null
  split=$(book "$a1" 2026-04-01 -100 "Fachbuchhandlung Beispiel" "Fachliteratur Spende")
  api PUT "/api/bookings/$split/lines" '{"lines": [{"amount": -60, "note": "Buch"}, {"amount": -40, "note": "Heft"}]}' >/dev/null
  book "$a1" 2026-03-04 -50 "Hilfswerk Beispiel e.V." "Spende Dezember" >/dev/null
  book "$a1" 2026-02-10 -9.99 "Udemy Beispiel" "Kurs" >/dev/null
  book "$a1" 2026-08-10 -450 "Monitor Markt Beispiel" "Monitor Arbeitsplatz" >/dev/null
  book "$a1" 2025-11-10 -33 "Seminar Beispiel" "Seminar Fortbildung" >/dev/null
  api POST /api/tax/years/2026/analyse >/dev/null; api POST /api/tax/years/2025/analyse >/dev/null
  echo "HOLD $base; the throwaway sign-in is in $work/login (password, then the secret of the one-time code); sleeping ${HOLD}s"
  sleep "$HOLD"
fi

echo "== done: $fails failure(s); removing the stack and its volumes"
[ "$fails" = 0 ] && echo "all claims hold" || echo "$fails claim(s) failed"
exit "$fails"
