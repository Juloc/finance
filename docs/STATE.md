# State: where Finanzen stands (hand-over page)

Updated 2026-11-27 by the project's chat. Every session updates this page at the end of its work: what was built, what was tested, and **Not checked:** spelled out.

## Where we are

- **Scope agreed:** [SCOPE.md](SCOPE.md) (owner, 2026-11-27; Juloc/FullWorth#231, #232).
- **Repository:** start project from base 0.4.0 (`scripts/new-app.sh finance … --accent 150 --title Finanzen`), local. Nothing built.
- **Inventory done (2026-11-27):** [INVENTORY.md](INVENTORY.md) with three parts in `inventory/`, read from the code of FullWorth 0.90.0 by three agents, not run. **Not checked:** FullWorth's real data and settings (needs the owner's yes), and about 60 import test files that were only skimmed by name.
- **Design drafted (2026-11-27):** [ARCHITECTURE.md](ARCHITECTURE.md), not yet read by the orchestrator; its open points are at the end.
- **Owner, 2026-11-27:** nothing is taken over from FullWorth (no export, no import of its data); collections belong to Finanzen; Enable Banking one application per person.
- **Next:** the orchestrator reads the design. Then the pages of milestone 1 with the owner, then milestone 1.
- **Building slot:** the family plan allows two projects at a time; the build starts when one is free. Planning runs now.

## Sources

- The old app: `~/projects/FullWorth` (Juloc/FullWorth). Its `CLAUDE.md` (money rules), `docs/IMPROVEMENT_PLAN.md` (29 verified defects), `src/FullWorth.Banking`, `src/FullWorth.FinTs`.
- The family plan: `~/projects/julos/docs/BASE.md`. The app contract: `base/docs/CONTRACT.md` in the base repository (section 4: capabilities).
- How Caddy did the same move: `~/projects/caddy/docs` (SCOPE, ARCHITECTURE, STATE, SWITCH, BUILD-PLAN).

## Who does what

The project's chat works here on one milestone at a time: it plans, designs and reviews; agents build. Releases, the GitHub repository, the image, the deployment and anything real (FullWorth's database, the banks, the server) are the orchestrator's and need the owner's yes, each time. Reading FullWorth's real data needs the owner's yes first.
