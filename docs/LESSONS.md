# Lessons

What went wrong in Finanzen, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

## Data and privacy

- **A scratch path of a machine got into a plan** (BUILD-PLAN, review of milestone 1). A note pointed at a folder on the builder's computer. Notes are written fast and nobody reads them for paths. *Prevents it:* a test fails when a file outside `base/` names a home folder or a scratch folder; docs say "the project chat's scratch folder" instead.
- **The history had to be rewritten once** (2026-11-27). Commits carried a private address and names went into early docs. The commit identity was not set before the first commit, and the docs named things as they were in real life. *Prevents it:* every commit uses the GitHub noreply address; the banks, brokers and people are named by role in docs; a test reads the test data and the fake bank's source for private values; look at the diff for private words before every push.
- **An example in a doc was a real name** (the inventory, the FinTS example). An example was copied from where it was found, not made up. *Prevents it:* invented examples only (`example.com`, `192.0.2.x`, "Market Hall"); the same test guard covers docs.

## Memory and speed

- **The import of 100 000 rows did not work at all** (milestone 1, first measurement). The image's heap ceiling was 192 MB and the dry run held the whole plan in memory; the apply wrote row by row (80 s). It was only found by measuring against the fixed target. *Prevents it:* `dev/measure.sh` runs the targets of ARCHITECTURE 9 on a throwaway stack; the reader reads row by row, the plan is kept in sealed compressed pieces, the apply writes in batches of 2 000; the ceiling and its reason are in DECISIONS.md.
- **The memory of a sign-in stayed for minutes, and the health check cost more than the idle app** (found by the measurement, fixed in the base 0.4.7). The cause was in the base, not in Finanzen, and showed only as two FAILs. *Prevents it:* measure idle CPU and memory after a sign-in with every new base release; report a cause in the base to the base's chief chat instead of working around it.

## The base

- **The base was copied from a working tree** (early sync). Unreleased changes of the base came into the app and nobody could say which version ran. The script then took the working tree. *Prevents it:* the base's `sync-base.sh` takes the newest release tag (base 0.4.5); the version in `CLAUDE.md` is changed with every sync; `check-app.sh` shows drift.
- **Workarounds outlived the part that replaced them** (the bar of Buchungen, the drop field and the steps of Import). A part missing in the base was built in the app and, once the base had it, the app's copy stayed and won in the cascade. *Prevents it:* a stopgap is marked with a comment naming the base; after every sync look for the stopgaps and replace them (CODE-07); the stopgaps of 0.4.8 were replaced with 0.4.12.

## Tests

- **A test passed on the builder's machine and failed in CI** (2026-11-30). A test counted the import runs of two file names that another test of the same class also uploads; it only passed when it ran first, and CI ran the class in another order. *Prevents it:* a test that counts rows uses names of its own; the tests run in CI on every push (`test.yml`), so an order that hides a fault shows within minutes.

- **A test run called the real rate provider** (E1, 2026-11-30). The fetcher bypassed the guarded handler "in development", and the test host runs as Development, so the first test fetched a year of real rates. Found because the stored rows were real and the fake saw no request. *Prevents it:* only plain `http` bypasses the handler, and the tests answer through the fake handler; a new outbound call is first run against a fake that counts requests.

- **A measurement stack called the real rate provider** (E1, 2026-11-30). The runner's first tick, a minute after any stack starts, fetches rates from the real address; the smokes and `dev/measure.sh` had no way to stop it, and one measurement run fetched a year of the ECB's public table (no personal data left, but a script must never call a real provider). *Prevents it:* `dev/smoke-lib.sh` and `dev/measure.sh` switch `rates.enabled` and `depot.price_source` off right after the sign-in; a script that wants them points them at the fake.

## Review

- **Own review finds what the builder cannot see** (phases A and B). Both independent reviews found real faults (bounded answers, read keys, the step-up for the bank key, the provider's address). *Prevents it:* an independent review at the end of every phase, its findings in a table in STATE.md, fixed before the push.

## An intermittent "failed" of the 100k apply was the heap ceiling, not the load (2026-11-30)
- **What happened:** the apply of 100 000 rows answered `{"error":"failed"}` now and then and was put down to the machine's load. It was an `OutOfMemoryException`: the kept dry-run view of the file (every row, kept for a minute) and the apply together reached the 224 MB heap ceiling.
- **Why:** nobody read the app's log; a failure that came and went was taken for a slow machine.
- **What prevents it now:** the apply lets go of the kept view first (`DryRunLists.Forget`, a test), `dev/measure.sh` prints the app's log after a failed apply, and a failure counts as load only after a quiet rerun passes.

## The measure script called addresses the move had removed and failed quietly (2026-12-01)
- **What happened:** targets 10, 11, 13 and 14 of `dev/measure.sh` failed because it still called JSON addresses that base 1.0 removed (`/api/accounts`, `/api/auth/step-up`); one branch printed an empty error when the server answered 500 in plain text.
- **Why:** the script was not moved with the pages, and its failure branches printed no status.
- **What prevents it now:** accounts are made through their form and the step-up is the page `/confirm`; every failure branch prints the HTTP status, the start of the body and the count of OutOfMemoryException in the app's log.

## A core dump nearly went into the repository (2026-12-11)
- **What happened:** a local app run crashed on a taken port and left a 220 MB core dump in `src/Finance/`; a later `git add -A` committed it. GitHub refused the push for its size, so it never left the machine; it was removed from the unpushed commits.
- **Why:** `git add -A` takes every new file, and `.gitignore` had no rule for core dumps.
- **What prevents it now:** `.gitignore` ignores `core` and `core.*`; look at `git status` before `git add -A`, and run a local app from a scratch folder, not from the project folder.

## The shared base checkout was switched to a tag for a few seconds (2026-12-12)
- **What happened:** to read base's newest tag, `git checkout --detach v2.0.0-dev.70` ran in the base repository's own folder, which the base chief chat works in; it was switched back to `dev` at once, with nothing changed.
- **Why:** reading another version was done by checking it out instead of reading it.
- **What prevents it now:** another repository's folder is only read, and another version only with `git show <tag>:<path>` or a worktree of one's own.

## A background release script tagged the wrong commit (2026-12-15)
- **What happened:** a background "wait, merge, bump, tag" script ran `git checkout dev` in the main checkout while edits for the next branch were open there; the merge stopped, the script went on and pushed the tag v1.0.5-dev.23 on the commit of dev.22, whose release failed (no image), and the open edits were committed on `dev` instead of their branch.
- **Why:** the script and the hand work shared one working folder, and the steps after the merge did not depend on it succeeding.
- **What prevents it now:** a release script works in a worktree of its own (`git worktree add --detach <scratch> origin/dev`) and tags only after checking that the version file names the tag; a stray tag is skipped, not moved.

## Hint text glued under the tiles of a card (2026-12)
- **What happened:** on the Doppelte cards the hint lines ("Was soll Finanzen anzeigen? …", "Gleich: …") sat right under the tiles, and a label and its value stood on one line or on two.
- **Why:** loose text came after a control inside a `.card.stack`, whose gap the kit sets to 0, and the label and value were a wrapping row.
- **What prevents it now:** text under a control is always inside the kit's `.stack` (with its `--s` gap variables), never loose after the control; a card that is a stack says its gap itself, and a label above a value is a stack of two, not a row that wraps.

## A setup check that wrote while it read (2026-12-16)
- **What happened:** after the setup moved onto the base frame, the sharing isolation test found a new legal-texts row of the owner that nobody had saved.
- **Why:** the legal step's check read the texts through `LegalStore.GetAsync`, which makes the row when it is missing; the frame asks every check on every page of a person, so a plain page view wrote.
- **What prevents it now:** a check reads with `LegalStore.FindAsync` (never writes); a Done or Applies check of the setup frame is a pure read, and the isolation test names the table that changed.
