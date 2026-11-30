#!/usr/bin/env bash
# The fixed walkthrough of an app (TEST-04): starts a throwaway instance (the app from its build, a throwaway PostgreSQL in Docker), makes a test
# account, opens the door and every place of the menu at 375, 820 and 1440 px (phone and wide also dark), and reports what can be measured:
# a page wider than its window, a table that scrolls the page, layout that jumps while loading, console errors, failed requests, the load time.
# Then everything is removed again. Look at the pictures before a push; the numbers do not show a page that is merely ugly (TEST-02).
#
#   base/tools/walkthrough.sh          in an app (in the base repository: tools/walkthrough.sh walks the start app)
#   base/tools/walkthrough.sh --pictures <folder> "name=path ..."
#                                      the README pictures (0.5.1, DOC-04): the named pages at 375 and 1440 px, light and dark, in English, with the
#                                      made-up rows of walkthrough-seed.sql, into <folder> (docs/screenshots); dev/screenshots.sh calls it
#
# Pictures and summary.md go outside the repository, to ~/.local/share/base-walkthrough/<app>/<time>/; the last 3 runs are kept.
# An app may add two files: scripts/walkthrough-pages.txt (more paths, one per line, "#/items/<id>") and scripts/walkthrough-seed.sql
# (rows for the test account, run with psql once the account exists; "select id from users limit 1" is its person).
# WALK_PROJECT names the app's project folder when the script cannot tell; WALK_CHROME the browser; WALK_BUILT=1 skips the build.
# Exit code 0: nothing found. 1: faults (listed). 2: the walkthrough itself failed. 3: it cannot run here (no Chromium or no Docker).
set -uo pipefail
pictures_dir=""; pictures=""
if [ "${1:-}" = --pictures ]; then
  pictures_dir="${2:-}"; pictures="${3:-}"
  [ -n "$pictures_dir" ] && [ -n "$pictures" ] || { echo 'usage: walkthrough.sh --pictures <folder> "name=path name=path"' >&2; exit 2; }
  mkdir -p "$pictures_dir" && pictures_dir="$(cd "$pictures_dir" && pwd)"
fi
here="$(cd "$(dirname "$0")" && pwd)"
# in an app its own files are in scripts/; in the base repository the start app is walked with the files a new app gets
if [ -f "$here/../MANIFEST" ]; then root="$(cd "$here/../.." && pwd)"; extras="$root/scripts"; else root="$(cd "$here/.." && pwd)"; extras="$root/templates/app"; fi
cd "$root" || exit 2

chrome="${WALK_CHROME:-}"
if [ -z "$chrome" ]; then
  for c in chromium chromium-browser google-chrome google-chrome-stable chrome; do
    if command -v "$c" >/dev/null 2>&1; then chrome="$(command -v "$c")"; break; fi
  done
fi
[ -n "$chrome" ] || chrome="$(ls -1d "$HOME"/.cache/ms-playwright/chromium-*/chrome-linux*/chrome 2>/dev/null | tail -n1)"
[ -n "$chrome" ] || { echo "walkthrough: no Chromium on this machine (WALK_CHROME names one)" >&2; exit 3; }
command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1 || { echo "walkthrough: Docker is not available (the throwaway PostgreSQL needs it)" >&2; exit 3; }

project="${WALK_PROJECT:-}"
if [ -z "$project" ]; then
  for p in src/*/ samples/*/; do
    if [ -f "$p/Program.cs" ] && [ -d "$p/wwwroot" ]; then project="${p%/}"; break; fi
  done
fi
[ -n "$project" ] && ls "$project"/*.csproj >/dev/null 2>&1 || { echo "walkthrough: no project of the app found (WALK_PROJECT names its folder)" >&2; exit 2; }
csproj="$(ls "$project"/*.csproj | head -n1)"

name="$(basename "$root")"
home="${XDG_DATA_HOME:-$HOME/.local/share}/base-walkthrough/$name"
out="$home/$(date +%Y%m%d-%H%M%S)"
work="$(mktemp -d)"
pg="walk-pg-$$"
app_pid=""
cleanup() {
  [ -z "$app_pid" ] || { kill "$app_pid" 2>/dev/null; wait "$app_pid" 2>/dev/null; }
  docker rm -f -v "$pg" >/dev/null 2>&1
  rm -rf "$work"
}
trap cleanup EXIT

export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
if [ "${WALK_BUILT:-}" != 1 ]; then
  nice -n 10 dotnet build "$csproj" -clp:ErrorsOnly >"$work/build.log" 2>&1 || { tail -n 30 "$work/build.log" >&2; echo "walkthrough: the app does not build" >&2; exit 2; }
fi
dll="$(dotnet msbuild "$csproj" -getProperty:TargetPath 2>/dev/null)"
[ -f "$dll" ] || { echo "walkthrough: the built app was not found ($dll)" >&2; exit 2; }

# the database: the same image as the app's stack, no volume that stays, a port on this machine only, gone at the end
image="$(grep -ohE 'image: +postgres:[A-Za-z0-9._-]+' docker-compose.yml samples/*/docker-compose.yml 2>/dev/null | head -n1 | sed 's/image: *//')"
docker run -d --rm --name "$pg" -e POSTGRES_PASSWORD=walk-throwaway -p 127.0.0.1::5432 "${image:-postgres}" >/dev/null || { echo "walkthrough: the throwaway PostgreSQL did not start" >&2; exit 2; }
port="$(docker port "$pg" 5432/tcp | head -n1 | sed 's/.*://')"
for _ in $(seq 1 120); do docker exec "$pg" pg_isready -U postgres >/dev/null 2>&1 && break; sleep 0.5; done

# the app: from its build, on a free port of this machine, with a data folder and a setup code of this run only
code="$(head -c 8 /dev/urandom | od -An -tx1 | tr -d ' \n')"
( cd "$project" && BASE_DB="Host=127.0.0.1;Port=$port;Database=postgres;Username=postgres;Password=walk-throwaway" BASE_DATA="$work/data" BASE_SETUP_CODE="$code" \
    ASPNETCORE_URLS="http://127.0.0.1:0" exec nice -n 10 dotnet "$dll" ) >"$work/app.log" 2>&1 &
app_pid=$!
address=""
for _ in $(seq 1 240); do
  address="$(grep -oE 'Now listening on: http://[0-9.]+:[0-9]+' "$work/app.log" | head -n1 | sed 's/.*: //')"
  [ -z "$address" ] || break
  kill -0 "$app_pid" 2>/dev/null || break
  sleep 0.5
done
[ -n "$address" ] || { tail -n 30 "$work/app.log" >&2; echo "walkthrough: the app did not start" >&2; exit 2; }

[ ! -f "$extras/walkthrough-pages.txt" ] || export WALK_PAGES="$extras/walkthrough-pages.txt"
[ ! -f "$extras/walkthrough-seed.sql" ] || export WALK_AFTER_SETUP="docker exec -i $pg psql -U postgres -q -v ON_ERROR_STOP=1 < '$extras/walkthrough-seed.sql' >/dev/null"
[ -z "$pictures_dir" ] || { out="$pictures_dir"; export WALK_PICTURES="$pictures"; }
mkdir -p "$out"
status=0
WALK_CHROME="$chrome" nice -n 10 dotnet run "$here/walkthrough.cs" -- "$address" "$out" "$code" || status=$?
[ -z "$pictures_dir" ] || exit "$status"           # the README's folder is not pruned
# keep the last 3 runs
ls -1dt "$home"/*/ 2>/dev/null | tail -n +4 | xargs -r rm -rf
exit "$status"
