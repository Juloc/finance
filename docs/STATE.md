# State: where Finanzen stands (hand-over page)

Updated 2026-11-28 (slice 1a). Every session updates this page at the end of its work: what was built, what was tested, and **Not checked:** spelled out.

## Where we are

- **Scope agreed:** [SCOPE.md](SCOPE.md) (owner, 2026-11-27; Juloc/FullWorth#231, #232).
- **Repository:** start project from base 0.4.0 (`scripts/new-app.sh finance … --accent 150 --title Finanzen`), on base 0.4.3 since 2026-11-28 (`sync-base.sh`; the minimal Compose file with the volumes `data` and `db`, the health check in the Dockerfile). Nothing built.
- **Inventory done (2026-11-27):** [INVENTORY.md](INVENTORY.md) with three parts in `inventory/`, read from the code of FullWorth 0.90.0 by three agents, not run. **Not checked:** FullWorth's real data and settings (needs the owner's yes), and about 60 import test files that were only skimmed by name.
- **Design accepted (2026-11-27):** [ARCHITECTURE.md](ARCHITECTURE.md), read by the orchestrator (the JulOS chat); its 15 corrections are worked in (callback, secrets bound to their row, composite owner keys, unscaled numeric, ingest lock and plan digest, background runner in the app, audit, file hardening, isolation tests, milestone 1 cut down, export designed).
- **Owner, 2026-11-27:** the banks FullWorth reads are not named in these docs ("bank A", "the FinTS bank", "a wallet"); code may name them where it has to talk to them. All commits use the GitHub noreply address (the history was rewritten once on 2026-11-27, owner's yes).
- **Owner, 2026-11-27:** nothing is taken over from FullWorth (no export, no import of its data); collections belong to Finanzen; Enable Banking one application per person.
- **Pages of milestone 1 decided (2026-11-28):** [PAGES.md](PAGES.md). Konten, Buchungen (one endless timeline, day cards on a soft shadow, the account as a filter), Import (three steps, under Einstellungen), Einstellungen. The drafts were throw-away files outside the repository.
- **Waiting on the base:** check box, category palette and symbols (0.4.4); the timeline list, choosing several, container columns in `table()`, the round avatar (0.4.5). Finanzen does not build these itself (CODE-07, decision 88 of the base).
- **Slice 1a built (2026-11-28):** `src/Finance/Money/` with `Money` (ISO 4217 minor units; more digits refused, never rounded; an unknown or malformed code refused; two currencies never add up), `ImportNumber` and `ImportDate` ported from FullWorth 0.90.0 with their tests. `tests/Finance.Tests` (xunit.v3, DECISIONS) with 80 tests, all green: the money rules that 1a can hold (one parser without a culture and its guard, P0-1; never rounded; never EUR for an unknown code; exact decimals; no way to overwrite an amount; a missing date is never today, O-1), plus a guard that the test data holds only the public sample IBAN. `scripts/test.sh` (throwaway PostgreSQL when `FINANCE_TEST_DB` is unset). `dev/fixtures/` with an MT940, a CAMT.053 and two CSV files (UTF-8, cp1252), and the Finanzguru builder in `tests/Finance.Tests/Fixtures/`, all invented (`dev/fixtures/README.md`).
  **Not checked:** no reader reads the fixtures yet (1d), so their shapes are only compared by eye with FullWorth's tests; the minor-unit table was written from the ISO 4217 list as known, not compared with the current published list (rare codes such as XCG, VED, ZWG, SLE); `ImportDate` has no `dd.MM.yy` although ARCHITECTURE 2 names it (FullWorth's parser has none, and a two-digit year needs a century rule: to decide before 1d); `XXX` ("no currency" in FullWorth's imports) is refused by `Money` (to decide with the readers); the app was not started (1a has no page and no endpoint); CI still only builds and does not run the tests.
- **Next:** milestone 1 when a building slot is free. Slices 1a–1d (money core, data, ingest, readers) need nothing from the base and can start first; 1e (pages) waits for base 0.4.5. Then the pages of milestone 1 with the owner, then milestone 1.
- **Building slot:** the family plan allows two projects at a time; the build starts when one is free. Planning runs now.

## Sources

- The old app: the repository Juloc/FullWorth. Its `CLAUDE.md` (money rules), `docs/IMPROVEMENT_PLAN.md` (29 verified defects), `src/FullWorth.Banking`, `src/FullWorth.FinTs`.
- The family plan: `docs/BASE.md` in the JulOS repository. The app contract: `base/docs/CONTRACT.md` in the base repository (section 4: capabilities).
- How Caddy did the same move: `docs/` in Juloc/caddy (SCOPE, ARCHITECTURE, STATE, SWITCH, BUILD-PLAN).

## Who does what

The project's chat works here on one milestone at a time: it plans, designs and reviews; agents build. Releases, the GitHub repository, the image, the deployment and anything real (FullWorth's database, the banks, the server) are the orchestrator's and need the owner's yes, each time. Reading FullWorth's real data needs the owner's yes first.
