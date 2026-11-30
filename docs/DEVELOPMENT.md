# Working on Finanzen

One container plus PostgreSQL, built on the shared base (a copy in `base/`, its version in `base/VERSION`).

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). What is built now: [SCOPE.md](SCOPE.md); where it stands: [STATE.md](STATE.md); the design: [ARCHITECTURE.md](ARCHITECTURE.md).
- The app's own code is in `src/Finance/`; `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog.html`.
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Finance`.
- The Compose file sets nothing for the app: without `BASE_DB` it connects to the service `db` (base 0.4.12 and later). A database volume made before 2026-11-30 holds the user `app`; remove it once with `docker compose down -v` (development data only).
- **Before every push run `base/tools/check.sh`** (base rule TEST-03): the build, the file rules of the base, `scripts/test.sh` and the walkthrough of every page at 375, 820 and 1440 px. `--quick` leaves the walkthrough out. It prints `check: green` or `check: red (what failed)`; logs of a red run are in `~/.cache/base-check/`.
- Development uses test data and a fake bank only (`dev/`, `dev/docker-compose.fake-bank.yml`), never a real account.
- The README is the product page (base rules DOC-01 to DOC-05): what Finanzen does for the person who uses it, screenshots with made-up data, how to install it. Work notes, plans and decisions stay in `docs/`. At the first release the README is read again and gets its screenshots.
- The two outbound price sources are **off by default in development** (`rates.enabled` is false and `depot.price_source` is `none` while `ASPNETCORE_ENVIRONMENT` is Development, which `dev/docker-compose.fake-bank.yml` sets), so a plain development `up` never calls a real provider. To try them, point them at the fake first and switch them on after: `rates.base_url` = `http://fake-bank:8090/fake/rates` and `depot.price_base_url` = `http://fake-bank:8090/fake/prices`, then `rates.enabled` = true and `depot.price_source` = `yahoo` (as `dev/smoke-wealth.sh` does). Production is unchanged: both are on by default.
