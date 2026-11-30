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


smoke_start() {
  echo "== build and start ($project on port $port)"
  "${compose[@]}" up -d --build >"$work/up.log" 2>&1 || { cat "$work/up.log"; exit 1; }
  for _ in $(seq 1 120); do [ "$(curl -s "$base/api/health" | jq -r .status 2>/dev/null)" = ok ] && break; sleep 1; done
  [ "$(curl -s "$base/api/health" | jq -r .status)" = ok ] && pass "the app answers, health ok" || { fail "health"; "${compose[@]}" logs app | tail -20; exit 1; }

  echo "== the first account, from the setup code in the log"
  code=$("${compose[@]}" logs app 2>/dev/null | grep -o 'setup code: [A-Z0-9-]*' | tail -1 | cut -d' ' -f3)
  password=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  secret=$(api POST /api/setup/begin "$(jq -n --arg c "$code" --arg p "$password" '{code: $c, user: "smoke", password: $p}')" | jq -r .secret)
  # the throwaway values of this run stay in its temporary folder (removed with the stack), so a person can sign in to a held stack in a browser
  printf '%s\n%s\n' "$password" "$secret" > "$work/login"
  api POST /api/setup/finish "$(jq -n --arg c "$code" --arg t "$(totp "$secret")" '{code: $c, user: "smoke", totp: $t}')" >/dev/null
  [ "$(api GET /api/auth/me | jq -r .user)" = smoke ] && pass "signed in as the throwaway first account" || { fail "setup"; exit 1; }
  # nothing real is ever called by a script: the runner's first tick is a minute after the start, so the two outbound sources are switched off before it (a script that wants them points them at the fake)
  api PUT /api/instance-settings/rates.enabled '{"value": false}' >/dev/null
  api PUT /api/instance-settings/depot.price_source '{"value": "none"}' >/dev/null
}
