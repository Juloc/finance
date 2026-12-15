# Decisions

A SHOULD rule of the base that this app does not follow is written here with its reason (CLAUDE.md, rule 1). A MUST rule that does not fit is not broken here: it is changed in the base first.

## 2026-12-15: a covered provider is not proposed again; "Gehört zu" adds an alias; changes can be undone

- A proposal is not made when any contract of the person (same currency and direction) has its provider key or an alias with it, whatever the amounts: the amount of a contract changes ("Geändert ab", "Gehört zu"), and a size that no longer lay within 35 % brought the proposal back. Another plan of one provider is therefore no longer proposed; the price change of its contract covers it. Exception: when one provider is paid in two sizes side by side (two plans), each size is a proposal of its own and is covered only by a contract of about its size (ReviewD4).
- "Gehört zu" stores the proposal's provider key in `contract_aliases` (migration 040, unique per person and key); the matcher and the proposal check read it like the contract's own key. `contract_changes` keeps what each "Gehört zu" and "Geändert ab" changed (old amount, account, end, alias, the ids of the bookings it linked) for "Rückgängig"; only the newest change not yet undone can be undone, so an older one never restores what a later one changed. Both tables are in the export.
- Monthly income (salary) is also read by the day of the month: payments within 15 % of the median amount, their day within 5 days of one usual day counted round the month end, one per month, at least three, 70 % of the months between present. The gap-in-days rule stays for everything else.
- A proposal has a page of its own (`/contracts/proposal/view`) with its payments and the four answers.
## 2026-12-15: a skipped bank account can be turned on again

- The choice page opens while any bank account has no account of its own (skipped ones included, they default to "skip"). When the bank states no currency the person picks it (EUR, USD, GBP, CHF, the currencies already in use); `ChoiceItem.Currency` is stored with `bank_accounts.currency` and used for "new", a 3-letter upper-case code only; never a guess. The read needs no change: it uses the linked account's currency, and each transaction carries its own.

## 2026-12-14: a proposal can be "ended" or "the same as" a contract

- A proposal is answered four ways: Add, No, "Gekündigt" (a contract with `ends_on` set, the last payment's day or the person's; it shows under Ended) and "Gehört zu …" (it is an existing contract that changed). The last two sit behind the row's "⋮" at every width, so four buttons never push a phone row out.
- "Gehört zu" and "Geändert ab" write the new amount and account to the contract and keep the old and new amount as a confirmed row of `contract_price_changes` (the day is the proposal's first payment, or the day the person gave). A change of the account only writes no price row. The proposal's payments get the link `manual`, so judging links again keeps them; an end day before them is cleared. A contract of another currency or direction is refused (`contract.attach_mismatch`).
- A changed day lies in the past or today: a price that starts later is not applied before it starts.
- Proposal names and the names of contracts made from them use `CounterpartyName.Display`; the bank's text stays the match text and the provider key. A web address keeps its ending small ("Netflix.com"); a two-letter word stays upper case as before.

## 2026-12-14: names as people know them, pending, next up, the month bar

A page shows the merchant's name, else `CounterpartyName.Display` of the bank's text (pure, display only; stored text and `counterparty_norm` unchanged, the dialog keeps the bank's text). A trailing "pending" of the bank is cut from the name and shown as the app's own "vorgemerkt" mark. "Als Nächstes" holds only what is still to come (contracts, budgets, booked rows dated ahead); a pending payment that already happened is a latest booking. The month bar was bare and full whenever spending reached income, so it got a visible text ("n % der Einnahmen ausgegeben") instead of being removed.

## Merchant logos and pictures are data, not symbols (KIT-01, SEC-02)

KIT-01 ("no brand logos") is about the app's own symbols. A merchant's logo or a picture the person chose for a merchant is the person's content, like a profile picture (agreed with the base's chief chat on 2026-11-28; the base adds this sentence to KIT-01). Conditions:

- **Fetched only on an action of the person** ("Logo holen" in the merchant's dialog), never while a page is shown.
- **Kept and served by the app itself,** never as a link to the other site (SEC-02: no foreign origin in a page).
- **Fixed limits on the fetch:**
  - https only, no private or local addresses;
  - every redirect is checked against the same rules;
  - size and type are limited;
  - an SVG is refused (see the next point for raster images).

  The fetch follows FullWorth's `BrandLogoFetcher`, except that FullWorth kept only SVG.
- An uploaded photo follows the same limits.
- **No re-encoding for now (CODE-02):** .NET has no image codec of its own on Linux, and CODE-02 stays closed. The owner decides on a codec once photos or receipts need previews; the base's chief puts the question to him for all apps together (note: ImageSharp is not plainly MIT). Until then (agreed with the base's chief, 2026-11-28):
  - PNG, JPEG and WebP only, checked by their signature and their dimensions; no SVG;
  - at most 256 KB and at most 1024 × 1024 pixels;
  - served with the exact type, `nosniff` and `img-src 'self'`.


## A test framework in the solution (CODE-02)

CODE-02 names the packages that run in an app. The tests need a framework: `xunit.v3` is referenced by `tests/Finance.Tests` only, its version stands in `Directory.Packages.props`, and nothing of it is in the app's image (`.dockerignore` leaves `tests/` out). As in Caddy; ARCHITECTURE 9 (tests only for what protects and for pure logic, TEST-01).

Since slice 1b the isolation tests run the real app in memory with `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`), in the version the base's own tests use; the same rule holds for it: `tests/` only, never in the image. The base, Calendar and Drift test the same way.

## The import parsers throw (CODE-04)

`ImportNumber` and `ImportDate` throw a `FormatException` that names the text, instead of returning a `Result`. They are ported from FullWorth with their behaviour and their tests unchanged (ARCHITECTURE 2), and each also has a `TryParse` that answers null for a blank cell. The readers of a file (slice 1d) catch the exception where they read a row and turn it into a refused row with a reason the browser translates (`ImportFile.Refusal`, thrown by the readers' cell parsers the same way), so no exception reaches an answer; a file that cannot be read as a whole is a `Result` with an `Error`. `Money.Of` returns a `Result` as CODE-04 asks; adding two currencies throws, because that is a bug in the caller, not an expected failure.

## The heap ceiling is 224 MB (it was 240 MB, and 192 MB before)

The base image's `DOTNET_GCHeapHardLimit` of 192 MB (a ceiling, not a size: an idle Finanzen holds far less) made a file of 100 000 Finanzguru rows fail with an out-of-memory error, which ARCHITECTURE 5 and 9 name as a size the import must take. The dry run keeps every candidate in memory (about 95 MB for 100 000 rows, 40 MB of it the raw rows kept for later repair), and an apply plans again from them.

Measured with `dev/measure.sh` (invented Finanzguru file of 100 000 rows, peak of the anonymous memory, sampled every 0.25 s from the upload to the end of the apply, the pages of the list included): after the review of milestone 1 worked the memory down (cells streamed, no document held, the plan sealed in pieces with its rows apart, the digest written straight into the hash, no group per row on a first import) the import **passes at a ceiling of 224 MB and above and fails at 208 MB**; at the ceiling set here, 240 MB, the peak is **243 to 254 MB anonymous** (runs of 2026-11-28), under the 256 MB aimed at. The ceiling before was 512 MB (peak about 430 MB). Not lower: a file with split bookings or with much more text per row needs more than the invented one, and an import that runs out of memory ends as an error, not as a refusal. The idle target (80 MB anonymous) is not touched: the memory goes back after the burst (the base's `IdleTrim`). The Dockerfile says so beside the setting (OPS-02).

## The bank's public identifiers are public facts and stay in code (SEC-06)

The bank Finanzen speaks FinTS to is named in the code: its name, its bank code (BLZ), its BIC and the address of its FinTS service (`FinTsBanks.Default`). They are public facts about a company, not about a person, and the app has to know them to talk to the bank at all. The owner decided (owner question 3, 2026-11-28) that the bank's real name is shown in the app as the institution of the person's accounts. What SEC-06 still forbids stays forbidden: nothing of a person (a name, an IBAN, an account number, a login, an amount) in the repository, the docs, the tests or a screenshot; the documentation names the bank generically ("the FinTS bank") where it can. The `id` of the profile (`fints-bank`) is part of the identity of the person's accounts and is never changed; the display name may be.

**2026-11-30 (milestone 3):** the import now also assigns categories, merchants and transfer marks, and its peak rose to 256 to 266 MB at the ceiling of 240 MB (three runs, the target is 256). The peak follows the ceiling (the heap fills up to it), so the ceiling went to **224 MB**: the same import then peaks at 240 MB and passes. The file's category texts are pooled in the reader (one string for each, not one per row). Not lower than 224: the rule of the first measurement (a file with split bookings or much more text per row needs more) still holds.

**2026-11-30 (margin):** the 224 MB passed with 16 MB to spare (208 failed), and an `OutOfMemoryException` in an apply happened once: a file with more text per row would have failed in production. The raw rows (40 MB of the 95 MB of candidates for 100 000 rows) are only needed when a booking is inserted, so a stored plan now keeps them in pieces of their own (`plan.w0`, ... one per 5 000 rows, ARCHITECTURE 3.1) and its candidates carry none; the apply opens one raw piece at a time while it writes, and a plan sealed again keeps its raw pieces byte for byte. A plan from before this change (no `w` pieces) still applies, because its candidates carry their raw rows, which is simpler than expiring it. The ceiling stays 224 MB, and the peak at it is unchanged (245 to 246 MB anonymous in two runs, the heap fills up to its ceiling; one run under other load read 256). What changed is the margin, which `dev/measure.sh` now ends with: the same import on a second app at **160 MB passes** (all 100 000 rows, no `OutOfMemoryException` in the app's log, peak 191 MB), 144 MB fails in the dry run (reading the file, not the apply). The margin is **64 MB** instead of 16, and what is left to take away is in the reader and the plan, not the apply.

## Caps per person, and what a file may add (milestone 3 review)

At most 500 own rules (a merchant's category rule counts), 1 000 categories, 20 000 merchants and 500 collections per person: the lists are kept whole by the pages and a runaway client or file must not grow them without end. Past the cap a request is refused with `*.too_many`; a file that names more categories than the room left leaves the rest of its bookings without a category instead of failing the import.

## Pictures tests use well-known public resolver addresses (SEC-06)

`PictureTests` needs addresses that count as public, and the documentation ranges are refused by design, so the true cases are the public resolver literals 8.8.8.8, 1.1.1.1 and 2606:4700:4700::1111 (a site's own address is no longer used). Whether the base's SEC-06 wording should allow such literals in tests is asked in OWNER-QUESTIONS.

## One scan per person, with an explicit statement timeout

The in-request scans of the rules page (preview, recategorising) run one at a time per person and each statement under `set local statement_timeout = '30s'`, not under the driver's default, so the limit is the database's and stays when the driver's changes.

## Caps on contracts and budgets

A person has at most 500 contracts and 200 budgets (`contract.too_many`, `budget.too_many`), counted under the person's lock like the other caps; a contract write that judges bookings' links again also takes the locks of all their accounts, in the order of their ids, after the person's.

## The price is the plain close, with the splits taken back

Prices come from the source's plain `close` (split-adjusted, not dividend-adjusted) and a day before a split is multiplied back by its ratio, so a past value stays what it was on its day and dividends stay trades; the adjusted close moved every past price with each dividend (ARCHITECTURE 15.4, 15.11).

## PostgreSQL runs without JIT

The database is used without JIT (since the move to base 1.0 as `Options=-c jit=off` on the app's own connection, set in `FinanzenHost`; before, the compose service started `postgres -c jit=off`, which OPS-02 does not allow): the queries of Finanzen are short, and the JIT compiler's start (about 20 ms for a ledger that reads 17 000 rows) cost more than the query. Measured on the start page and the budgets; if a person's data ever makes one query run for seconds, JIT may pay for itself on that one, and a setting for the database is then the place (ARCHITECTURE 16.10).

## An offer of a transfer reaches back six months

The hint of the start page and the card of offers in Buchungen read the same window (`TransferService.OfferMonths`): the full look over a long history (about 200 ms at 100 000 bookings) is too slow for a page that opens at once, and two windows made the number in the hint differ from the rows on the page. A pair older than that is linked by hand; "Erneut suchen" (`POST /transfers/detect`) still looks at everything and links what is sure.


## Live progress is a small in-memory job registry, polled by the page

A long request names a job (`?job=<guid>`), reports its step and how far it is into `JobRegistry` (`Finance.Jobs`, per person, in memory, dropped a minute after it ended) and the page asks `GET /api/jobs/{id}` every half second; the answer of the work stays the answer of its own request, so no route changed its shape, nothing is stored, and an id that is not the person's is "not found" like an unknown one. A queue or push channel would be a new moving part for numbers that are only shown; a restart loses the progress of a job that the restart killed anyway.

## Konten is paged by cursor with infinite load

The owner decided (2026-12-01) that Konten pages like every list (LIST-01): twenty accounts to a page in the order of the groups, the next page added in place with script and a real "Mehr" link without, a group that goes on being the same card with no second sum, because a silent cap of 500 rows is the one thing a list may not do.

## The selection of Buchungen posts its ids in the body and asks before it acts

Each chosen row posts its id in the body of one form (never in the address, which held at most 60), a repeated id counts once and a text that is no id is dropped; what needs a choice or cannot be undone is asked on a page that posts the same ids again with `confirm=1`, then one service does it in one transaction (at most 500, refused beyond, never cut) and the answer says the counts, because a page that says only "Erledigt" hides that rows were kept.

## One family look, Finanzen's identity kept in three marks

The owner decided (2026-12-01) that Finanzen takes base 1.0.2's family look B2 and keeps only the FullWorth logo, black-and-white contrasts and the black "Heute" pill, because all apps of the family should look alike while Finanzen stays recognisable by those three marks; the glass, shadow and graphite decisions of docs/PAGES.md are replaced.

## Import and Daten on base 1.0 (M2, 2026-12-01)

- **A job is a form post, a redirect and a live part.** The post answers at once with a redirect to the page of the step with the job's id; the job runs beside the request (`JobRegistry.Start`) and its page shows the step and "k of n" in a `LiveRegion` that the registry tells (throttled to four times a second); the page's script reads the page again when the job is done and asks the part every three seconds, so a stream that is late or lost costs seconds; without script a `noscript` meta refresh does it every three. An ended job stays ten minutes (only numbers, the plan of a restore and the path of an export), a running one two hours, four running at most per person. *Why:* the owner's rule (every wait shows live progress, every action ends visibly) and PAGE-01; a page that is read again by the id is the reattachment.
- **The upload's id is its job's id.** The page of the upload is `/settings/import/{id}`; whether it shows the job, the column step, the accounts, the dry run or the result follows from the job and from what is stored, so a reload or a link comes back to the right place. A CSV between its two steps waits in memory (two files per person, fifteen minutes, 20 MB: a bank file is never stored, ARCHITECTURE 5); its roles are checked before the job starts, so a wrong choice is a form error and not a failed job.
- **The restore's apply asks for the same file again.** The server keeps no copy of an export (ARCHITECTURE 18); after the dry run's page the person chooses the file once more and the post carries the digest. The proof is asked before the file is chosen (`ReadRestoreGate`, a service that only declares the step-up): a file does not survive a trip to the confirm page.
- **The export is a file waiting on the disk for ten minutes, sent once.** The job writes the ZIP (never held in memory) into a temporary file; `GET /settings/data/export/{id}/file` (the one answer of the app that is a file, a guarded endpoint of its own because the base answers pages and JSON) sends it with `attachment`, `no-store` and `nosniff` and deletes it once it was sent whole; a client that leaves in the middle leaves the file with its job (it expires with it), so a retry works. 0.x streamed it in the answer of the POST; the live progress needs the job and the answer needs a later request. Stopgap of base 1.x: a service whose answer is a file.
- **The proof of the export is the base's five minutes.** The 60 s of 0.x stay out: the confirm page leads on while any proof of the last five minutes stands, so a younger proof than that cannot be asked of it (it would loop). The base should offer a proof that one step uses up ("this once"; C-14).
- **Probably-same rows: the first 50 can be taken in anyway.** The tick is a check box in the apply form; further pages of that list are plain links without the ticks (a page of 50 rows costs about 15 kB; the rows of a 100 000-row file that look like duplicates are few).
- **Form limits.** `FormOptions` keeps a file of up to 20 MB in memory and counts up to 256 MB of body (the restore); every page that takes a file declares its own `MaxBody`.
- **An import apply keeps one transaction per account, and says what was not applied.** A run that failed or changed leaves the accounts before it written (they are applied and counted), the ones after it open; the job ends as `partial` (error) or `changed` with the number of accounts applied and not, and the page shows it as a notice. One transaction over all accounts would hold the locks of a 100 000-row file for the whole upload.
- **FinTS connect and TAN: two tries in fifteen minutes.** A bank locks the access after three wrong PINs (or TANs); the base's limit is a fixed minute and would allow three. The app counts them in a sliding window of its own (`ExportLimiter`, the one in-memory per-person limiter); a poll sends no answer and keeps five a minute.
- **"Nein" to a contract proposal is per size.** One provider can have two plans; the dismissal now holds provider, currency and amount and a proposal within 35 % of that amount counts as the same size (as a contract covers it), so a price that moves a little keeps the no. Amount 0 is every size: the rows from before keep their meaning (migration 035), and a request without an amount still says no to the provider as a whole.

## Sync to base dev (2026-12-04)

- **The look is the family look of the base with a black accent.** `--accent-color: #121212` (owner, 2026-12-04: the app is black and white; colour only for incoming money in green and for categories), the FullWorth logo (three bars and a W) where the app's name sits, the black "Heute" pill of the base's day list. This replaces the "B2 plus three touches" of PAGES.md. Reason: one look for the family, and the owner's own taste on top of it, as a colour and not as CSS.
- **The logo is a stopgap.** The base takes an icon of its own sprite for an app's mark only; the logo is drawn by a mask in `Assets/app.css` from `Assets/fullworth-logo.svg` (CODE-07, told to the base chief). Reason: no app mark of its own in the base yet.
- **The rows are the base's `ListRow`, `RowList` and `FoldCard`.** A row with a menu or a button is no link as a whole (the base's rule, `FileRow`): its title is the link. Reason: one row for the family, and about 40 lines of Finanzen CSS go.
- **The tool split.** `[Tool]` for reads and for the small safe writes of the person's own data (category, note, collections), `[Tool(Main = true)]` for ten, `[NoTool("why")]` for everything with a step-up, bank connections and credentials, import, export, restore and rollback, sharing and invitations, deleting an account or a person, AI consent and app keys, and the installation's settings. Reason: a model reads freely and corrects a category, but never moves money, credentials or rights (TOOL-04).
- **A bank's authorization address leaves through `PageResult.RedirectOut`** with the hosts the provider uses (`auth.enablebanking.com`, and `tilisy.enablebanking.com`, which Enable Banking answers for some banks such as PayPal, seen 2026-12-14; in Development the fake bank on loopback). Reason: the checked way of the base (SEC-02) replaces Finanzen's own page that moved on.
- **The bank's return page is `BounceCrossSite`.** The session cookie is `SameSite=Strict`, so a browser coming back from the bank arrives without it; the first visit bounces once, the second carries the cookie. Reason: the person was asked to sign in again after every bank.

## Owner's decisions of 2026-12-04 (form round via the JulOS chief)

- **Finanzen 1.0 runs as its own stack on a new subdomain; FullWorth's finance pages stay read-only until the owner's yes.** Reason: the switch is reversible until he says so.
- **FullWorth's real-estate extras, the depot extras (benchmark, watchlist, broker import) and the analysis extras (Sankey, saved views, chart builder) come after 1.0** (IDEAS.md). Reason: 1.0 replaces the core, not every extra.
- **AI category suggestions and the coach are in 1.0, each off until the person turns it on.** Reason: the person decides about an AI.
- **The AI may do everything, but always with a log or archive, restorable, a history, and a notice when it did something** (the base builds a shared "AI changes" part; Finanzen uses it once it is on base dev). Reason: the owner's AI rule.
- **Taxes are in 1.0, off by default.** Reason: most people do not want the part.
- **Notices carry amounts and names only in the in-app inbox; push goes without them.** Reason: a lock screen shows push.
- **Delivery is the in-app inbox plus the hub's push, no e-mail.** Reason: no mail server, nothing to leak.
- **No bank-statement PDF readers in 1.0.** Reason: bank-specific readers break with every layout.
- **Every row "decided without the owner" in OWNER-QUESTIONS.md stands for 1.0;** the owner changes them when he sees the pages live. Reason: the pages are the better place to decide.
- **M6a: the writes of assets and loans are `Op.Write`; the reads of the net worth stay `Op.Execute` wrappers.** Reason: a write needs only the person's own rows and the call's transaction; the net worth reads accounts, balances, bookings and the depot through stores that are not moved yet (M6b, M7).
- **M6a: the history uses `PlanChart` (the Planung stopgap), now with gaps and a faint estimated stretch.** Reason: one chart for lines until the base has it; a gap must end the line, never bridge it.
- **M6a: the kind of an asset is chosen first, then fixed.** Reason: its facts depend on it, and a changed kind would orphan them.
- **M6a: a late-joining account is said in words under the history, not as a tick on the line.** Reason: the line is a plain chart; the words carry the name and the day.
- **2026-12-11 Store image and install block:** the store installs it from `ghcr.io/juloc/finance` with the install block in `store/install.json`; a GitHub workflow builds and pushes that image on every version tag, dev tags (`-dev.N`) included. Reason: the docker app's store runs the image by digest, and the owner decided on 2026-12-11 that GitHub builds public images.
- **2026-12-11 Base 2.0.0-dev.68:** the app pins the base's package versions (Fido2, NetVips, the patched `Microsoft.Bcl.Cryptography` 10.0.16 with transitive pinning) in its own `Directory.Packages.props`. Reason: the sync does not touch that file, and 10.0.2 has a high advisory that turns the build red (base decision 443).
- **2026-12-11 Confirmation is a button:** the 0.x bank endpoints keep `current` in their bodies but no password is checked any more; only a fresh confirmation of the session counts. Reason: base decision 418 (the owner's choice of 8 December 2026, AUTH-15).
- **2026-12-11 Store database:** the install block asks the docker app for a database on the shared PostgreSQL (`"database": true`, `BASE_DB: ${DB_CONNECTION}` with a generated password) instead of an own `db` service with `trust`. Reason: the owner's decision of 2026-12-11 (shared by default, switchable per app to an own container and back); `jit=off` stays a setting of the app's connection, so any PostgreSQL works.
- **2026-12-12 The coach lives in the AI app:** Finanzen builds no coach of its own (the side panel of phase I is dropped); it gives its figures as tools to the AI app, which looks across all apps. Reason: the owner's choice in this chat ("In der AI-App"), under his rule of never two ways for the same thing.
- **2026-12-12 Savings goals come to Finanzen:** name, target, saved so far and an optional date, shown under Planung; the AI app reads them and may add one behind its approval card; nothing ever moves money. Reason: the owner's choice in this chat ("Ja, in Finanzen"), asked for by the AI app's plan of finding joy without buying.
- **2026-12-11 Start page B · Banking:** the start page `/` is draft B (the owner chose it over the cards of draft A); every figure still comes from `StartService` through `ReadStart`, the page adds no sum. Hint links are paths of the 1.0 pages, not `#/` routes. Reason: the page is a banking-style overview, and a link that starts with `#` goes nowhere on 1.0.
- **2026-12-12 Base 2.0.0-dev.71:** synced; only the "+ Buchung" bars opt in to `ActionBar.InHeadWide`; Bin, dialogs, row menus and the settings page are left for later. Reason: the owner's order to bring the copy up first and switch in small steps.
- **2026-12-12 Buchungen: the future folded, dense on a PC:** the first page opens at today with the future in one closed `<details>` above it, and from 1100 px the days are one table-like card (CSS only). Reason: the owner's order of 2026-12-11; it replaces the rule that the future is part of the list.
- **2026-12-13 Base 2.0.0-dev.72:** synced straight after dev.71 for the fix that a form inside a dialog posts to its own action (the base chief asked every app to sync before its release); the app uses no dialog forms of dev.71 yet.
- **2026-12-12 Savings goals keep plain `numeric` and the goal's own currency:** as budgets do, not `numeric(18,2)`. Reason: a currency with three decimals must stay exact; the digits of the currency are checked by `Money.Of`.
- **2026-12-12 The spending summary is signed and per currency:** money out is negative, a refund counts against what was spent, and groups of different currencies are never added. Reason: money is exact and a sum across currencies means nothing.
- **2026-12-12 A savings goal is deleted on a plain confirmation page:** the base copy (2.0.0-dev.68) has no bin with undo. Reason: the app's other deletes work the same; the tool door has no delete for goals (`[NoTool]`).
- **2026-12-13 The AI tool switch is the base's:** `AiToolsOffByDefault = true`, setting `ai.tools`, page `/settings/ai-tools`, refusal `tools_off`, since base 2.0.1-dev.4; Finanzen's own gate (`AiService`, `ai_access`, `/settings/ai-access`, `err.ai_off`) is removed. Reason: the owner wants the tools off until the person turns them on, and a part of the base replaces a stopgap.
- **2026-12-13 `err.ai_off` overrides the base text of the same key:** base 2.0.0 brings `err.ai_off` for the hub AI; Finanzen marks its own text `#! override`. Reason: the code stays the one the base will use for the per-app switch, and the text tells the person where to turn it on.
- **2026-12-13 A new FinTS PIN has its own limit of two tries in fifteen minutes (key `fints_pin`):** separate from the limit on connecting. Reason: every new PIN is tried at the bank by the next read and three wrong ones lock the access, but a person who just connected must still be able to correct a PIN.
- **2026-12-13 A read of one bank account leaves the connection's schedule, failures and last success alone:** only a read of all accounts counts as the connection's success. Reason: one account says nothing about the others, and a streak of failures must not be forgotten by a click.
- **2026-12-13 A read that cannot begin (the application's key does not open, FinTS is off) is a failed run with back-off:** `bank.no_profile` or `bank.fints_off` in the runs, not a silent refusal. Reason: otherwise the connection is due at every tick and nothing says why it is old.
- **2026-12-13 Only a refusal of the bank ends a FinTS approval wait:** a failed round trip (network, timeout) keeps the challenge and the next poll asks again. Reason: the server polls up to 40 times, so one hiccup must not delete the attempt.
- **2026-12-13 A person may start six bank reads a minute:** in memory, per person (`bank.read`). Reason: each start holds an entry for ten minutes and a task, even when the connection is busy.
- **2026-12-13 A CSV header has at most 200 columns and a cell at most 32 768 characters (`CsvReader.MaxColumns`, `MaxCellChars`):** the header and the ten records of the column step are checked before their cells are built; more is refused as `import.too_wide`. Reason: the page writes a select per header and keeps the records for 15 minutes, so a file of separators would run the app out of memory (IMP-2); the numbers are those of a row of a workbook (`FinanzguruReader`), which no bank export comes near.
- **2026-12-13 A restore drops the link of a transfer leg whose partner is not there:** the leg comes in as a booking without `transfer_id` (its mark stays only for a person's or a rule's own) and is counted `needs_action: transfer_unlinked`. Reason: ARCHITECTURE 13 says two legs share the id and a transfer to an account not kept has none, so a lone id is a fault (`ImportStore` repairs the same state); refusing the booking would lose a booking over a link, and keeping both is impossible when the partner is missing.
- **2026-12-13 Export format version 2 (`savings_goals`, `ai_access`):** a new kind raises the version, with an identity step 1 to 2. Reason: a build that reads only 1 then says "too new" instead of "not an export"; a file of version 1 restores as before. The switch of the AI comes back only when the person has none (a restore never changes what exists).
- **2026-12-13 Amounts of a file are read by one shape (`-?digits(.digits)?`):** not by the import parser with its grouping. Reason: the format writes the database's own text, so anything else is a damaged file, and booking and other kinds must agree (IMP-4). Columns that are not marked as money are still not checked against the currency, except the lines of a split.
- **2026-12-13 Slash dates are read day-first only:** a date that only month-first can read (`04/13/2026`) is refused, not read as month-first for that row. Reason: one file must have one reading (IMP-7); the other readings are the person's to convert.
- **2026-12-13 A number never reads "0,125" as 125:** a leading group of a number is never `0`. `ImportNumber.TryParse` is a Try method (false for blank and for text that is no number, never throws); the bounds of a rule read "1.000" as a thousand like every amount. Reason: factor 1000 without an error (IMP-8, AI-7); a form field with a wrong number must come back marked, not save 0 or crash.
- **2026-12-13 The day of an import is the person's day:** services take it from the caller's zone (`PersonDay`); a store call without one uses the installation's zone, never the server's own. Reason: a balance dated today was refused as future near midnight (IMP-11).
- **2026-12-13 An export file and a restore upload are created for the app's user only, and both leftovers are swept after an hour:** reason: the file holds all of a person's finances (IMP-13).
- **2026-12-13 Rates, percents, counts and asset facts are read by `PlainNumber`, not by the money rule:** a rate or percent takes a comma or a point as the decimal mark and has no grouping ("3,125" and "3.125" are 3.125); any other plain number follows the German rule (comma is the decimal mark, a point groups thousands only in threes: "1.250" is 1250, "1.25" is refused); text that is no number is a field error, never 0. Reason: `ImportNumber` must guess at "1.234" and for a currency with two decimals it guesses "group", so a rate of 3,125 % became 3125.
- **2026-12-13 Carry "from this period" stores the day it was chosen in `carry_from`:** like "from a date", and a later save of the same choice keeps the day. Reason: recomputing the period from today at every read made the option carry nothing, ever; a new column would have needed a migration for a day the table already has.
- **2026-12-13 A loan's form never changes its contract link:** the update keeps `contract_id` unless a contract is named (`coalesce`). Reason: the form has no field for it, so "none" meant "keep"; unlinking removed the loan's contract from the page and let a second one be made.
- **2026-12-13 A contract made from a loan ends on the lender's day, else on the plan's payoff day:** Reason: with no end it was expected, and taken off the forecast, for ever.
- **2026-12-13 The raise to "Schreiben" and the lowering are two services:** `RaiseShare` declares the step-up, `LowerShare` does not. Reason: a step-up is declared on the service (decision 10 of the move) and only the raise reaches further; one service with a mode field would ask again for the lowering too.
- **2026-12-13 A booking by hand links its transfer pairs in its own transaction:** `CreateBooking` is an `Op.Write` service, so the search for pairs that link by themselves runs inside it (`TransfersLogic.LinkAutoAsync`) after the locks of all the person's accounts, taken in the order of their ids, instead of after the commit. Reason: a service has no step after the commit, and taking the locks first keeps the order that two writers can never wait for each other with.
- **2026-12-13 The limits of sharing are read on the setting's own connection:** `ShareConfig` (instance settings) is read before the write service takes anything. Reason: the settings store opens its own connection; the trips of a sharing call are therefore one more than the framework counts until the settings are read through the request.

- **2026-12-13 M6c: the tax and analysis services are `Op.Execute` wrappers over the stores, not `Op.Read` and `Op.Write`.** Reason: the tax store and the analysis queries open their own connections (the daily runner and the job share them), so a call's transaction cannot cover them; they move when the stores take the transaction (as in M6a).
- **2026-12-13 M6c: the tax export is a file kept under the id of its answer and fetched at the one file address of the export.** Reason: the base has no answer that is a file; one address that streams and deletes a file already exists (`/settings/data/export/{id}/file`) and now also names the content type of a CSV or JSON.
- **2026-12-13 M6c: the export and the deletion of tax data declare their second factor on the service (`tax.export`, `tax.delete`), and the button of the form is the confirmation.** Reason: MOVE-1.0 decision 10; the person presses once.
- **2026-12-13 M6c: Steuern is always the third entry of Analyse's capsule; the page says "off" and leads to the switch.** Reason: the draft shows it, a link that disappears leaves a person who switched it off without the way back.
- **2026-12-13 M6c: Auswertung and Steuern declare `[Budget(Trips = 20)]` and `[Budget(Trips = 30)]` at about 150 ms.** Reason: the stores open one connection per read (the wrappers above); decision 7 allows the declaration for a heavy page.
- **2026-12-13 The start page layout is one person setting `start.layout`, checked by one function (`StartLayout.Check`) for the form, the service and a restore:** no stored layout means today's page. Reason: nothing else can be stored (OPS-03), the export carries it as any setting, and a page nobody changed does not change.
- **2026-12-13 Hints are `ReadHints` (a tool) and `DismissHint` (not a tool):** the hint chips of Start stay links without a dismiss button (PAGES). Reason: the AI may ask what needs attention, but hiding a hint is the person's own act, and a new button on the chips is a look decision for the owner.
- **2026-12-13 The depot reads that span several stores stay `Op.Execute` wrappers:** `ReadDepots`, `ReadDepot`, `ReadProposals`, `ReadPerformance`, `ReadDepotCards` and `AcceptProposals` use stores with their own connections. Reason: the depot is Logic only with Start (M7); the ledger and securities reads and every write are real `Op.Read` / `Op.Write`.
- **2026-12-13 "Kurse aktualisieren" is `Op.Execute` and a job of the registry:** it calls a price source over the network. Reason: no connection of the request may be held while another server is waited for, and the person sees live progress.
- **2026-12-13 The depot's tool door is read-only plus securities' reads:** trades, proposals, securities writes and the refresh are `[NoTool]`. Reason: a purchase is taken over by the person after looking at it, and a refresh asks a server on the internet.
- **2026-12-13 The FinTS test counts requests by PIN:** `FakeFinTsBank.RequestsOf(pin)`. Reason: a read of another test that outlives it sends its own PIN, so a count of all requests was flaky; a retry would hide it.
- 2026-12-13: The sharing isolation test lets an editor see the owner's not archived category ids on /api/shares/categories only, as ARCHITECTURE 17 says (the picker of a guest); every other id of hers stays a leak (the owner's decision).
- 2026-12-14: The same test also lets an editor and a viewer see, on the two picker routes only, the categories the shared account's bookings and lines use with their ancestors and the merchants its bookings (not a guest's) name, worked out from the tables in the test, as ARCHITECTURE 17 says; the owner's decision "Doku gilt" of 2026-12-13.
- **2026-12-13 A rule preview with a wrong field goes back to the rule form with the plain notice (`err.invalid`):** the preview page has no form of its own to show again. Reason: the page's POST runs without Load, so showing it again threw; keeping the typed input needs a page that holds the form (ORDNEN-4, not done).
- **2026-12-13 The merchant's own category rule is a rule with a category and no transfer mark:** a rule that marks transfers on a merchant is the person's rule on Regeln and the merchant dialog never reads, rewrites or deletes it. Reason: ORDNEN-1.
- **2026-12-13 A transfer pair is the nearest in days among equal scores:** weekly transfers of one amount pair once confirmed. Reason: ORDNEN-7.
- **2026-12-13 Export download is the page `ExportFilePage`:** `PageContext.File` with a stream that tells when it was read to the end; the job's file is taken (and deleted) only then. Reason: an aborted copy must leave the file for a retry (the endpoint did the same); the address is unchanged.
- **2026-12-13 Bookings uses `DayList.Selectable` and `Toolbar` chips with `TextKey`:** `FilterChips` and the plan-row CSS are gone. Reason: C-14, the base has both now; the chips now stand inside the toolbar form.
- **2026-12-13 Picture door and `GroupCard` stay (BASE-SWITCH #3, #9):** the base's `FileAnswer` has no cache policy or ETag, `FoldCard` has no continued head or attributes. Reason: a workaround would be a copy; what is missing is written in `docs/BASE-SWITCH.md`.
- **2026-12-13 `StoreRead` is `Op.Read`, the spending summary cuts per currency:** the store reads are reads for the base's tool gate (no approval, listed for a read-only token); their own connections are still counted by the request's counter. The summary keeps at most 60 groups of each currency and answers `truncated` when it left some out. Reason: review AI-2 and AI-8; no write wrapper is a `[Tool]` (a test), since the base records only `Op.Write` tool writes.
- **2026-12-14 A hand un-mark of a transfer is kept as `transfer_source = 'none'` (ORDNEN-6):** a null source was movable, so a rule with `mark_transfer` marked it again at "Erneut anwenden". Reason: a mark by hand was protected, the removal by hand must be too; the constraint now reads `is_transfer = (source is not null and source <> 'none')`.
- **2026-12-14 The owner's AI switch hides the owner's shared data from a guest's tool call (AI-3):** a token or hub call that touches a shared account whose owner has `ai.tools` off gets "not found", lists leave her rows out, writes are refused the same way; pages are never refused. Reason: the switch is the owner's consent for her data, and the guest's own switch only speaks for the guest; the owners are read once per call in `ToolReach` with the base's `SettingsStore` and the shared reads take them as a parameter.
- **2026-12-14 "Immer so zuordnen" counts once per match key, not once per case:** `TaxStore.SimilarAsync` and the index `bookings_counterparty_idx` (migration 039); the bulk page and a single case no longer ask for the count they do not show. Reason: with 10 000 rows the old statement ran past the 30 s timeout and /tax answered 500.
- **2026-12-14 The tax page's bar holds only the steps of the year (check, add by hand, choose several); export, print view and learned assignments are a row of links under the note:** the bar is the base's own ActionBar now, so a phone puts it into its pill. Reason: six ways did not fit the bar, and on a phone and a wide screen "Add by hand" and "Learned assignments" were cut off.
- **2026-12-14 The private key can be chosen as a file, read by a small page script into the text box (no multipart):** `BankProfileKey.js` fills the `privateKey` field, so the post, the step-up resume and the checks (PEM, 16 000 characters) stay exactly as for pasted text, and a file bigger than 32 KiB is refused in the browser. Reason: the base `Form` cannot send `multipart/form-data` and a file would not survive the step-up resume; without script the text box remains.

## A failed bank read logs the database's message and SqlState (SEC-06)

For an `NpgsqlException` or `PostgresException` the log of a failed bank read also holds its `Message` and `SqlState`, because without them a database fault could not be told from another; they hold no row data, and the command text, its parameters, `Detail` and the inner exception are never logged. Every other exception stays type-only (`FailureLog`).

## The kind of a FinTS account is the bank's Kontoart

The kind comes from the *Kontoart* of HIUPD (10-29 savings, 40-49 loan, 50-59 credit card, 70-99 other, 1-9 or none current) because reading the product name for it was guessed and put every savings account under "Girokonto".

## /accounts offers "Bank verbinden" next to "Konto"

The action bar of Konten gets a tonal "Bank verbinden" (and "Per FinTS" when it is on) by the rule of Einstellungen > Bankverbindungen, because a person looking for a way to add accounts through the bank found only the manual form behind the round "+", and a bar button needs no extra page between.

## Bank connections ask for no confirmation (owner, 2026-12-14)

Starting or renewing a bank connection (`bank.connect`) no longer asks the person for the password again, because the owner said "bitte Bestätigungen weg, die sind so unnötig" and the bank itself signs the person in before it shares anything; storing a key or a PIN (`bank.key`) still asks, until the owner has answered whether that goes too.

## The bank's sign-in fields are typed in the app, as FullWorth did

A bank whose provider entry lists `auth_methods` with credential fields gets its own sign-in page before the connection starts (the fields go to `POST /auth` once, validated against the provider's schema, never stored, logged or echoed), because DKB and C24 ended in an error at the provider without them and no callback came back; C24's fields have texts of their own in a small table, the provider's words stay for every other bank.

## The bank list filters as you type

The connect page asks the server again while the person types (a small page script, no build) and swaps the box of results, because the list is long and shown in part, so only the server can search all of it; without script the "Anzeigen" button still does the same by a reload.

## Settings pages are settings areas of the base

Bank connections, import, sharing, taxes and data are places with a settings group "Finanzen" (decision 422), so the side menu under /settings lists them and /settings is `SettingsAreas`; categories, rules and merchants stay under Buchungen.

## One refresh per group on Konten: one read job per connection, one page for all

"Alle aktualisieren" posts the group's connection ids to `/settings/banks/refresh`, which starts a read for each (the same `StartBankRead`, so the connection lock still keeps one bank from being read twice at once) and leads to `/settings/banks/reads`, one card per read; this was simpler than one sequential job, and the "back" address travels with it.

## The sub line of an account has no "refreshed" time

The row on Konten drops "aktualisiert vor ..." and shows the last digits only once, because the line wrapped on a phone; when a bank was read is on Einstellungen > Bankverbindungen.

## A connect left at the bank is removed when its sign-in has run out

An Enable Banking `connecting` row older than the state's life (15 minutes) with no bank account and no usable state is deleted by the hourly `bank_callbacks` job and audited as `bank.connect_expired`; the lists already hide `connecting` rows, a fresh one stays so the callback works.

## FinTS: the bank's kind is taken over once, only for an account the bank link made

On a read, an account of source `fints` that still has kind `current` gets the Kontoart the bank reports (audit `account.kind_from_bank`); the person cannot edit the kind of such an account (`AccountStore.UpdateAsync` writes it for manual accounts only), so no extra flag is needed. While a stored account has no Kontoart the dialog sends UPD version 0 so the bank sends the accounts again; unconfirmed against a real bank.
- **Finanzen may be framed by the linked hub only** (`Embeddable = true`): JulOS shows it as a desktop window like Todo; the share page that hands access out stays `NeverFramed`. (2026-12-14)
- **A savings rate below −100 % is not shown** (Start leaves it out, Analysis shows "–"): spending more than twice the income, as before the salary in a month, gives numbers like -5860 % that say nothing (the owner's screenshot, 2026-12-14). (2026-12-14)
- **"Add" on a contract proposal stays in the list; an existing item opens without focus** (the owner, 2026-12-14: he wants to check and press OK, not land in an edit form with the keyboard open). The name field takes the focus only on a new contract, budget or goal. (2026-12-14)
- **Buchungen: the future scrolls up instead of folding** (owner's wish, 2026-12-14: "die kommenden Buchungen sollen wie in Finanzguru einfach nach oben scrollend sein"). This replaces the owner's order of 2026-12-11 ("future folded"). The future days are day cards above today; the page script scrolls to `#today` before the first paint, only for a fresh visit without fragment or cursor (back/forward and reload keep the browser's own place). (2026-12-14)
- **The forecast includes the past behaviour** (2026-12-14): the line is contracts + budgets + behaviour; behaviour is the median daily rate of the unexplained spending and income (not linked to a contract, not in a budget's scope, no transfer, no row above the 95th percentile), from 3 blocks of 30 days or the last 6 calendar months, whichever strays less; the band is the 25th to 75th percentile of the blocks, widening with the square root of the months (`ForecastMath`). It replaces the "upper edge" band on the page; `fixed` stays in the answer. Start and the hints keep the old forecast without behaviour. (2026-12-14)
- **Accounts have more ids than the IBAN** (2026-12-15, migration 041): table `account_ids` (account, kind, token, last 4; primary key account + token, so two accounts can share an id and the import sees it as not unique and leaves the choice to the person; the brief said unique per person and token, which would have made that case impossible). Tokens are the `IbanToken` HMAC of a prefixed text (`email:`, `acct:` + bank code + number without leading zeros, `num:`, `other:`; an IBAN has none; a German IBAN also gives `acct:`). Enable Banking: the details of the account are asked once per bank account (`bank_accounts.ids_read_at`), also for accounts linked before; FinTS: written at every read (idempotent). The import takes a file's reference only when exactly one account carries it (whole reference first, then the number alone: the last ten digits as account or depot number); a name that fits (words, case ignored) is only a suggestion, marked, and posting the account step confirms it.
- **A Finanzguru row is matched to the bank's booking within a window of days** (the owner's dry run, 2026-12-15: 4639 rows "new", 6 "probably the same", although the bank had delivered the last 90 days): after the exact pass, the rows still new are compared with the bookings no key and no exact match took (and that are not Finanzguru's own) of equal amount and currency whose day is from 3 days before to 10 days after the row's day; one row alone with one booking alone and a similar name is the same or enriches, every other row with a booking in the window is probably the same (`ambiguous`, or `near_day` when the pair is alone but the names are not alike), so a doubtful row is never imported unless kept. (2026-12-15)
