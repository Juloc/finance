# Working on Finanzen

One container plus PostgreSQL, built on the shared base (a copy in `base/`, its version in `base/VERSION`).

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). What is built now: [SCOPE.md](SCOPE.md); where it stands: [STATE.md](STATE.md); the design: [ARCHITECTURE.md](ARCHITECTURE.md).
- The app's own code is in `src/Finance/`; `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog.html`.
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Finance`.
- Development uses test data and a fake bank only (`dev/`, `dev/docker-compose.fake-bank.yml`), never a real account.
- The README is the product page (base rules DOC-01 to DOC-05): what Finanzen does for the person who uses it, screenshots with made-up data, how to install it. Work notes, plans and decisions stay in `docs/`. At the first release the README is read again and gets its screenshots.
