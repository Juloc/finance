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

Milestone 1 has **no exchange rates**. Totals across currencies come with wealth (milestone 5), and the rate fetch is an outbound call, which belongs with the background runner (section 6.3). Categories, rules, merchants and collections (milestone 3, section 13), contracts and budgets (4, section 14), assets, depot, loans and rates (5), notices (7) and shares (8) each get their scripts in their milestone, designed in this file before they are built. Their shapes follow the inventory (inv. data 1.4–1.6). One thing is fixed already: **a depot position is derived from a ledger of trades and never stored**. A FinTS depot report becomes a *position snapshot* of its own, in a table of its own, instead of FullWorth's `fints_snapshot` trades with a rest rule (inv. data, open question 3).

### 1.2 Bank connections (milestone 2)

Designed in B0 (2026-11-28). The scripts come in the slice that needs them: `009_jobs.sql` (B1), `010_banks.sql` (B2), `011_bank_sync.sql` (B4), `012_bank_reports.sql` (B5). Every table that belongs to a person follows the pattern of the head of section 1. The one that does not is named, with its reason.

```sql
-- 009_jobs.sql (B1): the runner's own jobs; they belong to no person (section 6.3)
create table job_state (        -- no user_id: only a job's name and its times, never data of a person
  job text primary key,
  next_run_at timestamptz not null,
  last_started_at timestamptz, last_finished_at timestamptz,
  failures int not null default 0, error_code text
);

-- 010_banks.sql (B2)
create table bank_profiles (    -- a person's own Enable Banking application (owner, 2026-11-27)
  user_id uuid primary key references users (id) on delete cascade,
  app_id text not null,
  private_key bytea not null,   -- RowSecret('bank_profiles', 'private_key', user_id)
  environment text not null check (environment in ('sandbox','production')),
  active boolean not null,      -- what "GET /application" said at the last check; a production application that is not active blocks a new connect
  verified_at timestamptz not null,
  created_at timestamptz not null, updated_at timestamptz not null
);

create table bank_connections (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  provider text not null check (provider in ('enable_banking','fints')),
  institution text not null,    -- the bank's name as the provider lists it (FinTS: the one bank's name from its profile)
  country char(2) not null,
  psu_type text not null default 'personal' check (psu_type in ('personal','business')),
  state text not null check (state in ('connecting','active','tan_needed','consent_ended','failing','removed')),
  secret bytea,                 -- RowSecret('bank_connections', 'secret', id): EB {session_id}; FinTS {login, pin, system_id, tan_medium, bank data cache, parked TAN}
  valid_until timestamptz,      -- end of the consent (Enable Banking only)
  required_psu_headers text[] not null default '{}',  -- what the bank wants to see of the person's browser (section 6.2)
  renews_id uuid,               -- set on a connection made to replace another one (section 6.8)
  next_run_at timestamptz,      -- null: nothing is due, a person has to act (state tan_needed, consent_ended, or failing without a time)
  rest_until timestamptz,       -- a rate limit: nothing is asked of this bank before this moment
  failures int not null default 0, error_code text,
  last_attempt_at timestamptz, last_ok_at timestamptz,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  foreign key (renews_id, user_id) references bank_connections (id, user_id) on delete set null (renews_id)
);
create index bank_connections_due_idx on bank_connections (next_run_at) where state in ('active','failing') and next_run_at is not null;

create table bank_accounts (    -- the bank's account and the Finanzen account it fills; the link is the person's choice (section 6.1)
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  connection_id uuid not null,
  identity text not null,       -- EB: the bank's identification_hash (stable across sessions); FinTS: IbanToken over bank and account number
  provider_uid text not null,   -- EB: the account's uid in this session (it changes with a new session); FinTS: ''
  display_name text not null,   -- what the bank calls it, for the choice step only; the account's own name is the person's (section 0)
  account_id uuid,              -- null until the person chose
  sync boolean not null default true,        -- false: the person chose "not this one"
  latest_booking_day date,      -- the newest booked day of a COMPLETE read; the next window starts here minus the overlap
  last_complete_at timestamptz, last_attempt_at timestamptz, error_code text,
  unique (id, user_id), unique (connection_id, identity),
  foreign key (connection_id, user_id) references bank_connections (id, user_id) on delete cascade,
  foreign key (account_id, user_id)    references accounts (id, user_id) on delete set null (account_id)
);
create unique index bank_accounts_one_per_account on bank_accounts (account_id) where account_id is not null;
create index accounts_iban_idx on accounts (user_id, iban_token) where iban_token is not null;

create table bank_callbacks (   -- the state of one connect attempt (section 6.1)
  state_hash bytea primary key, -- sha256 of the state; the state itself is never stored
  user_id uuid not null references users (id) on delete cascade,
  connection_id uuid not null, expires_at timestamptz not null, used_at timestamptz,
  foreign key (connection_id, user_id) references bank_connections (id, user_id) on delete cascade
);

create table bank_sync_runs (   -- every attempt, so "why is it old" has an answer; the last 50 per connection are kept (pruned when a run is written)
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  connection_id uuid not null, bank_account_id uuid,
  trigger text not null check (trigger in ('auto','manual','connect')),
  started_at timestamptz not null, finished_at timestamptz,
  result text check (result in ('success','partial','failed')),
  error_code text,              -- our code, with a text (I18N-02)
  provider_code text,           -- the bank's error code, cut to A-Z, 0-9 and _ and 80 characters; never a body
  counts jsonb not null default '{}',   -- new, updated, same, upgraded, superseded, resolved, ended, held_back, refused (reason codes), pages
  foreign key (connection_id, user_id)   references bank_connections (id, user_id) on delete cascade,
  foreign key (bank_account_id, user_id) references bank_accounts (id, user_id) on delete set null (bank_account_id)
);
create index bank_sync_runs_idx on bank_sync_runs (connection_id, started_at desc);

-- 011_bank_sync.sql (B4)
alter table bookings
  add column ended_at timestamptz,   -- a pending row a person had worked on: the bank no longer reports it (complete sync) ...
  add column ended_by_id uuid,       -- ... or this booking replaced it (the pairing rule matched, but the row is not untouched)
  add foreign key (ended_by_id, user_id) references bookings (id, user_id) on delete set null (ended_by_id);

create table booking_successors (   -- an id that once existed never answers an empty 404 (section 3.2)
  user_id uuid not null references users (id) on delete cascade,
  old_id uuid not null,
  new_id uuid,                      -- the booking that replaced it; null: it is gone (deleted, rolled back, or a pending row the bank dropped)
  account_id uuid,
  old_key text,                     -- a replaced PENDING key: the sync skips a pending row of this key again for 90 days (section 6.6)
  at timestamptz not null,
  primary key (user_id, old_id),
  foreign key (new_id, user_id)     references bookings (id, user_id) on delete set null (new_id),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete set null (account_id)
);
create index booking_successors_key_idx on booking_successors (account_id, old_key) where old_key is not null;

-- 012_bank_reports.sql (B5)
create table bank_raw_reports (     -- a FinTS depot report (MT535), kept as the bank sent it for phase E; nothing reads it before
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  kind text not null check (kind in ('mt535')),
  body bytea not null,              -- RowSecret('bank_raw_reports', 'body', id)
  body_mac bytea not null,       -- HMAC-SHA256 with an HKDF key (ContentMac), not a plain hash: a dump must not confirm a guess
  captured_at timestamptz not null,
  unique (account_id, body_mac),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
```

**What is sealed with `RowSecret`** (the list of section 1.3, now with its columns):

| Column | Bound to | Holds |
|---|---|---|
| `bank_profiles.private_key` | the person's id | the PEM of the application's key |
| `bank_connections.secret` | the connection's id | EB: the `session_id`. FinTS: login, PIN, system id, TAN medium, the bank's data cache and a parked TAN (section 6.9) |
| `bookings.raw` | the booking's id | the bank's transaction as JSON, or the MT940 text (exists since 1c) |
| `bank_raw_reports.body` | the report's id | an MT535 text |

**What is not sealed, and why:** `provider_uid` and `identity` (a handle that works only with the session and the person's own key; the identity is the bank's own hash, or a keyed token); `institution` (a bank's name); every `error_code` (ours). **No IBAN is stored in the clear**, as in 1.1: the token and the last four characters.

**Deleting a person** deletes all of it through `users` (AUTH-12); `DataErasure` has nothing special to know, except that the remote sessions of Enable Banking are not closed by it (the consent simply runs out at the bank). Said in the page that deletes a person.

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
| Enable Banking without (milestone 2) | `fp:<sha256(account, booking day, amount, currency, counterparty)>#<n>` | without status and purpose, which banks change between pending and booked (FullWorth had both inside); `n` counts identical rows of a day in one read; re-keyed to `er:` in place when the reference appears later (6.5.2) |
| FinTS (milestone 2) | `fints:<sha256 of the exact material>#<n>` | the material is fixed in 6.9 and pinned by a test: in FullWorth a changed newline made history double (inv. bank 5) |

**The same payment from two sources.** A Finanzguru export read onto an account that a bank also fills is matched by its meaning: the same day, amount, currency and counterparty. **Only a one-to-one match enriches** the existing booking (category, transfer, split). When two rows on either side could match, all of them become "probably same", shown unselected, and nothing is enriched automatically (inv. data 2.7).

**Pending and booked** (milestone 2, O-2, inv. data 2.3):
1. On a *complete* sync, pending rows the bank no longer reports disappear. Rows with something a person added are kept and marked.
2. When a bank keeps reporting a pending row after it booked, the pair is matched by the same amount to the cent and the same currency, the booking from 1 day before to 10 days after the pending one (6.6), and the same first word (at least three letters) of the counterparty. The replaced key is remembered, so it does not come back.

Both rules are ported as pure functions, with FullWorth's tests (`PendingSupersession`).

**A booking id stays valid for other apps.** Another app (Belege) keeps a booking's id as a link, so an id never silently disappears:
- Enrichment keeps the existing booking and its id. There is no merge of bookings.
- When a booking is replaced, the old id is written to `booking_successors (user_id, old_id, new_id, at)`. That happens when a pending row is replaced by its booked row, or when a key upgrade has to make a new row.
- A rollback or a delete writes `new_id = null`.
- The capability's lookup by id answers the booking, or `replaced_by: <id>`, or `gone`. It never returns an empty 404 for an id that once existed.

The table is `011_bank_sync.sql` (section 1.2), written in B4 together with the pending pairing (6.6).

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

- **Which balance is current:** per (account, currency) the latest `as_of`, then the latest `captured_at`, then the type order `ITAV > CLAV > CLBD > ITBD > XPCD > entered > others`. Types are kept as the bank sends them (ISO 20022 codes). FullWorth's order used names (`interimAvailable` …) that Enable Banking may not send (inv. bank 8). The ranking is checked against what the sandbox sends in B4 (6.7); FullWorth's real data is not read. The headline currency of an account is its declared one, otherwise the largest holding (P1-6).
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

## 6. Bank connections (milestone 2)

Designed in B0 (2026-11-28) from FullWorth's code at 0.90.0, [inventory/bank-and-import.md](inventory/bank-and-import.md) and FullWorth #210 (which has no answers yet: its questions are answered here or in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md)). A figure that was read from FullWorth and not proven against the provider is **[unconfirmed]**; B3 proves each against the sandbox with the fake in front, and the owner's sandbox application once.

**The shape.**
- Two providers, one account model: Enable Banking for what has a PSD2 interface, FinTS for the one bank that does not give it for the depot. Both write through the same candidates, the same lock and the same writer as a file (section 3.1).
- **One difference, and why:** a file only adds. A bank is the authority on what it reports, so a sync also *updates* the bank's fields of a row it already knows (status, days, amount, text). It never touches an owner field (section 0). That is why a bank sync has its own plan, `BankIngest.Plan`, a pure function next to `Ingest.Plan`, and no dry run.
- Code lives in `src/Finance/Banks/` (`BankStore`, `BankEndpoints`, `BankRunner`, `BankSyncService`, `BankIngest`, `EnableBanking/`, `FinTs/`). FinTS is a folder, not a project: the Dockerfile copies one project, and the stack has no dependency to keep out (FullWorth kept it out for the browser; Finanzen has no browser build of it).
- Nothing here is shown to the owner as a page before he has seen it (BUILD-PLAN). The callback page is the one exception: it has one line of text and no design.

### 6.1 Connecting: the callback

Enable Banking sends the browser back from another site, so the session cookie (`SameSite=Strict`, AUTH-02) does not arrive, and a GET may change nothing (SEC-04).

1. **Start.** `POST /api/bank/connect {institution, country, psu_type, renews?}` with the session. It needs a `bank_profiles` row that is verified and, in production, `active`, and the setting `bank.redirect_url` (6.4); otherwise it answers with the code that says which is missing (`bank.no_profile`, `bank.profile_inactive`, `bank.redirect_missing`). It looks the bank up by name in a fresh `GET /aspsps` (case-insensitive; the psu type must be one of the bank's), takes the **longest consent the bank allows, at most 365 days, 90 when the bank says nothing** (the person does not choose a length: fewer renewals), makes a `bank_connections` row (`connecting`) and a state of 256 random bits, valid 15 minutes, **stored only as its SHA-256** in `bank_callbacks`. Then `POST /auth` with `access {balances, transactions, valid_until}`, `aspsp`, `state`, `redirect_url`, `psu_type`. The answer is `{url}` for the browser.
2. **The bank sends the browser back** to `<bank.redirect_url>?code=…&state=…` (or `?error=…&state=…`). The address is the static page `wwwroot/bank/callback.html`, a page of the app itself. **It changes nothing:** it reads the two values, removes them from the address bar (`history.replaceState`) and goes to step 3.
3. **Finish.** The page POSTs `{state, code}` (or `{state, error}`) to `POST /api/bank/connect/finish`. The session cookie arrives now, because the browser is on the app's own site. The server hashes the state and looks it up for **this** person: it must exist, be unused and not expired. It marks it used **before** it calls the bank (a code works once at the bank anyway; a failure means "connect again"). Unknown, used, expired and another person's state all answer the same `400 bank.state_invalid` with no detail. At most 10 finish calls a minute and person (in memory).
4. **With an error** (`access_denied`, anything): the connection that was only `connecting` is deleted; a renewal's new row too, and the old connection is not touched (FullWorth quirk 10).
5. **With a code:** `POST /sessions {code}` must answer a `session_id` and a readable `access.valid_until`; otherwise the session is closed at the bank (best effort) and the connection deleted. The server seals the session in `secret`, sets `valid_until` and `required_psu_headers` (from the bank's listing), makes one `bank_accounts` row for every account of the session (6.5, "Which accounts"), and sets `state = active` with **`next_run_at = null`**: nothing is read before the person has chosen. The answer is the connection with its bank accounts, so the page can show the choice.
6. **The choice.** `PUT /api/bank/connections/{id}/accounts` takes, per bank account, `new` (Finanzen makes an account), an `account_id` of the person's own, or `skip`. It sets `next_run_at = now` and wakes the runner, which makes the first read (`trigger = connect`), so the request stays short.
   - **An existing account** is accepted only when it has no bank link and **no bookings** (a manual account that only has a balance). Why: a sync applies without asking, and a file's rows have `file:` keys, so a bank read into an account with history would double it silently. A bank account whose IBAN token equals an account that has bookings is offered as "new", with a note naming the other account; the Finanzguru file is then read *onto* the bank account, where the one-to-one rule of 3.2 enriches (owner question 6).
   - `skip` keeps the row with `sync = false` (so a later sync does not ask again); the person can change it.
7. **The redirect address is a setting** and is never taken from the Host header. It must be registered in the person's Enable Banking application character for character; a profile whose `redirect_urls` lack it is refused at setup with `bank.redirect_unregistered`. An empty bank list explains why (O-8).

This needs no exception to AUTH-02, unlike Caddy's gate cookie (Caddy `docs/DECISIONS.md`): the app's own page carries the session. A person whose session ended meanwhile gets "sign in and connect again" from the page; the state is not kept in the browser.

**The application of the person** (`bank_profiles`):
- `PUT /api/bank/profile {app_id, private_key, environment}` needs the **current password** (AUTH-10). The PEM is checked by `RSA.ImportFromPem` (PKCS#8 or PKCS#1, at least 2 048 bits, at most 16 000 characters). Then `GET /application` must answer `kid == app_id`, the environment, the service `AIS` and `redirect_urls` containing the setting. Only then it is stored, sealed. The answer never holds the key, and neither does any log.
- `GET /api/bank/profile` answers app id, environment, `active`, `verified_at`; `POST /api/bank/profile/verify` asks again (a production application becomes active only after the person linked their own accounts at Enable Banking). `DELETE` is refused while a connection exists.

**What B2 decided** (built in `src/Finance/Banks/`: `BankStore`, `BankService`, `BankEndpoints`, `EnableBanking/`):
- **The step-up** is the base's (AUTH-15, base 0.4.7): the endpoints of the key (`PUT /profile`), of a FinTS login (`POST /fints/connect`) and of a new PIN (`PUT …/pin`) call `StepUp.RequireAsync(ctx, "bank.key", body.current)` before they read anything of the key. A password or code sent as `current` confirms first; without one it passes only while a proof of the last five minutes stands (else `403 stepup.needed`, and the page asks with `withStepUp`). A person of the central sign-in confirms with a fresh sign-in at the hub.
- **`bank_accounts` has four more columns** than 1.2 showed: `currency` (what the bank states; null for none or `XXX`), `cash_account_type`, `iban_token`, `iban_last4`. The choice "new" needs them, and it runs at the choice, before any read. A bank account with no currency cannot be made into an account (`bank.currency_unknown`; the declared currency is not optional yet); it can be skipped or linked to an existing account.
- **The note of owner question 6** (a bank account whose IBAN token equals an account with bookings) is not built: file accounts do not store an `iban_token` yet, so there is nothing to compare. A bank account is always new or fills an empty account; B4 decides when it reads.
- **`renews` is not taken by `POST /connect` in B2.** Renewal is moved and closed as one piece in B4 (6.8), so a half renewal cannot exist.
- **The profile answer** always carries `redirectUrl` (the address to register at the provider, which a non-administrator cannot read from the settings) and the application's fields only when there is one. `GET /institutions` answers `emptyReason` (`bank.profile_inactive` or `bank.empty_list`) when the list is empty.
- **The check at the provider** (profile set and verify): `kid` equals the app id, the environment matches, `services` (when given) contains `AIS`, and `redirect_urls` contains the setting; a missing `active` counts as active. All [unconfirmed] against the sandbox (B3).
- **A session answer** needs `session_id` and a readable `access.valid_until`; an account needs `uid` and `identification_hash`; an account named only by its uid is resolved by `GET /accounts/{uid}/details` (with the person's PSU headers when the bank asks), and one that cannot be is left out. An unusable session is closed at the bank at once.
- **Provider failures as answers:** rate limit 429 with the time, consent, application, PSU and period 409, anything else 500 with our code (the base has no 502). No body, address or exception text leaves.
- **The log of the HTTP client is off** (`System.Net.Http.HttpClient` at warning): it would write every address, and closing a session has the session in its address. A test reads every log line of a whole connect.
- **The callback page** is served at `/bank/callback` by a route (`BankEndpoints`), from `wwwroot/bank/callback.html`, so the address the application registers is exactly the setting. It is **provisional** (STATE.md).

### 6.2 The Enable Banking client

A client of its own over `HttpClient`, with no package. It talks to the person's application and to nothing else: the base address is the setting `bank.base_url` (6.4), redirects are **not followed**, the timeout is 90 s.

| Piece | Behaviour | |
|---|---|---|
| JWT | `{"typ":"JWT","alg":"RS256","kid":<app id>}` and `{"iss":"enablebanking.com","aud":"api.enablebanking.com","iat":now,"exp":now+3600}`, signed with `RSA.SignData(…, SHA256, Pkcs1)`; a fresh one per request. Own code of 15 lines, as BUILD-PLAN says (the allowed token library would also do; it brings a key ring and a validator this client never uses). A test checks the signature with the public key | [unconfirmed] claims and lifetime |
| Calls | `GET /application`, `GET /aspsps?country&service=AIS`, `POST /auth`, `POST /sessions`, `GET /sessions/{id}`, `DELETE /sessions/{id}`, `GET /accounts/{uid}/details`, `…/balances`, `…/transactions?strategy&date_from&date_to&continuation_key`. **Not ported:** the single transaction's details, the status filter, the Control Panel, the bank status feed, the institution catalogue worker | |
| Pace | **per person** (per application, since the limits are the application's): calls one after another and at least **1 000 ms** apart, held over the whole round trip. A constant, not a setting | [unconfirmed] |
| Retry | 408, 500, 502, 503, 504 at most **twice**, waiting `Retry-After` if there is one, else `2^(attempt+1)` s plus up to 1 s, at most **30 s**. The wait uses `TimeProvider` (CODE-05) | [unconfirmed] |
| 429 | **never retried** and not in the list above. The caller rests the connection (6.8) | |
| Errors | a failure is a `Result` with an error class (6.8), never an exception (CODE-04). The bank's code is read from `error_code`, then `code`, then `error`, **cut to A-Z, 0-9, `_`, 80 characters**. The body is never stored, logged or returned | |
| PSU headers | the allowed names: `Psu-Ip-Address, Psu-User-Agent, Psu-Referer, Psu-Accept, Psu-Accept-Charset, Psu-Accept-Encoding, Psu-Accept-Language`. **Send the bank's complete `required_psu_headers` or none** (a partial set gives `PSU_HEADER_NOT_PROVIDED`). A request of a person (manual refresh, the choice) carries the person's own values, cut to 64/1 024/2 048/1 024/512/512/512 characters; the address comes from the connection as the base resolved it (ProxyTrust). The runner sends none | |
| Targets | **In production only the provider's own address** (`https://api.enablebanking.com`, its host, its port): the key signs every request, so any other host would be handed a valid token. Only when the environment is Development (the dev override of Compose sets `ASPNETCORE_ENVIRONMENT`), any host over https or plain http, for the fake. No guess about what a host name can be reached from. Checked when the setting is written and again at each call | |

### 6.3 The background runner (in the app, not waiting for the base)

- **One `BackgroundService`**, like Caddy's `DdnsRunner`. It waits for `ApplicationStarted` and one more minute, then wakes every **15 minutes** (a `PeriodicTimer` on the `TimeProvider`) or when `BankRunner.Wake()` is called (the choice step does). 15 minutes is only the grain: what is due is decided by the database.
- **One lock per tick.** It takes `pg_try_advisory_lock(hashtextextended('finance.runner', 0))` on a connection of its own and gives it back at the end of the tick; without it the tick is skipped. So two instances never both run, and a restart in the middle loses nothing.
- **The jobs of a tick, in this order,** each in its own `try`, so one failing job stops no other:

  | Job | Due | What |
  |---|---|---|
  | `import_plans` | hourly | the per-person expiry of section 3.3, for every person that has an expired plan (B1, the first job) |
  | `bank_callbacks` | daily | deletes used and expired states a day after they ended, and `connecting` connections with no state left and no session |
  | `bank_removals` | every tick | a connection in `removed`: `DELETE /sessions/{id}` again; the row goes when the bank answered 200, 404 or 410, or after 7 days (6.8) |
  | `bank_sync` | every tick | the due connections (below) |
  | `bank_health` | every tick | sets the signals (below) from the database |

  Later jobs (rates, notices) are rows of the same table and the same loop.
- **What `bank_sync` picks:** `state in ('active','failing') and next_run_at <= now and (rest_until is null or rest_until <= now)`, the person's `bank.auto_sync` true and the person's profile present; oldest first, **at most 20 per tick** (the rest waits for the next one). A connection whose `valid_until` has passed becomes `consent_ended` **without a call**. One after another, never in parallel: the pace of 6.2 is per person and the app is small.
- **Each piece runs as its owner:** every statement names the connection's `user_id`; the sync service gets `(userId, connectionId)` and nothing else.
- **A connection is locked while it is read:** `pg_try_advisory_lock(hashtextextended('bankconn:' || id, 0))` on a connection of its own, held for the sync. A manual refresh meeting it answers `409 bank.sync_running`. The account lock of 3.3 is taken inside, per write, as before.
- **State lives only in the database:** `job_state` for the jobs, the connection's columns for a sync (`next_run_at`, `rest_until`, `failures`, `error_code`). The clock is a `TimeProvider`, so a test moves a week in a line.
- **Back-off** (a fault, not a rate limit): the `n`-th failure in a row sets `next_run_at = now + min(F × 2^(n−1), 24 h)`, with `F` the setting `bank.min_interval_minutes`: 6 h, 12 h, 24 h, 24 h. A later `Retry-After` wins. Success sets `failures = 0` and `next_run_at = now + F`. From the 3rd failure the state is `failing`.
- **How a failure reaches the person and the health:**
  - The person sees it on the page: the connection's `state`, `error_code` (a code with a text in German and English), `last_ok_at`, `next_run_at` and the last runs. The unattended failures that need the person (consent ended, TAN needed, PIN wrong) are *not* a fault of the installation and never degrade it; push for them comes with milestone 7.
  - `HealthState` (CONTRACT-01) gets two named signals, set by the job `bank_health` from the database and by the runner: **`bank.failing`** (some connection is `failing` with a time, that is, it keeps failing on its own) and **`runner.job_failed`** (a job ended in an unexpected exception; cleared by the job's next success). Health says `degraded` and nothing else leaves the app without a session.
- **What B1 decided** (built in `src/Finance/Banks/`: `BankRunner`, `JobStateStore`, `RunnerJobs`):
  - **A job is data:** `RunnerJob(name, every, run)`, registered in order; the tick reads `job_state`, runs what is due and writes the result. `every = 0` means at every tick. A job seen for the first time is due at once.
  - **The loop sleeps with `Task.Delay(grain, TimeProvider)`, not a `PeriodicTimer`,** so one wait can end early on a wake. The wake is its own singleton, `RunnerWake`, so the rest of the app depends on a signal and not on a hosted service (and a test can remove the hosted service by its type). A wake that comes during a tick is kept for the next sleep.
  - **The tick lock is per schema as well as per database** (`'finance.runner:' || current_schema()`): the same in production (one schema), and two apps or two tests in different schemas of one database do not hold each other off.
  - **The back-off of a job** is the one of the connections: the n-th failure in a row waits `max(every, 15 min) × 2^(n−1)`, at most 24 h (`BankRunner.Backoff`, pure). Success resets it. `job_state.error_code` holds `runner.job_failed`, never what the exception said (the exception is logged).
  - **`runner.job_failed`** is set from `job_state` at the end of every tick (some job has `failures > 0`) and so clears with the job's next success; `bank.failing` is set by the job `bank_health` (B2, since the connection table exists there). `bank_callbacks`, `bank_removals` and `bank_health` are built in B2; `bank_sync` comes with B4.
  - **The tests do not run the hosted runner on their own** (`TestKit` removes it): a tick under a test would expire plans that a test made old on purpose. `RunnerTests` builds its runners and moves their clock (`StepTime` steps through the loop's sleeps).
- **Why not wait for the base:** Caddy and Finanzen are the two apps that need it; the base builds background jobs from the two (base CLAUDE.md, rule 2).

### 6.4 Settings

All of them are `SettingRule`s (OPS-03). The lower and upper bounds are the clamps FullWorth hid in code (inventory 7, quirk 29) moved into the rule: **a value the code would ignore cannot be stored.** Every constant that is not in this table is code, because nobody would reasonably change it ("nothing unnecessary").

| Key | Scope | Rule | Default | Why this limit |
|---|---|---|---|---|
| `bank.auto_sync` | person | `Bool` | `true` | a person may stop unattended access to their accounts |
| `bank.min_interval_minutes` | instance | `Int 360–10080` | 360 | PSD2 allows four unattended reads a day and account; 6 h is the floor, a higher value only slows down |
| `bank.rate_limit_rest_minutes` | instance | `Int 360–10080` | 360 | how long a bank that said 429 is left alone |
| `bank.overlap_days` | instance | `Int 0–90` | 7 | the window re-read behind the newest booked day (late bookings); 90 is the longest a bank lets a later read go back |
| `bank.fints_history_days` | instance | `Int 1–90` | 90 | what a FinTS read asks for; the bank gives at most 90 without a TAN [unconfirmed] |
| `bank.fints_product_id` | instance | `Text 64` | empty | the registered product id; **empty means FinTS is off** (owner question 4) |
| `bank.redirect_url` | instance | own rule: https, or http to loopback; no query or fragment; path exactly `/bank/callback`; at most 200 characters | empty | the address the bank sends the browser back to; **empty means "connect" refuses** (`bank.redirect_missing`) |
| `bank.base_url` | instance | own rule: the provider's own address, any other host only in Development (6.2); no path beyond `/`; at most 200 | empty = `https://api.enablebanking.com` | where the client talks; the fake in `dev/` is set here |

The address rules are one place, `BankUrls` (6.2 "Targets" uses the same): `bank.redirect_url` allows plain http only to this machine (it is where the *browser* comes back to, so a Compose service name is no use), `bank.base_url` is the provider's address, and any other host in Development only. Both are stored in their plain form (`GetLeftPart`), refuse user information, and treat an empty value as "not set".

**Left out as settings:** the runner's 15 minutes, the 1 000 ms pace, the retry count, the page fuses (250 and 50), the batch size (the apply writes in batches of 2 000 already), the consent length, the state's 15 minutes, the country and psu type (a connect's parameters), the registration and bank-status settings of the Control Panel.

### 6.5 The sync (Enable Banking)

`BankSyncService.SyncAsync(userId, connectionId, trigger, psuContext?, onlyBankAccountId?)` is the one place that reads. The runner calls it with `auto` and no headers; a person's refresh calls it with `manual`, the headers of their request and the one account they pressed ↻ on; the choice step wakes the runner with `connect`.

**A run, step by step:**
1. Lock the connection (6.3). Open the session: `GET /sessions/{id}`. A status other than `AUTHORIZED` ends the run in the state of 6.8 (`EXPIRED`, `REVOKED`, `CLOSED`, `CANCELLED`, `INVALID`). Otherwise keep `access.valid_until`.
2. **Which accounts.** The session's accounts are the objects of `accounts_data` and the objects or bare uids of `accounts`, once per uid. One needs `uid` and `identification_hash`; a bare uid is resolved through `GET /accounts/{uid}/details`, and an account that cannot be resolved is **skipped** and the run is `partial` (`account_resolution_failed`). Every account of the session is a `bank_accounts` row (`identity` = the hash, found by `identity` first, then by an alias hash in `details`, so a renamed primary hash keeps its account). Only rows with an `account_id` and `sync` are read. No type filter: current, savings, card and wallet all come.
3. **A new Finanzen account** (made by the choice step) takes: the name = `product`, else `details`, else the bank's name (a machine-like `WORD_WORD` name is refused, the holder's name is never a name); `institution` = the bank; `kind` from `cash_account_type` (`CACC` current, `SVGS` savings, `CARD` credit card, `LOAN` loan, else `other`) [unconfirmed]; `source = enable_banking`; `iban_token` and `iban_last4` (1.3). **The currency** is what the bank says; `XXX` ("none") is replaced by the first real currency among the balances; with none the account has **no declared currency** (`accounts.currency` is nullable) and says so. Never EUR as a guess (FullWorth's last resort). The credit limit has no column yet (it comes with the balance's meaning, milestone 5).
4. **Per account:** read the balances (`GET …/balances`), then the transactions (6.5.1), apply them page by page, resolve pending (6.6), write the balances last (6.7), then set `latest_booking_day`, `last_complete_at` and `last_attempt_at`.
5. **One account failing does not stop its connection.** Classes `transient`, `invalid_request`, `transactions_period` and `unknown` end *that account* (`partial`, `account_sync_failed`) and the loop goes on. Connection errors (rate limit, consent, application authentication, PSU context) end the run (6.8).
6. Write the run (`bank_sync_runs`), update the connection (6.3), and **only then** release the lock. A write failing here is logged; the sync's data is already committed.

**The result words:** `success` (every account complete), `partial` (something was skipped or cut: `account_resolution_failed`, `history_page_limit`, `balance_unreadable`, `rows_unreadable`, `account_sync_failed`), `failed` (the run ended on an error). A `partial` counts as a failure for the back-off (6.3), as in FullWorth, but **never loses what was written**.

#### 6.5.1 The window

| Case | Request |
|---|---|
| First read (`latest_booking_day` is null) | `strategy=longest`, **no dates**: the bank's whole history |
| Later reads | `strategy=default`, `date_from = latest_booking_day − bank.overlap_days`, `date_to = today` (a `date_from` in the future is pulled back to `today − overlap`) |
| `WRONG_TRANSACTIONS_PERIOD` on the first page of a later read with `date_from` older than 90 days | narrow **once** to `today − 90`, ask again once, never loop |
| Pages | follow `continuation_key` one after another, through empty pages, **at most 250 pages** an account |
| The cap is reached | the read is `partial` (`history_page_limit`), `latest_booking_day` is **not** advanced and pending is not resolved; what was written stays. A first read that hit the cap repeats as a first read next time (it would add nothing; the person sees the code) |
| Pending | the default status set of the bank, which includes the pending rows |
| Today | the day of `TimeProvider` in the server's zone (`TZ`) |

[unconfirmed]: the order of the rows in a page (newest first?), the size of a page, and whether `date_from` cuts a day. The fp numbering below does not depend on the order.

`latest_booking_day` is the newest `booking_day` of a **booked** row of a **complete** read, and it only ever moves forward.

#### 6.5.2 A row of the bank becomes a candidate

| Field | Rule |
|---|---|
| Amount | `transaction_amount.amount` through `ImportNumber` (a JSON number or a text), the sign from `credit_debit_indicator` (`DBIT` negative, `CRDT` positive; the sign of the number is ignored when there is an indicator). An amount that cannot be read is **a refused row** (`amount_unreadable`), never 0 |
| Currency | the amount's own, else the account's; none: refused (`currency_missing`) |
| Days | `booking_day` = `booking_date`, else `transaction_date`, else `value_date`; `value_day` = `value_date`. ISO date, or ISO date and time with `T` at the 11th character, through `ImportDate`; **no other format is guessed** (`date_unreadable`). A row with no date at all stays dateless (O-1) |
| Status | `BOOK` is booked, `PDNG` pending; `HOLD`, `OTHR`, `SCHD` read as pending, `CNCL` and `RJCT` are **refused** (`status_refused`: a cancelled or rejected payment is not a booking) [unconfirmed] |
| Counterparty | on a debit the creditor's name, the debtor's as fallback; on a credit the reverse; cut to the limits of 5.1 |
| Purpose | `remittance_information` lines joined with ` | `, else `note`, else the transaction code's text, then the purpose normaliser of FullWorth (`TransactionPurpose.Normalize`, **ported with its tests**; it drops EREF, MREF, KREF, CRED, DEBT, ABWA, ABWE, PURP, COAM and the like, strips labels, prefers `SVWZ+`, joins at most two pieces) **cut to 500 characters, not 180**: 180 was a list's width, and a list cuts by itself |
| MCC | `merchant_category_code` |
| Counterparty IBAN | `debtor_account`/`creditor_account` `.iban` as `counter_iban_token` (never in the clear) |
| `raw` | the transaction's JSON, sealed |

**Keys** (3.2, fixed here):

| | Key |
|---|---|
| With `entry_reference` | `er:<entry_reference>`; its **alternative key** is the `fp:` of the same row |
| Without | `fp:<sha256(account id, booking day, amount without trailing zeros, currency, counterparty normalised)>#<n>` |

- **No status, no purpose** in the `fp:` material: the bank changes both between pending and booked, and then the same payment keeps its key and is updated in place. FullWorth had both inside, which is why it needed so much clean-up.
- **`#n` numbers identical rows of one day in one read:** a counter per `fp:` base, running across the pages of the read, **booked rows before pending ones** in the order the bank gives them. Two real equal payments are two bookings; identical rows are interchangeable, so a changed order moves no data. The `#n` is also why a read's window always starts on a whole day.
- **`transaction_id` is never an identity.** It is not stored.
- **Key upgrade.** A candidate with an `er:` key whose alternative `fp:#n` finds a stored row (and no row has the `er:` key yet) **re-keys that row in place**: the id stays, nothing replaces anything. If a row with the `er:` key exists already **and** one with the `fp:` key, the `fp:` row is a second copy: untouched, it is deleted and `booking_successors` gets `old_id → the er: row's id`; touched, it stays and is `ended` by the er: row (`ended_by_id`). The legacy adoption by `transaction_id` is **not** ported: there are no legacy rows.

#### 6.5.3 What a page does

`BankIngest.Plan(stored rows by key, candidates, remembered pending keys, today)` is pure and gives, per candidate: **insert**, **update**, **same**, **upgrade** (re-key), **skip** (a pending key that a booking replaced within the last 90 days, 6.6) or **held back**. The store applies one page in one transaction under the account lock (3.3), bookings through the same writer a file uses (`raw` sealed, the audit counts only).

- **Update** changes the bank's fields: `status`, both days, `amount`, `currency`, `counterparty` (and its normal form), `purpose`, `mcc`, `counter_iban_token`, `raw`. It writes **only when something differs**, so the second sync of the same data changes nothing, not even `updated_at` (`dev/smoke-bank.sh` checks it).
- **Never** in an update: `note`, `is_ignored`, `transfer_id`, `refund_of_id`, lines, and every owner field a later milestone adds (category, collection, contract). A test lists the owner columns of `bookings` and fails when a new one is not in this list: the one place it is forgotten becomes a red test.
- **Held back:** a booking that has split lines and whose amount the bank now reports differently keeps its amount and its lines (they are the person's) and is counted `held_back`; the run stays a success (decided in B4: a person's split is no fault of the bank, and every sync would otherwise count a failure). A page may show it ("Die Bank meldet einen anderen Betrag").
- **A booked row can become pending again?** It is updated as the bank says; the person's data stays. (A bank that does it is [unconfirmed].)
- **An applied page is not undone** by a later failure of the same read. Nothing is rolled back; a sync has no `import_runs` row and no rollback, because the bank is the truth and the next read puts it right.

### 6.6 Pending against booked

Four things, in this order, inside one account.

**What "untouched" means.** One definition, `BookingStore.Untouched`: a pending row with an empty `note`, not `is_ignored`, no `transfer_id`, no `refund_of_id`, no split lines, and no other booking pointing at it as its refund. **Every later milestone adds its owner fields to this one definition** (a category the person chose, a collection, a contract link); the guard test of 6.5.3 covers it. A row that is not untouched is never deleted by a sync.

1. **A pending row the bank keeps reporting is updated in place** (the same key, a new status, 6.5.3). This is the normal case with an `er:` reference or an `fp:` key: the booking arrives under the **same key** and nothing needs pairing.
2. **The complete-sync rule.** After a **complete** read of an account (no page fuse hit, no error, no refused page) the rows the read **did not see** are resolved: every pending row of the account whose day lies **inside the window** (`day >= date_from`; with no `date_from`, every pending row; **a pending row with no day is outside**, FullWorth's rule) and whose key is not among the keys seen:
   - untouched: **deleted**, and `booking_successors (old_id, new_id = null, old_key)` written: the bank dropped it, it either booked under another key (step 3 pairs those first) or was cancelled;
   - touched: kept and marked `ended_at = now`. It is not counted anywhere (a pending row never is) and the person decides.

   An incomplete read resolves **nothing**: a truncated history may simply not have reached the row. A pending row that comes back clears its mark.
3. **Supersession: pending that the bank keeps reporting although it booked.** Run after step 2's read, on stored rows (also after a partial read: it only looks at what is in the database). `PendingSupersession.Pair` is **ported unchanged with its tests**. A pending row `P` and a booked row `B` of one account match when **all** hold:
   - the same amount **to the cent** and the same currency;
   - `B.day − P.day` is from **−1 to +10** days. *(FullWorth's code and its tests say −1; the first text of this document said "0 to 10, never before". The code is right: a bank's pending day and booking day differ by one across midnight. Corrected here.)*
   - `B.first_seen_at >= P.first_seen_at` (a booking that was already there cannot be the end of a pending row that came later: yesterday's coffee and today's);
   - the **first word, at least three letters,** of `counterparty_norm` is equal; an empty or shorter word never matches.

   One booking replaces **at most one** pending row. The pendings choose in the order oldest day, oldest `first_seen_at`, id; each takes the booking nearest in days, then the older `first_seen_at`, then the id: so two runs decide the same. **Better a duplicate than a lost payment:** when in doubt nothing is paired.
   - `P` untouched: **deleted**, and `booking_successors (P.id → B.id, old_key = P.key)` written.
   - `P` not untouched: kept, `ended_at = now`, `ended_by_id = B.id`.
4. **The remembered key.** The next read may hand over `P`'s key again. A candidate that is **pending** and whose key is in `booking_successors.old_key` for this account within the last **90 days** is **skipped**. After 90 days the row is read as new; a bank does not repeat a pending entry that long.

**A booking id stays valid** (3.2): every delete of a booking a person's data once had (by hand, rollback, the steps above) writes `booking_successors`. This changes the manual delete and the import rollback of milestone 1 in B4 (their tests get the line). `BookingStore.ResolveAsync(userId, id)` answers `Found`, `ReplacedBy(id)` (it follows the chain, at most 5 links), `Gone` or `NeverExisted`; the capability of milestone 8 reads it.

### 6.7 Balances

- Every balance the bank lists is stored **as it sends it**: the ISO 20022 code in `type` (`CLBD`, `ITBD`, `CLAV`, `ITAV`, `XPCD`, `OTHR`, `OPBD`, `PRCD`, `FWAV`, `INFO`, `VALU`: whatever comes; the order of section 4 ranks the known ones and leaves the rest last), `currency` its own, `source = enable_banking`, `as_of = reference_date`, else the day of the read. A reference date in the future is stored as today (a balance is true now); older than a year ahead is not possible by then.
- **Append-only, but not noisy:** a figure is appended only when the latest balance of the same (account, currency, type) differs in amount or `as_of`. The sync every six hours does not write four rows a day for an unchanged account.
- **A balance that cannot be read** (no amount, no currency on it and none on the account) is **counted, never 0**: the run is `partial` (`balance_unreadable`) and the account shows no wrong figure.
- Balances are written **after** the rows of the same read, so a figure is never ahead of its bookings on the page. [A booking that arrives between the two calls shows in the next read.]
- **FinTS** writes `CLBD` (FullWorth wrote `closingBooked`, a name the ranking of section 4 does not know: this is the mismatch of inventory risk 6, closed by writing the ISO code; FullWorth's real data is not read, the owner decided on 2026-11-27 that nothing is taken over).
- **Pending rows never enter a history walk** (4): the walk uses booked rows only.

### 6.8 Errors, rate limits, consent

**Classes** (ported from `EnableBankingErrorClassifier`, 20 tests) and what the run does:

| Signal | Our code | Class | Connection | Run |
|---|---|---|---|---|
| 429 or `ASPSP_RATE_LIMIT_EXCEEDED` | `bank.rate_limited` | rate limit | `rest_until = max(Retry-After, now + bank.rate_limit_rest_minutes)`, `next_run_at = rest_until`; `failures` **unchanged** (not a fault) | ends |
| code with `CONSENT`, `SESSION`, `ACCESS_EXPIRED`, `TOKEN_EXPIRED`, `EXPIRED` (`REVOK` → revoked, `CLOSED` → closed) | `bank.consent_ended` | consent | `state = consent_ended`, `next_run_at = null` | ends |
| `AUTHORIZATION_FAILED`, `AUTHORIZATION_REQUIRED`, `REAUTHORIZE` | `bank.consent_ended` | auth required | the same | ends |
| 401/403 or `UNAUTHORIZED`/`FORBIDDEN` | `bank.app_auth_failed` | application | `state = failing`, `next_run_at = null`: **a person must look** (a bare 401 is not an expired consent, FullWorth quirk 9) | ends |
| `PSU_HEADER_NOT_PROVIDED` | `bank.psu_context` | PSU | `failing` + back-off; a background read can never send the headers, so the code says "press refresh" | ends |
| `WRONG_TRANSACTIONS_PERIOD` | `bank.history_period` | period | after the one narrowing of 6.5.1 | that account |
| 408, 500, 502, 503, 504 (after the 2 retries) | `bank.provider_unavailable` | transient | back-off | that account |
| 400, 404, 422 | `bank.request_rejected` (+ `provider_code`) | invalid | back-off | that account |
| anything else | `bank.sync_failed` | unknown | back-off | that account |

A manual refresh **bypasses `next_run_at` and never `rest_until`**: it answers `429 bank.resting {until}`. A manual refresh meeting a consent that has ended says so first (`bank.consent_ended`), before it asks anything.

**Raw bodies are never returned** (FullWorth's `ProviderApiError` rule). The browser gets our code and, for a rest, the time.

**Consent end.**
- `valid_until` is stored; a person's page shows "endet in n Tagen" from **14 days** before (computed when read, not a state), and the push of milestone 7 uses the same figure.
- The consent ends when the bank says so on a read, or when `valid_until` has passed (the runner marks it without a call).
- **Renewal** is a connect (6.1) with `renews = <old id>`: a **new** connection row with its own state and `renews_id`. The old one is **not touched** until the new one has a session. On finish, the new session's accounts are matched to the old connection's `bank_accounts` by `identity` (the bank's hash is stable across sessions), their `account_id`, `sync` and `latest_booking_day` are **moved** to the new rows (so no duplicate, no new first read, and the choice step is skipped for those), the old connection's remote session is closed (best effort) and the old row deleted. An account the bank no longer lists keeps its Finanzen account and its history and has no bank link. A renewal that is abandoned leaves everything as it was; its `connecting` row goes away with its state.
- A renewed consent does **not** read the whole history again: `latest_booking_day` came along.

**Removing a connection.** `DELETE /api/bank/connections/{id}` sets `state = removed` and **keeps all accounts and bookings** (deleting data is the account's own action). The runner's job `bank_removals` closes the session at the bank until it answers 200, 404 or 410 (a refusal on a session that has already ended counts as done), then deletes the row (`bank_accounts` go with it; the accounts stay, with no bank link). After 7 days of trying it deletes the row anyway and the consent runs out at the bank. No route deletes a connection without this path. Removing takes the connection's lock and answers `409 bank.sync_running` while a read runs (and the run-ending update never touches a `removed` row).

**What B4 decided** (built in `src/Finance/Banks/`: `BankSyncService`, `BankSyncStore`, `BankIngest`, `PendingSupersession`, `SyncCounts`, `EnableBanking/EbRows`, `EnableBanking/TransactionPurpose`; `011_bank_sync.sql`; the runner job `bank_sync`):
- **One read is a transaction per page, planned inside the lock.** `BankSyncStore.ApplyPageAsync` takes the account lock, reads the stored rows by the page's keys and alternative keys, plans with the pure `BankIngest.Plan`, and writes: new rows in one `unnest` statement, `UpdateSql` for a row whose bank fields differ (the one statement that names columns, with a test that no owner column is in it and that every column of `bookings` is the bank's, the person's, or fixed: a new column fails the test until it is classified), a re-key in place for an `er:` row whose `fp:` row is stored, and a merge of a second copy. A row nothing differs in is **not written at all**, not even `updated_at` or the sealed `raw` (a test compares whole rows as JSON before and after). Amounts a person split keep their amount (`held_back`, counted, **not** partial).
- **Keys:** `#n` runs across the pages of one read; booked rows come before pending ones only **within a page** (the later pages are not known when a page is applied). Identical rows are interchangeable, so a changed order moves a status between them at worst. `Seen` keys for the resolution are every key and alternative key of the read.
- **Amounts of a bank are read with the decimal mark only** (`ThreeDigitTail.Decimal`): "1.234" is one euro and 234 thousandths, refused as too precise, never read as a thousand. A currency the bank does not state is the account's; no currency at all refuses the row. An unknown or missing status is refused (`status_unreadable`), `CNCL` and `RJCT` are refused (`status_refused`) and are **not** a fault: every other refused row (an amount, a date) leaves the read **incomplete** (flag `rows_unreadable`), because its key is not among those seen and resolving would delete a payment. A key twice in one read is refused `duplicate_key`. The reasons have their texts `import.reason.<code>` like a file's.
- **The accounts of a read are those stored at the connect** (and moved by a renewal): the session's account list is not read again at every sync, since a session's accounts do not change. `GET /sessions/{id}` is read for its status and for the end of the consent.
- **One read per connection at a time** by a session-level advisory lock on a connection of its own (`bankconn:<id>`); a person's refresh meeting it answers `409 bank.sync_running`, the runner skips. Ownership is checked first (an id of somebody else is "not found"), then the lock, then the state is read again inside the lock.
- **What a run does to its connection:** success sets the next read `bank.min_interval_minutes` (6 h) away, clears the rest and the failures and reactivates a `failing` connection. A rate limit sets `rest_until` to the later of the bank's `Retry-After` and the setting and leaves `failures` alone. A consent that ended, or a status other than `AUTHORIZED`, sets `consent_ended` and nothing is due. A refusal of the application sets `failing` with nothing due. Everything else, and a `partial` run, counts a failure and backs off with `BankRunner.Backoff` (6 h, 12 h, 24 h), `failing` from the third in a row. A refresh by hand sets the cadence from its own success too, for the whole connection, also when it read one account only.
- **Balances are written after the rows, and only after a read that had no error**; a read that ended at the page fuse writes them (the figure is true, the history is what is cut). A figure is appended only when the latest of its account, currency and type differs in amount or day. A reference date in the future is stored as today.
- **The remembered key of 6.6 step 4 covers every untouched pending row the sync deleted**, those a booking replaced and those the bank dropped: a bank that reports such a pending key again within 90 days gets it skipped (a dropped pending row either booked under another key or was cancelled, and showing it again would only be removed once more).
- **A touched pending row is marked once:** `ended_at` is set when it is first resolved, not again; a row ended by a booking keeps `ended_by_id` and is not cleared when the bank still reports it; a row the bank dropped and then reports again has its mark cleared. The person may delete such a row (`DELETE /api/bookings/{id}` is allowed for a pending row with `ended_at`, nothing else of a bank's); `GET /api/bookings` carries `endedAt` so a page can say "Bank meldet nicht mehr". The pages are designed with the owner.
- **Ids that once were** (`booking_successors`): written by the manual delete, the import rollback, the delete of a pending row, the resolution, the pairing and the merge of a copy; `BookingStore.ResolveAsync` answers `Found`, `ReplacedBy` (the chain, at most 5 links), `Gone` or `NeverExisted`. An account that is deleted takes its bookings with it without a successor (only an empty manual account or an import-made account can be deleted).
- **Renewal** is `POST /api/bank/connect {renews}` (the bank, the country and the kind of person are the old connection's unless given): a new `connecting` row with `renews_id`; at the finish the old bank accounts' account, `sync`, `latest_booking_day` and `last_complete_at` move to the new rows with the same `identity` in the transaction that activates the new connection, which is due at once when it has an account to read, and the old connection is deleted in that same transaction (its remote session is closed afterwards, best effort). A renewal that is abandoned (denied, failed) deletes only its own `connecting` row.
- **The runner job `bank_sync`** first ends the consents whose date passed (no call), then reads the due connections oldest first, at most 20, one after another, with trigger `connect` for the first read after the choice. One connection's unexpected exception fails and backs off **that connection only** (`RecordCrashAsync`: a failed run with `bank.sync_failed`, `failures + 1`, the connection's own back-off); the job does not fail as a whole, so one broken connection cannot hold back everybody else's read. `bank.auto_sync` is read by the query that picks the connections (a person without the setting reads); a connection that rests is not picked.
- **Audit:** a failed run writes `bank.sync_failed` with the **class** of the failure and our code, **the first of a streak** (the connection's error code changed), never an amount and never a text. A partial run is not audited; it is in the connection's runs (`GET /api/bank/connections/{id}/runs`, the last 50 are kept) with the counts and the flags of why (`bank.flag.<code>`).
- **Not done in B4, and why:** the audit of a sync that fails for a reason of its own is not repeated while it persists (by design); the FinTS rows come with B5.

### 6.9 FinTS (one bank)

**What is ported, with its tests:** the whole stack of `FullWorth.FinTs` (no package): wire codec and its escaping (`? + : ' @`), message builder, response and segment parser, HTTPS transport (POST of a Base64 body as `text/plain`, **5 minute** timeout, HTTPS enforced), the one bank's profile (id, bank code, BIC, endpoint, capabilities: accounts, balances, transactions, portfolio, TAN, decoupled TAN; **read-only: there is no payment segment**), the HITANS and TAN-method reading, the account element per version, the MT940 reading with `Mt940Information` (structured `:86:`: purpose pieces without a separator, hard wraps at 65 characters are not spaces, counterparty IBAN from `?31`), the MT535 reader, and the error classification (`9340`, `9942` → `pin_wrong`; `9930`, `9931` → `access_locked`; everything else `bank_error` with **all codes logged**, as `9800` hides the real one). About 85 tests; the 17 test files come over (`FinTsWireTests`, `FinTsResponseTests`, `HitansParsingTests`, `Mt940InformationTests`, `Mt535*Tests`…).

**What changes in the port:**
- `TimeProvider` instead of `DateTime.Now` in the two message headers (CODE-05); the clock is the server's local zone (`TimeProvider.LocalTimeZone`, `TZ`), as the bank has always seen it [unconfirmed that local time is needed].
- The product id is the setting `bank.fints_product_id`; **empty: every FinTS connect answers `503 bank.fints_off`** (as FullWorth did).
- Failures are `Result`s (CODE-04), as in 6.2.
- The one-off repair of old rows (`Mt940TextRepairService`) is not ported (no old rows).

**The exact key material.** The key is `fints:<sha256 hex lower>` over this text, UTF-8, joined by `|`, and **a test pins one key computed outside .NET** (as the file key's test does):

```
{booking day yyyyMMdd}|{value day yyyyMMdd}|{amount, invariant, no trailing zeros}|{currency}|{the part of :61: after the amount}|{:86: with every line break as one space, trimmed}
```

then `#n` for identical rows, counted as in 6.5.2. Differences from FullWorth's material, all deliberate because Finanzen has no old rows to keep: **no `pending` flag** (a pending row that books with the same text keeps its key and is updated in place; if the bank rewrites the text it is a new row and 6.6 pairs it); the amount is written **invariant** (FullWorth's interpolation used the culture of the process); the hex is lower case like the file keys. The newline-as-space is kept, because it is how the text has always been read and the structured parser works on the raw text. **Whoever changes this material after the first real read makes the whole history appear twice** (FullWorth, inventory quirk 15): the pin test and a comment say so.

**Connecting and choosing.** `POST /api/bank/fints/connect {login, pin, current?}`: the step-up first (`bank.key`, review finding 11: removing the bank and connecting it again must not skip the PIN's confirmation), then needs the product id; `SynchronizeAsync` (HKIDN + HKVVB + HKSYN with system id `0`) gets the bank's data (BPD/UPD versions, system id, accounts from HIUPD, PIN/TAN rules, TAN methods) and **fetches no bookings**. The connection is saved `connecting` with `provider = fints`, the bank's name and the secret sealed; its accounts (cash accounts and depots) become `bank_accounts` rows with `identity = IbanToken(bank id | IBAN)`, or without an IBAN (a depot) `bank id | account number | sub-account`. Then the same choice step as 6.1 (`new` / existing account / `skip`); a depot becomes an account of kind `depot` and has no balance.

**The TAN state machine.** A TAN is a state of its own with its own actions (FullWorth P1-13). The state lives in `bank_connections.state` and the parked challenge in the sealed `secret`:

| From | Event | To |
|---|---|---|
| `connecting` | HKSYN needs a TAN | stays `connecting`, challenge parked; after the TAN the connect goes on |
| `active` | a sync meets a TAN (`0030`, `3955`; `3076` means exempt and is not one) | **`tan_needed`**, challenge parked, `next_run_at = null`, error `bank.tan_needed` |
| `tan_needed` | `POST …/tan {tan}` accepted | the parked dialog continues, the sync finishes, `active` |
| `tan_needed` | decoupled method (`3955`/`3956`: approval in the bank's app): `POST …/poll`, **one round trip per call** | still pending: stays; approved: as above; refused or timed out: the parked challenge is dropped, state stays `tan_needed` **without** a challenge |
| `tan_needed` | `POST …/challenge` reads it back (text, medium, whether decoupled, the poll time the bank announced) | – |
| `tan_needed` without a challenge | a person's refresh | a new dialog and a **new** challenge |
| `tan_needed` | `POST …/cancel` | the challenge is dropped, state stays `tan_needed` |
| any | `pin_wrong`, `access_locked` | **`failing`, `next_run_at = null`, never retried by itself** (three wrong PINs lock the bank access); a new PIN through `PUT …/pin` (current password, AUTH-10, audited) sets `active` and `next_run_at = now` |
| `active` | other bank error `9xxx` | `bank.fints_<code>`, back-off (6.3) |
| `active` | anything else | `bank.fints_sync_failed`, back-off |

- **The runner never sends a TAN request twice.** A connection in `tan_needed` has no `next_run_at`, so the phone of the person is not asked every six hours. A TAN may arrive in the middle of a sync (cash and depot are one dialog); the sync parks and stops.
- A reconnect would discard the parked challenge, so the TAN state is checked **before** the consent state everywhere (FullWorth quirk 11).
- HKTAN is sent only when the bank announces HITANS version 6 or higher for the active security function; the highest HITANS version wins; one HITANS block carries all methods; a decoupled method is preferred (inventory 4.1).

**What a sync reads.** Same cadence floor and back-off as 6.3. **Cash account:** `HKSAL` → one balance `CLBD`, `as_of` the balance's date; `HKKAZ` for `today − bank.fints_history_days` to today, **re-read on every sync** (no incremental window, idempotent by key), pages by touchdown (`3040`) at most **50**; both booked and the unbooked MT940 (pending); applied page by page and resolved by 6.6 (complete = the touchdown chain ended inside the fuse). The `Extra` product name is not read for a kind any more: the kind is `current` unless the person says otherwise. **Depot:** an account of kind `depot` is made through the normal path first; `HKWPD` with touchdown, **no output currency** (`9210`), the account element capped at version 6 (a depot has no IBAN, `9160`); the MT535 answer is stored as it came in `bank_raw_reports` (sealed, deduplicated by its SHA-256, the **last 10 per account** kept). **Nothing reads the report before phase E**: no holdings, no snapshot, no trade is derived here (1.1: a position is never stored). The shape log of FullWorth (identifiers, never values) is ported.
- A depot that has no IBAN is keyed as above and **never silently dropped** (FullWorth quirk 18); one that cannot be keyed is a `partial` run with a code.
- **Disconnect:** no remote consent exists, so the row is deleted at once (secret and all); accounts and bookings stay.

**What B5 decided** (built in `src/Finance/Banks/FinTs/`; `012_bank_reports.sql`; ported tests in `tests/Finance.Tests/FinTs/`, the new ones in `FinTsFlowTests`, `FinTsRowsTests`, `FakeFinTsBank`):
- **Files.** The stack: `FinTsWire`, `FinTsMessages`, `FinTsResponse` (with the account, TAN-method and MT940 readers), `Mt535Parser`, `Mt940Information`, `FinTsModels`, `FinTsTransport`, `FinTsClient`. Ours: `FinTsBanks` (the one profile), `FinTsKeys` (the key), `FinTsNumber` (numbers), `FinTsRows` (identity and rows for the shared sync), `FinTsSecret`, `FinTsFailure`, `FinTsStore`, `FinTsService` (the flows a person is present for), `FinTsSyncService` (the read), `FinTsEndpoints`. A read is dispatched by `BankSyncService.SyncAsync` (the one entry, so the runner, a refresh and `POST /accounts/{id}/refresh` need no change): it asks `BankSyncStore.ProviderOfAsync` and hands a FinTS connection to `FinTsSyncService`, which uses the same lock, `ApplyPageAsync`, `ResolvePendingAsync`, `SupersedePendingAsync`, `AddBalancesAsync`, `RecordRunAsync` as Enable Banking.
- **What the port changed besides the clock (CODE-05).** `FinTsClient` takes a `TimeProvider`; the local time goes into the two message headers (`FinTsMessages.Build` takes it). `FinTsClient` is created per read, not shared (it remembers the shape of its last message for the log), so it is a transient service behind a `Func<FinTsClient>`. Left out as unused or guessing: the business-level TAN continuations (nothing called them: after a TAN the dialog is closed and the next read opens a new one, as FullWorth's service did), and the fallback that read a `HIWPD` without an MT535 by taking its first number as quantity and its second as price. **Every number goes through `ImportNumber`** (`FinTsNumber`: the decimal comma, no grouping, `10,` is ten): `ImportNumberTests.Only_ImportNumber_parses_a_decimal_in_the_app` forbids another parser, and the ported code had three. The stack throws `FinTsException` inside; `FinTsFailure.Of` turns every exception at the boundary of a service into our code (CODE-04), and nothing else leaves.
- **The profile.** One constant, `FinTsBanks.Default`: id `fints-bank`, name `ING` (the owner decided that the bank's real name is shown, DECISIONS.md), the bank code, the BIC and the published address of the bank (public facts, as FullWorth had them; the BIC is the account's fallback in a message of version 7). The id is part of every account's identity (`FinTsRows.Identity`: an `IbanToken` over `fints-bank|IBAN`, or for a depot `fints-bank|number|sub-account`), so it never changes. The name shown to the person is generic; whether it may be the bank's real name is [open](OWNER-QUESTIONS.md).
- **The key** is `FinTsKeys`: `fints:` and the lower-case SHA-256 hex of the material of 6.9, then `#n` (`BankIngest.FpCounter`, across the pages of one read, booked rows before pending ones). The amount is signed (a debit is `-12.5`). The pin: `Mt940InformationTests.The_key_of_a_booking_is_pinned_by_a_value_computed_outside_dotnet` holds one key computed with `sha256sum` and one with python, and the material of a debit without value day and text; a second test runs the material under three cultures.
- **Connecting.** `POST /api/bank/fints/connect {login, pin, tanMedium?}`: the product id first (empty: `409 bank.fints_off`; the base has no 503, as for 6.2), then at most 5 a minute and person (three wrong PINs lock the access), one FinTS bank per person (`bank.fints_exists`, also a unique index; an attempt left open is replaced), then `SynchronizeAsync` and `OpenAsync`. The open dialog is a real one with the TAN step, because the person is here to approve it and the first read of the runner then needs none. The accounts the bank lists become `bank_accounts` (`provider_uid` empty, `cash_account_type` `CACC` or `DEPOT`, currency as listed, the token of the IBAN and its last four characters, for a depot the last four of its number); an account with neither IBAN nor number is left out and counted in the log. The state is `active` with nothing due, or `connecting` with the challenge parked when the bank wants a TAN; a `connecting` FinTS connection is not in the person's list, and the daily job `bank_callbacks` deletes one left for a day, with its sealed login and PIN (`BankStore.PurgeCallbacksAsync`). The choice is the one of 6.1: `accounts.source` is now the connection's provider (`fints`), `EbData.KindOf("DEPOT")` is `depot`.
- **The TAN.** `GET /connections/{id}/challenge` (the text, the medium, whether it is an approval to poll, the wait the bank announced; not found when none is parked), `POST …/tan {tan}`, `POST …/poll` (one round trip a call; only for an approval), `POST …/cancel`, `PUT …/pin {pin, current}`. The routes of the plan said "GET/POST challenge": there is only a GET; a new challenge is made by the person's refresh (`POST …/sync`), which opens a new dialog. A refresh while a challenge is parked is `409 bank.tan_pending` and asks the bank nothing, and the runner cannot pick a `tan_needed` connection (no `next_run_at`). Details the table of 6.9 left open: a **wrong TAN** leaves the dialog and its challenge as they were (`409 bank.tan_refused`, the person may try again); a poll that fails (refused or timed out) drops the challenge, and a connection that was only being made goes with it; a wrong PIN in a TAN call ends the connection in `failing`. A TAN accepted ends the dialog; a connection that was `connecting` waits for the choice, one that a read had stopped is set due and the runner is woken (the read does not run inside the request, and does not continue the parked dialog: FullWorth's proven way). Every call that talks to the bank takes the connection's lock (`409 bank.sync_running`).
- **The PIN.** `PUT …/pin` needs the step-up (`bank.key`), changes only a connection in `active`, `failing` or `tan_needed`, drops a parked TAN, sets `active`, `next_run_at = now`, wakes the runner, and writes `bank.fints_pin_changed` (never the PIN) to the audit. **A refresh does not retry a refused PIN either**: while a connection is `failing` with `bank.fints_pin_wrong` or `bank.fints_access_locked`, `POST …/sync` answers that code at once and does not call the bank (a manual refresh would otherwise burn the second of three tries); a secret that does not open is `bank.fints_secret_missing` and the person removes the bank and connects it again.
- **The read.** Per linked bank account the bank's account is found by identity in the cached UPD. **Cash:** `HKSAL` → one `CLBD` (the bank's day, a day in the future stored as today), then `HKKAZ` from today minus `bank.fints_history_days` to today (a window the setting clamps to 1–90; every read the same window, no `from` of the previous read), pages by touchdown, at most 50, each applied at once; resolved after a complete read (window = `from`), then paired. **Depot:** `HKWPD` with touchdown (50 pages), the account element capped at version 6 (the client does that), every MT535 answered kept through `FinTsStore.AddRawReportAsync` (sealed, once per content, last 10 per account, the same content again only moves its time), counted as `reports`; one log line per read with the shape of the answer and the number of holdings, a warning when it is zero; **nothing is derived from the report**. A row that is not money (more digits than the currency has, an unknown currency) is refused with the reason of the file readers and leaves the read incomplete. Flags and counts are those of 6.5 (`history_page_limit`, `balance_unreadable`, `rows_unreadable`, `account_sync_failed`; an account the bank no longer lists is `account_sync_failed`, never dropped silently).
- **What a run does to its connection** (`FinTsSyncService.ConcludeAsync`): success sets the next read `bank.min_interval_minutes` away; a TAN is a failed run with code `bank.tan_needed` (audited once per streak, class `tan`), `tan_needed`, nothing due, `failures` unchanged; a wrong PIN or a locked access is `failing`, nothing due, `failures + 1`, class `pin_wrong` or `access_locked`; everything else, and a partial run, backs off (`BankRunner.Backoff`, `failing` from the third). **The code for another bank error is `bank.fints_bank_error` and the bank's four-digit code is the run's `provider_code`**, not `bank.fints_<code>` as 6.9 wrote: a code made from the bank's text cannot have a text of its own (I18N-02, `ErrorTextTests`). Transport failures are `bank.provider_unavailable`, the rest `bank.fints_sync_failed`.
- **Audit and logs.** Audit, by class, never an amount: `bank.connected` (provider, number of accounts), `bank.removed`, `bank.fints_pin_changed`, `bank.sync_failed` (class and our code). The log of a failed dialog has every code the bank sent, the segment it pointed at and the shape of what was sent, and the bank's text with the login and the PIN taken out. The exception text of an unexpected failure is not logged (only its type). `FinTsFlowTests.No_login_PIN_or_TAN_is_in_an_answer_the_audit_a_log_or_the_database_in_the_clear` runs a connect with a TAN, a read with a TAN, a wrong PIN and a new PIN, and looks for the login, every PIN, the TAN and the system id in all answers, all log lines, the audit, the runs, and in the sealed bytes of the secret and of a booking's `raw` (the secret does open under its own row and under no other).
- **Disconnect** (`DELETE /connections/{id}`): the row, its secret and its bank accounts go in the same transaction that audits it; accounts and bookings stay.
- **Tests.** The 17 test files came over with their 85 tests, scrubbed: every depot, name and number of FullWorth's MT535 tests was the owner's real depot and is replaced by an invented one (ISINs `DE000EXMPL01`…, `BEISPIEL-ETF …`, invented quantities that add up), the story texts of the owner's complaints are gone from the comments, the bank's name is gone from the tests, and the sample IBAN is the one of the fixtures (`FixtureTests` insists). `FakeFinTsBank` answers in the wire format of the messages the app reads with its own parser: login and PIN, a cash account (v6) and a depot (v5), the TAN methods (typed, or an approval), what needs a TAN (the identification, the transactions), pages with a touchdown, a locked access; the app's HTTP transport is replaced by it in `FinanceApp`. Isolation test for every new route (`IsolationTests`, with `Covered` extended); the pure parts (`FinTsRowsTests`).
- **Not built, and why:** a fake FinTS in `dev/` for the Docker smoke (the tests already drive the whole flow in memory; a second answerer would be a copy to keep in step); a page for any of it (the owner first); a reader that unifies `Mt940Information` with the file reader's smaller `Information` (the file reader does not need the counterparty's IBAN; milestone 4 pairs two own accounts and settles it); a second FinTS bank (the profile is a constant; a table comes with the second bank).

### 6.10 The fake Enable Banking (development only)

`dev/fake-enable-banking/`: a small ASP.NET program of its own (own `csproj`, in `Finance.slnx` under `/dev/`, **not** in the Dockerfile, not in the image), started by `dev/docker-compose.fake-bank.yml`, a Compose override for development. **Nothing in the app knows it exists** except that, in Development, the setting `bank.base_url` may name another host (6.2). It proves only our side.

- **Start:** `docker compose -f docker-compose.yml -f dev/docker-compose.fake-bank.yml up -d --build`; the service is `fake-bank` on port 8090 (published to the own machine only). `dev/smoke-bank.sh` sets `bank.base_url = http://fake-bank:8090` and `bank.redirect_url = http://localhost:<port>/bank/callback` through the settings API.
- **No key in the repository** (SEC-06): the smoke script makes a fresh RSA key with `openssl genpkey` per run and hands the public half to the fake (`FAKE_BANK_PUBLIC_KEY`); the person's profile gets the private half through the API. The fake **verifies the JWT** (RS256 signature, `kid`, `aud`, `exp`) and answers 401 otherwise.
- **What it serves** (the calls of 6.2): `GET /application` (the app id, `SANDBOX`, `AIS`, the redirect address it was given), `GET /aspsps`, `POST /auth` (returns a link to its own page `/fake/authorize`), `POST /sessions`, `GET/DELETE /sessions/{id}`, and per fixture account `details`, `balances` (`CLBD` and `ITAV`) and `transactions` with paging (`continuation_key`, a page size of 20, an empty page in between) and both strategies, windows honoured. Fixtures: two invented accounts (public sample IBANs), 60 bookings over 90 days, rows with and without `entry_reference`, two identical rows on one day, a pending card payment.
- **The authorize step:** `GET /fake/authorize?state=…` redirects with `302` to `redirect_url?code=<code>&state=<state>` (the smoke script follows it with curl and POSTs the finish itself, as the callback page would).
- **Control calls** (not part of the real API, `POST /fake/…`): `scenario {name}`: `book_pending` (the pending row books **under another key** and is still reported pending: supersession), `pending_vanishes` (the complete-sync rule), `rate_limit_next` (one 429 with `Retry-After`), `end_consent` (the session turns `EXPIRED`), `fail_next {status}` (a 503), `entry_reference_appears` (the `fp:` rows get a reference: key upgrade), `change_amount` (a booked amount differs: held back); `advance {days}` moves the fake's own clock; `GET /fake/log` lists the calls with their time, so the smoke can say "the second sync asked for `date_from` x and no more".
- **Stays small:** about 400 lines, no database, state in memory. The provider's real sandbox is tried once per milestone by the owner's sandbox application (the numbers marked [unconfirmed]).

**What B3 decided** (built in `dev/fake-enable-banking/`, `dev/docker-compose.fake-bank.yml`, `dev/smoke-bank.sh`, `dev/smoke-lib.sh`):
- **The public key comes by a call, not by an environment variable:** `POST /fake/setup {publicKey, appId, redirectUrl, publicUrl}` (the Compose file has no variables, OPS-02, and a literal in a throwaway override would only move the same thing around). The call also gives the fake the address of the app's callback and the address of itself as the person's browser reaches it (`publicUrl`, used in the link `POST /auth` answers with); it clears the fake's state, so a run starts clean.
- **The fake is a project of its own** in `Finance.slnx` under `/dev/` (so the Release build compiles it and keeps it honest), with its own Dockerfile. The app's Dockerfile copies and publishes `src/Finance` only: nothing of it is in the app's image. The Compose override publishes it on `127.0.0.1:8090`; the smoke script publishes it on a free port of its own.
- **A session's account ids change with every session, their hash does not** (like the provider's `identification_hash`), so a renewal is a real test of the move by `identity`. A code works once; `DELETE /sessions/{id}` makes the session `CLOSED`; `end_consent` makes every session `EXPIRED`.
- **Fixtures:** the first account (`Girokonto Beispiel`, the public sample IBAN) has 60 booked rows over 90 days, two thirds with an `entry_reference`, two identical rows without one on one day, and three pending rows (`ER-P1`, `ER-P2`, `ER-P3`); the second (`Tagesgeld Beispiel`, no IBAN: only one sample IBAN is allowed in the test data) has six. Balances are `CLBD` (booked) and `ITAV` (with the pending rows).
- **Scenarios** (`POST /fake/scenario {name, ref, newRef, amount, count, status, days}`, `ref` is an entry reference, default `ER-P1`): `book_pending` (same key, status `BOOK`), `book_pending_new_key` (the pending row is gone, a booked row has a reference of its own), `book_pending_ghost` (the booked row has its own reference **and the pending row is still reported**), `pending_vanishes`, `add_pending`, `change_amount`, `entry_reference_appears`, `rate_limit_next {count}` (429, `Retry-After: 120`), `fail_next {status, count}` (a 503 with `Retry-After: 1`, then it recovers), `end_consent`, `advance {days}`. `GET /fake/log` lists every call with its address (the smoke reads the window the app asked for).
- **Pages:** newest first, 20 to a page, and an **empty page after the first** that still carries a continuation key. The default strategy honours `date_from` and `date_to`, `longest` ignores them.
- **`dev/smoke-lib.sh`** holds what `dev/smoke.sh` and `dev/smoke-bank.sh` share (throwaway project, free port, the helpers, the first account); `smoke.sh` was cut down to what it tests and was run again after the move.

`dev/smoke-bank.sh` (B3 starts it, B4 completes it): connect; choose accounts; first read; **second read changes nothing** (counts, `updated_at`, balances); pending books and is superseded; a pending row vanishes; a rate limit rests and a manual refresh is refused with the time; the consent ends and a renewal keeps the accounts and does not read the history again.

### 6.11 What is taken from FullWorth, and what is left in milestone 2

| Taken, with its tests | From |
|---|---|
| `PendingSupersession.Pair` | `Backend/Modules/Ingestion/PendingSupersession.cs` (pure, no database) |
| The error classes | `EnableBankingErrorClassifier` |
| The client's behaviour (pace, retries, 429, PSU rule, window, `WRONG_TRANSACTIONS_PERIOD`) | `EnableBankingClient`, `BankSyncService` |
| The row parser's rules (sign, counterparty, dates, `XXX`) and `TransactionPurpose` | `BankSyncService`, `TransactionPurpose` |
| The FinTS stack, `Mt940Information`, MT535 reader | `FullWorth.FinTs`, `Shared/Mt940Information.cs` |
| The consent-health words (expiring ≤ 14 days instead of 7, cooldown, error, TAN, expired, revoked, closed) | `BankConnectionConsentHealth` |

| Left behind | Why |
|---|---|
| The Control Panel: automatic registration of the application, its email-link sign-in, the status feed, the RSA key made by the server | a second outbound surface and an email sign-in for something a person does once; the key is made at Enable Banking, the person pastes it (owner question 5) |
| The institution catalogue worker and its table | the list is asked when someone connects and kept a day in memory |
| The separate Banking host, its API key, the loopback calls to a backend, the hand-mirrored DTOs, one process-wide gate | one app, one process, one database (FullWorth quirk 28) |
| `FinTs:HistoryDays` 1–3 650 and every other setting the code clamped | the clamps are the rule now (6.4) |
| The admin menu's publishing of settings into configuration | the base's settings (OPS-03) |
| Legacy global Enable Banking credentials | one application per person, as decided |
| Account de-duplication across providers by IBAN at creation | an account is never made over another's data; a bank account either is new or fills an empty account (6.1) |
| `Mt940TextRepairService`, adoption of `transaction_id` keys | no old rows |
| Transaction details by id, the status filter, `Psu-Geo-Location` | no caller |
| Per-transaction push (`NewBookingNotificationService`) | milestone 7 |
| Sync history that swallowed write failures silently | the run is written and a failure is logged |

### 6.12 Routes, tests and the cut

**Routes** (all under `/api/bank`, session, SEC-04; each has an isolation test):

| Route | What |
|---|---|
| `GET/PUT/DELETE /profile`, `POST /profile/verify` | the application (6.1) |
| `GET /institutions?country=` | the bank's list, or the reason it is empty |
| `POST /connect`, `POST /connect/finish` | 6.1 |
| `GET /connections`, `GET /connections/{id}` | with `state`, `error_code`, `valid_until`, `next_run_at`, `rest_until`, the bank accounts |
| `PUT /connections/{id}/accounts` | the choice |
| `POST /connections/{id}/sync`, `POST /api/accounts/{id}/refresh` | manual, `409 bank.sync_running`, `429 bank.resting` |
| `GET /connections/{id}/runs` | the last runs |
| `DELETE /connections/{id}` | 6.8 |
| `POST /fints/connect`, `GET/POST /connections/{id}/challenge`, `…/tan`, `…/poll`, `…/cancel`, `PUT /connections/{id}/pin` | 6.9 |

**Tests** (TEST-01), on top of section 9: the pure plan (`BankIngest`, `PendingSupersession`, the keys, the upgrade, the window) without a database; the sync against the handler fakes and a real PostgreSQL; **a second sync of the same data changes nothing**; the complete-sync rule with a page fuse (nothing resolved); the state of a connect used once, expired, of another person; the client's pace, retries and no retry on 429 with a fake clock; the JWT signature; the runner's lock (two runners, one works); the back-off with a moved clock; the health signals; the TAN machine; the FinTS key pinned; **no secret, no `session_id`, no PIN, no key, no `raw` in any answer of any bank route and none in the logs** (a test reads the log lines of a whole connect and sync).

**The steps** (BUILD-PLAN, recut in B0): B1 runner, `job_state`, settings rules, health, the expiry job; B2 profile, client, connect and the choice, the callback page; B3 the fake and its smoke for connecting; B4 the sync, ingest, pending, successors, balances, consent end and renewal; B5 FinTS; B6 the review.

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
- a bank connected or removed, and a sync that failed (its class and code, never an amount);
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
  - A **fake Enable Banking** in `dev/` (milestone 2, like Caddy's fake DNS provider) runs from a Compose override for development only (OPS-01, OPS-02); designed in 6.10. Its address is a setting, and http is allowed only to loopback and to a single-label host (6.2). It stays small and proves only our side. The provider's sandbox is tried once per milestone.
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
| 3 | `TransactionRuleEngine`, the Germany catalogue, `TransferDetection` and `TransferRules`, `RefundCandidateScoring` (section 13.8) |
| 4 | `ContractCycle` and the contract detection, price changes, `BudgetCycleCalculator`, `BudgetCarryOverCalculator`, `BudgetAmountSuggestion` (section 14.8) |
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

## 13. Milestone 3: categories, rules, merchants, collections, transfers, refunds, splits

Designed in C0 (2026-11-30, under the owner's mandate of that day) from FullWorth #197, #196 and #218 (they hold questions and no answers: each is answered here, and the answers that are a matter of taste or money stand in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) as "decided without the owner"), inventory data 1.4, 2.4 and 2.6, pages 2.5 to 2.7, 2.12 and 2.13, and FullWorth's code at 0.90.0. The scripts are `014_categories.sql`, `015_merchants.sql`, `016_assignments.sql`, `017_collections.sql`. Code lives in `src/Finance/Categories/`, `Merchants/`, `Collections/`, `Transfers/` and, for refunds and splits, `Bookings/`. The owner's fields on a booking follow the rule of section 0 and the guard of 6.5.3: a sync or an import never writes them.

### 13.1 The data in plain SQL

Every table follows the ownership pattern of section 1: `user_id` with `on delete cascade`, every reference with the owner as a composite key. Colour and symbol are the base's: ten category colours (`--cat-0` to `--cat-9`, `avatar({cat})`) and the symbols of `icons.js`. The server keeps the list of symbol names in one place and a test compares it with the base's file, so a renamed symbol turns red instead of drawing nothing.

```sql
-- 014_categories.sql
create table categories (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  key text not null check (key ~ '^[a-z][a-z0-9]*(\.[a-z0-9]+)*$'),  -- stable dotted key, never changes even when the name does ('housing.rent'); a person's own: 'custom.' + 12 hex digits of the id
  parent_id uuid,
  name text not null,                 -- the person's word for it; seeded in their language, editable
  color smallint check (color between 0 and 9),   -- null: the root's colour
  icon text,
  sort int not null default 0,
  is_default boolean not null,        -- came from the seed
  archived_at timestamptz,            -- hidden from the pickers, still on the bookings that have it
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, key), unique (id, user_id),
  foreign key (parent_id, user_id) references categories (id, user_id) on delete restrict
);
create index categories_parent_idx on categories (user_id, parent_id);
create table category_seeds (         -- the default set is made once per person; a deleted default never comes back (inv. data 3.3)
  user_id uuid primary key references users (id) on delete cascade,
  seeded_at timestamptz not null, language text not null check (language in ('de','en'))
);

-- 015_merchants.sql
create table merchants (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, name_norm text not null,         -- name_norm: Counterparty.Normalise(name)
  color smallint check (color between 0 and 9), icon text,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, name_norm), unique (id, user_id)
);
create table merchant_spellings (     -- every bank text that means this merchant; its own name is one of them
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  merchant_id uuid not null, spelling_norm text not null check (spelling_norm <> ''), created_at timestamptz not null,
  unique (user_id, spelling_norm),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create table merchant_pictures (      -- the person's picture or the fetched logo: one slot, one row; apart from `merchants` so a list never reads the bytes
  merchant_id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  content_type text not null check (content_type in ('image/png','image/jpeg','image/webp')),
  bytes bytea not null check (octet_length(bytes) <= 262144),
  sha256 bytea not null,              -- the ETag and the version in the picture's address
  width int not null check (width between 1 and 1024), height int not null check (height between 1 and 1024),
  source text not null check (source in ('upload','fetched')), source_host text,   -- the host a logo came from: a public fact, kept to say where it came from
  created_at timestamptz not null,
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create table merchant_dismissals (    -- "gehört vielleicht dazu: Nein"
  user_id uuid not null references users (id) on delete cascade,
  merchant_id uuid not null, spelling_norm text not null, primary key (merchant_id, spelling_norm),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);

-- 016_assignments.sql
create table category_rules (         -- the person's rules and what the app learned from a correction: one table, one engine
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  origin text not null check (origin in ('own','learned')),
  priority int not null default 100 check (priority between 0 and 10000),   -- lower first; learned rules have none that matters
  is_enabled boolean not null default true,
  match_field text not null check (match_field in ('any','counterparty','counterparty_norm','purpose','merchant','mcc','iban')),
  match_mode text not null default 'contains' check (match_mode in ('contains','equals','starts_with','ends_with')),
  pattern text not null default '' check (length(pattern) <= 200),          -- empty matches every booking (only the conditions below narrow it)
  merchant_id uuid,                   -- match_field 'merchant'
  iban_token bytea, iban_last4 text,  -- match_field 'iban': the typed IBAN becomes a token at once and is never stored (1.3)
  direction text not null default 'any' check (direction in ('any','in','out')),
  min_amount numeric check (min_amount >= 0), max_amount numeric check (max_amount >= 0),   -- on the absolute amount
  mcc text,                           -- an extra exact condition
  category_id uuid, mark_transfer boolean not null default false,
  stop boolean not null default true,
  created_at timestamptz not null, updated_at timestamptz not null,
  check (category_id is not null or mark_transfer),
  check ((match_field = 'merchant') = (merchant_id is not null)),
  check ((match_field = 'iban') = (iban_token is not null)),
  check (origin = 'own' or (direction <> 'any' and match_field in ('merchant','counterparty_norm') and category_id is not null)),
  unique (id, user_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete restrict,
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create unique index category_rules_learned_merchant on category_rules (user_id, merchant_id, direction) where origin = 'learned' and match_field = 'merchant';
create unique index category_rules_learned_text on category_rules (user_id, pattern, direction) where origin = 'learned' and match_field = 'counterparty_norm';

create table transfer_rules (         -- what a confirmed transfer taught (FullWorth #146): this counterparty on this account, in this direction, goes to that account, or to none of mine
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, counterparty_norm text not null check (counterparty_norm <> ''), direction text not null check (direction in ('in','out')),
  target_account_id uuid,             -- null: an account that is not kept here (cash, a savings account elsewhere): still a transfer, never spending
  updated_at timestamptz not null,
  unique (user_id, account_id, counterparty_norm, direction),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (target_account_id, user_id) references accounts (id, user_id) on delete cascade
);
create table refund_dismissals (      -- "nicht diese Ausgabe"
  user_id uuid not null references users (id) on delete cascade,
  refund_id uuid not null, original_id uuid not null, primary key (refund_id, original_id),
  foreign key (refund_id, user_id) references bookings (id, user_id) on delete cascade,
  foreign key (original_id, user_id) references bookings (id, user_id) on delete cascade
);

alter table bookings
  add column category_id uuid,
  add column category_source text check (category_source in ('manual','import','rule','learned','catalog')),   -- manual and import are the person's (protected); the rest the app may compute again
  add column merchant_id uuid,                              -- derived from the counterparty's spelling; never typed
  add column is_transfer boolean not null default false,
  add column transfer_source text check (transfer_source in ('auto','rule','manual','import')),
  add column counter_iban_last4 text;                       -- the bank's or the file's: only for the "medium" evidence of 13.2, never the IBAN
update bookings set is_transfer = true, transfer_source = 'manual' where transfer_id is not null;   -- milestone 1's only way to a transfer was by hand
alter table bookings
  add constraint bookings_category_pair check ((category_id is null) = (category_source is null)),
  add constraint bookings_transfer_flag check ((transfer_id is null or is_transfer) and (is_transfer = (transfer_source is not null))),
  add foreign key (category_id, user_id) references categories (id, user_id) on delete restrict,
  add foreign key (merchant_id, user_id) references merchants (id, user_id) on delete set null (merchant_id);
create index bookings_category_idx on bookings (user_id, category_id) where category_id is not null;
create index bookings_merchant_idx on bookings (user_id, merchant_id) where merchant_id is not null;
create index bookings_unpaired_idx on bookings (user_id, day) where transfer_id is null and status = 'booked' and not is_ignored;
alter table booking_lines add column category_id uuid, add foreign key (category_id, user_id) references categories (id, user_id) on delete restrict;

-- 017_collections.sql
create table collections (            -- "Sammlung": a trip, a project; a second assignment beside the category (#218)
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, name_norm text not null, note text not null default '',
  color smallint check (color between 0 and 9), icon text,
  starts_on date, ends_on date check (ends_on is null or starts_on is null or ends_on >= starts_on),   -- a hint for the page, never a rule for what belongs
  status text not null default 'active' check (status in ('active','completed','archived')),
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, name_norm), unique (id, user_id)
);
create table booking_collections (
  user_id uuid not null references users (id) on delete cascade,
  collection_id uuid not null, booking_id uuid not null, added_at timestamptz not null,
  primary key (collection_id, booking_id),
  foreign key (collection_id, user_id) references collections (id, user_id) on delete cascade,
  foreign key (booking_id, user_id)    references bookings (id, user_id)    on delete cascade
);
create index booking_collections_booking_idx on booking_collections (user_id, booking_id);

create view counted_rows as           -- what every sum reads (13.2 "Counted rows"): budgets, collections, later the analysis
  select b.user_id, b.id as booking_id, l.id as line_id, b.account_id, b.day, b.status, l.amount, b.currency,
         l.category_id, b.merchant_id, null::uuid as original_account_id
  from bookings b join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id
  where not b.is_ignored and not b.is_transfer
  union all
  select b.user_id, b.id, null, b.account_id, b.day, b.status, b.amount, b.currency,
         case when b.refund_of_id is null then b.category_id else orig.category_id end, b.merchant_id, orig.account_id
  from bookings b
  left join lateral (select o.account_id, coalesce((select l.category_id from booking_lines l where l.booking_id = o.id and l.user_id = o.user_id
                                                    order by abs(l.amount) desc, l.sort, l.id limit 1), o.category_id) as category_id
                     from bookings o where o.id = b.refund_of_id and o.user_id = b.user_id) orig on b.refund_of_id is not null
  where not b.is_ignored and not b.is_transfer
    and not exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id);
```

`bookings.category_source` is null exactly when there is no category. `is_transfer` is true exactly when a source says so (`transfer_id` set means it is one). Only the owner columns of the booking change: `BookingStore.OwnerColumns` gets `category_id`, `category_source`, `merchant_id`, `is_transfer`, `transfer_source` (the guard test of 6.5.3 turns red until it does), and `counter_iban_last4` is one of the bank's fields (it is in `UpdateSql`, where the same test classifies it).

**What "untouched" gets** (6.6, the one definition `BookingStore.Untouched`): a person's work on a pending row is now also a category with source `manual` or `import`, a transfer with source `manual` or `import`, and a row in `booking_collections`. A category that the app computed, a merchant and a transfer by `auto` or `rule` are not the person's work: a pending row that only has those is deleted by the sync as before, and the booking that replaces it gets them again by the same rules.

### 13.2 The rules

**Categories.**
- **The seed.** On the first read or write of a person's categories `CategoryStore.EnsureSeededAsync` inserts the marker in `category_seeds` (`on conflict do nothing`) and, only if the marker was new, the default set in the person's language (the base's language setting, else German), in one transaction. A default the person deletes never comes back; a key added to the set in a later version is not added to anyone's tree (FullWorth's rule, inv. data 3.3).
- **The set** is FullWorth's `DefaultCategoryNames` without its grocery sub-tree: 22 roots (`income housing food transport vehicle shopping health insurance subscriptions leisure travel education family pets cash fees taxes donations savings debt transfers other`) and their second level, about 70 keys, names in German and English. The 18 keys under `food.groceries.*` are for receipt items and belong to Belege (each app has its own categories, SCOPE).
- **Identity is the key, never the name.** Rules and the catalogue name a category by key or id; the person renames and moves freely. The tree is at most four levels deep, and a move that would make a category its own ancestor is refused (`category.cycle`); the composite key alone cannot see that, so the store walks the parent chain.
- **Archive, merge, delete.**
  - A category is archived (hidden from pickers) or merged into another one: `CategoryStore.MergeAsync(source, target)` moves, in one transaction, its bookings, split lines, rules and budget scopes (the wider `include_children` wins), its children, then archives or deletes the source. FullWorth's merge touched eight tables and had a guard against the live schema (`CategoryMergeStore`); here a test asks the database which columns reference `categories` and fails for one the merge does not move.
  - Delete is allowed only while nothing references the category (`on delete restrict` says so; the answer is `category.in_use` with the counts).
  - Neither changes a booking's `category_source`.
- A parent's colour and symbol are the default of its children.

**The catalogue** is FullWorth's `GermanyCategorizationCatalog`, ported as it is (238 lines, 53 entries: brand phrases matched as token phrases against the normalised counterparty, the most specific first, intermediaries such as PayPal and Klarna never treated as merchants; text patterns for the description; a direction per entry) with its 11 tests. It yields a **key**, and the key is resolved to the person's active category by falling up the dotted path (`a.b.c`, `a.b`, `a`) until one exists (inv. data 2.6). If none exists the catalogue says nothing. The merchants and keywords are public facts about companies (SEC-06 is not touched); the list is code, so it is the same for every installation and a change is a release, not a setting.

**A rule matches** (`CategoryRule.Matches`, pure, ported from `TransactionRuleEngine.MatchesRule` with its 9 tests):
- direction `in` needs `amount > 0`, `out` needs `amount < 0`; `min_amount` and `max_amount` compare the absolute amount; `mcc` is an exact, case-insensitive condition;
- the text is the field the rule names: `counterparty` (the raw text), `counterparty_norm`, `purpose`, `mcc`, or `any` (counterparty, its normal form, purpose and MCC joined by a space, the empty ones left out); `merchant` compares the booking's `merchant_id`; `iban` compares `counter_iban_token`;
- a text compares case-insensitively with `contains`, `equals`, `starts_with` or `ends_with` after trimming both sides; **an empty pattern matches every booking** (so a rule can be only "amount from 500 €, outgoing"); a missing text never matches a non-empty pattern;
- **the typed IBAN of an `iban` rule becomes `IbanToken` and last four characters at once**, and the answer shows only the last four (1.3).

**The order** (`Categorizer.Decide`, pure, one function that the ingest, the recategorising and the preview all call, so the three can never differ, inv. data 3.3):

| Step | What | Source written |
|---|---|---|
| 0 | **The gate.** A booking whose `category_source` is `manual` or `import` is never changed by anything automatic. A person's own act (a click, a bulk action) is the only way past it | |
| 1 | The person's rules (`origin = own`, enabled) in order of `priority`, then `created_at`, then id. A match sets the category and `mark_transfer`; if the rule has `stop` (the default) the evaluation ends, otherwise a later match overrides: FullWorth's semantics, ported with their tests | `rule` |
| 2 | Learned rules (`origin = learned`): the one on the booking's merchant first, then the one on its normalised counterparty, each for its direction | `learned` |
| 3 | The built-in catalogue | `catalog` |
| – | Nothing matched: no category, `category_source` null | |

A rule beats everything automatic, and the gate beats every rule: this is the order BUILD-PLAN named (the person's rule, learned, what the person set stays, built-in), with "stays" as a gate in front instead of a layer, because FullWorth's reapply did exactly that (it skips `manual` and nothing else, `CategoryStore`). **FullWorth's instance-wide merchant mapping** (`InstanceMerchantMapping`, confidence ≥ 0.80, fed by the abolished cloud) **and the legacy `cloud` source are left behind**: Finanzen has no source of cross-installation knowledge, and no installation holds a row with that source. Suggestions from an AI (milestone 7) arrive as proposals; accepting one is the person's act and writes `manual`.

**Learning.** Changing a category by hand offers "Immer so zuordnen" with the number of other bookings it would change. Switched on, it writes a learned rule (on the booking's merchant if it has one, else on its normalised counterparty, for its direction; the younger decision replaces the older) and applies it to the bookings that are not protected. The rules page lists learned rules apart and lets the person delete one.

**Merchants.**
- **Normalisation** is `Counterparty.Normalise` (upper case, every run of non-alphanumerics one space), the one place (inv. data 2.6).
- **Recognition.** `MerchantIndex` holds every spelling of a person. A counterparty is cut into tokens and every run of at most 12 consecutive tokens is looked up; **the longest match (by characters) wins, then the older spelling**. FullWorth tested a plain substring of the normalised text, so `ALDI` matched `ALDIANA`; the run of tokens is the rule the catalogue already used, and a test pins `ALDI` against `ALDIANA`. A counterparty with no spelling has no merchant.
- **Spellings** are unique per person. A merchant's name is its first spelling, and a rename adds the new name as one more. Adding a spelling recomputes the merchant of the bookings that contain its phrase (found by a `like` on the normalised text, decided by the same index); removing one or deleting or merging a merchant recomputes the bookings that had it. Merging moves the spellings, the picture if the target has none, and the rules.
- **Merchants are made by the person**, from a booking ("Empfänger bearbeiten": the counterparty becomes the first spelling) or on the Händler page. Nothing makes one by itself and no list of brands is fetched. The page offers the counterparties that occur most often without a merchant, so the start is not empty.
- **Proposals ("gehört vielleicht dazu").** A counterparty without a merchant is proposed for a merchant when `ContractIdentity.Matches` says they are the same provider: equal after folding German umlauts and dropping legal suffixes (`AG GMBH KG OHG SE SA SAS BV NV INC LTD LLC PLC AB`), or one contains the other with spaces removed and both are at least 6 characters (FullWorth's rule for contracts, one function for both: it moves to `Counterparty.ProviderKey` and `Counterparty.SameProvider` with its tests). The person answers Dazunehmen (adds the spelling) or Nein (`merchant_dismissals`, so it is not proposed again).
- **The merchant's category** is a rule: setting it in the merchant's dialog writes a rule of `origin = own`, `match_field = merchant`, with the category, so the Regeln page shows it and it follows the order above. There is no second place a merchant holds a category.

**Transfers** (inv. data 2.4):
- **What a transfer is.** A booking with `is_transfer`. It is **never spending and never income**: `counted_rows` leaves it out, and so do budgets, collections and the later analysis, whatever its category. Two legs share a `transfer_id`; a transfer to an account that is not kept here (cash, a savings account elsewhere) has none. It keeps its category if it has one; `savings` and the like are still usable.
- **Detection** (`TransferDetection`, pure, ported with its 5 tests):
  - candidates: booked (**never pending**: a pending row may re-key), no `transfer_id`, not ignored, amount not 0, a day;
  - two candidates are counterparts when their accounts differ, the currency is the same, the amounts are exactly opposite, and the days are **at most 3 apart**;
  - the evidence is the account reference: the booking's `counter_iban_token` equals the other account's `iban_token` (one point each way). **A pair is linked by itself only when** there is evidence, both sides name each other as their best, and each has exactly one best (mutual and unique);
  - a pair without evidence that is mutual and unique is only offered for review: `high` (evidence, or a pair the person confirmed before, see below), `medium` (the counterparty's last four characters equal the other account's last four, from `counter_iban_last4` and `accounts.iban_last4`), `suggested` (amount, currency and days only);
  - **a pair the person confirmed before is linked by itself** when both legs' rules name each other (`transfer_rules` both ways), **and the days may then be up to 7 apart**: the case FullWorth's #146 wrote down and its code never reached (a counterpart four days later). The 7 is new, not ported.
- **Accounts need a reference to be found.** `accounts.iban_token` and `iban_last4` exist for a bank account. For a file or manual account C3 sets them from the reference a file names (a Finanzguru `Referenzkonto`, a statement's `:25:`, a CAMT `Acct`) when the person maps the file to that account, and from an optional field "IBAN" in the account's dialog, which is turned into a token and last four characters at once. Without any, the account is matched only by amount, currency and days, and every pair is a review.
- **Memory** (`transfer_rules`): linking a pair by hand or confirming a suggestion writes a rule on each leg (this counterparty on this account in this direction goes to that account); marking one booking as a transfer to "a Konto, das ich hier nicht führe" writes a rule with no target. The younger decision replaces the older. A rule with no target **marks later bookings as transfers by itself** (`transfer_source = rule`); FullWorth only suggested them again and again. Rules are listed and deleted on the Regeln page.
- **Unlinking** removes the `transfer_id` and the transfer mark of both legs; the rules stay until the person deletes them (and a rule with no target would mark a leg again, which is why the Regeln page lists them).
- **Finanzguru**: a row with `Analyse-Umbuchung` is `is_transfer` with source `import` and no partner; it is paired by the rules above if its other leg is read later.

**Refunds** (inv. data 2.4):
- **Reverse mode only.** A refund is a booking with `amount > 0` and `refund_of_id` on an outgoing booking of the same currency (never itself, never another refund). It **reduces the spending of the category of the original** (`counted_rows` gives it the original's category, with the largest line's category when the original is split). The other two modes of FullWorth (`exclude`, count as income) are left behind: nobody set them.
- **A refund never widens a report**: `original_account_id` is in the view, and a report filtered to accounts counts a refund only if the original's account is among them.
- **Spending of a figure is `max(0, −Σ signed amounts)`** of its outgoing and refund rows: refunds are positive and reduce it, and a figure with more refunds than spending is 0, never negative (FullWorth's `Spend = max(0, expense − refund)`, inv. data 2.4).
- **Suggestions** (`RefundCandidateScoring`, pure, ported with its 6 tests): for a positive booking, outgoing bookings of the same currency in the 180 days before it, minus the dismissed ones, scored: exact amount (to 0.01) **45**, else a refund not larger than the original **15** (possible partial refund); same merchant **30** (merchant, else the same normalised counterparty); days apart ≤ 7 **15**, ≤ 30 **10**, ≤ 90 **5**; the refund's text holds `REFUND`, `ERSTATT`, `RÜCKERSTATT`, `RUECKERSTATT`, `RETOURE` or `RETURN` **5**; under **20** it is not offered; shown as `strong` from 75, `good` from 45, else `possible`, best first. The 50 points for the same purchase need Belege and wait for its capability. It is only a suggestion; the person links.
- **Linking** sets `refund_of_id` (the column of milestone 1), copies the original's collections to the refund, and is one transaction under both accounts' locks (taken in the order of their ids). A pending row that is linked is touched (6.6).

**Splits** (`booking_lines`, inv. data 2.4):
- **When a booking has lines, every sum reads the lines and never the booking** (`counted_rows`). A line has an amount, a category and a note.
- **The lines add up to the booking's amount to the cent**, in its currency (`split.sum_mismatch` otherwise; the editor shows the rest and fills the last line). At most 50 lines, none of amount 0, at least two (one line is a category, so it is refused), none on a refund or on a booking that has a refund pointing at it from a line of its own (`split.refund`). A line of the opposite sign is allowed (a deposit inside a purchase).
- `PUT /api/bookings/{id}/lines` replaces all lines at once under the account's lock. Removing them gives the booking's own category back. A line is always the person's: no automatic step writes a line's category, and a sync that reports another amount for a split booking keeps it and counts `held_back` (6.5.3).

**Collections** (#218):
- **A second assignment beside the category.** It is a list of bookings, **not** a place money is counted: a booking may be in several collections, so **sums are never added across collections** and the page says so in words.
- **Membership is the booking's, not a line's** (the answer to #218 question 3). A split booking counts with its whole amount in each collection it is in.
- **The sum of one collection**, per currency: Σ amounts of its booked, not ignored, not transferred bookings, the outgoing and the incoming apart, each booking once; pending rows are listed, marked and not summed. **No sum across currencies before the rates of milestone 5**; then `Sum` makes it `Complete` or `Incomplete(currencies)` and the page names them (money rules, section 2).
- **Dates and status** are hints: `starts_on`/`ends_on` open the "add bookings" list on the right days, `status` only sorts (active, completed, archived). Deleting a collection removes the memberships and nothing else (a confirm says so).
- **No receipts here.** Belege has tags of its own (SCOPE); a link between the two is a later capability.

**Counted rows.** `counted_rows` (13.1) is the one definition of "what a sum counts": a booking or its lines, never an ignored one, never a transfer, with a refund under its original's category. It carries `status`: **budgets and collections count booked rows only; a forecast counts pending ones as already spent** (14.4). Everything that sums (milestone 4's budgets, milestone 6's analysis) selects from it, and a test fails for a store that sums `bookings.amount` for a report (a source scan of `sum(` outside `counted_rows` and the balance code).

### 13.3 How a booking gets its assignments

**One writer.** Three places insert a booking today (`ImportStore`, `BankSyncStore`, `BookingStore.AddManualAsync`). Step C1 makes them one `BookingWriter.InsertAsync`, and a source test fails for any other `insert into bookings`. Everything below happens inside it, so **a booking has its category, its merchant and its transfer mark the moment it exists**, whichever way it came.

1. The writer loads the **assignment context** of the person once per apply or per sync page (`AssignmentContext.LoadAsync`): the categories (id by key), the enabled rules ordered, the merchant index, the transfer rules and the account tokens. A page of 2 000 rows costs six small queries, not 2 000.
2. For each new row: **merchant** (`MerchantIndex`) → **transfer rule with no target** (account, normalised counterparty, direction) → **`Categorizer.Decide`** → in milestone 4 the **contract** (14.3) → `insert`. A rule with `mark_transfer` sets the transfer by `rule`.
3. A row that **enriches** an existing booking (3.2: the one-to-one match of a Finanzguru file) gets the file's category and transfer mark with source `import`, unless the existing booking is protected; its own lines are added if it has none.
   - **The file's category text** (Finanzguru's `Analyse-Hauptkategorie` and `Analyse-Unterkategorie`, the only reader that has one) is matched to the person's categories by name, case-insensitively, the subcategory first and then the main category, **after** the seed. A text that matches none makes **one category of the person's own** (`custom.…`, named as in the file, no parent, once per text), so a first import also fills the tree the person will work with; FullWorth did the same (inv. pages 9.3). A row's category then has source `import`; the lines of a split get theirs the same way (until now the text was the line's note).
   - `Analyse-Umbuchung` marks the booking `is_transfer` with source `import` and no partner.
4. A row that a sync **updates** (6.5.3) is judged again only when its counterparty, purpose, amount or MCC changed: the merchant is derived afresh, and the category only if its source is not protected. The update statement still names no owner column; the assignment is its own statement afterwards, in the same transaction.
5. **After the commit**, `TransferService.DetectAfterAsync(userId, accountIds)` looks for pairs between the new rows and the unlinked rows of other accounts (13.2) and links them in a transaction of their own, taking the two accounts' advisory locks **in the order of their ids** (the apply holds only its own account's lock, so a second lock inside it could deadlock with another apply) and checking again inside that both are still unpaired.
6. **Supersession keeps the person's work** (6.6 step 3): when a booking replaces a pending row that was touched, a category with source `manual` and the collections of the pending row move to the booking if it has none of its own, in the same transaction.
7. **Pending rows are assigned too**, so the row looks right while it waits.

**What recategorising does** (`POST /api/rules/reapply`): every booking that is not protected is decided again by `Categorizer.Decide` after a **dry run** (`{changes: n, protected: m, examples: [...]}`, the first 20 changes), and the apply is one batch per account under that account's lock, 2 000 rows to the statement. It is in the request, not in the runner; `dev/measure.sh` gets the target **100 000 bookings under 20 s**, and a miss moves it to the runner instead of changing the rule. Audited with the counts (`rules.reapplied`).

### 13.4 The background runner

**Milestone 3 adds no job on a timer, and says why:** every assignment happens in the writer, so the runner's `bank_sync` job (6.3) already assigns what it reads, and a person's action (a rule, a merchant, a transfer) changes what it changes in its own request. A timer would only make the page lag behind the person's last click. Two things are deliberately **not** done by the runner: catalogue updates (the list is code) and fetching logos (only on a person's action, DECISIONS.md).

### 13.5 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`. Lists come in pages (LIST-01); a small list that is always read whole (categories, merchants without pictures) is not paged and says so.

| Route | What |
|---|---|
| `GET/POST /categories`, `PUT/DELETE /categories/{id}`, `POST /categories/{id}/merge`, `POST /categories/{id}/move` (up, down, parent) | the tree, with the number of bookings per category; seeding on first read |
| `GET/POST /rules`, `PUT/DELETE /rules/{id}`, `POST /rules/preview`, `POST /rules/reapply {dryRun}` | own and learned rules; the preview answers "passt auf n von m" with three examples |
| `GET/POST /merchants`, `GET/PUT/DELETE /merchants/{id}`, `POST /merchants/{id}/merge`, `POST/DELETE /merchants/{id}/spellings`, `GET /merchants/proposals`, `POST /merchants/{id}/proposals {spelling, accept}` | merchants with their spellings and counts; `GET /merchants?lite=1` is what the list page keeps in memory (id, name, colour, symbol, picture version) |
| `GET/PUT/DELETE /merchants/{id}/picture`, `POST /merchants/{id}/picture/fetch {domain}` | 13.7 |
| `GET/POST /collections`, `GET/PUT/DELETE /collections/{id}`, `GET /collections/{id}/bookings`, `POST/DELETE /collections/{id}/bookings {ids}` | the sums per currency come with the collection |
| `PUT /bookings/{id}/category {categoryId, learn}`, `GET /bookings/{id}/learn-preview`, `PUT /bookings/{id}/lines`, `PUT /bookings/{id}/collections {ids}`, `PUT /bookings/{id}/transfer {mark, targetAccountId?}`, `PUT /bookings/{id}/refund-of {id}` | one route per owner field; the booking's `PUT` keeps note and ignore |
| `GET /bookings/{id}/refund-candidates`, `POST /bookings/{id}/refund-candidates/dismiss` | the scoring of 13.2 |
| `POST /bookings/bulk {ids (at most 500), action, …}` | `category`, `confirm_category`, `collection_add`, `collection_remove`, `ignore`; the answer counts what changed and what stayed (protected, not found) |
| `GET /transfers/candidates`, `POST /transfers/link {firstId, secondId}`, `POST /transfers/unlink {id}`, `POST /transfers/detect {apply}`, `GET/DELETE /transfers/rules` | review, link, detect again (after an account got its IBAN) |
| `GET /bookings` | gains `categoryId`, `categorySource`, `merchantId`, `collectionIds`, `isTransfer`, and the filters `categoryIds` (with children), `collectionId`, `merchantId`, `unconfirmed`, `transfers` |

Ids in a bulk request that are not the person's are counted as "not found", never as an error that names them. `X-Base: 1` and `Origin` as everywhere.

**Also in this milestone.** *Audit* (section 8; the detail names the subject and counts, never an amount or a text): `category.merged`, `category.deleted`, `rules.reapplied`, `merchant.merged`, `merchant.picture_*`, `collection.deleted`, `transfer.linked` and `transfer.unlinked` when a person did it. *Erasure*: all of it hangs on `users` (AUTH-12); pictures go with their merchants. *Export* (11) gets the categories with their keys, the rules (an IBAN rule keeps its token and last four characters, which a re-import cannot use: it is named in the file's notes), the merchants with their pictures, the collections and their members. *Sharing* (7): categories, rules, merchants and collections belong to the person, not to the account; a person who sees a shared account gets each booking with its category's name, colour and symbol resolved by the owner's tree, and no rule, merchant or collection of the owner.

### 13.6 What Buchungen shows

- **Every row:** the round mark in the order of PAGES (the merchant's picture, else the category's symbol on its colour, else the initial) and, on a wide screen, **the category as a chip** tinted in its colour that opens the picker. Marks of one look: *Umbuchung* (with the other account's name when paired), *Aufgeteilt*, *Erstattung*, *In Sammlung* (a count). A category the app guessed (source `rule`, `learned` or `catalog`) is shown plain; one the person set or confirmed has a small tick in the chip. The filter "Kategorie prüfen" lists exactly the unconfirmed ones; "Bestätigen" (one or many) sets `manual` without changing the category.
- **The booking's dialog** gains, in this order: *Empfänger bearbeiten*; Kategorie (chip, picker, "Immer so zuordnen"); Sammlungen; Umbuchung (the candidate counterpart with Verknüpfen, or "Ist eine Umbuchung" / "Konto nicht hier geführt"); Erstattung (candidates with a word for their strength, or "Erstattung von …"); Aufteilen (the lines editor with the rest shown).
- **The filter dialog** gains category (several, with children), collection, merchant, "Kategorie prüfen", "nur Umbuchungen".
- **The data it needs is small:** the list carries ids; the page keeps the categories (one call) and the lite merchants in memory, so a row never costs a join.

### 13.7 The merchant picture and the logo fetch

The rules of [DECISIONS.md](DECISIONS.md) hold as written; this is how they are built (`Merchants/PictureStore`, `PictureFetcher`, `PictureCheck`). The order of the sources in the app is PAGES': the person's own picture or the fetched logo (one slot), the category's symbol, the initial. A **round** mark everywhere; the image is cut to the circle with `object-fit: cover`.

**The picture itself** (upload and fetch share `PictureCheck`, one function):
- **Checked by its bytes, never by the name or the header:** a PNG (8-byte signature, `IHDR`), a JPEG (`FF D8`, the size from the first frame marker), a WebP (`RIFF`…`WEBP` with `VP8 `, `VP8L` or `VP8X`). The type that is kept is the one the signature says. Anything else, **every SVG**, and every GIF is refused (`picture.type_refused`).
- **At most 256 KB and at most 1 024 × 1 024**, read from the file's own header; **and at least 64 × 64 and not wider or taller than 1.25 : 1** (new, not in DECISIONS: a 16 px favicon is a blur in a 40 px circle, and a wide wordmark is unreadable there, the lesson of FullWorth Cloud's brand plan). A person's own upload is held to the first limits and to the size only, not to the shape: it is their choice.
- **Nothing is decoded or re-encoded** (CODE-02): the bytes are stored as they are. The browser decodes them, which is why the limits are on the header and the size.
- **Per person at most 64 MB of pictures** (`picture.quota`; new: a bound so a loop cannot fill the volume).

**Serving:** `GET /api/merchants/{id}/picture` with the session; `Content-Type` exactly the stored one, `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`, `ETag` = the hash, `Cache-Control: private, max-age=0, must-revalidate`; the address in the page carries `?v=<first 8 hex of the hash>` so it is cached hard and renewed with the picture. `img-src 'self'` is enough; no `data:` or `blob:`.

**The fetch** ("Logo holen", only a person's action, never while a page is shown; the instance setting `merchants.logo_fetch`, `Bool`, default `true`, lets an administrator switch every outbound call of this kind off, OPS-03):
1. **The domain is typed by the person**, nothing is guessed from the merchant's name and no search runs (PAGES: no image search). It is cut to the host, lower-cased, converted to punycode, and must have at least one dot and valid labels, at most 253 characters, **no port, no user information, no IP literal, no `localhost`**, and not end in `.local`, `.internal`, `.localhost`, `.test`, `.invalid` or `.lan` (`picture.domain_invalid`).
2. **The address is built by the app:** `https://<host>` plus a fixed list, in this order, stopping at the first that passes: `/apple-touch-icon.png`, `/apple-touch-icon-precomposed.png`, `/android-chrome-512x512.png`, `/android-chrome-192x192.png`, `/favicon-196x196.png`, `/favicon.png`. The page's own HTML is **not** read to find the icon: a `<link>` would let the other site choose the address. (FullWorth's list was six SVG paths; SVG is refused here.) Reading the page for `rel=apple-touch-icon` is a better hit rate bought with a parser and a site-chosen address; it is an idea (IDEAS.md), not part of this build.
3. **Public addresses only, checked where it counts:** a `SocketsHttpHandler` whose `ConnectCallback` resolves the host itself, **refuses the connection unless every address it got is public**, and connects to the address it checked (so a name that changes between a check and the connect, DNS rebinding, buys nothing). Refused: loopback, `0.0.0.0/8`, private `10/8`, `172.16/12`, `192.168/16`, link-local `169.254/16` (the cloud metadata address), carrier-grade `100.64/10`, benchmark, documentation and multicast ranges, and the IPv6 equivalents (`::1`, `::`, `fc00::/7`, `fe80::/10`, `ff00::/8`, IPv4-mapped and IPv4-compatible forms judged by the IPv4 inside). One function, `PublicAddress.Is(ip)`, with a table test of all of these and of their IPv4-mapped forms.
4. **https only, port 443 only.** **No automatic redirect.** A redirect (301, 302, 303, 307, 308) is followed by the app by hand **at most 3 times**, and each `Location` is resolved against the current address and put through the rules above again (https, valid host, public address at connect); a redirect to http, to a literal IP, to another port or to a private name ends the attempt (`picture.address_refused`).
5. **Small and quick:** 8 s per request and 20 s for the whole fetch (`TimeProvider`); `Accept: image/png, image/jpeg, image/webp`; **automatic decompression off** (a compressed body is not a bomb here); no cookies, no credentials, a fixed `User-Agent` of the app's name; the body read through `BoundedBody` up to 256 KB + 1 byte, and a declared `Content-Length` above 256 KB ends the attempt at once; the answer must be `200` with an image type in its header (a hint only; the bytes decide in step 6).
6. **Checked before it is kept** by `PictureCheck` as above, then stored and the old picture replaced (the dialog says first that it will replace one). **Nothing of the person leaves:** only the host is asked; the other site sees the server's address and the fixed `User-Agent`, and the dialog says so.
7. **Limits and answers:** at most 10 fetches a minute and person (in memory, like `connect/finish`, 6.1) and 2 at a time for the instance; failures are codes with texts: `picture.domain_invalid`, `picture.address_refused`, `picture.not_found` (every path answered but none was a usable image), `picture.unreachable`, `picture.too_large`, `picture.type_refused`, `picture.dimensions`, `picture.not_a_mark`, `picture.quota`, `picture.fetch_off`. No body, address or exception text of the other site leaves.
8. **Audit** (`merchant.picture_set`, `merchant.picture_fetched` with the host, `merchant.picture_removed`): never the bytes. A test reads the log of a whole fetch and finds no address beyond the host.

**The upload:** `PUT /api/merchants/{id}/picture` takes the bytes as the body (`.WithMaxBody(262 144 + 1 024)`, SEC-04), the same `PictureCheck`, the person's choice of shape. On a phone the file field offers the camera (`capture`); the choice is the base's `fileDrop` or a plain file button.

**"Logo is wrong"** is *Bild entfernen*: there is no shared catalogue to reject a logo from (FullWorth's `brands/reject`), so there is nothing to teach.

**Tests** use a handler fake and an address-resolver fake, no network: the fixed paths in order, a redirect to http, to `127.0.0.1`, to `10.0.0.5`, to `169.254.169.254`, to a name that resolves to a private address and to its IPv4-mapped IPv6 form, a fourth redirect, a body one byte over 256 KB, a `Content-Length` over, an SVG answered as `image/png`, a PNG answered as `text/html`, a JPEG whose header says 4 000 × 4 000, a wordmark, a 32 px icon, a gzip answer, a slow answer (the clock moves 9 s), the quota, and that **no log line, audit entry or answer holds more than the host**. The real fetch against a public site is tried once by the owner and is written in STATE.md as not checked by the build.

### 13.8 What is taken from FullWorth, and what is left in milestone 3

| Taken, with its tests | From |
|---|---|
| `TransactionRuleEngine`: the order of rules, `stop`, the matching, the key resolution up the dotted path | `Categories/TransactionRuleEngine.cs`, 9 tests |
| `GermanyCategorizationCatalog`, `DefaultCategoryNames` (without the grocery sub-tree) | `Categories/`, 11 tests |
| `MerchantNormalization` (as `Counterparty.Normalise`, exists) and the longest-match resolution (as a token run) | `Merchants/` |
| `ContractIdentity` (as `Counterparty.ProviderKey` and `Counterparty.SameProvider`, also for contracts in 14) | `Contracts/ContractIdentity.cs` |
| `TransferDetection` (the pure pairing) and the learned rule (`TransferRules`, `TransferRuleStore`) | `Transactions/`, 5 + 6 tests |
| `RefundCandidateScoring` | `Transactions/`, 6 tests |
| The category merge, the rule preview and reapply, the collection sums (per currency) | `CategoryMergeStore`, `CategoryStore`, `CollectionStore` |

| Left behind | Why |
|---|---|
| `InstanceMerchantMapping`, `LearnedMerchantMapping` in `IntelligenceDbContext`, the `cloud` source, brand assets and their pipeline | the cloud is abolished; AI comes through the hub (milestone 7); logos are the person's, fetched on an action |
| The grocery sub-tree and the receipt-item rules (`Target` other than the booking) | Belege |
| Refund modes `exclude` and "counts as income" | nobody set them (reverse is the default and the money rule) |
| A refund distributed over the original's lines in proportion | the rare case does not earn the code: it goes in full to the largest line's category |
| `TransferPurpose` | a category does the same job |
| Category drag-and-drop order | "Nach oben / Nach unten" in the menu (taste, owner questions) |
| Category "appearances" as a separate table | colour and symbol are columns of the category |
| `ReviewState` as its own table | "confirmed" is `category_source in (manual, import)` |
| The Intelligence console's brand and rule-suggestion screens | milestone 7 |
| Merging categories "across eight tables" by hand | one merge store with a schema-guard test |

### 13.9 Tests and the steps

**Tests** (TEST-01), on top of section 9: the pure parts without a database (`Categorizer`, `CategoryRule.Matches`, `MerchantIndex`, `TransferDetection`, `RefundCandidateScoring`, `PictureCheck`, `PublicAddress`); against PostgreSQL: the gate (a manual category survives a recategorise, a sync update, a catalogue change, a rule), the writer assigns on insert for all three ways in, **a second sync of the same data changes nothing** (not even `category_id`), the guard of 6.5.3 with the new owner columns, `Untouched` with each new owner field, supersession carrying the person's category, merge of a category (the schema guard), seeding once and a deleted default staying deleted, learned rule replacing the older, isolation of every route and of the composite keys (a rule, a booking line, a collection and a transfer rule naming another person's row), refunds (inherit, never widen a filtered report), splits (sum, refund, sync held back), transfers with two accounts' locks in both orders at once (two threads, no deadlock). **The measure** gets: recategorise 100 000 bookings under 20 s; the first page of Buchungen with categories and merchants still under 100 ms.

**The steps** (BUILD-PLAN C1 to C4, recut):

| Step | What | Done when |
|---|---|---|
| C1 | `014`, `016` (without the transfer parts), the one `BookingWriter`; categories and the seed; the rules, `Categorizer`, the catalogue; reapply with its dry run; the owner columns of 6.5.3 and `Untouched`; the category in `GET /bookings` | the pure tests and the gate tests pass; a booking from a file, a sync and by hand has its category |
| C2 | `015`; merchants, spellings, the index, proposals, merging; the picture upload and `PictureCheck`; **the logo fetch** with `PublicAddress` | the table tests of 13.7 pass; no log line beyond the host |
| C3 | `017`; collections and their sums; transfers (detection, memory, the account's IBAN, review), refunds (scoring, link), splits (the editor's route) | the pure ports pass; two apply paths at once do not deadlock; `dev/smoke-assign.sh` (a fixture, a rule, a merchant, a transfer pair across two accounts, a refund, a split, a collection: its counts, and everything twice) is green |
| C3p | The pages of 13.6 and PAGES.md: Kategorien, Regeln, Händler, Sammlungen, the picker, the booking's dialog | looked at at 375 px and wide, light and dark |
| C4 | Independent security review of C, above all the fetch (13.7), the picture's serving, the composite keys of every new table, the bulk route | findings worked off, a table in STATE.md |

### 13.10 What C1 and C2 decided (2026-11-30)

Where the build departed from or filled in the text above; nothing here changes a rule.

- **Scripts.** `014_categories`, `015_merchants` (all four tables), `016_assignments` (rules, the owner columns, `booking_lines.category_id`). The transfer rules, the refund dismissals and the view `counted_rows` follow in `017` with the collections (C3), so each script only names tables that exist before it.
- **`Assigner` is the one place that decides again** (`ReassignAsync`): the writer's pure functions plus the same walk for bookings that exist, after a rule, a merchant, a spelling, a correction, a sync that changed a booking's words, and for "Erneut anwenden". It derives the merchant afresh, decides the category only where the gate lets it, marks a transfer by a rule, **and never touches `updated_at`** (that is the moment a person last changed a booking, and an import's rollback trusts it). A recategorising reads 5 000 rows at a time by id and writes 2 000 to the statement; measured with `dev/measure.sh`: 100 000 bookings, dry run 1.2 s, apply 3.8 s (target 20 s).
- **The dry run's "protected" count** is the bookings a person set (or a file brought) that the automatic order would have decided differently: the number behind "63 bleiben, weil du sie selbst gesetzt hast".
- **A rule that only marks a transfer** leaves the category to the learned rules and the catalogue; it does not stop the walk.
- **Own rules are at most 500 per person** (`rule.too_many`); their order is `priority` (renumbered by 10 on every move), then age, then id. A learned rule is only deleted, never edited.
- **"Keine Kategorie"** (`categoryId: null`) clears the category and its source; the next recategorising may assign one again, because a protected "none" would need a source without a category, which the constraint `bookings_category_pair` forbids on purpose.
- **Setting a category with "Immer so zuordnen"** takes the locks of every account of the person in the order of their ids (`AccountLock.TakeAllAsync`), because the learned rule changes bookings on all of them; a plain correction takes only its own account's lock.
- **A file's categories** (Finanzguru) reach the writer through `Candidate.MainCategory`, `SubCategory` and `IsTransfer` (and the same on a split line); the sub category is the name looked up first, else the main one; a name no category of the person has makes a category of their own. A row the file enriches takes the file's category and transfer mark unless the person set one, and the rollback puts the earlier ones back (`import_effects.before`).
- **`PUT /api/bookings/{id}` is the note and the ignore mark only.** The refund moves to its own route in C3 (it has rules of its own); `refundOfId` is gone from the booking's `POST` and `PUT`.
- **A merchant change is one transaction under every account's lock** and ends with the affected bookings decided again; a refusal after something was written rolls all of it back (the store leaves by an exception, not by a returned error). Deleting a merchant takes its spellings and rules first and decides its bookings again without it; merging moves spellings, rules and the picture, and a learned rule the target has already for a direction is the target's.
- **The merchant's category** is an own rule on the merchant (any direction, no amounts, no code); the dialog finds the oldest such rule and changes it, or removes it when the category is cleared. A rule with more conditions is a rule of the page "Regeln", not the merchant's.
- **Proposals** are computed on the person's loose counterparties (at most 2 000 distinct, the most frequent first) against the merchant's spellings with `Counterparty.SameProvider`; a spelling that is accepted later removes an earlier "no".
- **The picture** is served with `?v=<8 hex>` as an immutable one-year cache, and without it (or with an old one) revalidated by its ETag. The PUT reads at most 256 KB + 1 byte itself; the guard's own limit is 257 KB, over which it answers `too_large`.
- **The logo fetch** is `PictureFetcher` over `PublicHttp`, whose `ConnectCallback` resolves and checks every address; `IAddressResolver` and `PublicHttp.Create` are the two places a test answers for the network (`FakeLogoSite`), so no test calls a website. A redirect to anything that is not allowed ends the whole fetch with `picture.address_refused`; paths that answer 404 or a page are skipped. The instance setting is `merchants.logo_fetch` (default on).

- **C3 (collections, transfers, refunds, splits).** `017_collections` holds the collections, `transfer_rules`, `refund_dismissals` and the view `counted_rows`, and an index on `booking_lines (booking_id)`. The bookings list carries `collectionIds` and `hasLines` (two subselects per row, an index each) and filters by `collectionId`; the collection's bookings are that filter, not a route of their own. Adding and taking out are two `POST` routes (`/bookings` and `/bookings/remove`): a `DELETE` has no body to carry up to 500 ids.
- **The sums of a collection** read `counted_rows`, summed per booking first and classified by the booking's sign, so a split booking is one outgoing or incoming booking; a test fails for any source file that sums amounts outside `counted_rows` and the balance code (`Nothing_sums_the_amount_…`).
- **Transfers.** `TransferDetection` is pure (FullWorth's two algorithms in one pass, grouped by currency and amount so 20 000 bookings cost no pairwise scan); a pair is **confirmed** only when both legs' rules name each other's account (rules are keyed by account, counterparty and direction, and held in memory as the same dictionary the assignment uses). `TransferService` finds candidates with one SQL (rows with a counterpart within 7 days on another account, one level wider than the rows of the touched accounts, so "each has exactly one counterpart" is judged on the whole neighbourhood), links under two account locks in id order after reading both legs again `for update`, and runs **after the commit** of an import apply, of every page of a sync and of a booking by hand; it is best effort and never fails the write. A booking marked `rule` or by a rule with no target has no partner to find; `manual` with a target does.
- **An account's reference.** `PUT /accounts/{id}` takes `iban` (null: unchanged, empty: cleared) and keeps its token and last four characters only (a bank's account keeps its bank's); a file that names its account's reference gives a manual or file account that has none the token (the file source's key is that token). Setting one runs the detection again for that account.
- **Marking a transfer.** `PUT /bookings/{id}/transfer {mark, targetAccountId}` marks it `manual` and remembers the rule (a target account: the pair is searched at once; none: later bookings of the counterparty are marked by themselves, `rule`); `mark: false` forgets the rule. A linked booking is unlinked, not marked.
- **Refunds.** The original must be outgoing, in the refund's currency, and not a refund itself; the refund positive and without lines; the original's collections are copied; unlinking is `{id: null}`. Scoring reasons are codes (`exact_amount`, `partial`, `same_merchant`, `days:n`, `refund_text`).
- **Splits.** Lines on a booking that is a refund are refused (`split.refund`), at least two, none of 0, the amounts must be valid in the booking's currency; setting lines and changing collections count as the person's work on the booking (`updated_at`), like a note.
- **A rollback of an import** deletes what it created; a transfer leg whose partner it deleted keeps its mark (a booking by hand, a bank's row or the person's `manual` mark would otherwise be lost silently); the person unlinks it.

## 14. Milestone 4: contracts and budgets, and the expected future

Designed in D0 (2026-11-30, under the owner's mandate) from FullWorth #200 and #199 (questions only; answered here and in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md)), #223 for the future's place in the list, inventory data 1.5, 2.8 and 3, and FullWorth's code at 0.90.0. The scripts are `018_contracts.sql` and `019_budgets.sql`. Code lives in `src/Finance/Contracts/`, `Budgets/` and `Expected/`. It builds on section 13: `counted_rows`, the one writer, the category tree and the merchants.

### 14.1 The data in plain SQL

```sql
-- 018_contracts.sql
create table contracts (             -- a payment that comes back: a subscription, a rent, an insurance, also a salary (direction 'income')
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  direction text not null default 'expense' check (direction in ('expense','income')),
  name text not null,
  provider_key text not null,        -- Counterparty.ProviderKey(name): what a booking's counterparty is matched with (14.2)
  amount numeric not null check (amount > 0),   -- the magnitude of one payment
  currency currency_code,
  cycle text not null check (cycle in ('weekly','monthly','quarterly','yearly')),
  interval int not null default 1 check (interval between 1 and 52),    -- every 2 weeks, every 6 months ...
  anchor_on date not null,           -- a day a payment was or will be made; the days of the contract are anchor + n cycles, counted from here (no drift at month ends)
  ends_on date,                      -- the last day it can be due
  account_id uuid, category_id uuid, -- the usual payment account (information, never part of the identity); the category
  is_active boolean not null default true,
  counts_as_fixed_cost boolean not null default true,   -- false: stays listed, but is left out of the future and of the forecast
  auto_detected boolean not null default false,
  min_term_ends_on date, notice_value int check (notice_value >= 0), notice_unit text check (notice_unit in ('days','weeks','months')),
  auto_renews boolean not null default false,
  cancel_state text not null default 'none' check (cancel_state in ('none','planned','sent','confirmed')),
  cancel_sent_on date, cancel_confirmed_on date,
  customer_number text not null default '' check (length(customer_number) <= 100), contact text not null default '' check (length(contact) <= 300),
  note text not null default '' check (length(note) <= 2000),
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)   on delete set null (account_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete set null (category_id)
);
create index contracts_user_idx on contracts (user_id) where is_active;
create table contract_dismissals (   -- "Nein" to a proposal
  user_id uuid not null references users (id) on delete cascade, provider_key text not null, currency currency_code, dismissed_at timestamptz not null,
  primary key (user_id, provider_key, currency)
);
create table contract_price_changes (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  contract_id uuid not null, old_amount numeric not null, new_amount numeric not null, percent numeric not null,
  detected_on date not null, evidence_id uuid,       -- the booking that showed it
  status text not null default 'pending' check (status in ('pending','confirmed','ignored')), created_at timestamptz not null,
  unique (contract_id, new_amount),                   -- an ignored amount is not proposed again
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade,
  foreign key (evidence_id, user_id) references bookings (id, user_id)  on delete set null (evidence_id)
);
alter table bookings
  add column contract_id uuid,
  add column contract_source text check (contract_source in ('auto','manual','none')),   -- 'none': the person said "not a payment of any contract"
  add constraint bookings_contract_link check (contract_id is null or contract_source in ('auto','manual')),
  add foreign key (contract_id, user_id) references contracts (id, user_id) on delete set null (contract_id);   -- a SET NULL cannot clear the source too: deleting a contract clears it first, in the same transaction, and a test finds no row with a source of 'auto' or 'manual' and no contract
create index bookings_contract_idx on bookings (user_id, contract_id, day desc) where contract_id is not null;

-- 019_budgets.sql
create table budgets (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, amount numeric not null check (amount >= 0), currency currency_code,
  period text not null check (period in ('weekly','biweekly','monthly','quarterly','yearly','pay_cycle','custom')),
  anchor_on date,                    -- weekly, biweekly: a day a period starts (none: Monday 2024-01-01); pay_cycle: its day of the month is the pay day; custom: the first day
  length_days int check (length_days >= 1),             -- custom only
  starts_on date, ends_on date,      -- before and after these days nothing is counted
  carry text not null default 'off' check (carry in ('off','positive','full')),   -- Disabled, PositiveOnly, Enabled
  carry_start text not null default 'first' check (carry_start in ('first','this_period','from_date')), carry_from date,
  is_active boolean not null default true,
  created_at timestamptz not null, updated_at timestamptz not null,
  check ((period = 'custom') = (length_days is not null)), check ((carry_start = 'from_date') = (carry_from is not null)),
  check (period <> 'pay_cycle' or anchor_on is not null),
  unique (id, user_id)
);
-- the scope: a booking counts when it matches every kind that has rows, and any row of that kind; a budget with no rows counts all spending
create table budget_categories  (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, category_id uuid not null, include_children boolean not null default true, primary key (budget_id, category_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (category_id, user_id) references categories (id, user_id) on delete restrict);
create table budget_accounts    (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, account_id uuid not null,    primary key (budget_id, account_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade);
create table budget_merchants   (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, merchant_id uuid not null,   primary key (budget_id, merchant_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade);
create table budget_collections (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, collection_id uuid not null, primary key (budget_id, collection_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (collection_id, user_id) references collections (id, user_id) on delete cascade);
```

Nothing is stored for the future: expected payments are computed when read (14.4), so there is no row to drift from the contract. `bookings.contract_id` and `contract_source` are owner columns of the booking: `BookingStore.OwnerColumns` gets them, `Untouched` gets "`contract_source` is not `manual` or `none`", and the guard of 6.5.3 turns red until both are done. An `auto` link is computed, like a merchant, and does not make a pending row touched.

### 14.2 The rules

**What a contract is** (the answer to #200 question 1): **one concept.** A recurring payment with a provider, an amount, a rhythm and, if it has them, a minimum term and a notice period. A "Abo" is a contract with no notice period; the list shows it with that word. A salary or another regular income is the same row with `direction = income`; FullWorth kept contracts and income schedules in two concepts on one page of 2 245 lines (inv. pages 2.9). Bundles of several contracts under one payment are left behind (a note says it).

**Identity and payment account.** A contract is matched to bookings by **provider and currency**, **not by account**: a payment moving to another account keeps its contract. This removes FullWorth's continuity and payment-account-change detection (`ContractContinuityDetectionService`) and its merged-away rows, and it is why `account_id` is only the usual account. `provider_key` is `Counterparty.ProviderKey(name)`: upper case, umlauts folded, non-alphanumerics a space, trailing legal suffixes dropped (`ContractIdentity.Normalize`, ported with the `Matches` rule of 13.2 as `Counterparty.SameProvider`).

**Days.** A contract's days are `anchor + n × (interval cycles)`, **each counted from the anchor** (`ContractCycle.Occurrence(anchor, cycle, interval, n)`): month ends do not drift (31 January, 28 February, 31 March). FullWorth stepped from the previous day (`ContractCycle.Next`: 31 Jan, 28 Feb, 28 Mar, …); that is the one deliberate change to the ported function, with its 6 tests kept and a seventh that pins the month-end case. `daily` is dropped (nobody has one). Periods a year: weekly `52/interval`, monthly `12/interval`, quarterly `4/interval`, yearly `1/interval` (`PeriodsPerYear`, ported). **The cost per month** of a contract is `amount × PeriodsPerYear / 12` and per year `amount × PeriodsPerYear`: derived, never stored, shown rounded to the currency's minor unit with `MidpointRounding.AwayFromZero` and never added into a booking.

**Detection** (`ContractDetection.Find`, pure; the numbers are FullWorth's, `ContractDetectionService`):
- **Rows:** booked or pending, not ignored, not transferred, with a day and a normalised counterparty, in the last **450 days**; outgoing for expense proposals, incoming for income proposals. Grouped by `ProviderKey` and currency.
- **At least 3 payments and at least 2 gaps** (a gap is the difference in days between two consecutive payments, and only gaps above 0 count: two on the same day are one).
- **The cycle** is told by the median gap (the upper middle of the sorted gaps): 5 to 9 days weekly; 12 to 16 every two weeks; 25 to 36 monthly; 55 to 70 every two months; 80 to 100 quarterly; 170 to 195 every six months; 340 to 385 yearly; anything else is no contract.
- **The amount:** the median (upper middle), and the largest deviation from it divided by it must be **at most 0.35**.
- **Confidence** = `0.45 × gapScore + 0.35 × amountScore + 0.20 × sampleScore`, with `gapScore = max(0, 1 − mean(|gap − median gap|) / max(1, median gap))`, `amountScore = max(0, 1 − variation)`, `sampleScore = min(1, n / 6)`; **kept at 0.68 or more.** Worked example for the tests: six payments of 9.99 with gaps 30, 31, 28, 31, 30 give a median of 30, a gap score of 0.973 (the mean deviation is 0.8 days), an amount score of 1, a sample score of 1 and a confidence of 0.988; three payments with gaps 30 and 30 give 0.90.
- **One proposal per provider, currency, cycle, interval and amount** (the one with the higher confidence, then more payments), minus the dismissed (`contract_dismissals`) and minus a provider that already has a contract in that currency (FullWorth also compared accounts; here the account is not part of identity). The category is the most common one among the payments; the next day is the occurrence after the last payment.
- **Proposals are computed when the page asks and never stored**; they need the person's yes (`POST /api/contracts/proposals/accept`), which makes the contract with `auto_detected` and links its bookings. "Nein" writes the dismissal.

**Linking a booking to a contract** (`ContractMatcher.Match`, pure; new, FullWorth linked by hand and by the account):
- candidates are the person's active contracts with the same currency and direction as the booking's sign, whose provider matches (`SameProvider`), and whose `ends_on` is not before the booking's day;
- the booking's amount must be **within 35 %** of the contract's (the bound detection uses): a bigger change is not linked by itself, shows as an unlinked booking and a missing payment, and the person links it with "Zu Vertrag" in the booking's dialog;
- one candidate: it. Several (two phone lines of one provider): the one whose amount equals the booking's to the cent, if exactly one does; else the nearest, if it is strictly nearer than every other; else none (and a proposal in the booking's dialog);
- `auto` links are recomputed when a contract is made or changed (`ContractStore.RelinkAsync`: the person's `manual` and `none` are never touched); a link that stopped matching is removed.

**Expected against actual.** For a contract the occurrence `D` is **met** by a booking linked to it whose day lies within a window of `D`: **2 days for a weekly cycle with interval 1, 3 days for every two weeks, else 7**; each booking meets at most one occurrence (the nearest) and each occurrence at most one booking. Pending bookings meet occurrences, which is how "a debit the bank announced replaces the expected one" (PAGES) works. An occurrence that is unmet and in the past by more than its window is **missing**: the contract says "Zahlung fehlt" (a price changed past 35 %, a cancellation, or a new account's bank text). The windows are new numbers, not ported.

**Price changes** (ported, `PriceChanges`): among the booked bookings linked to an active contract in the last **180 days**, the amount of the newest distinct amount (to the cent) is compared with the contract's; when it differs by **5 % or more** a proposal is written (`contract_price_changes`, one pending per contract, refreshed while it stays pending, `evidence_id` the booking). Confirming sets the contract's amount; ignoring remembers that amount (the unique key), so it is not proposed again. FullWorth's optional absolute threshold is left behind (nobody set one).

**Cancellation.** The fields are FullWorth's (`ContractCancellationDetails`): minimum term, notice, auto-renewal, state `none → planned → sent → confirmed`, the dates, customer number, contact. **The deadline is derived, not stored** (`ContractTerm.NextCancelBy`, pure, new, tested): the next end of a term (the minimum term's end; if `auto_renews`, then each following cycle) that is not before today, minus the notice (days, weeks, or months by calendar). A contract with `confirmed` and an `ends_on` stops producing days after it. The page warns **60 days** before a deadline (a constant, shown as a mark, not a notice; push comes in milestone 7). The letter generator is left behind.

**Fixed costs and the family.** `counts_as_fixed_cost = false` leaves a contract out of the expected future and the forecast; it stays listed. `ContractStore.MonthlyFixedCosts(userId, currency)` (the sum of the cost per month of active expense contracts that count) is the one number a capability will hand to Gehalt ("what is left of the net pay after fixed costs", SCOPE) in milestone 8; nothing else of contracts is offered outside.

**Merging** (two proposals or two rows for one provider): the person chooses a survivor and the others; a preview says how many bookings move and what stays (the survivor's fields win; the largest notice and the latest term are not guessed); the merge moves the absorbed contracts' `auto` and `manual` links to the survivor, deletes them, and audits `contract.merged` with the counts. FullWorth kept merged-away rows for history and a preview token; neither is needed once identity ignores the account.

**Budgets.**
- **What counts** (`BudgetStore.Spent`): rows of `counted_rows` (13.2) that are **booked** (a pending row is not spent yet: inv. data 2.8), in the budget's currency, whose day lies in the period, and that match the scope. **A scope matches** when, for every kind that has rows (categories, accounts, merchants, collections), the booking matches **any** row of that kind (FullWorth's rule: AND between kinds, OR inside one kind, ported from `BudgetReconciliationService`); a category row with `include_children` takes the whole subtree (`ExpandCategoryScopes`, ported); a budget with no rows counts all spending. A refund counts under its original's category and **only when the original's account would count too** (13.2). **The spend of a period is `max(0, −Σ signed amounts)`**: a period with more refunds than spending is spent 0, not negative.
- **Other currencies:** rows in another currency are **not counted and not guessed at 1:1**. The budget says "ohne 3 Buchungen in USD" with the currencies (`otherCurrencies`), until milestone 5's rates make it a conversion at the booking's day with the incompleteness rule of section 2.
- **The period** (`BudgetCycleCalculator`, ported with its 10 tests; `Resolve` takes the row's fields): `monthly`, `quarterly`, `yearly` are calendar periods; `weekly` and `biweekly` are cycles of 7 and 14 days counted from `anchor_on` (no anchor: Monday 2024-01-01); `custom` is `length_days` from `anchor_on`; `pay_cycle` runs from the pay day of one month to the day before the next, the anchor's day of the month clamped to the month's length (a 31 falls on 28 February). `daily` is dropped. The current period of a budget is the one that holds today, or its last if it has ended.
- **Carry-over** (`BudgetCarryOverCalculator` and `BudgetCarryOverWindow`, ported with their 7 + 5 + 6 tests): `off`, `positive` (an overspend never reduces the next period), `full` (the remainder either way). Each prior period's effective budget is the base amount plus what rolled in, its leftover is the next period's carry-in. It starts `first` (the budget's `starts_on`, else its creation's period), `this_period`, or `from_date` (the whole period that holds the date; a half carry exists in no statement). **A pure calculation over the spends of the prior periods, never written down**: history is not rewritten when a booking is corrected. The periods before the current one are at most 20 000 (the guard) and their spends come from **one** query grouped by day, bucketed by the calculator.
- **What is left** is `effective − spent` and `percent = round(spent / effective × 100, 2)`; for an effective budget of 0 or less, 101 if anything is spent or it is negative, else 0 (`PercentUsed`, ported). The state is `ok`, **`near` from 80 %, `over` from 100 %** (FullWorth's alert thresholds, fixed now; milestone 7 notifies on the same function). A day figure "pro Tag noch" is `left / days left` (nothing more clever; the pace forecast is milestone 6's).
- **The amount's suggestion** (`BudgetAmountSuggestion`, ported with its tests for the amount): from the closed periods, at most 12 for weekly, 6 monthly, 4 quarterly, 3 otherwise; a period above twice the median is damped to it (from 3 periods on); newer periods weigh more (linear weights); the result is rounded **up** to a number a person writes (to 1 below 20, 5 below 100, 10 below 500, 50 below 2 000, 100 below 10 000, else 500). It fills the field and stays editable. The cadence inference (`BudgetCadenceInference`) is left behind: the person picks a period, monthly by default.
- **Mixed cycles** (#199 question 8): **budgets are never summed across periods.** The page groups budgets by period (weekly, monthly, …) and shows a total only inside a group of one period and one currency.
- **Budget groups** of FullWorth (`BudgetGroups`) are left behind: a budget list is short and sorted by period and name.

### 14.3 How it plugs into the ingest and the sync

- **The contract of a new booking** is the last step of 13.3 item 2: `ContractMatcher.Match` against the contracts that are loaded into the assignment context once per page. A pending row links too.
- **A booking that a sync updates** is linked again only if its counterparty or amount changed and its link is `auto` or none.
- **Contracts and budgets read bookings; they never write them.** The one write they cause is the link (`contract_id`, in the writer's statement for a new row, in its own statement for a relink).
- **A budget reads `counted_rows`** at the moment of the question: a booking that arrives, a category that is corrected or a split is in the next answer; nothing is kept up to date (section 0).
- **Supersession** (6.6) keeps a touched pending row's link when it is `manual` or `none`, as it does the category (13.3 item 6).

### 14.4 The expected future

`Expected` (a pure generator and `ExpectedStore`) is what Buchungen shows after today, **in the same list as the real bookings, not as something to fold away** (PAGES), and what milestone 6's forecast reads, so there is one source of "what is coming".

**A row of the future** is not stored: `{source, refId, day, amount (signed), currency, accountId?, label}`, with `source` one of `pending` (a real booking, stored), `contract`, `budget`; the usual income is a contract with `direction = income`, and later the AI's expectations are another source.

- **Pending and future-dated bookings** are real rows (`bookings`): those with status `pending`, or with a day after today, and they come first in their day.
- **Contracts:** every active contract with `counts_as_fixed_cost` produces its occurrences (`anchor + n cycles`) from `today − window` up to the horizon, **minus the met ones** (14.2) and minus those after `ends_on`. A late occurrence (unmet, within its window of the past) stays, dated its own day, marked late. The row says the contract's name and its amount; the category and the account are the contract's.
- **Budgets:** a budget with an expected remainder produces **one row per period, on the period's last day**: `−max(0, effective − spent − expected contract rows of the period inside its scope)`, in the budget's currency. The current period uses its real figures (pending rows count as spent here, since they are on the list on their own days); a later period uses the budget's `amount` alone (what will be carried in is not known yet) and the contract rows inside its scope. So a budget and the contracts it covers are **never counted twice**, and a row shrinks with every booking and disappears when the budget is used up. A contract row counts against a budget when its category (with children) and its account match the scope's categories and accounts; a scope with merchants or collections never claims a contract row (a contract has neither). A budget with several accounts in its scope is shown without an account.
- **Replacement is the rule, not an action:** a booking that arrives (pending or booked) is linked or counted, so the row that stood for it is not generated any more. There is nothing to clean up.
- **Horizon:** the first request asks for the next 365 days; **later requests continue after the cursor, one year further each time, up to 10 years** (the cap guards the generator). Pages are 100 rows, ascending by day then source then id (LIST-01, a cursor of the last row's place). Generation is lazy: one generator per contract and per budget, merged by day, so a page costs the rows of the page.
- **The balance at the end of a future day** (PAGES) is the account's current balance (4) plus the sum of every row of the future up to that day, **per account and currency**: the answer carries the sums per day, account and currency of its rows, and the page adds them to the balances it has. With several currencies and no rates it shows none rather than a sum across them. "voraussichtlich" stands beside it.
- **Filters:** an account filter keeps the rows of that account, and the rows of budgets whose scope holds it or no account at all; a category filter keeps the rows of its category (a budget row has none unless its scope is one category).

### 14.5 The background runner

One job, **`contracts`**, daily, after `bank_sync` in the order of 6.3 and in its own `try`: for every person with an active contract, **price-change detection** (14.2), which needs the history and no click. That is all. The expected future, budgets and proposals are computed when asked, so no job keeps them; milestone 7 adds its jobs to the same table (contract due in 3 days, once per occurrence; budget near and over, once per period and threshold, skipped when the figure is incomplete) and reads the pure functions of this section, so it adds no logic. A failing `contracts` job sets `runner.job_failed` like any other.

### 14.6 Endpoints (outline)

| Route | What |
|---|---|
| `GET /contracts?state=active\|ended\|income`, `GET /contracts/{id}`, `POST`, `PUT`, `DELETE` | with next day, cost per month and year, deadline, "missing"; `GET /contracts/{id}/bookings` the linked payments in pages; delete unlinks (set null) and audits |
| `GET /contracts/proposals`, `POST /contracts/proposals/accept`, `POST /contracts/proposals/dismiss` | detection, computed on demand |
| `POST /contracts/merge {survivorId, absorbedIds, preview}` | preview, then the merge |
| `GET /contracts/price-changes`, `POST /contracts/price-changes/{id}/confirm`, `…/ignore` | |
| `GET /contracts/summary` | per currency: cost per month and per year of the active expense contracts that count |
| `PUT /bookings/{id}/contract {contractId \| null}` | by hand (`manual`), or "not a contract" (`none`) |
| `GET /budgets?at=<day>`, `GET /budgets/{id}?at=`, `POST`, `PUT`, `DELETE` | the status of the period holding `at` (default today): amount, carried in, spent, left, percent, state, days left, other currencies; the detail has the last periods' spends for a small line and `…/bookings` the counted rows in pages |
| `POST /budgets/suggest {scope, period}` | the amount's suggestion with the periods it used |
| `GET /bookings/ahead?from=&accountId=&cursor=&limit=` | **the future:** pending and future-dated bookings, contract and budget rows, ascending, with the per-day sums |

Each has an isolation test. A budget or a contract naming another person's account, category, merchant or collection answers "not found": the composite keys refuse it and a test names the four.

### 14.7 What Buchungen shows

- **Every row** carries the mark of what it belongs to, in the one look of the marks: *Vertrag* (with its name), *Budget*, *Einkommen*; a booking that is linked shows it on its second line, and the wide screen has the column "Vertrag / Budget" (PAGES).
- **The future** above today, dashed cards and quieter, in the order of 14.4: a contract's expected payment is a row with the name, the amount and "Vertrag", a budget's remainder "Budget Lebensmittel, noch 120,00" with "Budget". A late one says "überfällig". The day head says the expected balance "voraussichtlich".
- **A booking that replaces an expected row simply stands in its place:** nothing is shown twice. Tapping an expected row opens its contract or budget, not a booking dialog.
- **A booking's dialog** gains "Zu Vertrag" (the matching contract, a choice, "Kein Vertrag") and shows the budgets it counts toward ("Zählt zu: Lebensmittel, Dezember").
- **The filter** gains "Vertrag" and "ohne Zukunft".

### 14.8 What is taken from FullWorth, and what is left in milestone 4

| Taken, with its tests | From |
|---|---|
| `ContractCycle` (days, periods a year; the days counted from the anchor) | `Contracts/ContractCycle.cs`, 6 tests + the month-end one |
| The detection: the thresholds, the cycle table, the confidence, the dismissals | `ContractDetectionService`, `ContractIdentity` (`ContractDetectionCandidateLifecycleTests`, 5) |
| Price changes | `PriceChanges/`, 4 tests |
| The cancellation fields | `ContractCancellationDetails` |
| `BudgetCycleCalculator` and its resolver | `Budgets/Cycles/`, 10 tests |
| `BudgetCarryOverCalculator`, `BudgetCarryOverWindow` | `Budgets/CarryOver/`, 7 + 6 + 5 tests |
| The scope expansion and the spend rule; the amount's suggestion | `BudgetScopeStore`, `BudgetReconciliationService`, `BudgetAmountSuggestion` |

| Left behind | Why |
|---|---|
| Income schedules as a second concept, `IncomeCandidateDismissals`, the pay-cycle's link to a schedule | one concept: a contract with `direction = income`; the pay day is typed |
| Continuity and payment-account-change detection, `MergedIntoContractId` rows, the merge preview token | the account is not part of the identity |
| Contract bundles | rare; a note |
| Cancellation letters | not needed for the money; an idea |
| `BudgetCadenceInference`, budget groups, `BudgetAdvancedSettings` (alert percentages, scope version) | the person picks the period; thresholds are constants until milestone 7 |
| The budget forecast calculator (`BudgetForecastCalculator`) | milestone 6's forecast |
| `CashflowPlanSettings` (horizon, safety reserve, pace blend) | milestone 6 |
| The contract due push and the budget push | milestone 7, over the functions above |

### 14.9 Tests and the steps

**Tests** (TEST-01), on top of section 9: the pure parts without a database (the cycle and the month-end case, `Occurrence`, detection with the worked examples and each threshold on both sides of its number, the matcher with its tie rules, the met window for the three cycles, the term and its deadline, `PriceChange`, the cycle calculator, carry-over in all three modes and three starts, the suggestion, the generator of the future: contracts and a budget in one scope never count twice, a booking replaces its row, the horizon's years, the cap, the order of a day); against PostgreSQL: the link on insert for the three ways in, a relink on a changed contract (`manual` and `none` kept), a budget's scope with each kind and `include_children`, a refund inside and outside an account scope, another currency not counted and named, `Untouched` with the contract link, a second sync changing nothing (not even `contract_id`), isolation of every route and of the four scope tables, the merge. **The measure** gets: the first page of `ahead` under 100 ms with 40 contracts and 20 budgets; the status of 20 budgets under 200 ms over 100 000 bookings.

**The steps** (BUILD-PLAN D1 to D4, recut):

| Step | What | Done when |
|---|---|---|
| D1 | `018`; contracts by hand, `Counterparty.SameProvider`, the matcher in the writer, the days and the cost, detection as proposals, price changes and the job `contracts`, merging, `MonthlyFixedCosts` | the pure ports pass; a contract links the bookings of three ways in; the job runs under a moved clock |
| D2 | `019`; budgets with scopes, cycles, carry-over, the status, the suggestion | the ported tests pass; the status of a budget equals a hand sum over a fixture |
| D3 | `Expected` and `GET /bookings/ahead`; the marks and the future in the timeline | a booking replaces its row in a test; `dev/smoke-plan.sh` (a fixture, a detected contract accepted, a budget, `ahead` before and after the booking arrives, everything twice) is green |
| D3p | The pages of 14.7 and PAGES.md: Verträge, Budgets, the future in Buchungen | looked at at 375 px and wide, light and dark |
| D4 | Independent review of D (the composite keys of all new tables, the generator's cap, the isolation of `ahead`, the merge) and fixes | findings worked off, a table in STATE.md |

## The orchestrator's answers (2026-11-27)

1. **DATA-03 and sharing:** no exception in this app; DATA-03 and SEC-03 are changed in the base before milestone 8 (section 7).
2. **Milestone 0:** the base has none of the five yet and builds each one when an app needs it.
   - Background jobs are built in this app now (section 6.3).
   - No file store is needed.
   - Push comes in milestone 7, capabilities in milestone 8, passkeys before the switch.
3. **The fake Enable Banking:** in `dev/` here, from a development-only Compose override (section 9).

## Still open

1. ~~Balance types~~ closed in B0: Finanzen stores the bank's ISO codes verbatim (6.7), FinTS writes `CLBD`, and FullWorth's real data is not read (nothing is taken over). B4 sees the types the sandbox sends.
2. **Commit author and bank names in this public repository:** the owner decides (STATE.md).
