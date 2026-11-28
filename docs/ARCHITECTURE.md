# Architecture

Status: **accepted by the orchestrator after read-through (2026-11-27); its 15 corrections and the answers to the open points are worked in.** The owner is not asked to approve it. Nothing in here is built. The repository is public (MIT), so everything here is written as if anyone reads it. The input is [SCOPE.md](SCOPE.md) and [INVENTORY.md](INVENTORY.md). A reference like *(inv. data 2.3)* points to the inventory section a decision comes from. **[unconfirmed]** marks a fact read from FullWorth's code and not yet proven against the provider; each one is confirmed in the milestone that uses it.

## 0. In one page

- **One owner per row.** Every table that holds money data has a `user_id` that references `users` with `on delete cascade` (AUTH-12). Composite foreign keys keep a row from pointing at somebody else's row (section 1). Sharing comes in milestone 8, after DATA-03 and SEC-03 are changed in the base (section 7).
- **One way in.** Files and, from milestone 2, the banks all produce *candidates*. One ingest step turns them into bookings and balances: it recognises each booking by its key, compares, shows a dry run when a person started it, and writes in one transaction under a lock per account (section 3). FullWorth had four import flows and three ways to connect a bank (inv. pages 5); Finanzen has one of each.
- **Money is exact and a pair.** An amount is an unscaled `numeric` beside its currency code. `Money` refuses more digits than the currency's ISO 4217 minor unit and never rounds (section 2). A conversion is computed when it is read, with the rate of the day, and says when it could not convert. Nothing is ever stored converted.
- **Balances are measured, not kept up to date.** A balance is an append-only snapshot with its source, type and date. The current balance is chosen by one rule in one place (section 4).
- **Owner fields beat synced fields.** A sync never changes what a person set: the name, hidden, counted in the net worth, the category, the note, a link (inv. data 3.3).
- **No data from FullWorth.** Finanzen starts empty (SCOPE). FullWorth is a **reference for rules and quirks**, not a source of data. Code that holds a hard-won rule is ported deliberately, with its tests, not rewritten from memory (section 11).
- **Background work runs in the app**: one runner of its own, like Caddy's `DdnsRunner`, with its state in the database (section 6.3). The base gets background jobs once Caddy and Finanzen both use them (base rule: built in a real app first).
- **What changes something important is audited** (CONTRACT §5, section 8).

## 1. The data in plain SQL

The people come from the base (`users`). The names are English and final; FullWorth's double vocabulary (`Finance*` against `FullWorth*`, inv. data P3) is not repeated. Ids are UUID version 7 (`Ids.New()`), and time comes from `TimeProvider` (CODE-05). A *day* is a `date`, and a moment is a `timestamptz`. A currency column is always `char(3) not null check (… ~ '^[A-Z]{3}$')`, written below as `currency_code`.

**The ownership pattern.** Every table that belongs to a person has `user_id uuid not null references users (id) on delete cascade`. Every table that points at an account or a booking points with the owner: `(account_id, user_id) references accounts (id, user_id)`. So no row can name another person's account, group, booking or source, even by a guessed id. `accounts` and `bookings` carry `unique (id, user_id)` for that purpose.

### 1.1 Milestone 1

```sql
-- 001_accounts.sql
create table account_groups (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, sort int not null default 0, is_default boolean not null default false,
  unique (id, user_id)
);
create unique index account_groups_one_default on account_groups (user_id) where is_default;

create table accounts (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  group_id      uuid,
  kind          text not null check (kind in ('current','savings','credit_card','wallet','cash','depot','loan','other')),
  name          text not null,                 -- the person's name for it; a sync never changes it
  institution   text not null default '',
  currency      currency_code,                 -- declared currency; balances carry their own (P0-2)
  iban_token    bytea,                         -- HMAC-SHA256 of the normalised IBAN (section 1.3), never the IBAN
  iban_last4    text,
  source        text not null check (source in ('manual','file','enable_banking','fints')),
  is_active     boolean not null default true, -- owner field
  in_net_worth  boolean not null default true, -- owner field
  counts_as_id  uuid,                          -- "this is the same money as": counting only, moves nothing (O-4/O-5)
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  foreign key (group_id, user_id)     references account_groups (id, user_id) on delete set null (group_id),
  foreign key (counts_as_id, user_id) references accounts (id, user_id)       on delete set null (counts_as_id)
);
create index accounts_user_idx on accounts (user_id);

-- 002_balances.sql: append-only; the current balance is chosen, not stored
create table balances (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  amount numeric not null, currency currency_code,
  type   text not null,          -- ISO 20022 codes as the bank sends them: CLBD, ITBD, CLAV, ITAV, XPCD, … ; 'entered' for a person's figure
  source text not null check (source in ('manual','file','enable_banking','fints')),
  as_of  date not null,          -- the day the figure is true for; a future day is refused
  note   text not null default '',
  captured_at timestamptz not null,
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index balances_account_idx on balances (account_id, currency, as_of desc, captured_at desc);

-- 003_bookings.sql
create table bookings (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  account_id    uuid not null,
  key           text not null,     -- identity (section 3.2)
  status        text not null check (status in ('booked','pending')),
  booking_day   date,              -- may be missing; never replaced by the time of an import or sync (O-1)
  value_day     date,
  amount        numeric not null,  -- signed, in the original currency; never overwritten by a conversion
  currency      currency_code,
  counterparty  text not null default '',
  counterparty_norm text not null default '', -- upper case, non-alphanumerics as one space (inv. data 2.6)
  counter_iban_token bytea,
  purpose       text not null default '',
  mcc           text,
  note          text not null default '',      -- owner field
  is_ignored    boolean not null default false, -- owner field
  transfer_id   uuid,                          -- the two legs of a transfer between own accounts share it
  refund_of_id  uuid,
  raw           bytea,                         -- the source row, encrypted (section 1.3); for later repair, never sent to a browser
  first_seen_at timestamptz not null,
  updated_at    timestamptz not null,
  day           date generated always as (coalesce(booking_day, value_day)) stored,
  unique (account_id, key), unique (id, user_id),
  foreign key (account_id, user_id)   references accounts (id, user_id) on delete cascade,
  foreign key (refund_of_id, user_id) references bookings (id, user_id) on delete set null (refund_of_id)
);
create index bookings_timeline_idx on bookings (user_id, day desc nulls last, id desc);

-- split lines: when a booking has lines, reports read only the lines, never the booking and its lines (inv. data 2.4)
create table booking_lines (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  booking_id uuid not null,
  amount numeric not null, note text not null default '', sort int not null default 0,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);

-- 004_imports.sql: every run is kept; what it made can be taken back
create table import_runs (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid,
  format text not null check (format in ('csv','xlsx','mt940','camt','finanzguru')),
  file_name text not null, file_sha256 bytea not null,
  plan bytea,                    -- the candidates and the plan between dry run and apply, encrypted; cleared on apply and after 24 h
  plan_digest bytea,             -- sha256 of the plan; apply refuses a digest that is not the current one
  state text not null check (state in ('previewed','applied','rolled_back','failed','expired')),
  counts jsonb not null,         -- new, enriched, same, probably_same, refused (with reason codes)
  created_at timestamptz not null, applied_at timestamptz,
  foreign key (account_id, user_id) references accounts (id, user_id) on delete set null (account_id)
);
create table import_effects (    -- what a run created or changed: the rollback reads this, nothing else
  run_id uuid not null references import_runs (id) on delete cascade,
  user_id uuid not null references users (id) on delete cascade,
  booking_id uuid not null, effect text not null check (effect in ('created','enriched')), before jsonb,
  primary key (run_id, booking_id)
);
create table import_sources (    -- "this account in the file is that account here", remembered per person
  user_id uuid not null references users (id) on delete cascade,
  format text not null, source_key text not null, account_id uuid not null,
  primary key (user_id, format, source_key),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);

-- 005_audit.sql (section 8)
create table app_audit (
  id uuid primary key, user_id uuid references users (id) on delete set null,
  at timestamptz not null, action text not null, subject uuid, detail jsonb not null default '{}'  -- never a secret, never an amount
);
```

`currency_code` is written out in each script (`char(3) not null check (currency ~ '^[A-Z]{3}$')`), since a domain would be one more object to migrate. The scripts are numbered from 001, as every set of the base is: the example's `001_items.sql` was replaced in slice 1b, before any installation existed, so the numbers this section first had (002–006) moved down by one.

Slice 1c added `006_import_balances.sql`: a balance that an import anchored names its run (`balances.import_run_id`, with the owner through `(import_run_id, user_id) references import_runs (id, user_id)`, for which `import_runs` got `unique (id, user_id)`), so the rollback takes it back too. `import_effects` holds bookings only, and a balance is not one.

Slice 1d added `007_import_files.sql`: `import_runs.upload_id` (the runs of one file, one per account it names, section 5), `import_runs.made_account` (the apply made the account, so the rollback deletes it again when nothing is left on it) and `import_sources.layout` (the column roles of a CSV layout, remembered with its account).

Milestone 1 has **no exchange rates**. Totals across currencies come with wealth (milestone 5), and the rate fetch is an outbound call, which belongs with the background runner (section 6.3). Categories, rules, merchants and collections (milestone 3), contracts and budgets (4), assets, depot, loans and rates (5), notices (7) and shares (8) each get their scripts in their milestone, designed in this file before they are built. Their shapes follow the inventory (inv. data 1.4–1.6). One thing is fixed already: **a depot position is derived from a ledger of trades and never stored**. A FinTS depot report becomes a *position snapshot* of its own, in a table of its own, instead of FullWorth's `fints_snapshot` trades with a rest rule (inv. data, open question 3).

### 1.2 Bank connections (milestone 2)

```sql
create table bank_profiles (       -- a person's own Enable Banking application (owner, 2026-11-27)
  user_id uuid primary key references users (id) on delete cascade,
  app_id text not null, private_key bytea not null,       -- encrypted, bound to user_id (section 1.3)
  environment text not null check (environment in ('sandbox','production')),
  created_at timestamptz not null, updated_at timestamptz not null
);
create table bank_connections (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  provider text not null check (provider in ('enable_banking','fints')),
  state text not null check (state in ('connecting','active','tan_needed','consent_ended','failing','removed')),
  secret bytea,                    -- encrypted, bound to this connection's id: EB session_id; FinTS login, PIN, system id, parked TAN state
  valid_until timestamptz,         -- end of the consent
  next_run_at timestamptz, rest_until timestamptz, failures int not null default 0, error_code text,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id)
);
create table bank_callbacks (      -- the state of one connect attempt (section 6.1)
  state_hash bytea primary key, user_id uuid not null references users (id) on delete cascade,
  connection_id uuid not null, expires_at timestamptz not null, used_at timestamptz,
  foreign key (connection_id, user_id) references bank_connections (id, user_id) on delete cascade
);
```

### 1.3 Secrets at rest

- **What is encrypted** with `SecretBox`:
  - the Enable Banking private key;
  - the Enable Banking `session_id`, which is a bearer that can read the accounts;
  - the FinTS login, PIN, system id and parked TAN state;
  - `bookings.raw`;
  - `import_runs.plan`.
- **Each ciphertext is bound to its row**: the associated data names the table, the column and the row's id (the connection id, the booking id), not only the owner. So a ciphertext copied into another row does not open there. The base's `SecretBox` takes one id as associated data, so `RowSecret` (slice 1c) gives it the first 16 bytes of SHA-256 over `table.column:<row id>`.
- **The IBAN token** is an HMAC-SHA256 with a key derived from the server key by HKDF (`info = "finance/iban"`). Both are primitives of .NET (CODE-03).
- **`secret.key` lies in the volume `data`, the database in the volume `db`** (base 0.4.3). A backup of both together is a secret: whoever has both can read the encrypted columns.
- **Changing the private key or the FinTS PIN needs the current password**, as a password change does (AUTH-10).
- **No secret is ever in an answer, a log or the audit.** A test checks the answers of the bank endpoints for it (section 9).

## 2. Money in code

| Piece | What | Taken from |
|---|---|---|
| `Money(decimal Amount, string Currency)` | the pair. More digits than the currency's minor unit (ISO 4217: EUR 2, JPY 0, KWD 3 …) are **refused, never rounded**. Two currencies never add up to one sum | new |
| `ImportNumber.Parse(text, ThreeDigitTail)` | separators decide, never a culture. Both present: the last one is the decimal mark. One repeated: grouping. One with exactly three digits after it: the caller decides (money = grouping, price and quantity = decimal). A trailing minus is a debit. Malformed text fails and names the text | FullWorth `Validation/ImportNumber.cs`, with its tests |
| `ImportDate.Parse(text)` | `dd.MM.yyyy`, `yyyy-MM-dd`, invariant; no two-digit years (FullWorth read none, and they need a century rule); the Finanzguru reader uses it too (in FullWorth it still used a culture, inv. bank 6) | FullWorth `ImportDate` |
| `Fx.Convert` (milestone 5) | `Converted(amount, rate, fixingDay)` or `Missing(currency)`. Cross rates through EUR give the **older** fixing day. Up to 14 days back; older than 4 days counts as *stale* | FullWorth `FxSnapshot` (inv. data 2.1) |
| `Sum` (milestone 5) | a total of converted parts is `Complete` or `Incomplete(missing currencies)`. A day that cannot be converted is **unknown**, never a smaller total (P1-12) | new, after P2 "subtotals" |

**Each money rule of SCOPE.md has a test, and so does every rule of inv. data 3.2 that a milestone touches.** In milestone 1 those are P0-1, P0-2, P0-4, P1-6, P1-11, O-1 and the P2 currency items. The tests are named after the rule, for example `More_digits_than_the_currency_has_are_refused_and_never_rounded`. What is only shown, such as the meaning of a balance written beside it, has no test (TEST-01).

## 3. How a booking comes in

### 3.1 One path for every source

```
source (file reader | from milestone 2: Enable Banking, FinTS)
   -> candidates: account reference, key material, day(s), Money, counterparty, purpose, status, raw
   -> Ingest.Plan(person, account, candidates)   pure: compares with what is stored, nothing written
        new | same | enriches | probably same (shown unselected) | refused (reason code)
   -> started by a person?  store the plan encrypted in import_runs (24 h), show it (dry run), wait for "apply"
   -> Ingest.Apply(plan, digest)                 one transaction under pg_advisory_xact_lock(account):
        the digest must be the current one (re-planned if the account changed meanwhile);
        bookings, lines, balances, import_effects, audit
```

- **One writer per account at a time.** An import and a sync of the same account take the same advisory lock, as Caddy has one apply at a time. Apply plans again inside the lock. If the result differs from the plan the person saw, it refuses and shows the new plan.
- **A file import is always a dry run first**, and it can be repeated: a second run of the same file changes nothing (`same`), and a newer, overlapping file only adds what is new.
- **A bank sync (milestone 2) applies without asking**, because nothing a person set can be lost: owner fields are never in the `update` (section 0).
- **A rollback** reads `import_effects`. It deletes what the run created and puts back what it enriched, unless a person changed that booking since; then that booking is kept and named.

### 3.2 Identity: the key

Milestone 1 has the keys of files and of manual bookings. The bank keys come with milestone 2 and are listed here so that the shape is fixed once.

| Source | Key | Note |
|---|---|---|
| Finanzguru | `finanzguru:<Buchungs-ID>` | |
| CSV, MT940, CAMT | `file:<sha256(account, day, amount, currency, counterparty, purpose)>#<n>` | `n` counts identical rows **of the same day**, so two real equal payments are two bookings. An overlapping newer file reaches the same `n` when it holds the whole day, and a day cut off at a file's edge is marked as such (rows on a file's first and last day go to "probably same", not "new") |
| By hand | `manual:<id>` | only on manual accounts |
| Enable Banking with `entry_reference` (milestone 2) | `er:<entry_reference>` | the bank's `transaction_id` is never an identity (inv. data 3.3) [unconfirmed] |
| Enable Banking without (milestone 2) | `fp:<sha256(account, booking day, amount, currency, counterparty)>` | without status and purpose, which banks change between pending and booked (FullWorth had both inside); re-keyed to `er:` when the reference appears later |
| FinTS (milestone 2) | `fints:<sha256 of the exact material>` | the material is fixed once and pinned by a test: in FullWorth a changed newline made history double (inv. bank 5) |

**The same payment from two sources.** A Finanzguru export read onto an account that a bank also fills is matched by its meaning: the same day, amount, currency and counterparty. **Only a one-to-one match enriches** the existing booking (category, transfer, split). When two rows on either side could match, all of them become "probably same", shown unselected, and nothing is enriched automatically (inv. data 2.7).

**Pending and booked** (milestone 2, O-2, inv. data 2.3):
1. On a *complete* sync, pending rows the bank no longer reports disappear. Rows with something a person added are kept and marked.
2. When a bank keeps reporting a pending row after it booked, the pair is matched by the same amount to the cent and the same currency, the booking 0 to 10 days after the pending one (never before), and the same first word (at least three letters) of the counterparty. The replaced key is remembered, so it does not come back.

Both rules are ported as pure functions, with FullWorth's tests (`PendingSupersession`).

**A booking id stays valid for other apps.** Another app (Belege) keeps a booking's id as a link, so an id never silently disappears:
- Enrichment keeps the existing booking and its id. There is no merge of bookings.
- When a booking is replaced, the old id is written to `booking_successors (user_id, old_id, new_id, at)`. That happens when a pending row is replaced by its booked row, or when a key upgrade has to make a new row.
- A rollback or a delete writes `new_id = null`.
- The capability's lookup by id answers the booking, or `replaced_by: <id>`, or `gone`. It never returns an empty 404 for an id that once existed.

The table comes with milestone 2, together with the pending pairing.

### 3.3 What slice 1c decided

Built in `src/Finance/Imports/` (`Candidate`, the pure `Ingest`, `ImportStore`, `ImportEndpoints`). What this section did not say and the build had to decide:

- **The file key material** is the Finanzen account id, the day (`booking_day`, else `value_day`, else empty), the amount without trailing zeros, the currency, the counterparty normalised (inv. data 2.6) and the purpose with every run of white space as one space, one per line, then SHA-256. A test pins one key computed outside .NET.
- **The edge rule** compares a new row of a CSV, MT940 or CAMT file on its first or last day with the stored bookings of the same meaning that no key of the file already claimed. A Finanzguru row is compared the same way on any day, by the one-to-one rule.
- **Enriching** adds split lines to a booking that has none. A one-to-one match with nothing to add is `same`. A probably-same row the person chooses becomes a new booking with its own key, so the next run of the file finds it as `same`.
- **The balance check** (section 4): the reader hands the rows oldest first, and a reported balance is the one after its row. The newest becomes an anchor (type `CLBD`, source `file`) only when there are at least two and each is the one before plus the rows between, in its currency, **and every one of those rows is written** (a refused row is not in the account: `balance_mismatch`), and no figure lies after today (`balance_future`). A single figure has nothing to be checked against and is not believed.
- **The digest** is SHA-256 of the plan as JSON: keys, outcomes, reason codes and the ids of the matched bookings, no amount and no text, so it changes exactly when an outcome does. A refused apply answers `409 import.changed` with the new plan, which is stored on the run, so the person can apply that one: the answer is the new dry run of the whole upload with the first pages of its lists, like an upload's, never a list of all rows.
- **The lock** is `pg_advisory_xact_lock(hashtextextended('account:' || account_id, 0))` (`AccountLock`); an import, a booking by hand (add and delete) and, in milestone 2, a sync take the same one.
- **The rollback** keeps every booking of the run a person changed since, the created ones too: a note would go with a deleted booking. "Changed since" is `updated_at` differing from the run's `applied_at`; the apply writes both with one moment.
- **Expiry** sets `expired` and clears the plan and digest. It runs per person (DATA-03) at the start of every plan and every apply, so a plan older than 24 hours can never be applied, whether the background runner has run or not. A read (the list of runs, the pages of a dry run) writes nothing: it treats such a plan as expired by its age. For the same reason `GET /api/groups` makes no default group; a write that needs one (an account, a group, an import that makes an account) makes it.
- **The stored plan** is sealed in pieces: its head (everything but the candidates and the plan's rows, with the number of candidates), then, for every 5 000 candidates, a piece of them and the piece of the plan's rows that belong to them, each bound to its kind and place (`plan.h`, `plan.c0`, `plan.r0`, ...). An apply and a new mapping open the head and the candidates only (they plan again); the lists of a dry run are made piece by piece. A file of 100 000 rows never needs more than the candidates in memory at once (`dev/measure.sh` measures the peak).

## 4. Balances

- **Which balance is current:** per (account, currency) the latest `as_of`, then the latest `captured_at`, then the type order `ITAV > CLAV > CLBD > ITBD > XPCD > entered > others`. Types are kept as the bank sends them (ISO 20022 codes). FullWorth's order used names (`interimAvailable` …) that Enable Banking may not send (inv. bank 8). **Before milestone 2 this is checked once against FullWorth's real data, with the owner's yes.** The headline currency of an account is its declared one, otherwise the largest holding (P1-6).
- **What the figure means** (available, booked, expected, entered) is derived from the type in one place and shown beside it.
- **History:** the latest booked balance is the anchor, and the history walks back through booked rows in the same currency. A measured balance of a past day is kept, and the walk re-anchors on it (P2 "history rewriting").
- **The Finanzguru "balance check"** (inv. data, open question 4) is one thing:
  - The export's `Kontostand` becomes an anchor (`source = 'file'`) **only if it recomputes** from the bookings (previous balance + amount).
  - Otherwise the account has no figure yet and says so, instead of showing a wrong one.
  - Linking a Finanzguru account to a bank account is an explicit step a person chooses, with a dry run. It is not done automatically by three heuristics.
- **A statement (MT940, CAMT) is one thing too** (slice 1d): its opening balance is the first figure, before its first row, and its closing balance the figure after its last row, so the closing balance becomes an anchor only if **opening + the sum of its rows = closing to the cent**. It is the same check as the `Kontostand` above (`Ingest.Plan`, `SourceRows.Opening`). Several statements of one account in a file chain: each closing + the rows of the next statement = its closing, so a gap between two statements anchors nothing. A closing balance without an opening (a CAMT without `OPBD` or `PRCD`) has nothing to be checked against and is not believed. Only `CLBD` closes (as in FullWorth); the opening is `OPBD`, else `PRCD`.
- **An account without any balance** is not incomplete. It has no figure yet and offers "Kontostand eintragen" (P0-4: an import must never need a hidden manual step).

## 5. Files

Every upload has its own body limit (`.WithMaxBody`, 20 MB; SEC-04). The file is read in memory and never stored; only its sha256 and the plan are kept (section 3.1).

| Format | Reader | Hardening |
|---|---|---|
| CSV | own; UTF-8, and **cp1252 when the bytes are not valid UTF-8** (German bank files; `CodePagesEncodingProvider` comes with .NET). The column layout of a bank is remembered per person (`import_sources`) | at most 100 000 rows |
| XLSX (Finanzguru) | own: `System.IO.Compression` + `System.Xml`, no package (CODE-02); first sheet only. Headers by name (`Buchungstag`, `Betrag`, `Währung`, `Buchungs-ID`, `Referenzkonto`, `Analyse-Hauptkategorie`, `Analyse-Umbuchung`, `Split-Typ`, `Referenz-Original-ID`, `Kontostand` …). Splits become `booking_lines` and must add up to the original (inv. data 2.7) | ZIP limits: at most 64 entries, 100 MB unpacked, a ratio of 100:1 per entry; `DtdProcessing.Prohibit`, no resolver; at most 100 000 rows |
| MT940, CAMT.053 | ported from FullWorth. `1.234` in MT940/CAMT is a decimal number (`ThreeDigitTail.Decimal`) | CAMT: `DtdProcessing.Prohibit`, no resolver |
| PDF statements | **not in milestone 1.** They are bank-specific readers. When they come, they read words with positions (`pdftotext -bbox-layout`, as FullWorth does, inv. bank 9.2; not `-layout`). The figures are recomputed and not believed, and if they do not reconcile to the cent, nothing is preselected | when built: a 60 s timeout, at most 30 pages, `poppler-utils` in the image |

### 5.1 What slice 1d decided

Built in `src/Finance/Imports/Readers/` (`ImportFile`, `CsvReader`, `Mt940Reader`, `CamtReader`, `FinanzguruReader`) and the upload in `ImportEndpoints`. What this section did not say and the build had to decide:

- **One file, several accounts.** A reader hands over a `SourceRows` per account the file names (Finanzguru's `Referenzkonto` or `Name Referenzkonto`, a statement's `:25:` or `Acct`). Every account is a run of its own under its own lock (section 3.1), and the runs of one upload share `upload_id`. The upload answers the dry run of all of them; `PUT /api/imports/{upload}/accounts` maps them anew and plans every open run again; apply and rollback stay per run.
- **Which account.** What the person names in the upload (a CSV always, a statement of one account may), else what was remembered for that source (`import_sources`), else **a new account, made by the apply**: its id is chosen at the dry run, so the plan and its file keys are the ones the apply computes. It is a `file` account, kind `current`, in the default group, named as the file names it (`Name Referenzkonto`, or "…" and the last four characters of the reference). An apply that would write nothing makes no account. The rollback deletes the account its run made once nothing is left on it. The account a run ended on is remembered at the apply, a CSV's roles with it.
- **The source key** is the IBAN token of section 1.3 (`IbanToken`): HMAC-SHA256 over the reference without spaces, in capitals, with a key HKDF derives from the server key; the first 32 hex digits are kept. No IBAN and no plain hash of one stands in `import_sources`. A CSV's key is the hash of its header cells (its layout). The name of the uploaded file is kept in the clear, so it is stored without a directory and with anything that looks like an IBAN or an account number (ten digits in a row) replaced by "…".
- **The format is told by the content**, never by the name: a ZIP is Finanzguru's export, markup is CAMT (the reader checks the `camt.05` namespace), a line starting with `:20:` or `:61:` is MT940, the rest is CSV.
- **Text** is UTF-8 when it is valid UTF-8, else Windows-1252 (CSV and MT940; the two cannot be confused, since a cp1252 umlaut is a byte UTF-8 never allows alone). CAMT is read from its bytes and its own declaration.
- **Numbers.** CSV: `Grouping` (money as a bank writes it). MT940 and CAMT: `Decimal`. Finanzguru: a text cell `Grouping`, but a **number cell `Decimal`**, because OOXML stores numbers invariant: FullWorth read both as `Grouping`, so a number cell `1.234` would have been 1234. MT940 writes a round amount as `100,`; the empty decimals are read as zero.
- **Days.** CSV and Finanzguru through `ImportDate` (Finanzguru also as an Excel serial). MT940's `YYMMDD` has no century and is read as 20YY; its entry date `MMDD` takes the year of the value date, or the one before or after when they are more than six months apart (FullWorth's rule). CAMT `Dt` or `DtTm` through `ImportDate`.
- **A row the reader cannot read is refused with a reason**, never guessed and never dropped: `amount_unreadable`, `amount_too_precise`, `currency_missing` (the column is there, the cell is empty; without the column a CSV is in the account's currency), `currency_unknown`, `date_missing`, `date_unreadable`, `columns_mismatch` (a CSV row with more cells than its header), `line_unreadable` (an MT940 `:61:`, which FullWorth skipped), `no_account`, `split_type_unknown`, `split_no_original`, `split_no_parts`, `amount_too_large`. A refused row keeps its line and its text (cut at 300 characters) for the dry run and counts as refused (`Plan.Unreadable`). A file that cannot be read as a whole is refused with a code: `import.empty`, `import.too_many_rows`, `import.too_many_accounts` (more than 20 accounts in one file), `import.format_unknown`, `import.xml_refused`, `import.xlsx_invalid`, `import.zip_refused`, `import.columns_missing`, `import.columns_duplicate`.
- **Finanzguru splits** (inv. data 2.7): the parts become the lines of their original (the category as the line's note until categories exist), never bookings; a part without its original, or of another account or currency, is refused, and so is an original without parts or with a refused part, since its lines would be incomplete. A row dated after today keeps no `Kontostand`: the account does not have that balance yet. A row that names no account is shown with the first account of the file. The first sheet is the first `xl/worksheets/*.xml` by name (`sheet1.xml`), as in FullWorth.
- **Hardening.** The end record of the ZIP is read before `ZipArchive` reads the directory: the count of entries, the size of the directory (a few kilobytes at most) and that it ends where the end record starts (ZIP64 is refused); every part is unpacked through a cap of the size it declares, which is what the 100 MB and 100:1 limits checked. Every XML is streamed by `XmlReader` (a sheet cell by cell, a CAMT entry at a time) with `DtdProcessing.Prohibit` and no resolver; the cells of a row beyond the header's last column are dropped, and the cells per row, the shared strings, their characters together and the characters of one cell are limited. A CSV is counted while it is split and stops past 100 000 rows. A number has at most 28 significant digits and an amount stays below 10^15; a figure of a balance a year or more ahead of today, and an MT940 year more than one year ahead, are refused. The text of a row (counterparty, purpose, a split line's note) is cut to the API's limits (200, 500, 2 000) and loses its control characters. The upload is read in memory (the form would otherwise buffer a large file to a temporary file) and limited to 20 MB plus 64 KB for the form.
- **A CSV takes two requests**: without roles the answer is the column step (encoding, separator, headers, the roles proposed from the header names or remembered for the layout, the first ten rows, the remembered account); with roles and an account it is the dry run.
- **The lists of a dry run** (coming, probably the same, refused) come page by page from `GET /api/imports/{upload}/rows`. The cursor is the place of the last row (rank, run, row) and the digest of the plans it was cut from; the next page starts after that place, and a cursor of another digest is refused (`409 import.cursor_stale`). The lists are kept in memory for a minute (three uploads at most, `DryRunLists`), valid for a digest: a page after the first does not open the plans again, and after the minute the lists are made again from the stored plan, piece by piece.

## 6. Bank connections (milestone 2; outline, details before the milestone)

### 6.1 Connecting: the callback

Enable Banking sends the browser back from another site, so the session cookie (`SameSite=Strict`, AUTH-02) does not arrive, and a GET may change nothing (SEC-04).

1. "Connect" (POST, with the session) creates a `bank_connections` row (`connecting`) and a state: 256 random bits, used once, bound to the person and the connection, **stored only as its hash**, valid for 15 minutes.
2. The bank sends the browser to the **callback page**. The page changes nothing. It is a static page of the app that reads `code` and `state` from the address.
3. That page POSTs `code` and `state` to `/api/bank/connect/finish` with the session, which arrives now that the browser is on the app's own site. The server checks the state (hash, person, not used, not expired), marks it used, fetches the session from Enable Banking, and stores it encrypted.
4. **The redirect address is a setting** (OPS-03) and is never taken from the Host header. It must be registered in the person's Enable Banking application. An empty bank list explains why (O-8).

This needs no exception to AUTH-02, unlike Caddy's gate cookie (Caddy `docs/DECISIONS.md`): the app's own page carries the session.

### 6.2 The providers

**Enable Banking** is a client of its own: a JWT signed RS256 with .NET's `RSA` (CODE-03), one application per person (owner, 2026-11-27), its private key in `bank_profiles`. The client's behaviour is taken over with its numbers, **all [unconfirmed]** until the sandbox shows them (inv. bank 3, 7):
- calls one after another, at least 1 000 ms apart;
- a 429 is never retried, and the connection rests for 360 min;
- a 408 or 5xx is retried at most twice, waiting up to 30 s;
- the first read uses `strategy=longest`, later reads go 7 days back, at most 250 pages per account;
- a consent lasts up to 365 days, or 90 when the bank names none.

**FinTS (the depot)** reuses FullWorth's own code, with a `TimeProvider` instead of `DateTime.Now` (CODE-05). The login, PIN, system id and parked TAN state are kept in `bank_connections.secret`. History is at most 90 days per sync [unconfirmed]. A TAN request is a state of its own with its own action (P1-13).

**One account failing does not stop its connection.** Connection errors (rate limit, consent ended) do (P2).

### 6.3 The background runner (in the app, not waiting for the base)

- **One `BackgroundService`**, like Caddy's `DdnsRunner`, wakes every 15 minutes and takes a `pg_try_advisory_lock`, so only one instance runs.
- **It picks due work from the database:** connections with `next_run_at <= now` and `rest_until` passed, and later the rate fetch and the notices.
- **Each piece runs as its owner:** every statement names the connection's `user_id`.
- **Its state lives only in the database:** next run, rest until, failures, error code. A restart loses nothing.
- **Time comes from `TimeProvider`**, so tests move the clock.
- **The limits live in the setting rules** (OPS-03): at least 360 min per connection, history at most 90 days. The form cannot accept a value the code would later ignore, which happened in FullWorth (inv. bank 2).
- **A connection that keeps failing shows in `HealthState`** (CONTRACT-01) and on the person's page.

Once Caddy and Finanzen both have such a runner, the base gets background jobs from the two (base CLAUDE.md, rule 2).

## 7. Sharing (milestone 8; the rules change in the base first)

The owner decided: single accounts, one person, read-only or editable (#232). FullWorth has three layers (owner and viewer per account, grants, templates); Finanzen will have one. Sharing conflicts with two MUST rules of the base:
- **DATA-03:** a row of a person is read and changed only together with its owner; every statement names the `user_id` of the signed-in person.
- **SEC-03:** no rights per object.

**No exception is made in this app.** The base changed DATA-03 and SEC-03 for this (agreed with the base's chief chat on 2026-11-27, released with base 0.4.1 once the owner agrees):
- Another person reaches a row only through an explicit share that names the row or its list, the person and what they may do (read, or read and change, **which an app may narrow**). Deleting and sharing stay with the owner. Each app tests both directions.
- A row one person makes on another person's row belongs to its maker, **unless the app's rules make it part of the shared row.** In Finanzen they do: a booking, a split or a note made by a person with change rights on a shared account belongs to the account, and both see it.

The share code and its isolation test stay here; they move to the base once a second app (wishlist) shares the same way (CODE-07). Milestone 1 holds nothing of sharing: no table, no view.

To be decided with that rule change, and written here before milestone 8:
- **What a person with change rights may do** (Finanzen narrows DATA-03's "read and change"): book, split, categorise and note. **Not:** import files, roll back an import, connect or remove a bank, delete the account or share it.
- **What a viewer sees:** bookings with their categories and notes, but never `raw`, the connection or its secrets (proposal).
- **What is shared besides the account:** SCOPE names budgets and contracts. They are shared with their account when every booking they count lies in shared accounts. Otherwise they show *partial access* (inv. data 2.11).
- **No copied owner:** the share table has no `owner_id` of its own. It refers to `(account_id, user_id)` of the account, so it cannot drift.
- **Capabilities** (SEC-07, a key per app pair): a call reads the data of the person the key was given by, and only that.

## 8. Audit

`app_audit` (as Caddy's) records:
- a manual account made or deleted, a manual booking deleted (from slice 1b: a delete cannot be undone);
- a bank connected or removed;
- the private key or the PIN changed;
- an import applied or rolled back;
- a share given or taken back;
- an export written.

The detail names the subject and the counts, **never a secret and never an amount**. Milestone 1 audits imports and the manual deletes. The person sees their own entries, and an administrator sees all of them.

## 9. Test setup and measurement

- **Tests** (TEST-01) cover the money rules, the readers, ingest and rollback, and protection:
  - **data isolation for every finance endpoint**: person B gets 404 for everything of person A, also through the composite keys (DATA-03);
  - the callback state: used once, expired, belongs to another person;
  - **no secret in any answer.**
  
  The test project references `xunit.v3` only in `tests/`, recorded in `docs/DECISIONS.md` like Caddy's (CODE-02).
- **No real data, ever, in development.**
  - `dev/fixtures/` holds invented files, one per format, built from FullWorth's test builders (`FinanzguruWorkbook`, MT940/CAMT samples, later the invented statement PDFs and MT535). Before copying, every file is checked for real names. IBANs are public sample IBANs only (inv. bank 9).
  - A **fake Enable Banking** in `dev/` (milestone 2, like Caddy's fake DNS provider) runs from a Compose override for development only (OPS-01, OPS-02). Its address is a setting, and http is allowed in development only. It stays small and proves only our side: fixture accounts, pending rows that later book, a 429, an ended consent. The provider's sandbox is tried once per milestone.
- **Smoke scripts** per milestone in `dev/` run against the app in Docker. `dev/smoke.sh` imports each fixture, makes a dry run, applies, applies again (nothing changes) and rolls back, and checks that the balances are as expected.
- **`dev/measure.sh` with fixed targets** reads `/proc` and prints PASS or FAIL for each:

  | Target | Limit |
  |---|---|
  | Idle CPU | below 0.1 % |
  | Memory, anonymous, idle | below 80 MB (the base's target) |
  | PostgreSQL | below 100 MB |
  | Import of 100 000 Finanzguru rows | under 60 s |
  | Booking list over 100 000 rows, first page | under 100 ms |

## 10. Milestone 1 in detail

Milestone 1 is the money core, manual accounts, one ingest path, and the files Finanzguru, CSV, MT940 and CAMT. The slices come in order, and each ends in something that runs:

| Slice | What | Done when |
|---|---|---|
| 1a | `Money` with the ISO 4217 minor units, `ImportNumber`, `ImportDate` with the ported tests; FullWorth's test builders checked and copied into `dev/fixtures/` | the money-rule tests pass |
| 1b | migrations 001–005, the stores for groups, accounts, balances and bookings, manual accounts and manual bookings, the audit | a manual account with a balance and bookings; the list comes in pages (LIST-01); the isolation tests pass |
| 1c | `Ingest.Plan` / `Apply` with the advisory lock, the plan digest, the file keys, the one-to-one rule, rollback | the pure tests, and one against a real PostgreSQL |
| 1d | the readers: CSV (with cp1252), MT940, CAMT, Finanzguru XLSX with splits and the balance check, with their hardening | `dev/smoke.sh` imports each fixture twice with the same result |
| 1e | the pages of milestone 1 as decided in [PAGES.md](PAGES.md): Konten, Buchungen, Import, Einstellungen, with the base's parts of 0.4.5 | looked at at 375 px and wide, light and dark |
| 1f | `dev/measure.sh`, the list for the security review in STATE.md | all PASS, the review done and its findings worked off |

**Moved out of milestone 1:**
- the bank keys and the pending pairing go to milestone 2, with the banks;
- the exchange rates go to milestone 5, with the totals;
- the PDF readers come later, as bank-specific readers;
- sharing goes to milestone 8.

## 11. The export (milestone 10)

After the switch it is the only way out, so it is designed now:
- **One file** with everything a person owns: accounts, balances, bookings with lines, categories, rules, collections, contracts, budgets, assets, trades, loans, imports, and their audit entries. It is JSON in a ZIP, with a version.
- **Never a secret:** no `raw`, no bank connection, no key, no PIN, no IBAN token. Connections have to be made again after a re-import.
- **The file can be read in again** through the same ingest path, as a dry run first. The keys make a second import change nothing.
- **Writing it needs the second factor again**, is audited, and is offered for download once.

## 12. What is taken from FullWorth, and what is left

**Ported, with its tests:**

| Milestone | What |
|---|---|
| 1 | `ImportNumber`, `ImportDate`, the MT940, CAMT and Finanzguru readers |
| 2 | `PendingSupersession`, FinTS, the Enable Banking client's behaviour |
| 3 | `TransferDetection` and `TransferRules` |
| 4 | `ContractCycle` and the contract detection, `BudgetCarryOverCalculator` |
| 5 | `AmortizationCalculator`, `InvestmentPerformanceMath` |
| later | the statement-PDF readers |

**Left behind:**
- EF and the second persistence style;
- the hand-written `FullWorthSpaceId` filters;
- the three-layer permissions;
- the `cloud` category source;
- the Intelligence console and its own database (AI goes through JulOS);
- the Codex bridge;
- DOM-injected dialogs;
- the second net-worth history;
- the second and third forecast;
- notifications without an inbox;
- the one-off MT940 repair at start-up (there is no old data to repair).

## The orchestrator's answers (2026-11-27)

1. **DATA-03 and sharing:** no exception in this app; DATA-03 and SEC-03 are changed in the base before milestone 8 (section 7).
2. **Milestone 0:** the base has none of the five yet and builds each one when an app needs it.
   - Background jobs are built in this app now (section 6.3).
   - No file store is needed.
   - Push comes in milestone 7, capabilities in milestone 8, passkeys before the switch.
3. **The fake Enable Banking:** in `dev/` here, from a development-only Compose override (section 9).

## Still open

1. **Balance types** (section 4): read FullWorth's real balance types once, with the owner's yes, before milestone 2.
2. **Commit author and bank names in this public repository:** the owner decides (STATE.md).
