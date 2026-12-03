#!/usr/bin/env bash
# Development only (ARCHITECTURE 17.8, step G5): sharing a single account between two people, against the app in Docker. Builds and starts this repository's stack under a
# project name of its own on a free local port, makes the first account with throwaway values (the owner), adds two more people (a guest who may change, a guest who may only
# read), and then, with invented data only: invites, accepts, reads, changes within the narrowing (book, categorise, note, split), shows that a reader and a stranger can
# change nothing, that the owner sees what the guest made, and that taking a share back ends the access at once. The whole round is done a second time (an invitation after a
# revoke, an answer twice): nothing may change. The stack is removed with its own volumes and image (nothing else is touched).
# Needs docker, curl, jq and python3. Prints PASS/FAIL per claim and exits with the number of failures.
set -euo pipefail
cd "$(dirname "$0")/.."
source dev/smoke-lib.sh
smoke_start
owner_password=$(sed -n 1p "$work/login")

check() { if [ "$2" = "$3" ]; then pass "$1: $2"; else fail "$1: got '$3', expected '$2'"; fi; }

# a second and a third person, each with a cookie jar of their own: made by the owner (an administrator), set up through the invitation link
person() { # name -> prints nothing; leaves $work/jar-<name>
  local name=$1 token pw secret
  token=$(api POST /api/people "$(jq -n --arg n "$name" '{name: $n, role: "member"}')" | jq -r .invite.token)
  pw=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  secret=$(curl -s -c "$work/jar-$name" -H 'X-Base: 1' -H "Origin: $base" -H 'Content-Type: application/json' -d "$(jq -n --arg t "$token" --arg p "$pw" '{token: $t, password: $p}')" "$base/api/invite/begin" | jq -r .secret)
  curl -s -b "$work/jar-$name" -c "$work/jar-$name" -H 'X-Base: 1' -H "Origin: $base" -H 'Content-Type: application/json' -d "$(jq -n --arg t "$token" --arg c "$(totp "$secret")" '{token: $t, totp: $c}')" "$base/api/invite/finish" >/dev/null
  printf '%s\n%s\n' "$pw" "$secret" > "$work/login-$name"
}
as() { # name method path [body]: the same as api, with this person's session
  local jar="$work/jar-$1"; shift
  local args=(-s -b "$jar" -c "$jar" -H 'X-Base: 1' -H "Origin: $base" -X "$1" "$base$2")
  if [ $# -ge 3 ]; then args+=(-H 'Content-Type: application/json' -d "$3"); fi
  curl "${args[@]}"
}
confirm_owner() { api POST /api/auth/step-up "$(jq -n --arg p "$owner_password" '{proof: $p, purpose: "share"}')" >/dev/null; }

echo "== the cast: owner, a guest who may change (ben), one who may read (carla)"
person ben; person carla
check "ben signed in" ben "$(as ben GET /api/auth/me | jq -r .user)"
check "carla signed in" carla "$(as carla GET /api/auth/me | jq -r .user)"

echo "== the owner's data: a shared account with a booking, a private one"
shared=$(api POST /api/accounts '{"name": "Gemeinsam", "kind": "current", "currency": "EUR"}' | jq -r .id)
private=$(api POST /api/accounts '{"name": "Privat", "kind": "current", "currency": "EUR"}' | jq -r .id)
book() { api POST /api/bookings "$(jq -n --arg a "$1" --arg d "$2" --argjson m "$3" --arg c "$4" '{accountId: $a, day: $d, amount: $m, currency: "EUR", counterparty: $c}')" | jq -r .id; }
first=$(book "$shared" 2026-11-01 -12.34 "Markt Beispiel")
secret_booking=$(book "$private" 2026-11-02 -5 "Geheim Beispiel")
food=$(api GET /api/categories | jq -r '.items[] | select(.key == "food") | .id')
leisure=$(api GET /api/categories | jq -r '.items[] | select(.key == "leisure") | .id')

round() { # the whole round, called twice
  echo "== round $1: invite, answer, read"
  confirm_owner
  check "nothing is readable before the yes" 0 "$(as ben GET /api/accounts | jq '.shared | length')"
  api POST "/api/accounts/$shared/shares" "$(jq -n '{person: "ben", mode: "editor"}')" | jq -e .state >/dev/null && pass "ben is invited" || fail "invite ben"
  api POST "/api/accounts/$shared/shares" "$(jq -n '{person: "carla", mode: "viewer"}')" >/dev/null
  check "an unknown name is not a person" share.person_unknown "$(api POST "/api/accounts/$shared/shares" '{"person": "nobody", "mode": "viewer"}' | jq -r .error)"
  check "the open invitation names the account" Gemeinsam "$(as ben GET /api/shares/incoming | jq -r '.items[0].account')"
  check "still nothing readable" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" "$base/api/bookings?accountId=$shared")"
  as ben POST "/api/shares/$shared/accept" '{"mode": "editor"}' >/dev/null; as carla POST "/api/shares/$shared/accept" '{"mode": "viewer"}' >/dev/null
  check "ben has the account" "Gemeinsam" "$(as ben GET /api/accounts | jq -r '.shared[0].name')"
  check "ben sees the booking" "$first" "$(as ben GET "/api/bookings?accountId=$shared&limit=200" | jq -r --arg id "$first" '.items[] | select(.id == $id) | .id')"
  check "ben does not see the private account" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" "$base/api/bookings?accountId=$private")"
  check "ben does not see the private booking" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" "$base/api/bookings/$secret_booking")"
  check "ben's own list has nothing of the owner" 0 "$(as ben GET /api/accounts | jq '.items | length')"

  echo "== round $1: what ben may do, and what he may not"
  made_row=$(as ben POST /api/bookings "$(jq -n --arg a "$shared" '{accountId: $a, day: "2026-11-10", amount: -3.5, currency: "EUR", counterparty: "Baeckerei Beispiel"}')")
  made=$(echo "$made_row" | jq -r .id)
  check "the owner's rule does not answer ben's booking" none "$(echo "$made_row" | jq -r '.categoryId // "none"')"
  check "the owner sees what ben booked" "$made" "$(api GET "/api/bookings?accountId=$shared" | jq -r --arg id "$made" '.items[] | select(.id == $id) | .id')"
  v=$(as ben GET "/api/bookings/$made" | jq -r .booking.updatedAt)
  check "ben notes" "Broetchen" "$(as ben PUT "/api/bookings/$made/note" "$(jq -n --arg v "$v" '{note: "Broetchen", updatedAt: $v}')" | jq -r .note)"
  check "a stale version is refused" booking.changed "$(as ben PUT "/api/bookings/$made/note" "$(jq -n --arg v "$v" '{note: "x", updatedAt: $v}')" | jq -r .error)"
  v=$(as ben GET "/api/bookings/$made" | jq -r .booking.updatedAt)
  check "ben categorises" manual "$(as ben PUT "/api/bookings/$made/category" "$(jq -n --arg c "$leisure" --arg v "$v" '{categoryId: $c, updatedAt: $v}')" | jq -r .booking.categorySource)"
  v=$(as ben GET "/api/bookings/$made" | jq -r .booking.updatedAt)
  check "'always like this' is the owner's" share.not_allowed "$(as ben PUT "/api/bookings/$made/category" "$(jq -n --arg c "$food" --arg v "$v" '{categoryId: $c, learn: true, updatedAt: $v}')" | jq -r .error)"
  check "ben cannot delete" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" -H 'X-Base: 1' -H "Origin: $base" -X DELETE "$base/api/bookings/$made")"
  # the base's step-up asks first (403); with a fresh proof the answer is the 404 of an account that is not his (xunit ShareInviteTests)
  code=$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" -H 'X-Base: 1' -H "Origin: $base" -H 'Content-Type: application/json' -d '{"person":"carla","mode":"viewer"}' "$base/api/accounts/$shared/shares")
  case "$code" in 403|404) pass "ben cannot share onward: $code";; *) fail "ben cannot share onward: $code";; esac
  check "carla reads" "$first" "$(as carla GET "/api/bookings?accountId=$shared&limit=50" | jq -r '.items[-1].id')"
  check "carla cannot book" share.read_only "$(as carla POST /api/bookings "$(jq -n --arg a "$shared" '{accountId: $a, day: "2026-11-10", amount: -1, currency: "EUR"}')" | jq -r .error)"
  check "ben's own figures are untouched" 0 "$(as ben GET /api/bookings | jq '.items | length')"

  echo "== round $1: taking back ends it at once"
  api DELETE "/api/accounts/$shared/shares/$(api GET "/api/accounts/$shared/shares" | jq -r '.items[] | select(.person == "ben") | .personId')" >/dev/null
  check "ben is out at the next request" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" "$base/api/bookings?accountId=$shared")"
  check "ben cannot write any more" 404 "$(curl -s -o /dev/null -w '%{http_code}' -b "$work/jar-ben" -H 'X-Base: 1' -H "Origin: $base" -H 'Content-Type: application/json' -X POST -d "$(jq -n --arg a "$shared" '{accountId: $a, day: "2026-11-10", amount: -1, currency: "EUR"}')" "$base/api/bookings")"
  check "what ben booked stays on the account" "$made" "$(api GET "/api/bookings?accountId=$shared" | jq -r --arg id "$made" '.items[] | select(.id == $id) | .id')"
  api DELETE "/api/accounts/$shared/shares/$(api GET "/api/accounts/$shared/shares" | jq -r '.items[] | select(.person == "carla") | .personId')" >/dev/null
}
api POST /api/rules "$(jq -n --arg c "$food" '{matchField: "counterparty", pattern: "Baeckerei", categoryId: $c}')" >/dev/null   # the owner's rule a guest's booking must not meet
round 1
round 2
check "the owner's account has the two bookings of ben once each" 2 "$(api GET "/api/bookings?accountId=$shared" | jq '[.items[] | select(.counterparty == "Baeckerei Beispiel")] | length')"

if [ -n "${SMOKE_HOLD:-}" ]; then   # for looking at the pages: shares are made again and the stack stays for this many seconds
  confirm_owner
  api POST "/api/accounts/$shared/shares" '{"person": "ben", "mode": "editor"}' >/dev/null; api POST "/api/accounts/$shared/shares" '{"person": "carla", "mode": "viewer"}' >/dev/null
  as ben POST "/api/shares/$shared/accept" '{"mode": "editor"}' >/dev/null
  budget_make Haushalt 300 monthly >/dev/null; form "/budgets/$(sql "select id from budgets where name = 'Haushalt' order by created_at desc limit 1")/scope/accounts" --data-urlencode "ids=$shared" >/dev/null >/dev/null
  echo "HOLD $base owner=smoke ben carla; logins in $work (login, login-ben, login-carla); sleeping ${SMOKE_HOLD}s"
  sleep "$SMOKE_HOLD"
fi

echo "== done: $fails failure(s); removing the stack and its volumes"
exit "$fails"
