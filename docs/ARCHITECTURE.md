# Architecture

Status: **accepted by the orchestrator after read-through (2026-11-27); its 15 corrections and the answers to the open points are worked in.** The owner is not asked to approve it. Nothing in here is built. The repository is public (MIT), so everything here is written as if anyone reads it. The input is [SCOPE.md](SCOPE.md) and the old inventory (git history). A reference like *(inv. data 2.3)* points to the inventory section a decision comes from. **[unconfirmed]** marks a fact read from FullWorth's code and not yet proven against the provider; each one is confirmed in the milestone that uses it.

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
  iban_token    bytea,                         -- HMAC-SHA256 of the normalised IBAN (section 1.3), never the IBAN (kept whole only on request: 078)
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
- **The whole IBAN, only when its owner asks for it** (migration 078, `AccountNumbers`): `accounts.keep_iban` (off for every account until its owner turns it on), `iban_sealed` (`RowSecret`, bound to table, column and row; a check keeps it null without `keep_iban`) and `bic` (the public name of a bank, in the clear). It is opened only for the page of the account and its window; no list, tool, share, capability, export or log has it. Turning it on asks the bank once more for the account's details (`bank_accounts.ids_read_at` back to null); a file's IBAN travels in the run's sealed plan and is kept by the apply only when asked for, and only on the account that has this token. An IBAN typed to be kept must have the right check digits, and for a bank's account it must be the one the bank named. Off deletes both.
- **`secret.key` lies in the volume `data`, the database in the volume `db`** (base 0.4.3). A backup of both together is a secret: whoever has both can read the encrypted columns.
- **Changing the private key or the FinTS PIN needs the current password**, as a password change does (AUTH-10).
- **No secret is ever in an answer, a log or the audit.** A test checks the answers of the bank endpoints for it (section 9).

## 2. Money in code

| Piece | What | Taken from |
|---|---|---|
| `Money(decimal Amount, string Currency)` | the pair. More digits than the currency's minor unit (ISO 4217: EUR 2, JPY 0, KWD 3 …) are **refused, never rounded**. Two currencies never add up to one sum | new |
| `ImportNumber.Parse(text, ThreeDigitTail)` | separators decide, never a culture. Both present: the last one is the decimal mark. One repeated: grouping. One with exactly three digits after it: the caller decides (money = grouping, price and quantity = decimal). A trailing minus is a debit. Malformed text fails and names the text | FullWorth `Validation/ImportNumber.cs`, with its tests |
| `ImportDate.Parse(text)` | `dd.MM.yyyy`, `yyyy-MM-dd`, invariant; no two-digit years (FullWorth read none, and they need a century rule); the Finanzguru reader uses it too (in FullWorth it still used a culture, inv. bank 6) | FullWorth `ImportDate` |
| `PersonDay` | **the only source of "today"** and of the day a time stamp is shown as, by the person's zone (IMP-11): a job's person, else the request's caller, else the installation. A job without a request sets it once per person (`days.As(await days.ZoneOfAsync(person, ct))`); `TimeProvider` stays for time stamps and delays | audit 2026-12-30 |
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
- **A rollback** reads `import_effects`. It deletes what the run created and puts back what it enriched, unless a person changed that booking since; then that booking is kept and named. Links made after the apply (transfers, refunds) are taken apart first (13.10).

### 3.2 Identity: the key

Milestone 1 has the keys of files and of manual bookings. The bank keys come with milestone 2 and are listed here so that the shape is fixed once.

| Source | Key | Note |
|---|---|---|
| Finanzguru | `finanzguru:<Buchungs-ID>` | |
| CSV, MT940, CAMT | `file:<sha256(account, day, amount, currency, counterparty, purpose)>#<n>` | `n` counts identical rows **of the same day**, so two real equal payments are two bookings. An overlapping newer file reaches the same `n` when it holds the whole day, and a day cut off at a file's edge is marked as such (rows on a file's first and last day go to "probably same", not "new") |
| Credit card statement (PDF) | `card:<last day of the statement>:<the hash of a file's row>#<n>` | a statement is whole, so the same row in two statements is two bookings; a row of another file (or by hand) is still paired by its meaning |
| By hand | `manual:<id>` | only on manual accounts and on cash that came with a file: no bank ever brings its next bookings |
| Enable Banking with `entry_reference` (milestone 2) | `er:<entry_reference>` | the bank's `transaction_id` is never an identity (inv. data 3.3) [unconfirmed] |
| Enable Banking without (milestone 2) | `fp:<sha256(account, booking day, amount, currency, counterparty)>#<n>` | without status and purpose, which banks change between pending and booked (FullWorth had both inside); `n` counts identical rows of a day in one read; re-keyed to `er:` in place when the reference appears later (6.5.2) |
| FinTS (milestone 2) | `fints:<sha256 of the exact material>#<n>` | the material is fixed in 6.9 and pinned by a test: in FullWorth a changed newline made history double (inv. bank 5) |

**The same payment from two sources.** A Finanzguru export read onto an account that a bank also fills is matched by its meaning: the same day, amount, currency and counterparty. **Only a one-to-one match enriches** the existing booking (category, transfer, split). When two rows on either side could match, all of them become "probably same", shown unselected, and nothing is enriched automatically (inv. data 2.7).

**A file and the bank** (30 Dec 2026). One pairing rule, `Ingest.Possibles` and `Ingest.OneToOne`, serves both directions, so a payment that comes once from a file and once from the bank is one booking whichever comes first.
- **File first:** a row the bank would insert takes over a file's booking of the account that no bank row has claimed (its key is still a file's): the booking keeps its id and everything the person set, and takes the bank's key, days, raw answer and an origin `bank` (`BankIngest.TakeOver`, counted `taken`). One row takes one booking. The amount alone counts only when the bank's name is empty or a code, since nobody sees a take-over before it happens; a booking a stored bank booking already stands for is not offered (nothing stored twice is changed). A read on an account with file bookings is applied as one, over all its pages. What is not taken is inserted, and "dieselbe Zahlung?" (16.4) asks about a file's and a bank's booking of one amount, up to 4 days apart, whatever the names say; with an alike name or purpose as far as the pairing rule (the bank's day 3 before to 10 after the file's), so that none stays without a word.
- **Rolling the import back** leaves what the bank took over (it was changed since).
- **Pending rows of a file:** a booked row of a later file books it (same key, the pairing above, or `PendingSupersession`: same amount to the cent; another final amount is not the same payment). One that nobody touched and a later file of the same format covering its day no longer lists goes (`import_dropped` keeps it for the rollback); the dry run says both. A file with an unreadable row drops nothing.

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

Built in `src/Finance/Imports/` (`Candidate`, the pure `Ingest`, `ImportStore`, `ImportEndpoints`). The split lines of a batch of new bookings are one `insert … select from unnest(…)`, in the file's order (`sort`). What this section did not say and the build had to decide:

- **The file key material** is the Finanzen account id, the day (`booking_day`, else `value_day`, else empty), the amount without trailing zeros, the currency, the counterparty normalised (inv. data 2.6) and the purpose with every run of white space as one space, one per line, then SHA-256. A test pins one key computed outside .NET.
- **One pairing rule for every file.** The rows no key claimed are paired one-to-one with the stored bookings no key claimed, the same pass for every format: same amount and currency, the day in the window, strong when the meaning is equal, the names are alike, the purposes agree or the row is an own transfer; the nearest day first, where the distance of a row and a booking is the smallest over every pair of their known days (the booking day and the value day of each side; one that is missing is left out), the windows being the same. A statement of one account (CSV, MT940, CAMT, a Revolut statement) is that account's own record, so there the same amount up to `Ingest.SameBankDays` (2) days apart is strong as well, whatever the names say: the bank sync names a card payment by an order id and the statement by the shop, and the statement gives the day the payment completed (a Revolut row therefore has the started day as its booking day and the completed day as its value day, and an amount with its fee is one booking of amount minus fee, as the bank has it; its file key still hashes the completed day, so a file imported earlier stays `same`). The older edge rule (only the first and last day, only the same meaning) left the sync's bookings in the middle of a statement unmatched and would have doubled them; it is gone.
- **Enriching** adds split lines to a booking that has none. A one-to-one match with nothing to add is `same`. A probably-same row the person chooses becomes a new booking with its own key, so the next run of the file finds it as `same`.
- **The balance check** (section 4): the reader hands the rows oldest first, and a reported balance is the one after its row. The newest becomes an anchor (type `CLBD`, source `file`) only when there are at least two and each is the one before plus the rows between, in its currency, **and every one of those rows is written** (a refused row is not in the account: `balance_mismatch`), and no figure lies after today (`balance_future`). A single figure has nothing to be checked against and is not believed.
- **The digest** is SHA-256 of the plan as JSON: keys, outcomes, reason codes and the ids of the matched bookings, no amount and no text, so it changes exactly when an outcome does. A refused apply answers `409 import.changed` with the new plan, which is stored on the run, so the person can apply that one: the answer is the new dry run of the whole upload with the first pages of its lists, like an upload's, never a list of all rows.
- **The lock** is `pg_advisory_xact_lock(hashtextextended('account:' || account_id, 0))` (`AccountLock`); an import, a booking by hand (add and delete) and, in milestone 2, a sync take the same one.
- **The rollback** keeps every booking of the run a person changed since, the created ones too: a note would go with a deleted booking. "Changed since" is `updated_at` differing from the run's `applied_at`; the apply writes both with one moment.
- **Expiry** sets `expired` and clears the plan and digest. It runs per person (DATA-03) at the start of every plan and every apply, so a plan older than 24 hours can never be applied, whether the background runner has run or not. A read (the list of runs, the pages of a dry run) writes nothing: it treats such a plan as expired by its age. For the same reason `GET /api/groups` makes no default group; a write that needs one (an account, a group, an import that makes an account) makes it.
- **The stored plan** is sealed in pieces: its head (everything but the candidates and the plan's rows, with the number of candidates), then, for every 5 000 candidates, a piece of them, the piece of the plan's rows that belong to them and the piece of their **raw rows** (the file's own text of each, needed only when a booking is written), each bound to its kind and place (`plan.h`, `plan.c0`, `plan.r0`, `plan.w0`, ...). The candidates in a `c` piece carry no raw row. An apply and a new mapping open the head and the candidates only (they plan again); the apply reads the raw piece of the chunk it is writing, one at a time, and a plan sealed again keeps its raw pieces byte for byte. A plan from before the raw rows stood apart (no `w` pieces, its candidates carry them) still opens and applies, and is moved to the new form when it is sealed again; a plan with some but not all of its raw pieces is not open (`import.not_open`). The lists of a dry run are made piece by piece. A file of 100 000 rows never needs more than the candidates in memory at once (`dev/measure.sh` measures the peak).

## 4. Balances

- **Which balance is current:** per (account, currency) the latest `as_of`, then the latest `captured_at`, then the type order `ITAV > CLAV > CLBD > ITBD > XPCD > entered > others`. Types are kept as the bank sends them (ISO 20022 codes). FullWorth's order used names (`interimAvailable` …) that Enable Banking may not send (inv. bank 8). The ranking is checked against what the sandbox sends in B4 (6.7); FullWorth's real data is not read. The headline currency of an account is its declared one, otherwise the largest holding (P1-6). The read takes only the latest day of each (account, currency) as `(account_id, currency, as_of) in (select … max(as_of) … group by account_id, currency)` over the index `balances_latest_idx (user_id, account_id, currency, as_of desc)` (055), one pass instead of one subquery per row; the rows are the same.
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
| PDF: a credit card statement (Ikano Bank) | `CardStatementReader` on the lines with positions of base's `IOcr`, joined to rows by `PdfText` like a broker's PDF (5.2). Other statements as a PDF are refused | what holds for every file; at most 10 pages; a statement that does not add up to the cent gives nothing |

### 5.1 What slice 1d decided

Built in `src/Finance/Imports/Readers/` (`ImportFile`, `CsvReader`, `Mt940Reader`, `CamtReader`, `FinanzguruReader`) and the upload in `ImportEndpoints`. What this section did not say and the build had to decide:

- **One file, several accounts.** A reader hands over a `SourceRows` per account the file names (Finanzguru's `Referenzkonto` or `Name Referenzkonto`, a statement's `:25:` or `Acct`). Every account is a run of its own under its own lock (section 3.1), and the runs of one upload share `upload_id`. The upload answers the dry run of all of them; `PUT /api/imports/{upload}/accounts` maps them anew and plans every open run again; apply and rollback stay per run.
- **Which account.** What the person names in the upload (a CSV always, a statement of one account may), else what was remembered for that source (`import_sources`), else **a new account, made by the apply**: its id is chosen at the dry run, so the plan and its file keys are the ones the apply computes. It is a `file` account, kind `current`, in the default group, named as the file names it (`Name Referenzkonto`, or "…" and the last four characters of the reference). An apply that would write nothing makes no account. The rollback deletes the account its run made once nothing is left on it. The account a run ended on is remembered at the apply, a CSV's roles with it.
- **The source key** is the IBAN token of section 1.3 (`IbanToken`): HMAC-SHA256 over the reference without spaces, in capitals, with a key HKDF derives from the server key; the first 32 hex digits are kept. No IBAN and no plain hash of one stands in `import_sources`. A CSV's key is the hash of its header cells (its layout). The name of the uploaded file is kept in the clear, so it is stored without a directory and with anything that looks like an IBAN or an account number (ten digits in a row) replaced by "…".
- **The format is told by the content**, never by the name: a ZIP is Finanzguru's export, markup is CAMT (the reader checks the `camt.05` namespace), a line starting with `:20:` or `:61:` is MT940, the rest is CSV.
- **Text** is UTF-8 when it is valid UTF-8, else Windows-1252 (CSV and MT940; the two cannot be confused, since a cp1252 umlaut is a byte UTF-8 never allows alone). CAMT is read from its bytes and its own declaration.
- **Quotes and cut-off lines (CSV).** A quote mark opens a quoted cell only at the start of a cell, elsewhere it is a character. A quoted cell closes before a separator or the end of the line, else the file is refused (`import.quote_open`), so no row is ever swallowed. A last line with fewer cells than the header is refused as a row (`columns_mismatch`).
- **Numbers.** CSV: by the currency of the row, as a field of the app (`ImportNumber.TailFor`: three decimals `Decimal`, else `Grouping`). MT940 and CAMT: `Decimal`. Finanzguru: a text cell `Grouping`, but a **number cell `Decimal`**, because OOXML stores numbers invariant: FullWorth read both as `Grouping`, so a number cell `1.234` would have been 1234. MT940 writes a round amount as `100,`; the empty decimals are read as zero.
- **Days.** CSV and Finanzguru through `ImportDate` (Finanzguru also as an Excel serial). MT940's `YYMMDD` has no century and is read as 20YY; its entry date `MMDD` takes the year of the value date, or the one before or after when they are more than six months apart (FullWorth's rule). CAMT `Dt` or `DtTm` through `ImportDate`.
- **A row the reader cannot read is refused with a reason**, never guessed and never dropped: `amount_unreadable`, `amount_too_precise`, `currency_missing` (the column is there, the cell is empty; without the column a CSV is in the account's currency), `currency_unknown`, `date_missing`, `date_unreadable`, `columns_mismatch` (a CSV row with more cells than its header), `line_unreadable` (an MT940 `:61:`, which FullWorth skipped), `no_account`, `split_type_unknown`, `split_no_original`, `split_no_parts`, `amount_too_large`. A refused row keeps its line and its text (cut at 300 characters) for the dry run and counts as refused (`Plan.Unreadable`). A file that cannot be read as a whole is refused with a code: `import.empty`, `import.too_many_rows`, `import.too_many_accounts` (more than 20 accounts in one file), `import.format_unknown`, `import.xml_refused`, `import.xlsx_invalid`, `import.zip_refused`, `import.columns_missing`, `import.columns_duplicate`.
- **Finanzguru splits** (inv. data 2.7): the parts become the lines of their original (the category as the line's note until categories exist), never bookings; a part without its original, or of another account or currency, is refused, and so is an original without parts or with a refused part, since its lines would be incomplete. A row dated after today keeps no `Kontostand`: the account does not have that balance yet. A row that names no account is shown with the first account of the file. The first sheet is the first `xl/worksheets/*.xml` by name (`sheet1.xml`), as in FullWorth.
- **Hardening.** The end record of the ZIP is read before `ZipArchive` reads the directory: the count of entries, the size of the directory (a few kilobytes at most) and that it ends where the end record starts (ZIP64 is refused); every part is unpacked through a cap of the size it declares, which is what the 100 MB and 100:1 limits checked. Every XML is streamed by `XmlReader` (a sheet cell by cell, a CAMT entry at a time) with `DtdProcessing.Prohibit` and no resolver; the cells of a row beyond the header's last column are dropped, and the cells per row, the shared strings, their characters together and the characters of one cell are limited. A CSV is counted while it is split and stops past 100 000 rows. A number has at most 28 significant digits and an amount stays below 10^15; a figure of a balance a year or more ahead of today, and an MT940 year more than one year ahead, are refused. The text of a row (counterparty, purpose, a split line's note) is cut to the API's limits (200, 500, 2 000) and loses its control characters. The upload is read in memory (the form would otherwise buffer a large file to a temporary file) and limited to 20 MB plus 64 KB for the form.
- **A CSV takes two requests**: without roles the answer is the column step (encoding, separator, headers, the roles proposed from the header names or remembered for the layout, the first ten rows, the remembered account); with roles and an account it is the dry run.
- **The lists of a dry run** (coming, probably the same, refused) come page by page from `GET /api/imports/{upload}/rows`. The cursor is the place of the last row (rank, run, row) and the digest of the plans it was cut from; the next page starts after that place, and a cursor of another digest is refused (`409 import.cursor_stale`). The lists are kept in memory for a minute (three uploads at most, `DryRunLists`), valid for a digest: a page after the first does not open the plans again, and after the minute the lists are made again from the stored plan, piece by piece.

### 5.2 A credit card statement (PDF)

`CardStatementReader` (pure, `CardStatementTests`) reads the monthly PDF of a card of Ikano Bank: it is chosen when the text names the bank and "Abrechnung vom … bis …". The sign stands behind an amount (`-` is debt).

- **Bookings** are the payments under "Gesamtsaldo alt" (money in) and the purchases and refunds under a card in "Umsätze". The day is the "Belegdatum", the value day the "Buchungsdatum". The place and the country at the end of a merchant go into the purpose where they can be told apart; "Klarna*Name" is the counterparty "Name" with "über Klarna" in the purpose; a foreign amount and its rate stand in the purpose too.
- **No bookings** are "Automatische Saldenkorrektur", "UMBUCHUNG IN RATENKAUF" with its "RATENKAUF, n MONATE" (they cancel each other) and "RATE … (n/N)". The last two are kept as `CardStatement.Starts` and `.Rates` for the instalment purchases (14.15).
- **All or nothing:** total before + every booking = "Saldo gesamt", to the cent. When it is not, or a row inside the blocks is not understood, the file is refused, and the page says which total or which row (`CardProblem`: shown once, never logged or stored). The shown "Saldo alt / neu" of the blocks are not checked: the bank's corrections move between them.
- **The account** is found by the token of the contract number (as an IBAN's, 5.1) and is made with the kind `credit_card`. The total before is the opening figure, "Saldo gesamt" the balance of the statement's last day; a statement in which nothing was booked still makes the account and its balance.
- **The payment on the card** is a transfer (`is_transfer`, source `import`) and carries the token of the account the statement says the bank collects from, so the detection (13.5) links it with the debit there: a purchase counts once, on its day.
- **A dash in a row** can come out of the text layer as a piece of its own, or two as one piece ("- -"): `PdfText` puts one that stands inside the words back between them, so it is never taken for the sign of the amount.
- **By name** a statement is only offered an account of the same bank, and that is always asked ("Kreditkarte" is what most cards are called).
- The whole text goes through the app's own process only; the file is written to a private temporary file for `IOcr` and removed at once.

## 6. Bank connections (milestone 2)

Designed in B0 (2026-11-28) from FullWorth's code at 0.90.0, the old inventory (git history) and FullWorth #210 (which has no answers yet: its questions are answered here or in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md)). A figure that was read from FullWorth and not proven against the provider is **[unconfirmed]**; B3 proves each against the sandbox with the fake in front, and the owner's sandbox application once.

**The shape.**
- Two providers, one account model: Enable Banking for what has a PSD2 interface, FinTS for the one bank that does not give it for the depot. Both write through the same candidates, the same lock and the same writer as a file (section 3.1).
- **One difference, and why:** a file only adds. A bank is the authority on what it reports, so a sync also *updates* the bank's fields of a row it already knows (status, days, amount, text). It never touches an owner field (section 0). That is why a bank sync has its own plan, `BankIngest.Plan`, a pure function next to `Ingest.Plan`, and no dry run.
- Code lives in `src/Finance/Banks/` (`BankStore`, `BankService`, `BankRunner`, `BankSyncService`, `BankIngest`, `EnableBanking/`, `FinTs/`). FinTS is a folder, not a project: the Dockerfile copies one project, and the stack has no dependency to keep out (FullWorth kept it out for the browser; Finanzen has no browser build of it).
- Nothing here is shown to the owner as a page before he has seen it (BUILD-PLAN). The callback page is the one exception: it has one line of text and no design.

### 6.1 Connecting: the callback

Enable Banking sends the browser back from another site, so the session cookie (`SameSite=Strict`, AUTH-02) does not arrive, and a GET may change nothing (SEC-04).

1. **Start.** `POST /api/bank/connect {institution, country, psu_type, renews?}` with the session. It needs a `bank_profiles` row that is verified and, in production, `active`, and the setting `bank.redirect_url` (6.4); otherwise it answers with the code that says which is missing (`bank.no_profile`, `bank.profile_inactive`, `bank.redirect_missing`). It looks the bank up by name in a fresh `GET /aspsps` (case-insensitive; the psu type must be one of the bank's), takes the **longest consent the bank allows, at most 365 days, 90 when the bank says nothing** (the person does not choose a length: fewer renewals), makes a `bank_connections` row (`connecting`) and a state of 256 random bits, valid 15 minutes, **stored only as its SHA-256** in `bank_callbacks`. Then `POST /auth` with `access {balances, transactions, valid_until}`, `aspsp`, `state`, `redirect_url`, `psu_type`. The answer is `{url}` for the browser. **A bank that wants its sign-in typed into the app** (its `aspsps` entry has `auth_methods` with `credentials` fields, hidden methods dropped; one way with fields, or a choice of ways) is not posted from the list: the row leads to `/settings/banks/connect/sign-in`, which shows the way (a choice when there are several) and its fields (title, description as the hint, `template` as the input pattern, a name with pin/passw/kennw as a password input; a table in `EbFieldTexts` gives the fields of particular banks, C24, words of their own). `POST /auth` then also carries `auth_method` and `credentials`. They are checked against the provider's schema first (`BankService.CheckSignIn`: a method the bank offers this kind of person, only its fields, each wanted one present and matching its template, none empty, credentials without a method refused), are request data only, never stored, logged, audited or written back into a page, and an answer names no value.
2. **The bank sends the browser back** to `<bank.redirect_url>?code=…&state=…` (or `?error=…&state=…`). The address is the server page `BankCallbackPage` (`Pages/Banks/BankConnectPages.cs`, route `/bank/callback`), a page of the app itself. **Opening it changes nothing:** it shows what the bank said as a form (the two values are hidden fields) and asks the bank for nothing; its small script submits the form at once, without script the person presses the button. The values stay in the address bar and the history until the redirect that follows step 3; that is harmless because the state works once and is marked used first.
3. **Finish.** The form POSTs `{state, code}` (or `{state, error}`) to the same address, `/bank/callback`, which runs the service `FinishBankConnection`. The session cookie arrives now, because the browser is on the app's own site. The server hashes the state and looks it up for **this** person: it must exist, be unused and not expired. It marks it used **before** it calls the bank (a code works once at the bank anyway; a failure means "connect again"). Unknown, used, expired and another person's state all answer the same `400 bank.state_invalid` with no detail. At most 10 finish calls a minute and person (in memory).
4. **With an error** (`access_denied`, anything): the connection that was only `connecting` is deleted; a renewal's new row too, and the old connection is not touched (FullWorth quirk 10).
5. **With a code:** `POST /sessions {code}` must answer a `session_id` and a readable `access.valid_until`; otherwise the session is closed at the bank (best effort) and the connection deleted. The server seals the session in `secret`, sets `valid_until` and `required_psu_headers` (from the bank's listing), makes one `bank_accounts` row for every account of the session (6.5, "Which accounts"), and sets `state = active` with **`next_run_at = null`**: nothing is read before the person has chosen. The answer is the connection with its bank accounts, so the page can show the choice.
6. **The choice.** `PUT /api/bank/connections/{id}/accounts` takes, per bank account, `new` (Finanzen makes an account), an `account_id` of the person's own, or `skip`. It sets `next_run_at = now` and wakes the runner, which makes the first read (`trigger = connect`), so the request stays short.
   - **An existing account** is accepted when it has no bank link and either no bookings, or it was **made from a file** and fits: the same kind where the bank says one and the same account number where both are known (a card is known by its contract, so no number is compared). Its bookings are recognised when the bank is read (3.2); the bank's balance counts from then on. Another kind or number answers `bank.account_mismatch`, an account that is not a file's and has bookings `bank.account_has_bookings`. A bank account whose IBAN token equals an account that has bookings is offered as "new", with a note naming the other account; the Finanzguru file is then read *onto* the bank account, where the one-to-one rule of 3.2 enriches (owner question 6).
   - `skip` keeps the row with `sync = false` (so a later sync does not ask again); the person can change it.
7. **The redirect address is a setting** and is never taken from the Host header. It must be registered in the person's Enable Banking application character for character; a profile whose `redirect_urls` lack it is refused at setup with `bank.redirect_unregistered`. An empty bank list explains why (O-8).

This needs no exception to AUTH-02, unlike Caddy's gate cookie (Caddy `docs/DECISIONS.md`): the app's own page carries the session. A person whose session ended meanwhile gets "sign in and connect again" from the page; the state is not kept in the browser.

**The application of the person** (`bank_profiles`):
- `PUT /api/bank/profile {app_id, private_key, environment}` needs the **current password** (AUTH-10). The PEM is checked by `RSA.ImportFromPem` (PKCS#8 or PKCS#1, at least 2 048 bits, at most 16 000 characters). Then `GET /application` must answer `kid == app_id`, the environment, the service `AIS` and `redirect_urls` containing the setting. Only then it is stored, sealed. The answer never holds the key, and neither does any log.
- `GET /api/bank/profile` answers app id, environment, `active`, `verified_at`; `POST /api/bank/profile/verify` asks again (a production application becomes active only after the person linked their own accounts at Enable Banking). `DELETE` is refused while a connection exists.

**What B2 decided** (built in `src/Finance/Banks/`: `BankStore`, `BankService`, `EnableBanking/`; the services are in `Service/BankServices.cs`, the pages in `Pages/Banks/`):
- **The step-up** (AUTH-15, base 0.4.7; starting a connection asks for none, see DECISIONS 2026-12-14): the endpoints of the key (`PUT /profile`), of a FinTS login (`POST /fints/connect`) and of a new PIN (`PUT …/pin`) call `StepUp.RequireAsync(ctx, "bank.key", body.current)` before they read anything of the key. A password or code sent as `current` confirms first; without one it passes only while a proof of the last five minutes stands (else `403 stepup.needed`, and the page asks with `withStepUp`). A person of the central sign-in confirms with a fresh sign-in at the hub.
- **`bank_accounts` has four more columns** than 1.2 showed: `currency` (what the bank states; null for none or `XXX`), `cash_account_type`, `iban_token`, `iban_last4`. The choice "new" needs them, and it runs at the choice, before any read. A bank account with no currency cannot be made into an account (`bank.currency_unknown`; the declared currency is not optional yet); it can be skipped or linked to an existing account.
- **The note of owner question 6** (a bank account whose IBAN token equals an account with bookings) is not built: file accounts do not store an `iban_token` yet, so there is nothing to compare. A bank account is always new or fills an empty account; B4 decides when it reads.
- **`renews` is not taken by `POST /connect` in B2.** Renewal is moved and closed as one piece in B4 (6.8), so a half renewal cannot exist.
- **The profile answer** always carries `redirectUrl` (the address to register at the provider, which a non-administrator cannot read from the settings) and the application's fields only when there is one. `GET /institutions` answers `emptyReason` (`bank.profile_inactive` or `bank.empty_list`) when the list is empty.
- **The check at the provider** (profile set and verify): `kid` equals the app id, the environment matches, `services` (when given) contains `AIS`, and `redirect_urls` contains the setting; a missing `active` counts as active. All [unconfirmed] against the sandbox (B3).
- **A session answer** needs `session_id` and a readable `access.valid_until`; an account needs `uid` and `identification_hash`; an account named only by its uid is resolved by `GET /accounts/{uid}/details` (with the person's PSU headers when the bank asks), and one that cannot be is left out. An unusable session is closed at the bank at once.
- **Provider failures as answers:** rate limit 429 with the time, consent, application, PSU and period 409, anything else 500 with our code (the base has no 502). No body, address or exception text leaves.
- **The log of the HTTP client is off** (`System.Net.Http.HttpClient` at warning): it would write every address, and closing a session has the session in its address. A test reads every log line of a whole connect.
- **The callback page** is `BankCallbackPage`, served at `/bank/callback` (`BankUrls.CallbackPath`), so the address the application registers is exactly the setting.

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
| Later reads | `strategy=default`, `date_from = latest_booking_day − bank.overlap_days`, or the day of the oldest row that is still pending when that is earlier (at most 90 days back), `date_to = today` (a `date_from` in the future is pulled back to `today − overlap`) |
| `WRONG_TRANSACTIONS_PERIOD` on the first page of a later read with `date_from` older than 90 days | narrow **once** to `today − 90`, ask again once, never loop |
| Pages | follow `continuation_key` one after another, through empty pages, **at most 250 pages** an account |
| The cap is reached | the read is `partial` (`history_page_limit`), `latest_booking_day` is **not** advanced and pending is not resolved; what was written stays. A first read that hit the cap repeats as a first read next time (it would add nothing; the person sees the code) |
| Pending | the default status set of the bank, which includes the pending rows |
| Today | the person's day (`PersonDay`, see section 2): in a runner's read the zone of the person it reads for |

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
| Purpose | `remittance_information` lines joined with ` | `, else `note`, else the transaction code's text (a bare code such as `PMNT` is no purpose), then the purpose normaliser of FullWorth (`TransactionPurpose.Normalize`, **ported with its tests**; it drops EREF, MREF, KREF, CRED, DEBT, ABWA, ABWE, PURP, COAM and the like, strips labels, prefers `SVWZ+`, joins at most two pieces) **cut to 500 characters, not 180**: 180 was a list's width, and a list cuts by itself |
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
2. **The complete-sync rule.** After a **complete** read of an account (no page fuse hit, no error, no refused page) the rows the read **did not see** are resolved: every pending row of the account whose day lies **inside the window** (`day >= date_from`; with no `date_from`, every pending row; a pending row the bank gave no day has the day it was first seen; one older than 90 days goes too, since no bank answers for it) and whose key is not among the keys seen:
   - untouched: **deleted**, and `booking_successors (old_id, new_id = null, old_key)` written: the bank dropped it, it either booked under another key (step 3 pairs those first) or was cancelled;
   - touched: kept and marked `ended_at = now`. It is not counted anywhere (a pending row never is) and the person decides.

   The window always reaches back to the oldest open pending row (6.5.1). Until 29 December 2026 it did not: a row that stayed pending longer than the overlap was never asked about again and stayed for good. An incomplete read resolves **nothing**, with one exception: a read that reached the end of the list but had single rows it could not read lets go of rows older than 14 days, or one unreadable row would keep every old one for ever: a truncated history may simply not have reached the row. A pending row that comes back clears its mark.
3. **Supersession: pending that the bank keeps reporting although it booked.** Run after step 2's read, on stored rows (also after a partial read: it only looks at what is in the database). `PendingSupersession.Pair` is **ported unchanged with its tests**. A pending row `P` and a booked row `B` of one account match when **all** hold:
   - the same amount **to the cent** and the same currency;
   - `B.day − P.day` is from **−1 to +10** days. *(FullWorth's code and its tests say −1; the first text of this document said "0 to 10, never before". The code is right: a bank's pending day and booking day differ by one across midnight. Corrected here.)*
   - `B.first_seen_at >= P.first_seen_at`, less ten minutes for the pages of one read (a booking that was already there cannot be the end of a pending row that came later: yesterday's coffee and today's);
   - the **first word, at least three letters,** of `counterparty_norm` is equal; an empty or shorter word never matches.

   One booking replaces **at most one** pending row. The pendings choose in the order oldest day, oldest `first_seen_at`, id; each takes the booking nearest in days, then the older `first_seen_at`, then the id: so two runs decide the same. **Better a duplicate than a lost payment:** when in doubt nothing is paired.
   - `P` untouched: **deleted**, and `booking_successors (P.id → B.id, old_key = P.key)` written.
   - `P` not untouched: kept, `ended_at = now`, `ended_by_id = B.id`.
4. **The remembered key.** The next read may hand over `P`'s key again. A candidate that is **pending** and whose key is in `booking_successors.old_key` for this account within the last **90 days** is **skipped**. A payment the bank lists as pending **and** as booked under one reference in the same read is booked, in whatever order or page the two come, and the read stays complete. Kept answers that are read again (a replay) add no pending row and make no booked row pending: what was pending then says nothing about today. After 90 days the row is read as new; a bank does not repeat a pending entry that long.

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

**What a sync reads.** Same cadence floor and back-off as 6.3. **Cash account:** `HKSAL` → one balance `CLBD`, `as_of` the balance's date; `HKKAZ` for `today − bank.fints_history_days` to today, **re-read on every sync** (no incremental window, idempotent by key), pages by touchdown (`3040`) at most **50**; both booked and the unbooked MT940 (pending); applied page by page and resolved by 6.6 (complete = the touchdown chain ended inside the fuse). The `Extra` product name is not read for a kind: the kind is the bank's *Kontoart* of the HIUPD segment (1-9 `current`, 10-29 `savings`, 40-49 `loan`, 50-59 `credit_card`, 70-99 `other`; 30-39 and 60-69 are a depot), and `current` when the bank sends none or the person says otherwise. **Depot:** an account of kind `depot` is made through the normal path first; `HKWPD` with touchdown, **no output currency** (`9210`), the account element capped at version 6 (a depot has no IBAN, `9160`); the MT535 answer is stored as it came in `bank_raw_reports` (sealed, deduplicated by its SHA-256, the **last 10 per account** kept). **Nothing reads the report before phase E**: no holdings, no snapshot, no trade is derived here (1.1: a position is never stored). The shape log of FullWorth (identifiers, never values) is ported.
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

## 7. Sharing (milestone 8; the rules changed in the base first)

The owner decided: single accounts, one person, read-only or editable (#232). FullWorth has three layers (owner and viewer per account, grants, templates); Finanzen has one. Sharing conflicts with two MUST rules of the base:
- **DATA-03:** a row of a person is read and changed only together with its owner; every statement names the `user_id` of the signed-in person.
- **SEC-03:** no rights per object.

**No exception is made in this app.** The base changed DATA-03 and SEC-03 for this (agreed with the base's chief chat on 2026-11-27, released with base 0.4.1):
- Another person reaches a row only through an explicit share that names the row or its list, the person and what they may do (read, or read and change, **which an app may narrow**). Deleting and sharing stay with the owner. Each app tests both directions.
- A row one person makes on another person's row belongs to its maker, **unless the app's rules make it part of the shared row.** In Finanzen they do: a booking, a split or a note made by a person with change rights on a shared account belongs to the account, and both see it.

The share code and its isolation test stay here; they move to the base once a second app (wishlist) shares the same way (CODE-07). Milestone 1 holds nothing of sharing: no table, no view. **The design is section 17** (written in G0): the table without a copied owner, the views, the narrowing, partial access, the invitation, the tests. The decisions this section held are carried there:
- **What a person with change rights may do:** book, split, categorise and note; **not** import, roll back, connect or remove a bank, delete the account or share it (17.2).
- **What a viewer sees:** bookings with their categories and notes, never `raw`, the connection or its secrets (17.1).
- **Budgets and contracts** are shared when every booking they count lies in shared accounts, otherwise *partial access* (17.4).
- **No copied owner:** the share table refers to `(account_id, person_id)`, so it cannot drift (17.1).
- **Capabilities** (SEC-07, a key per app pair): a call reads the data of the person it is made for, only that, never a share (19.2).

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

After the switch it is the only way out, so it is designed now; **the full design is section 18** (written in H0). In short:
- **One file** with everything a person owns: accounts, balances, bookings with lines, categories, rules, collections, contracts, budgets, assets, trades, loans, imports, and their audit entries. It is JSON in a ZIP, with a version.
- **Never a secret:** no `raw`, no bank connection, no key, no PIN, no IBAN token. Connections have to be made again after a re-import.
- **The file can be read in again** through the same ingest path, as a dry run first. The keys make a second import change nothing.
- **Writing it needs the second factor again**, is audited, and is offered for download once (nothing is kept: the answer *is* the file).

## 12. What is taken from FullWorth, and what is left

**Ported, with its tests:**

| Milestone | What |
|---|---|
| 1 | `ImportNumber`, `ImportDate`, the MT940, CAMT and Finanzguru readers |
| 2 | `PendingSupersession`, FinTS, the Enable Banking client's behaviour |
| 3 | `TransactionRuleEngine`, the Germany catalogue, `TransferDetection` and `TransferRules`, `RefundCandidateScoring` (section 13.8) |
| 4 | `ContractCycle` and the contract detection, price changes, `BudgetCycleCalculator`, `BudgetCarryOverCalculator`, `BudgetAmountSuggestion` (section 14.8) |
| 5 | `FxSnapshot` and the rate fetch's rules, `AmortizationCalculator`, `InvestmentPerformanceMath`, `SecuritiesBookingMatcher`, the Yahoo preset's two addresses (section 15.8) |
| 6 | the spend and income rules, the pay-cycle period, the computed insight families (section 16.7) |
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

`bookings.category_source` is null exactly when there is no category. `is_transfer` is true exactly when a source says so (`transfer_id` set means it is one). The source `none` (migration 038) is the person's "not a transfer": `is_transfer` is false, and rules, detection, link offers, file enrichment and a sync's removal leave it; only a hand mark or a link by hand replaces it. Only the owner columns of the booking change: `BookingStore.OwnerColumns` gets `category_id`, `category_source`, `merchant_id`, `is_transfer`, `transfer_source` (the guard test of 6.5.3 turns red until it does), and `counter_iban_last4` is one of the bank's fields (it is in `UpdateSql`, where the same test classifies it).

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

**The name a page shows** (`Bookings/CounterpartyName`, pure; the stored text never changes): the merchant's name, else the bank's text cleaned. A star in a card text is the processor's: `PAYPAL *SPOTIFY` shows `Spotify` (a short processor, then a name), but `Beispielgrab* A-1a2b3c4d5e6f` shows `Beispielgrab`, because what follows the star is the processor's reference, not a name (a text is a name when one of its words has no digit and is not the pattern letter, dash, run of letters and digits). Merchants are made from bank texts in two places only, the brands (a fixed name) and the import's "Dieselbe" naming (the file's name, as the file writes it); neither uses the star rule. A file row that is the same as a stored booking whose shown name is only a code (or empty) gives that booking the file's real name as its merchant (`merchant_source = 'import'`, an existing merchant of that name or a new one), the stored text stays and a merchant a person set (`manual`, `provider`) stays (`MerchantStore.ShowsCodeAsync`, the run's rollback puts the merchant back like any naming). Merchants have no column that tells who named them; migration 050 renames the ones whose bookings all carry `merchant_source = 'import'` and whose name is a code to the part before the star of their bookings' texts.

**Brands** (`Merchants/MerchantBrands`, pure): a small built-in list of bank texts that all mean one merchant, each a run of whole tokens the normalised counterparty must start with (Amazon: `AMZN …`, `AMAZON …`, so `Amazon.de`, `AMZN Mktp DE*2X3Y4Z`, `Amazon Payments Europe S.C.A.` but not `Amazonas Apotheke`); one more brand is one more entry. `AssignmentContext.Assign` uses it only when no spelling of the person matches; the person's merchant of that name (case-insensitive) is found, or made once (`EnsureBrandsAsync`, by the writer and the re-assignment, not by a dry run), and the booking gets it with `merchant_source = 'rule'`; a merchant set by the person (`manual`, `import`, `provider`) is never replaced. A brand names the merchant only: `PaymentProviders` (Amazon Payments among them) matters for transfer evidence and for the Doppelte hint, so the two rules do not meet.

**Catalogue additions (2026-12-16, public facts only).** A new default `leisure.gambling` (Freizeit › Glücksspiel; migration 053 adds it for people seeded earlier, under their Freizeit, in the language of their seed) for lottery and betting brands (Lotto24, Lottoland, Tipp24, the state lotteries, Tipico, bwin, bet365, Oddset); `subscriptions.software` also knows Anthropic, netcup, Hetzner Online, Strato and IONOS; `debt` knows the consumer credit banks Ikano Bank, Santander Consumer and Targobank Kredit. Ambiguous names (a bank's name alone, a surname) stay without a category.

**The catalogue** is FullWorth's `GermanyCategorizationCatalog`, ported as it is (238 lines, 53 entries: brand phrases matched as token phrases against the normalised counterparty, the most specific first, intermediaries such as PayPal and Klarna never treated as merchants; text patterns for the description; a direction per entry) with its 11 tests. It yields a **key**, and the key is resolved to the person's active category by falling up the dotted path (`a.b.c`, `a.b`, `a`) until one exists (inv. data 2.6). If none exists the catalogue says nothing. The merchants and keywords are public facts about companies (SEC-06 is not touched); the list is code, so it is the same for every installation and a change is a release, not a setting.

**Who teaches** (`LearnedHistory`, `TidyWaits.SeenSql`; migration 085): only what the owner set or a file brought. A category set by a person with a write share is marked (`bookings.category_by_guest`), stands on that booking like any manual one and teaches nothing, and neither does a booking a guest made. Rows from before the mark count as the owner's.

**The order of `Categorizer.Decide`** (2026-12-16, fewer bookings without a category): a category that the person set or a file brought (`manual`, `import`) is never touched, that gate is the caller's. For any other booking: (1) the person's own rules in their order (`rule`), (2) the category of the contract the booking pays (`contract`: the contract's `category_id`, found by the matcher of 14.2 or the person's own link; a contract the person refused for the booking, a transfer and an archived category give nothing; migration 052 adds the source to the check), (3) the learned rules of a correction (`learned`), (4) **the person's history** (`learned`): a merchant, else the normalised counterparty, per direction, with at least **three** bookings whose category the person set or a file brought and **all the same category** (`LearnedHistory`, read once per context; the app's own decisions never count, so it cannot teach itself; an archived category is no answer), (5) the built-in catalogue (`catalog`), else none. Two categories among the decided bookings of one merchant mean nothing is guessed.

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
- **A payment provider (PayPal)** (`PaymentProviders`, `ProviderMerchants`): the bank names PayPal, the PayPal account (its name or institution says so) holds the funding row and the real payments, so there is **no account reference** to find them by. A candidate whose normalised counterparty has the word `PAYPAL` and an opposite candidate in an account of the person at the provider are **evidence for each other** (one point), so the pair links by itself under the same rules (mutual, unique, best days; two equal debits on one day are never told apart and stay offered). Once such a pair is linked the bank booking is named by what it paid for: in the PayPal account the one payment of the same amount with the opposite sign of the funding, from five days before to one day after the funding (`PaymentDaysBefore`/`PaymentDaysAfter`, the same two numbers in the SQL of the list; PayPal books the payment first, the bank funds later), not a transfer itself, is looked up (none or two: nothing is done) and **its merchant is given to the bank booking** if that has none (an app-made assignment: a merchant the person's spellings give the bank booking is never replaced; `Assigner` keeps it while the pair is linked and drops it when the pair is taken apart; `updated_at` is untouched). The bank's counterparty and purpose stay as they are; the list row and the booking page add "über PayPal". Merchants are made by the person only, so a payment without a merchant gives nothing to assign: the list and the page then read its counterparty at display time (the booking, its partner in the PayPal account, the one covered payment) and show it as the name; when no payment is covered, the funding row's own counterparty is the name if it is not empty, no provider, no e-mail address and not one of the person's own accounts (Finanzguru writes the shop there), so a pair linked earlier or a payment that arrives later needs no backfill.
- **PayPal "pay in 30 days"** (`PayLater`, pure; `PayLaterStore`). A purchase stands in the PayPal account on its day; the bank debits PayPal days or weeks later, so no counterpart is near. A debit is one that names PayPal, is booked, not ignored, not of a guest and not marked "no transfer"; a purchase is a booked, not ignored minus row of the PayPal account that is no transfer. In this order: (1) a plus row in the PayPal account within 3 days of the debit leaves it to the rules above; (2) a plus row of the same amount 4 to 45 days before the debit, with a purchase of that amount on its day (a day more or less), is **linked** with the debit (an ordinary pair, source `auto`; a plus row without such a purchase is never taken); (3) else a purchase of the same amount and currency from 45 days before to one day after the debit **pays** it: the debit becomes `is_transfer`, source `auto`, **without** `transfer_id` (no migration: nothing else writes that) and counts nowhere. Every purchase pays at most one debit, the ones a linked plus row or a mark of the person covers are used up already; first each debit takes the purchase just before it (so a debit paid late never takes what a near debit paid), then the oldest. Both kinds are the app's own and are judged again after an import, a sync, a booking by hand, a change that deletes, hides or takes apart, and daily (job `pay_later`, the first tick covers what was there before): a purchase that goes makes its debit count again. All in one transaction per person under all the accounts' locks, `updated_at` untouched. "No transfer" on the debit (or taking a late pair apart, which writes it) stays for good. The debit's page says which purchase it paid, the purchase's page when it was taken; the debit takes the merchant of the purchase when there is only one and reads "via PayPal". The forecast does not know the coming debit: it takes the purchase from the PayPal account only (not built).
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
2. For each new row: **merchant** (`MerchantIndex`) → **transfer rule with no target**, or **a counterparty that is another account of the person** (`OwnAccountTokens`: the row's `counter_iban_token` equals the `iban_token` of one of the person's other accounts or an `iban` id of `account_ids`, whoever holds the account; the mark is `rule`, the row is an Umbuchung and no spending, and it needs no partner row) (account, normalised counterparty, direction) → the **contract** the row pays (14.2; its category goes into `Decide`) → **`Categorizer.Decide`** → `insert`. A rule with `mark_transfer` sets the transfer by `rule`.
3. A row that **enriches** an existing booking (3.2: the one-to-one match of a Finanzguru file) gets the file's category and transfer mark with source `import`, unless the existing booking is protected; its own lines are added if it has none.
   - **The file's category text** (Finanzguru's `Analyse-Hauptkategorie` and `Analyse-Unterkategorie`, the only reader that has one) is matched to the person's categories by name, case-insensitively, the subcategory first and then the main category, **after** the seed. **A name the catalogue has under another name** (`FileCategoryMap`: Finanzguru's "Shopping", "Kredit", "Tanken" … by a fixed list, then the catalogue's own German and English names; no case, umlauts written out) goes to the person's catalogue category of that key when they have it and have not archived it, so it is not made again. A text that matches none makes **one category of the person's own** (`custom.…`, named as in the file, no parent, once per text), so a first import also fills the tree the person will work with; FullWorth did the same (inv. pages 9.3). A row's category then has source `import`; the lines of a split get theirs the same way (until now the text was the line's note).
   - **Kategorien aufräumen** (`/categories/tidy`, `ReadCategoryTidy`, `MergeCategories`): the person's own non-archived `custom.` categories whose name `FileCategoryMap` maps to a catalogue category the person still has are listed as proposals (source, bookings, target path); the page merges the ticked ones through `CategoriesLogic.MergeAsync` (delete, not archive) in **one** transaction, the target always worked out by the server. The same list gives the notice on `/categories` and the Start hint `hint.tidy` (rank Data).
   - `Analyse-Umbuchung` marks the booking `is_transfer` with source `import` and no partner.
4. A row that a sync **updates** (6.5.3) is judged again only when its counterparty, purpose, amount or MCC changed: the merchant is derived afresh, and the category only if its source is not protected. The update statement still names no owner column; the assignment is its own statement afterwards, in the same transaction.
5. **After the commit**, `TransferService.DetectAfterAsync(userId, accountIds)` looks for pairs between the new rows and the unlinked rows of other accounts (13.2) and links them in a transaction of their own, taking the two accounts' advisory locks **in the order of their ids** (the apply holds only its own account's lock, so a second lock inside it could deadlock with another apply) and checking again inside that both are still unpaired.
6. **Supersession keeps the person's work** (6.6 step 3): when a booking replaces a pending row that was touched, a category with source `manual` and the collections of the pending row move to the booking if it has none of its own, in the same transaction.
7. **Pending rows are assigned too**, so the row looks right while it waits.

**The fill of old bookings** (`CategoryFillStore`, job `category_fill`, daily, after `bank_sync`, 2026-12-16). Per person, per account under the account's lock, for bookings with **no category** (or not yet marked as an Umbuchung while they name an own account's IBAN) that are not ignored: `AssignmentContext.Assign` decides as for a new booking (own rules, contract, learned, history, catalogue; the own-account mark) and only a decision is written; the unsure stay as they are. The update re-checks that the booking is still without a category, so a person's change is never overwritten, and it does not touch `updated_at`. What it did is kept in `category_fills` (one **open** run per person, unique index) and `category_fill_effects` (booking, category and source set, whether it marked an Umbuchung), the way `import_effects` keeps an import. The first tick after a deploy is the pass over old bookings; later ticks only find what the person's history has taught since, and a bank sync's new bookings are decided at insert (13.3 step 2), so they need no pass. **Undo** (`UndoAsync`, under the person's lock): sets back to no category exactly those effects whose booking still has the category *and source* the fill set (and likewise the Umbuchung mark), closes the run as `undone`; a booking of an undone run is never a candidate again. **Dismiss** closes it as `dismissed`. Pages: 13.6 and PAGES.md. The tables are in the export's left-out list (a record of the past, not data).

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

**The picture of a bank** (`Banks/BankPictures`, table `bank_pictures`) is the one fetch without a person's action. `BankLook`'s table names the address of the app icon of each known bank, and only those constants are ever asked, never a host from a bank's data, an account or a form. The runner job `bank_pictures` (daily) takes the banks that active accounts and bank connections name, that have no picture and were not tried in the last 30 days, at most 8 a run, through `PictureFetcher` with the guards above under one caller of its own; the setting `merchants.logo_fetch` switches it off. A failed fetch is kept as a try and logged as a code. The table holds one row per bank for the installation, no person in it, and is not exported (derived). Which banks have a picture (key and version) is held in memory, loaded at the start and after the job, so no page makes a trip for it; `GET /api/banks/pictures/{key}?v=` serves it with the guard and headers of a merchant's picture. No logo is in the repository.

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
- **The amount of a booking by hand** (1.0.5) is the one thing besides note and ignore mark that `UpdateBooking` takes, and only from the booking's dialog: `BookingsWrite.UpdateAsync` takes the account's lock, reads the row for update, refuses a key that is not `manual:` with `booking.amount_bank` and a booking with split lines with `booking.amount_split` (the lines must keep summing to the amount) and a sign change of a refund or of a refunded spending with `booking.amount_refund` (RefundsLogic: a refund is positive on a negative spending), checks the digits with the booking's currency, and lists `amount` among the edited fields of `booking_origins`. An amount equal to the stored one does nothing extra.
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
- **A rollback of an import** deletes what it created and puts back what it enriched (3.1). The links the app made after the apply are taken apart first, because an auto link leaves `updated_at` alone: a partner on another account becomes an ordinary booking again (or keeps the mark a file, a rule or the person gave it, never the one the app made), and a refund of a deleted original loses its link. It takes the lock of **every** account of the person, in the order of their ids. A category an enriched booking had before comes back only while it still exists (else none), and a merge rewrites `import_effects.before` along with the bookings.

### 13.11 What the review of C1 to C3 changed (2026-11-30)

- **`PersonLock`** (`pg_advisory_xact_lock` on `person:<id>`) guards what is shared by all of a person's accounts: the category tree (create, move, merge), the caps, the picture quota, the merchant merge, and a file import that may add categories. **The order is fixed: the person's lock first, then account locks in the order of their ids, never the other way round.** An import apply therefore takes it before its account's lock.
- **Caps** (one sentence each in [DECISIONS.md](DECISIONS.md)): 500 own rules (a merchant's category rule counts), 1 000 categories, 20 000 merchants, 500 collections. A file that names more categories than the cap leaves the rest of its bookings without a category; the import is not refused.
- **A collection's membership** stamps `updated_at` on bookings and so takes the locks of their accounts (`AccountLock.TakeForBookingsAsync`); a category merge takes all of them.
- **In-request scans** (`/api/rules/preview`, `/api/rules/reapply`): one per person at a time (a session-level `pg_try_advisory_lock`; the second answers 429 `rules.busy` with `Retry-After`), each statement under `set local statement_timeout = '30s'` (`rules.too_slow`). The apply is still one transaction per account.
- **Recursive category queries** are cycle-safe (`union`, `cycle ... set`), and the cycle check runs under the person's lock, so two moves cannot make a cycle.
- **NAT64** (`64:ff9b::/96`) is judged by the IPv4 inside; `64:ff9b:1::/48` is refused. The logo fetch gives a person at most one of its slots, and its per-person history is pruned.
- **Transfers.** A pending booking cannot be linked (`transfer.pending`); marking a booking reads its linked state under the account's lock.

### 13.12 Tidy up (2026-12-28)

- **What waits** is grouped by *payee and direction* (`PayeeKey`: the merchant, else the normalized name, else the single booking): bookings without a category, or, under "Zu prüfen", those the catalogue guessed (`category_source = 'catalog'`). Money in and money out of one payee are two rows, because they never mean the same category. At most 60 payees and 100 bookings of the open one are read.
- **The offer** (`TidySuggest`) is a count, not a guess of the app: the category most bookings of this payee have, else of payees with the same first word (four letters or more); a tie offers nothing.
- **One step** (`OrderPayee`) gives the chosen bookings the category (`manual`) and, with "Für künftige Buchungen merken", teaches the same rule a single booking teaches (13.4) and lets it work on the rest. Ids of another payee, account or person are left out without a word.
- **"Umbuchung"** stands among the keys: the bookings are marked as transfers instead of getting a category, as on one booking (`transfer_source = 'manual'`), and the same switch remembers it as a transfer rule without a target. Taken back, a booking that found its other side since stays a transfer.
- **The way back** (`UndoTidyStep`): `tidy_steps` and `tidy_step_bookings` keep for 90 days what each booking had before and after, and what the rule said before. Only a booking that still has what the step gave it goes back; what the person changed since stays. Not in the export: it is a way back, no data of the person.
- **The history** (`ReadHistory`, `/history`) is read from what the way back needs anyway: `tidy_steps`, `tidy_name_steps` and the answers `double:` and `names:` in `hint_answers`. What one press did is one entry. Nothing is written for it.

### 13.13 The AI proposes, the person takes (2026-12-28)

- **One question, one purpose** (`TidyAi`, purpose `tidy.categories`): "which of the person's categories fits this payee". It goes through the base (`HubAi`): the hub, an AI at the installation's own address, or an OpenAI-style one from the environment, so it works without JulOS. The person's switch, their calls a day and the model are the base's pages of the AI.
- **What is sent** (`TidyPrompt`): the paths of the categories, and per payee the direction, the usual amount in whole units, how many bookings, the name and the purpose of the newest one. `Clean` takes out numbers of five digits and more, IBANs and e-mail addresses. Payees and categories are numbered; no id leaves the house. Bookings of an account with `accounts.ai_hidden` (a switch per account, `/settings/tidy-ai`, in the export) are not in the question.
- **What comes back** is read as pairs of our own numbers and nothing else, so a text of a bank that tries to give orders can at worst bring a wrong proposal. An answer without such a list keeps nothing (`ai_failed`).
- **A transfer** is the last "category" of the question, so the AI can say "money between the own accounts" (`tidy_offers.transfer`); taking it is the key above.
- **Few words:** payees the person's own bookings answer (13.12) are never asked about, neither is one that was answered, "not sure" included, for 60 days (`tidy_offers`, `category_id` null). At most 40 payees a call and five calls a run. Taking a proposal teaches the rule, so the payee does not come again.
- **Nothing changes by itself.** The run is a job of the person (`JobRegistry`); with `tidy.ai_weekly` the runner does it once a week. Proposals stand on `/tidy?what=offers`; the form carries the category that was shown, so what the person saw is what happens. All that one press takes shares a `batch_id` and goes back with one press.

### 13.14 One merchant in several spellings, and what stands twice (2026-12-28)

- **What belongs together** (`MerchantGroups`, pure): bank texts without a merchant whose words are the same once numbers, legal forms and the bank's additions are out ("Drogerie Sonne 0412", "DROGERIE SONNE GMBH"), also with a longer text that starts with a shorter one, unless the shorter is only a kind of shop ("Kino"). A text that differs from a merchant there is only in its umlauts goes to that merchant. The rest is the AI's.
- **The AI** (`MerchantAi`, purpose `tidy.merchants`): one question a run with at most 200 texts and the names of 150 merchants, cleaned as in 13.13, without the accounts hidden from it, and none while there is no new text. It answers a name and our own numbers. `tidy_name_offers` keeps the answer for 60 days. The weekly look (`tidy.ai_weekly`) asks this too.
- **Never more than was shown:** a group whose spelling would win a text from another merchant is not proposed; a text a spelling takes along stands in the group. The form carries a stamp of what was shown, a group that changed since is passed over. A text left out that holds a chosen one is refused (`merchant.holds`), because the spelling would find it anyway.
- **Taking** (`MerchantStore.GatherAsync`) makes the merchant or adds to the one there is, gives it only the spellings that are needed (the name itself when all it finds is in the group, so further branches follow by themselves) and decides the bookings again once. Categories by hand stay.
- **The way back** (`tidy_name_steps`, 90 days): what one press took goes back with one press. A made merchant that was used, changed or merged since stays (`merchant.used_since`). "Getrennt lassen" is an answer in `hint_answers` (`names:<key>`), which goes with the export.
- **Duplicates** (`ReadTidyDoubles`) is the question of 16.4 as a list, all pairs (at most 300) where Start asks about 20; rule and answers are the same, no AI is asked.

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
  period text not null check (period in ('weekly','biweekly','monthly','quarterly','yearly','pay_cycle','custom','project')),
  anchor_on date,                    -- weekly, biweekly: a day a period starts (none: Monday 2024-01-01); pay_cycle: its day of the month is the pay day; custom: the first day
  length_days int check (length_days >= 1),             -- custom and project
  starts_on date, ends_on date,      -- before and after these days nothing is counted
  carry text not null default 'off' check (carry in ('off','positive','negative','full')),   -- nothing, what is left, an overspend, both
  carry_cap numeric, rest_goal_id uuid, rest_since date,   -- 072: the most that is collected; the savings goal that gets the rest, and since when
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

**Days.** A contract's days are `anchor + n × (interval cycles)`, **each counted from the anchor** (`ContractCycle.Occurrence(anchor, cycle, interval, n)`): month ends do not drift (31 January, 28 February, 31 March). FullWorth stepped from the previous day (`ContractCycle.Next`: 31 Jan, 28 Feb, 28 Mar, …); that is the one deliberate change to the ported function, with its 6 tests kept and a seventh that pins the month-end case. `daily` is dropped (nobody has one). **The anchor the days are counted from follows the payments** (`ContractSchedule.DueAnchor`, pure): of the newest six booked payments of a contract (at least three, all but one within 4 days, weekly 1, every two weeks 2) the middle day of the month (weekly: of the week) is the usual one. A payment that a weekend moved to the Friday before or the Monday after counts as on its day; a month end counts as the days past it, as `Occurrence` does; a quarterly or yearly contract keeps its month. An anchor after the newest payment was set by the person and stays. The stored `anchor_on` is not changed; the next payment, the missing payments, the words of the hint, the months ahead, the forecast and the matcher all count from this one. Periods a year: weekly `52/interval`, monthly `12/interval`, quarterly `4/interval`, yearly `1/interval` (`PeriodsPerYear`, ported). **The cost per month** of a contract is `amount × PeriodsPerYear / 12` and per year `amount × PeriodsPerYear`: derived, never stored, shown rounded to the currency's minor unit with `MidpointRounding.AwayFromZero` and never added into a booking.

**Detection** (`ContractDetection.Find`, pure; the numbers are FullWorth's, `ContractDetectionService`):
- **Rows:** booked or pending, not ignored, not transferred, with a day and a normalised counterparty, in the last **450 days**; outgoing for expense proposals, incoming for income proposals. Grouped by `ProviderKey` and currency. A **yearly** rhythm alone is looked for in the last **1 200 days** (the older rows are read of counterparties with at most 60 bookings).
- **At least 3 payments and at least 2 gaps** (a gap is the difference in days between two consecutive payments, and only gaps above 0 count: two on the same day are one).
- **The cycle** is told by the median gap (the upper middle of the sorted gaps): 5 to 9 days weekly; 12 to 16 every two weeks; 25 to 36 monthly; 55 to 70 every two months; 80 to 100 quarterly; 170 to 195 every six months; 340 to 385 yearly; anything else is no contract. **Every four weeks** is told from monthly by at least three gaps that are all 27 to 29 days. With only two gaps, and for a yearly rhythm, **every** gap has to fit. Weekly and two-weekly need amounts within 5 % of the median.
- **Exact amounts first** (outgoing): payments of one amount to the cent that run in a full rhythm of their own (no hole) are a plan of their own before similar ones are joined; a rhythm other than monthly or yearly is taken only when the similar ones do not join it into another.
- **What stopped is not proposed:** no payment on the next due day plus its window, as far as the account of the last payment has been read.
- **Two incoming payments** in months that follow each other are an income only when they look like pay: one is booked as salary, or both are at least 500 and booked as no other kind of income. A monthly income is **anchored on its usual day** (the middle one of the last six), not on the day of the last payment.
- **The amount:** the median (upper middle), and the largest deviation from it divided by it must be **at most 0.35**.
- **Confidence** = `0.45 × gapScore + 0.35 × amountScore + 0.20 × sampleScore`, with `gapScore = max(0, 1 − mean(|gap − median gap|) / max(1, median gap))`, `amountScore = max(0, 1 − variation)`, `sampleScore = min(1, n / 6)`; **kept at 0.68 or more.** Worked example for the tests: six payments of 9.99 with gaps 30, 31, 28, 31, 30 give a median of 30, a gap score of 0.973 (the mean deviation is 0.8 days), an amount score of 1, a sample score of 1 and a confidence of 0.988; three payments with gaps 30 and 30 give 0.90.
- **One proposal per provider, currency, cycle, interval and amount** (the one with the higher confidence, then more payments), minus the dismissed (`contract_dismissals`) and minus a provider that already has a running contract in that currency (FullWorth also compared accounts; here the account is not part of identity); a contract that has ended covers its provider only up to its end, so what is paid after it is proposed again. The category is the most common one among the payments; the next day is the occurrence after the last payment.
- **Proposals are computed when the page asks and never stored**; they need the person's yes (`POST /api/contracts/proposals/accept`), which makes the contract with `auto_detected` and links its bookings. "Nein" writes the dismissal.

**Linking a booking to a contract** (`ContractMatcher.Match`, pure; new, FullWorth linked by hand and by the account):
- candidates are the person's active contracts with the same currency and direction as the booking's sign, whose provider matches (`SameProvider`), and whose `ends_on` is not before the booking's day;
- the booking's amount must be **within 35 %** of the contract's (the bound detection uses): a bigger change is not linked by itself, shows as an unlinked booking and a missing payment, and the person links it with "Zu Vertrag" in the booking's dialog. An amount that differs by **5 % or more** is linked only **near a due day** of the contract (within the window below), so a one-off purchase at the same provider is no payment and reports no price change;
- one candidate: it. Several (two phone lines of one provider): the one whose amount is nearest to the booking's (equal to the cent comes first); two different amounts as near: a link that is there stays, else none (and a proposal in the booking's dialog). **Contracts of the same amount share the payments:** the usual account first, then the one due near the day, then the one without a payment for that due day yet (one each), then the one that ends, then the nearest due day, then the one linked now, then the older one. A tie never unlinks;
- `auto` links are recomputed when a contract is made or changed (`ContractStore.RelinkAsync`: the person's `manual` and `none` are never touched); a link that stopped matching is removed.

**Expected against actual.** For a contract the occurrence `D` is **met** by a booking linked to it whose day lies within a window of `D`: **2 days for a weekly cycle with interval 1, 3 days for every two weeks, else 7**; each booking meets at most one occurrence (the nearest) and each occurrence at most one booking. Pending bookings meet occurrences, which is how "a debit the bank announced replaces the expected one" (PAGES) works; a pending row that ended (`ended_at`) counts nowhere: no linked payment, nothing detection reads, not a row still to come in Buchungen, the forecast or a budget. A debit that came back (one booked refund of it, `refund_of_id`, of at least its amount) is not paid: it meets no occurrence, is no price and nothing detection reads. An occurrence that is unmet and in the past by more than its window is **missing**, but **no data is not "missing"**: it counts only when the contract's account (else the one it was last paid from) has been read up to the day plus the window, that is the last complete read of its bank, or for a file or manual account its newest booked day. A contract **no payment was ever linked to** is not missing anything: it says "Noch keine Zahlung gefunden" (`noPaymentYet`). The contract says "Zahlung fehlt" (a price changed past 35 %, a cancellation, or a new account's bank text). The windows are new numbers, not ported. **Payments that stopped are not one late payment** (`ContractSchedule.Gap`, `Stopped`): two due days in a row passed with nothing since the newest payment (for two payments a year or fewer one that is more than 60 days old is enough). The gap counts from the newest payment, also before the day the contract was made, and never before a day the person set after that payment. The hint then says since when nothing came ("Keine Zahlung mehr"), "Beendet" ends the contract on the day of its last payment, and the hint's key names the first day of the gap, so an answer holds as long as the gap does. That hint has a third answer, "Läuft jetzt woanders", which opens the merge with this contract as the one that stays. **A contract whose payments stopped is in no figure** until one comes again: not in the fixed costs, the averages, the months ahead, the expected future or the forecast (its past payments stay out of the everyday spending too). The list keeps it in a group of its own after the running ones, with the month since when nothing came. The page of one contract shows its open hints at the top, with the same sentences and the same two answers as "Braucht dich", and an answer stays on the contract. **The same contract under a new name** (`ContractRenames`, pure): two running contracts of one direction, currency, account and rhythm with amounts within 5 % and usual days at most 5 days apart, where the payments of one end and those of the other begin one rhythm later (within the window), are a question in "Braucht dich" ("… sind vermutlich derselbe Vertrag"). After those, two running contracts of one provider (or one name), direction and currency are the same question, whatever their amounts, when their payments do not overlap or one has none; two paid side by side are two. "Zusammenführen" opens the merge with both chosen; "Sind zwei" is an answer that stays and can be taken back. **One hint about payments per contract:** while the question is open neither contract says "fehlt" or "Keine Zahlung mehr"; a stopped contract says only "Keine Zahlung mehr" (no deadline, no price). While the question is open and the older one is overdue only the newer one counts (the older one reads as stopped). Nothing is merged by itself.

**Price changes** (ported, `PriceChanges`): the amount of the newest booked booking linked to an active contract, when it is of the last **180 days**, is compared with the contract's. **Two** newest payments equal to the cent and different from the contract are a change at any size; one alone is a change when it differs by **5 % or more** and lies outside the range of the **six** payments before it (an amount that swings is no new price). A change is a proposal that is written (`contract_price_changes`, one pending per contract, refreshed while it stays pending, `evidence_id` the booking). Confirming sets the contract's amount; ignoring remembers that amount (the unique key), so it is not proposed again. FullWorth's optional absolute threshold is left behind (nobody set one). **A price the person set** (the amount in the form, "Geändert ab", "Gehört zu") is kept as a confirmed change of that day; a payment before it is no sign of another price; one that has the amount of a change ahead (14.14) is none either. **An answer to a price can be taken back** ("Zurück"): the change is a question again and a confirmed one gives the contract its old amount back, only while the answer is the newest thing about the contract (no later answer about its price, nothing changed on it since, no newer question).

**Cancellation.** The fields are FullWorth's (`ContractCancellationDetails`) and one of our own, `renew_months` (migration 061, 1 to 120, "Verlängert sich um … Monate"): when it is set, the terms after the first one are that many months, whatever the payment rhythm (a policy paid monthly with a yearly term); empty, they are the payment rhythm. A merge keeps the survivor's, else takes another's. The fields: minimum term, notice, auto-renewal, state `none → planned → sent → confirmed`, the dates, customer number, contact. **The deadline is derived, not stored** (`ContractTerm.NextCancelBy`, pure, new, tested): the next end of a term (the minimum term's end; if `auto_renews`, then each following cycle) that is not before today, minus the notice (days, weeks, or months by calendar); for a contract that renews the deadline is never in the past, also in its first term: a term whose notice has run out is skipped. A contract with `confirmed` and an `ends_on` stops producing days after it. The page warns **60 days** before a deadline (a constant, shown as a mark, not a notice; push comes in milestone 7). The letter generator is left behind.

**Fixed costs and the family.** `counts_as_fixed_cost = false` leaves a contract out of the expected future and the forecast; it stays listed. `ContractStore.MonthlyFixedCosts(userId, currency)` (the sum of the cost per month of active expense contracts that count) is the one number a capability will hand to Gehalt ("what is left of the net pay after fixed costs", SCOPE) in milestone 8; nothing else of contracts is offered outside.

**Merging** (contracts that are one, also after a change of provider and amount): the person chooses the contract that stays and what is the same: contracts of its currency and direction, ended ones too, and proposals (found again as "Gehört zu" does). Whichever stays, **amount, rhythm, pay day, account, provider text and end come from the one with the newest payment**; the providers of the others become aliases (migration 063: an alias is keyed by person, contract and provider, so two contracts can both be found by one other provider; `ContractIndex` tells them apart by the amount). Term, notice, renewal, customer number, contact and note are the survivor's, else another's; name and category can be chosen. All payments move to the survivor as `manual`; the loan moves if the survivor has none. A preview writes nothing and says what happens; the price course is drawn from the payments and shows the change. Audit `contract.merged` with the counts. **A merge can be taken back** ("Zurück" in the message, "Rückgängig" in the changes of the contract, the tool `undo_contract_change` with the merge's id): `contract_merges` (063, undo data, not in the export) keeps the rows as they were; the absorbed contracts, aliases, price changes, changes, the loan and the payments' links come back, only while nothing else changed the survivor (its fields, a later change or merge, an answer to a price). A change older than a merge cannot be taken back while the merge stands.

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
- **A project** (`period = project`, 2026-12-28) is one span from its first to its last day: it never repeats, carries nothing, gets no suggestion, and shows its span before it begins and after it ends.
- **What a period leaves** has three ends: it is gone (`off`, `negative`), it is collected by the budget (`positive`, `full`; `carry_cap` is the most that is ever carried in, applied at every period), or it goes to a savings goal (`rest_goal_id`, the same owner and currency, only when the budget does not collect). An overspend is forgotten or taken off the next period (`negative`, `full`) on its own; the cap is no floor.
- **The rest to a goal** (`BudgetStore.SaveRestsAsync`, job `budget_rests`, daily): three days after a period closed (`RestDays`: card payments of the last day come late) its rest, `max(0, limit + carry - spent)`, is added to `savings_goals.saved` with a step in the course of the goal. `budget_rests` holds one row per closed period, also with 0, so a period is moved once, whatever is corrected later; `rest_since` is the day the goal was chosen, and no period that closed before it is ever moved. "Zurücknehmen" on the page of the budget takes a rest back out of the goal (never below 0) and leaves the row at 0. No money moves.

**A row of the future** is not stored: `{source, refId, day, amount (signed), currency, accountId?, label}`, with `source` one of `pending` (a real booking, stored), `contract`, `planned` (a payment the person planned, 14.13), `card` (what the bank collects for a credit card, 14.15), `budget`; the usual income is a contract with `direction = income`, and later the AI's expectations are another source.

- **Pending and future-dated bookings** are real rows (`bookings`): those with status `pending`, or with a day after today, and they come first in their day.
- **Contracts:** every active contract with `counts_as_fixed_cost` produces its occurrences (`anchor + n cycles`) from `today − window` up to the horizon, **minus the met ones** (14.2) and minus those after `ends_on`. A late occurrence (unmet, within its window of the past) stays, dated its own day, marked late. The row says the contract's name and its amount; the category and the account are the contract's.
- **Budgets:** a budget with an expected remainder produces **one row per period, on the period's last day**: `−max(0, effective − spent − expected contract rows of the period inside its scope)`, in the budget's currency. The current period uses its real figures (pending rows count as spent here, since they are on the list on their own days); a later period uses the budget's `amount` alone (what will be carried in is not known yet) and the contract rows inside its scope. So a budget and the contracts it covers are **never counted twice**, and a row shrinks with every booking and disappears when the budget is used up. A contract row counts against a budget when its category (with children) and its account match the scope's categories and accounts; a scope with merchants or collections never claims a contract row (a contract has neither). A budget with several accounts in its scope is shown without an account.
- **Replacement is the rule, not an action:** a booking that arrives (pending or booked) is linked or counted, so the row that stood for it is not generated any more. There is nothing to clean up.
- **Horizon:** the first request asks for the next 365 days; **later requests continue after the cursor, one year further each time, up to 10 years** (the cap guards the generator). Pages are 100 rows, ascending by day then source then id (LIST-01, a cursor of the last row's place). Generation is lazy: one generator per contract and per budget, merged by day, so a page costs the rows of the page.
- **The balance at the end of a future day** (PAGES) is the account's **booked** balance (the anchor of 15.3, not the preferred one: an available balance already holds the pending rows, which are added again here; corrected in F0) plus the sum of every row of the future up to that day, **per account and currency**: the answer carries the sums per day, account and currency of its rows, and the page adds them to the balances it has. With several currencies and no rates it shows none rather than a sum across them. "voraussichtlich" stands beside it.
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

### 14.10 What D1 to D3 decided (2026-11-30)

Where the build departed from or filled in the text above; nothing here changes a rule.

- **Scripts.** `018_contracts` and `019_budgets` as in 14.1, with two changes: `currency` is `char(3)` and **required** (there is no `currency_code` domain, and a contract or a budget in no currency has no meaning), and a notice has its value and its unit together or neither.
- **The link is written in three places and read in one.** `BookingWriter` (the insert), `Assigner.ReassignAsync` (a sync that changed a booking's words) and `ContractStore.RelinkAsync` (a contract made, changed, deleted, merged, a price confirmed). All three ask `ContractIndex.Match`. `RelinkAsync` reads the counterparties first (a few thousand distinct texts), keeps those whose provider matches a contract, and reads only those bookings; it never writes `updated_at`. **A link to a contract that is no longer active is left as history**, so an ended contract keeps its payments. A transfer is no payment and loses an automatic link.
- **Locks.** Every writer that judges links takes `PersonLock`, then the account locks of all accounts in id order (`ContractStore.LockAllAsync`); a person's say on one booking takes only that booking's account lock. Caps: 500 contracts, 200 budgets, counted under the person's lock.
- **Detection** departs from 14.2 in one point: when the whole group of a provider fails the amount rule, its payments are **clustered by size** (each cluster within 35 % of its smallest) and each cluster of three or more is judged for itself, so one provider with two plans gives two proposals. The numbers are FullWorth's; the confidence worked examples (0.988 and 0.90) are tests.
- **Terms.** `ContractTerm.NextCancelBy` skips, for a contract that renews itself, a term whose deadline has already passed (a deadline of the past is of no use); without renewal the single deadline is shown as it is. **"Zahlung fehlt" looks at occurrences not before the day the contract was made and not before its anchor**, at most 120 days back.
- **A merge makes the moved links `manual`.** The survivor's provider need not be the absorbed one's, and the next judging of `auto` links would take them away. Contracts of another currency or direction are refused (`contract.merge_mismatch`).
- **The payments of a contract are the list of bookings with its `contractId`** (the filter of 13.10's collections), not a route of their own; so is a budget's counted bookings (`GET /budgets/{id}/bookings`, a page of the bookings list restricted to the ids it counts).
- **What a budget counts** reads `counted_rows` as 14.2 says, with two sharpenings. A row counts when it is **outgoing or a refund** (an incoming booking that is no refund is no spending, whatever its category), and a refund is judged by **its original's account**, never its own. An account, a merchant or a collection that a budget's scope names cannot be deleted (`*.in_use`, like a category), and a merchant merge moves the scope: since the review (14.11) the scope never widens by itself.
- **Budget proposals (2026-12-16, rebuilt 2026-12-28):** `BudgetProposals` (pure) offers one budget for every top category with spending in the last six closed months, with its subcategories as parts and never money a budget counts already (`Covered`). Usual is `BudgetSuggestion.Propose` over all six months (zero months included), once for what contracts take and once for the rest; the amount is `BudgetSuggestion.Less` (percent off the rest only, rounded down, never below the contracts). At least 10 a month of free spending. `ReadBudgetProposals` is one trip over `counted_rows` as a budget reads them. `CreateBudgets` makes several in one transaction with one `created_at`; `UndoBudgets` takes back what still has that instant as `updated_at`, for a day. "Nein" is a row of `budget_proposal_dismissals`, per person, moved by a category merge; the category stays to choose on `/budgets/offers` but is not ticked.
- **Carry-over and the suggestion** are the ported pure functions (`BudgetCarryOver`, `BudgetSuggestion`); the period window of the suggestion is the shorter of "the person's first booking in that currency" and the window of the period (a first period that is only partly there is not used). Budgets are listed from **one ledger**: the counted rows of the widest range are read once and each budget's scope is judged in memory, so twenty budgets over a hundred thousand bookings cost one scan, not twenty (the first version read them side by side with `Task.WhenAll`; D3p replaced that).
- **The future.** `GET /bookings/ahead` as 14.6; the real rows (`pending` or dated after today, from today on) come from `BookingStore.AheadAsync`, which shares its conditions with the timeline (`Conditions`, `Part`); the timeline's `past=true` is its complement, so a booking is in exactly one of the two. A budget row claims a contract row by the contract's category (subtree) and account; the current period of a budget uses its effective amount (carry included) less what is spent (pending included) less the contract rows inside it. A late row is dated its own day and flagged. Cursor: `day|rank|id` with pending before contract before budget; the answer says its `horizonEnd` and `more`, and the page asks for `from = horizonEnd + 1`.
- **The balance at the end of a future day** is the page's: today's day end (booked rows and the measured figures, `BalanceHistory`) plus the page's per-day sums, added in order as the pages arrive. It is shown only when every row of the future is in the scope's currency.
- **The runner's job `contracts`** is daily and does the price changes; confirming a price changes the contract's amount and judges the links again; an ignored amount is not proposed again, a confirmed one that comes back is.
- **Measured** (`dev/measure.sh`, targets 7 and 8): see STATE.
### 14.11 What the review of D changed (2026-11-30)

The independent review of D1 to D3p found these; each has a test in `ReviewD4Tests` (or the pure test classes).

- **An ended budget stops projecting.** `PlansAsync` leaves out a budget whose end is before today, `ExpectedGenerator.Budgets` skips it again and never makes a row dated before today.
- **A scope never widens by itself.** `budget_accounts`, `budget_merchants` and `budget_collections` point with `on delete restrict` (`024_budget_scope_restrict`): deleting an account, a merchant or a collection a budget names is refused with `account.in_use`, `merchant.in_use`, `collection.in_use` (the details say how many budgets), as a category already was. A merchant merge moves `budget_merchants` to the target (one row when a budget names both); `MerchantStore.MovedColumns` lists every column that points at `merchants` and a test asks the database, like the category merge's, so a future scope table cannot be forgotten. There is no collection merge. An import rollback keeps the account its run made when a budget's scope names it (the account then stays, empty; the audit entry carries `account_kept: budget`). This overrules the first build, which let a deleted account leave the scope and so counted every account.
- **An automatic link of an inactive contract stays** when the rules are reapplied (`ContractIndex.Has`), as `RelinkAsync` already left it.
- **Dates and work are bounded.** `starts_on`, `ends_on`, `carry_from` and `anchor_on` of a budget, `anchor_on` and `ends_on` of a contract, the `anchorOn` of a suggestion and the `at` of a budget's status lie from 2000-01-01 to ten years after today (`PlanDates`, `plan.date_range`). `from` after the horizon of the future answers an empty page before any date arithmetic. The spend of a period is two binary searches over running totals (`DayTotals`), not a scan of every day per period; a carry past its guard keeps the **newest** 20 000 periods; the contract rows a budget covers are found once per budget and walked with its periods. `dev/measure.sh` target 9 puts 180 budgets of one-day periods since 2000 on the 20 of target 7 (the cap of 200) and asks for the status and the future under 2 s each.
- **A later period counts what the bank already announced.** `PlansAsync` reads the ledger up to the horizon (pending and future-dated rows included) and gives each plan `SpentIn(period)`; a later period's row is its amount less that less the contract rows inside it, so a debit the bank announced is not counted twice.
- **Accepting a proposal carries its amount** (`ProposalRequest.Amount`, matched to the cent of the currency), and the "has a contract already" test of detection is per proposal: the same provider, currency and direction with an amount within 35 % of the contract's. The other plan of a provider with a contract is still proposed. The contract made from a proposal is found by the proposal's text.
- **A contract is found by its own text.** `contracts.match_text` ("Text im Kontoauszug", `025_contract_match_text`) is set from the proposal or, when left empty, from the first name; `provider_key` is derived from it. Renaming a contract no longer relinks anything; changing the text does, on purpose. It is editable in the contract's dialog.
- **A confirmed cancellation needs `endsOn`** (`contract.cancel_needs_end`); **the next day of a contract that has not begun is its anchor.**
- **The daily job** `contracts` isolates each person (a failure is logged and the others are still done), takes the person's lock and reads the amount again inside the transaction, and refreshes a pending proposal for the same new amount (its evidence follows the newest payment).
- **A dismissal** is only taken for a proposal that is there (or one already dismissed), and its key is at most 200 characters.
- **The real rows of the future are cut at 2 000 openly.** `BookingStore.AheadAsync` returns whether it cut; the answer then ends before the last day it holds (`horizonEnd`, `more: true`, `truncated: true`) and the next request starts on that day.
- **Numbering.** The two scripts are `024` and `025`, not `020` and `021`: the scripts of milestone 5 (`020_rates` to `023_depot`) are built beside this one, and two scripts of one number stop the start.

### 14.12 Verträge: hints with an answer, "Gekündigt", groups, fixed costs ahead (2026-12-24)

- **Hints with an answer** (`ContractHints`, `AnswerHint`, `UndoHint`; table `hint_answers`, migration 060). "Erledigt" (`done`) and "Ignorieren" (`ignored`) stand until they are taken back. **The key names the reason**, so only a new reason shows again: `contract:<id>:<day to cancel by>:deadline`, `contract:<id>:<newest missed day>:missing`, `contract:<id>:<first missed day>:stopped` (so "Kommt noch" about a late payment does not hide that the payments stopped), `price:<change>` (one row per new amount; confirming or refusing the change clears the answer), `proposal:<currency>:<direction>:<rhythm>:<interval>:<amount>:<provider>` for a contract that was found. The last one is kept where "Nein" always was (`contract_dismissals`, new column `answer`), because a proposal is found again by its provider and a size that may move by 10 %. Only hints about contracts can be answered; the others name a thing and not a reason, and can only be hidden for 30 days. An answer changes the hint and nothing else. At most 2,000 answers per person; the oldest goes. `ContractsView.Hints` are the open ones, `Answered` those whose reason still stands. A found contract is only a hint on Verträge: detection reads more than a year of bookings, which the start page does not pay for.
- **"Gekündigt"** (`CancelContract`), the one way a contract ends, now, later or in the past: `ends_on`, `cancel_state = 'confirmed'`, `cancel_confirmed_on` (the day it was cancelled, when it is known) and the contract's note. The contract runs, is expected and counts as a fixed cost until that day, and has no deadline any more. Without a day it takes `ContractDetail.SuggestedEnd`: the last day it has already, else counted from the day the notice was sent (today when that is not known or still to come): the end of the term that could still be left then; without a minimum term the day before the first day it is due after that day plus the notice; else the day before the next payment. The filter `state=cancelled` shows these. After its last day it stands under "Beendet" and gives no hint any more, not of a price either. "Läuft doch weiter" takes the cancellation and its end away; an end the contract has without a cancellation stays while it is still to come. Nothing is sent to a provider.
- **Groups and filters** (`ContractGroups`, `ContractFilter`; the address through `ContractsAddress`): `group=due|category|account|cycle|amount|year`; filters `state`, `q`, `accountIds`, `categoryIds` (a main one with those under it), `cycles` (`monthly` or `monthly:3`). Every running contract is in exactly one group. A sum is per currency and direction, exact and rounded once. Keys: due `week`, `month`, `next_month`, `later`, `none` (late counts as `week`); bands `0-10`, `10-25`, … `250-` and `0-100` … `1000-` (the lower limit is in, the upper is not); a main category's id, an account's id, `monthly:1`; `none`. The summary, the fixed costs and the hints are always of all contracts.
- **Fixed costs month by month** (`FixedCostPlan`, pure): per currency the average of a month and a year, this month (`Paid`, `Open`, both together) and the twelve months after it, the first of which is next month. What is coming is `ExpectedGenerator`'s, so a yearly premium stands in its own month. Open this month: noted and future-dated bookings of a contract, every payment of this month that has not come (however late, unlike the forecast, which gives it up after its window), and one of the month before that can still come. Ignored bookings, income and contracts that do not count are out; what a contract that is over by now cost this month was paid and is in.

### 14.13 Planned payments (2026-12-28)

What a person knows of **one** payment to come: table `planned_payments` (migration 066): direction, amount without a sign, `is_about`, a day **or** the first of a month, name, account, category, contract, note, state (`open`, `met`, `dropped`), the booking that met it. Composite owner keys; a deleted account, category or contract clears its link, a deleted booking opens the payment again. `PlannedRules` is pure and holds every rule, `PlannedStore` the statements.

- **One more source of the generator** (`ExpectedGenerator.PlannedSource`, 14.4): Buchungen, Start, the forecast (kind "Einmalige Zahlungen") and the budgets read the same row. A planned expense in the scope of a budget is covered by it, like a contract's payment. In the order of a day it stands after the contracts and before the budgets.
- **Only a month is known:** money going out counts on the first day of the month, never before today; money coming in on the last.
- **Which booking can be it** (`Fits`): direction, currency, the account when one was named, the amount to the cent (`is_about`: within 20 %), a day within 14 days of the planned day or month. Transfers and ignored bookings never.
- **By itself or a question** (`Find`): linked by itself only when one booking fits **and** it shares a whole word with the name (or is a provider of the contract), no second planned payment could claim it, it is not a contract's regular amount, and it was first seen after the payment was planned. Everything else asks "Ist das die geplante Zahlung?". A "no" is kept in `hint_answers` as `planned:<payment>:<booking>`; taking a link back is a "no" too, so it is not linked again at the next sync. Runs after a sync, an import and a booking by hand, in a transaction of its own under the person's lock. A pending booking that is replaced by the booked one, or a copy that is merged, hands its planned payment on.
- **Late:** 14 days more as a payment of today (in the forecast it is trusted, unlike a late salary), then it no longer counts and a hint asks (`planned_late:<payment>:<last day>`, so a new day asks anew).
- **A booking that met a planned payment is no regular payment of a contract**: it meets no due day, is no price change and moves neither the rhythm nor the yearly cost.
- **A guest** of a shared account sees none, and nobody plans on an account that is only shared with them.
- **Merging contracts** moves the planned payments to the one that stays; taking the merge back gives them back.
- **No choice of looks in the app.** While a page is being decided it can be shown in several looks on the test server; before it goes to the real app one is chosen and the others are deleted, with the switch between them.

### 14.14 "Geändert ab" for a day to come (2026-12-28)

What a contract costs, or which account pays it, from a day up to ten years ahead: table `contract_changes_ahead` (migration 066), one row per contract and day; an empty amount or account stays as it is. The contract keeps its amount of today.

- **One rule** (`ChangesAhead.On`, pure): the amount and the account of a contract on a day are those of today with every change up to that day applied. `ExpectedGenerator.Contracts` asks it for each payment, so Buchungen, Start, the fixed costs of the months ahead, the budgets and the forecast all have the new amount from its day. The cost of a year, the sums and the groups stay those of today; the contract says "ab 1. März 650 €".
- **On its day** the daily job `contracts` makes it, exactly like "Geändert ab" with that day (history, way back), and deletes the row, so a second run finds nothing. A contract that is over keeps its changes and does not show them.
- **Before its day** it can be edited (`replaces`) and taken out. A second change for a day takes the place of the first; one that changes nothing is not kept; none after the end of the contract; at most 24 per contract. Another currency takes the amounts ahead out.
- **A payment that has the amount already** is no new price proposal.
- **Merging** keeps the changes of the contract with the newest payment, like its amount; taking the merge back gives all back. Deleting a contract takes its changes along; a deleted account leaves the rest of the change.

### 14.15 Instalment purchases of a credit card, and its next debit (2026-12-28)

What a card's statement (5.2) says beside its bookings. Migration 068: `card_statements` (days, totals, next debit; of the account it is taken from only the token and the last four characters), `card_statement_rows` (the "RATE … (n/N)" and "RATENKAUF, N MONATE" rows) and `card_plans`, the purchases made from them.

- **The statements are kept, the plans are made anew** (`CardPlans.Of`, pure; `CardStore.RebuildAsync`) after every import, rollback and restore. So the order in which statements are read makes no difference and an older one never moves a plan back. The export holds the statements, not the plans (EXPORT-FORMAT, version 6). A second statement with the same last day is not kept.
- **Which rate is which plan:** merchant, amount and N, and n grows with the statements; the last rate may differ by cents. A plan is done at N of N, or when the newest statement no longer lists it (paid off early).
- **The purchase** is the one of the price and the merchant that "RATENKAUF" names. A plan that began before the first statement has none. Then, and with interest, what is left is rate × rates to come and said with "etwa"; else it is the price less what was paid, to the cent.
- **The balance is the debt.** The plans explain it; their sum is nowhere shown as a second debt.
- **The next debit** (`CardDebits`, pure) is a row of the future with source `card`: the day and amount of the newest statement, and in the months after it only the rates still due, since new purchases are not known ("mindestens"). It stands on the account of the token, else on the only one with those last digits, else on none. It is a transfer to the card: no budget counts it, and a forecast that holds the card account as well leaves it out. A booking takes its place when it is linked with the card, or has the amount named, or comes from the card's bank with at least that amount, from 6 days before to 14 days after; after that the row is given up.
- **Missing statement:** when the total before is not the last total of the statement before it, the dry run and the page say between which days one is missing; the rows are taken, the balance stays the one of the newest statement.
- **Counted twice?** The dry run names a loan or a contract of the same bank with a link; nothing is changed.
- **A shared card account:** a guest sees bookings and balance, not the purchases or the debit (they name another account of the owner).

### 14.16 "Raten und später bezahlen" (2026-12-28)

What a person bought and has not paid yet, as one sum with its months (`Owed/OwedMoney`, pure; `/owed`, and a card on Start only while something is owed).

- **From two sources:** the open plans of the cards (14.15) and the purchases of PayPal "pay later" that no debit has paid (`Transfers/OpenPurchases`, the same matching as `PayLater`, read backwards). A loan has its own page and is not in it.
- **A purchase paid later speaks only for a person who has paid this way before:** PayPal does not say how a purchase is paid. It counts from the seventh day (a bank that pays at once has done so by then) to the 45th, and its day is the usual one, 30 days after the purchase, called "vermutlich". A purchase of a file that the bank brought too (16.4, "dieselbe Zahlung") is asked about and not owed twice, and a row that names PayPal itself is PayPal settling an earlier purchase, not one of its own.
- **The sum and the months agree.** The debit the newest statement names already holds its rate, so the first month is the one after it; months an old statement leaves behind are not shown as coming. An amount without a rate is left out and its currency named.
- **Each plan has its own months** (what is still open after each debit, until nothing is), for the picture on its page.
- The tool `read_owed` reads the same. `OwedMonth.Parts` are the single debits of a month; they add up to its amount.

### 14.17 Planned transfers (2026-12-29)

How money moves between a person's own accounts, once or regularly: tables `transfer_plans` and `transfer_plan_parts` (migration 082), composite owner keys, gone with the account they come from (a target goes with its account). **The app never moves money.** All accounts of a plan are the person's own, hold money (no depot, no loan) and are of one currency.

- **When** (`TransferPlanMath.Days`, pure): after the salary plus some days, on a day of the month (the 31st of a shorter month is its last day), every week, or once. A paused plan has no runs.
- **Which salary:** the contract the plan names, else every income of the salary category on the account (contract or booking), else the account's largest income contract. The day is the booked one, else the expected one; a late salary is not counted on.
- **How much** (`Amounts`): fixed, a percentage, or the rest, after `keep_amount` stays. After a salary a percentage is of the salary; else of the balance expected that day less what stays. Several percentages are together their exact share, to the cent (what cutting leaves goes to the parts that lost the most). The rest is never below 0 and takes the rounding. Without a balance a part has no amount and says why.
- **One place works it out** (`TransferOutlook`, pure; `ForecastPlan.Transfers`): the forecast, `ShortAccounts`, the list of one account, "Frei", the page and the hints read the same runs. An open part gives two moves, out of one account and into the other; over all accounts they add up to nothing, so budgets, spending and income never change. "Frei" takes off what goes to an account that does not count, in place of the standing order it would guess for the same two accounts; a plan never adds to it.
- **Contracts stay** (`keep_contracts`, migration 083; off for plans made before): what is shared out is the salary (or the balance) less the contracts and less `keep_amount`. The contracts are the payments of contracts (loans among them) and planned payments out of the account the money comes from (`TransferPlanMath.Kept`, from the rows of the one generator, so no second calculation), each once. After a salary: from its day to the day before the next one, also what is booked or pending already; without a known next salary (or one more than 45 days away) a month. A plan on a day, weekly or once: only what comes after the run's day (or today) until the next salary, since the balance holds the rest. Not among them: income, budgets, cards' debits, contracts of other accounts or without an account, and paused ones (a booked payment follows the same conditions as an expected one, so the sum does not change on the day it is booked; one ended since still counts as paid). A contract whose newest transfer went to a target of this plan, or to a target of another running plan from the same account that its amount fulfils, is left out (it would count twice); a standing order to an own account that no plan covers, or with an unknown other side, is kept. The debits of cards and the contracts without an account are named under the list, not subtracted. When contracts and `keep_amount` are all there is or more, a percentage and the rest get nothing and fixed amounts stay; the preview says what is missing. A percentage after a salary stays one of the whole salary.
- **Settled** by a booked transfer between the two accounts from 3 days before to 7 days after the run: a fixed amount to the cent; after a salary a share between half and double of what was worked out; else any. The nearest pairs first, one transfer settles one part. "Ist es doch nicht" is kept in `hint_answers` (`transfer_no:<plan>:<day>:<booking>`).
- **Pending** at the bank: a row that is still pending, leaves the account of the plan, has no contract and is the amount of a fixed part to the cent, inside the same days, settles that part for the time being (state `pending`), so it is not counted twice. It is read each time, nothing is stored: a row that ends without a booking leaves the part open.
- **Missing:** 3 days after its day a hint (`transfer:<plan>:<day>:<account>`) with "Ist erledigt" and "Diesmal nicht", both taken back again. An open part counts as money of today for 14 days, then no longer. Runs before the day the plan was made are not looked at.
- **Deleted** plans are kept a day for "Zurück" and go for good at the next change.
- Not read: the list of the future as a tool (`read_ahead`) and Start's "coming next" do not show planned transfers; there is no AI tool to make one.

## 15. Milestone 5: rates, net worth, depot, loans

Designed in E0 (2026-11-30, under the owner's mandate) from FullWorth #205, #204 and #201 (questions only; each is answered here, and the answers that are a matter of taste or money stand in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) as "decided without the owner"), inventory data 1.6, 2.1, 2.8 to 2.10 and 3.2, the owner's answer on depot prices (2026-11-28: a free source like FullWorth's Yahoo preset, found by the ISIN, values computed here), finance-2025's `FINANCIAL_DATA_CONSISTENCY.md` and FullWorth's code at 0.90.0 (`Fx`, `Portfolio`, `Loans`, `Reconciliation`). The scripts are `020_rates.sql`, `021_loans.sql`, `022_wealth.sql`, `023_depot.sql`. Code lives in `src/Finance/Rates/`, `Loans/`, `Wealth/` and `Depot/`. It builds on sections 1.2 (the FinTS reports B5 stored), 2 (`Fx` and `Sum`, named there), 4 (the current balance), 6.3 (the runner) and 13 (`counted_rows` is not used here: net worth reads balances, not bookings' categories).

**The principle of finance-2025's document, kept in one sentence:** a derived value is never allowed to go stale next to its source. FullWorth answered it with a pipeline that refreshed materialised snapshots after every write; Finanzen answers it by **storing no derived value at all except a measurement**: a position, a debt, a net worth of a past day and a converted amount are all computed when asked (section 0), and the one table that keeps something (`net_worth_parts`, 15.3) keeps what was *measured on its own day*, which cannot go stale because it is a fact about the past. There is no consistency pipeline to port and no "rebuild all history" job.

### 15.1 The data in plain SQL

Every table follows the ownership pattern of section 1, except `fx_rates` (public reference data, like `job_state` it holds nothing of a person and nothing that says which currency a person holds).

```sql
-- 020_rates.sql
create table fx_rates (          -- no user_id: the ECB's reference rates, the same for everyone
  day date not null,
  currency char(3) not null check (currency ~ '^[A-Z]{3}$' and currency <> 'EUR'),   -- EUR is never stored: its rate is 1
  rate numeric not null check (rate > 0),      -- the value of 1 EUR in this currency on that day (the ECB's own form)
  fetched_at timestamptz not null,
  primary key (day, currency)
);

-- 021_loans.sql
create table loans (             -- a debt with an optional repayment plan: one concept (FullWorth had "loans" and "liabilities")
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, kind text not null check (kind in ('installment','mortgage','private','other')),
  currency currency_code,
  account_id uuid,               -- the loan account kept here (kind 'loan') whose balance IS the debt; then no entered figure is needed (15.5)
  contract_id uuid,              -- the contract that expects the payments (14): the future reads the payments from there, never from the loan
  in_net_worth boolean not null default true,
  interest_rate numeric check (interest_rate between 0 and 100),   -- nominal, percent a year
  payment numeric check (payment > 0), cycle text check (cycle in ('weekly','monthly','quarterly','yearly')), interval int not null default 1 check (interval between 1 and 52),
  first_payment_on date,         -- the plan: rate, payment, cycle and this day, all four or none; the days are this day + n cycles (ContractCycle.Occurrence, no drift)
  ends_on date,                  -- what the lender says; information, the plan computes its own end
  fees numeric not null default 0 check (fees >= 0),
  is_active boolean not null default true,
  note text not null default '' check (length(note) <= 2000),
  created_at timestamptz not null, updated_at timestamptz not null,
  check ((interest_rate is null) = (payment is null) and (payment is null) = (cycle is null) and (cycle is null) = (first_payment_on is null)),
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)  on delete set null (account_id),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete set null (contract_id)
);
create unique index loans_one_per_account on loans (account_id) where account_id is not null;
create table loan_balances (     -- the remaining debt as stated: a measurement, append-only like balances; the plan rolls forward from the newest
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  loan_id uuid not null, as_of date not null, amount numeric not null check (amount >= 0),
  note text not null default '', captured_at timestamptz not null,
  unique (loan_id, as_of),       -- a second figure for the same day replaces the first
  foreign key (loan_id, user_id) references loans (id, user_id) on delete cascade
);

-- 022_wealth.sql
create table assets (            -- what is owned and is not an account: real estate, a car, metal, a collection, a claim, a stake, a pension claim
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('real_estate','vehicle','precious_metal','collectible','receivable','business_interest','insurance_pension','other')),
  name text not null, currency currency_code not null,    -- fixed once a value exists: a valuation can never relabel (P2 "asset valuation")
  share_percent numeric not null default 100 check (share_percent > 0 and share_percent <= 100),   -- shared ownership: the value counts by this share
  in_net_worth boolean not null default true,
  acquired_on date, purchase_price numeric check (purchase_price >= 0),
  facts jsonb not null default '{}',      -- what only this kind has (area, year built, usage; weight; plate): a fixed list of keys per kind, checked by AssetFacts
  note text not null default '' check (length(note) <= 2000),
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id)
);
create table asset_valuations (  -- history; the currency is the asset's, so a valuation cannot carry another one
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  asset_id uuid not null, amount numeric not null check (amount >= 0),
  valued_on date not null,       -- the day the value is true for, typed by the person (the form proposes today and says so); never filled in silently
  recorded_at timestamptz not null,      -- when Finanzen learned it: a second fact, never mixed with the first
  method text not null check (method in ('manual','purchase_price','estimate','appraisal')),
  note text not null default '' check (length(note) <= 500),
  foreign key (asset_id, user_id) references assets (id, user_id) on delete cascade
);
create index asset_valuations_idx on asset_valuations (asset_id, valued_on desc, recorded_at desc);
create table asset_debts (       -- "this loan is the mortgage of that flat": equity is shown, nothing is counted twice (15.3)
  user_id uuid not null references users (id) on delete cascade, asset_id uuid not null, loan_id uuid not null,
  allocation_percent numeric not null default 100 check (allocation_percent > 0 and allocation_percent <= 100),
  relation text not null default 'mortgage' check (relation in ('mortgage','secured','other')),
  primary key (asset_id, loan_id),
  foreign key (asset_id, user_id) references assets (id, user_id) on delete cascade,
  foreign key (loan_id, user_id)  references loans (id, user_id)  on delete cascade
);
create table net_worth_parts (   -- what the runner MEASURED on its own day, per source: the only derived thing kept (15.3)
  user_id uuid not null references users (id) on delete cascade,
  day date not null, kind text not null check (kind in ('account','depot','asset','loan')),
  account_id uuid, asset_id uuid, loan_id uuid,           -- exactly the one that fits the kind (a depot is an account)
  currency currency_code not null,
  amount numeric,                -- in the ORIGINAL currency, signed as it counts (a debt is negative); null: the source could not be valued that day (a price was missing)
  captured_at timestamptz not null,
  check (num_nonnulls(account_id, asset_id, loan_id) = 1 and (kind in ('account','depot')) = (account_id is not null)
         and (kind = 'asset') = (asset_id is not null) and (kind = 'loan') = (loan_id is not null)),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (asset_id, user_id)   references assets (id, user_id)   on delete cascade,
  foreign key (loan_id, user_id)    references loans (id, user_id)    on delete cascade
);
create unique index net_worth_parts_one on net_worth_parts (user_id, day, kind, coalesce(account_id, asset_id, loan_id), currency);

-- 023_depot.sql
create table securities (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  isin text check (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'), wkn text check (wkn ~ '^[A-Z0-9]{6}$'),
  name text not null,
  price_symbol text check (length(price_symbol) <= 24),    -- what the price source calls it, found by the ISIN once (15.4); the person may correct it
  symbol_checked_on date, price_error text,               -- ours: 'prices.not_found', 'prices.unreachable', ...; null when the last try went well
  created_at timestamptz not null,
  check (isin is not null or wkn is not null),            -- a holding without ISIN is allowed (P1-8), one without any identifier is not
  unique (id, user_id)
);
create unique index securities_isin on securities (user_id, isin) where isin is not null;
create unique index securities_wkn on securities (user_id, wkn) where isin is null and wkn is not null;
create table security_prices (   -- per person on purpose: a shared cache of ISINs would say that somebody holds them
  user_id uuid not null references users (id) on delete cascade,
  security_id uuid not null, day date not null,
  source text not null check (source in ('market','bank','manual')),
  price numeric not null check (price > 0), currency currency_code not null,    -- the quote currency, in major units (15.4: GBp is divided by 100)
  primary key (security_id, day, source),
  foreign key (security_id, user_id) references securities (id, user_id) on delete cascade
);
create table depot_trades (      -- THE LEDGER. A position is the replay of it, never stored (1.1)
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, security_id uuid,             -- null for a deposit, a withdrawal or an account-wide fee
  type text not null check (type in ('buy','sell','dividend','interest','fee','tax','deposit','withdrawal','transfer_in','transfer_out','split')),
  day date not null,
  quantity numeric check (quantity > 0),                  -- pieces; for 'split' the factor (2 = two for one)
  price numeric check (price > 0), amount numeric check (amount >= 0),     -- unsigned: the direction is in the type; amount is the gross value of the trade
  fees numeric not null default 0 check (fees >= 0), taxes numeric not null default 0 check (taxes >= 0),
  currency currency_code not null,
  cost_price numeric check (cost_price > 0),              -- the bank's or the person's price paid per piece; null = unknown, never 0, never the price
  source text not null check (source in ('manual','booking','file')),
  booking_id uuid,               -- the booking of the account that paid for it (type 'buy' from a proposal); one trade per booking
  note text not null default '' check (length(note) <= 500),
  created_at timestamptz not null,
  check ((type in ('buy','sell','transfer_in','transfer_out','dividend','split')) = (security_id is not null)),
  check (type not in ('buy','sell','transfer_in','transfer_out','split') or quantity is not null),
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)  on delete cascade,
  foreign key (security_id, user_id) references securities (id, user_id) on delete restrict,
  foreign key (booking_id, user_id)  references bookings (id, user_id)  on delete set null (booking_id)
);
create unique index depot_trades_booking on depot_trades (booking_id) where booking_id is not null;
create index depot_trades_idx on depot_trades (account_id, security_id, day);
create table depot_snapshots (   -- what the BANK said the depot held on a day (MT535): a measurement, like a balance; the ledger is the person's story
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, as_of date not null, report_id uuid unique, captured_at timestamptz not null,
  unique (account_id, as_of), unique (id, user_id),      -- a later report of the same day replaces that day's positions
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (report_id) references bank_raw_reports (id) on delete set null
);
create table depot_snapshot_positions (
  snapshot_id uuid not null, user_id uuid not null references users (id) on delete cascade, security_id uuid not null,
  quantity numeric not null check (quantity > 0),
  price numeric, price_currency currency_code, price_day date,       -- the bank's price, as it sent it
  market_value numeric, value_currency currency_code,
  cost_price numeric, cost_currency currency_code,                   -- per piece (FinTsHolding.CostPrice)
  primary key (snapshot_id, security_id),
  foreign key (snapshot_id, user_id) references depot_snapshots (id, user_id) on delete cascade,
  foreign key (security_id, user_id) references securities (id, user_id) on delete restrict
);
create table depot_booking_dismissals (   -- "this booking was not a purchase of a security"
  user_id uuid not null references users (id) on delete cascade, booking_id uuid not null, at timestamptz not null,
  primary key (user_id, booking_id),
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
alter table bank_raw_reports add column read_at timestamptz;      -- the depot job has made its snapshot from it (15.4); the report stays for the last-10 rule of 6.9
```

Four things to know about the scripts. **`fx_rates` has no owner**, and the ECB's table is the same for everyone; nothing in it says what a person holds, because the fetch asks for every currency and not for the ones a person has (15.2). **`net_worth_parts` is written only for today** (15.3). **`depot_trades.security_id` is `on delete restrict`**: a security that a trade or a snapshot names cannot be deleted from under it; the page deletes a security only when nothing names it (`DepotStore.DeleteSecurityAsync`). **A depot's accounts' `kind` is `depot`** (1.1); a depot has no balance of its own from the bank (6.9), so its value comes from its positions, and an entered balance is only the fallback of 15.3.

### 15.2 Rates and conversion

**The source.** The ECB's daily reference rates through Frankfurter (FullWorth's source, inv. data 2.1): no key, history by day, about 30 currencies, EUR as the base. The address is the instance setting `rates.base_url` (default `https://api.frankfurter.dev/v1` [unconfirmed: FullWorth used `api.frankfurter.app`, and the range answer's shape and its weekly thinning of long ranges are read from FullWorth's parser, not from the provider's current documentation: E1 checks both against the live service once and writes the result down]); a self-hoster can point it at his own mirror. `rates.enabled` (instance, `Bool`, default `true`) switches the fetch off: every conversion then says *missing* and every total *incomplete*, and nothing is ever assumed (P2 "rate provenance").

**What leaves the server, and the rules it leaves by.** The same rules as the logo fetch (13.7), written once as a shared handler, `Net/PublicHttp` (extracted from `PictureFetcher` in E1, the moment a second caller needs it; a source test forbids `new HttpClient` and `new SocketsHttpHandler` anywhere else, so no outbound call can skip a rule):
- **Only the date range and `base=EUR`.** No `symbols` parameter: the answer holds every currency, so **the fetch does not tell the provider which currencies a person holds** (nor that there is a person). The request has no cookie, no credentials and a fixed `User-Agent` of the app's name.
- **https and port 443 only; the host is the setting's host, fixed; public addresses only, checked where the connection is made** (`PublicAddress.Is`, `ConnectCallback`); **no redirect at all** (a provider that redirects is wrong, and the job fails with `rates.unreachable` instead of following it).
- **Small and quick:** 15 s per request; the body is read through `BoundedBody` up to 2 MB; **a window of at most 90 days per request** (it also keeps the answer a daily table where the provider thins long ranges [unconfirmed]); at most 10 requests per tick, one second apart.
- **What is kept of an answer:** only rows with a three-letter upper-case currency that is not EUR and a rate above 0; everything else is counted and dropped. No body, address or exception text is logged or audited, only counts.

**The job `rates`** (a row of 6.3's table, first in the order; no person's id anywhere in it):
- **Due** every 12 hours, and **at every tick while the table does not reach back far enough**.
- **How far back:** `need_from = min(today − 400 days, the earliest booked day or balance day of any person)`, never before 1999-01-04, the first ECB fixing. This is FullWorth's rule (`FxRateBackfill.ResolveFrom`, 400 days and the earliest booking) with its reason: the history converts every day with that day's rate, so a foreign amount without a rate makes that day *unknown* and the curve has a hole.
- **The table stays contiguous**, which is what makes "covered" a question with one answer: the job asks for the window that **ends at the earliest stored day** (the first fill: at today), so the table can never have a hole in the middle, stores the window in one transaction, and stops when `min(day) <= need_from + 7` (the slack for a window that starts on a weekend; without it the earliest stored day is always a little later than asked and every tick would ask again, FullWorth's measured lesson). A failed window changes nothing, and the next tick asks for the same one. At most 10 windows a tick, so 27 years take three ticks.
- **The daily part:** from the newest stored day minus 14 days to today (FullWorth re-checked 60; a revised ECB fixing is rare and 14 days covers a provider that was down, and a window of 14 days is one small request), `on conflict (day, currency) do update`.
- **Failure:** `rates.unreachable` (transport, status other than 200, redirect) or `rates.unreadable` (the body); back-off of the runner (6.3); `runner.job_failed` while it lasts. An installation without internet runs on, and every foreign amount is *missing*.

**`RateBook` and `Fx.Convert`** (pure; ported from `FxSnapshot` with its tests, with the changes named):
- `RateBook.Load(from, to, currencies)` reads the needed rates once (one query: the days of the window minus 14 for the lookback) so a total of 50 000 rows never costs a query per row. FullWorth's `FxAccumulator` is replaced by `Sum`.
- `Fixing(currency, day)`: the newest stored day at or before `day`, **at most 14 days back** (a weekend and a holiday have no fixing); none: missing. **EUR needs none and reports none** (inv. data 2.1: no invented provenance).
- `Convert(Money m, string target, DateOnly day)` answers **`Converted(amount, currency, fixing?)` or `Missing(currency)`**; nothing else, never a number for a missing rate, never 1:1, never 0 (P0-2's twin, P1-12). **The same currency is `Converted` with no fixing** (nothing was converted). A cross rate (neither side EUR) is `amount / rate(from) × rate(target)` with **two fixings, and the older day is the one reported**: a total is only as current as its stalest input. A fixing is **stale** when its day is more than **4 days** before the day asked (a label, not a refusal: FullWorth's reasoning, `StaleAfterDays`).
- **A converted amount is not `Money`.** `Money` refuses more digits than the currency has (2); a converted figure has many and is *derived*, so it is a `Derived(decimal, currency)` that is never stored, never offered as an input to an import, and **rounded once, at the display**, to the target's minor unit with `MidpointRounding.AwayFromZero`. A sum of derived parts is added unrounded and rounded once (a test: three parts that each round up do not add a cent that the whole does not have).
- **Which day's rate:** a booking, a balance's measured day and a measured net-worth day convert **at their own day** (the money rule: the past is not recomputed with today's rate); a figure that is a *stock today* (the current balance, today's positions) at today's day; **the future (the forecast, 16.3) at today's rate**, labelled as an estimate, because no rate for tomorrow exists.

**`Sum`** (pure, new): `Sum.Add(Converted | Missing)` builds `Total(amount, currency, complete, missing: {currency → how many parts}, oldestFixing, stale)`.
- **`amount` is the sum of what could be converted, and `complete` says whether that is everything.** A page may show it only with the words ("ohne 2 Beträge in USD: Kurs fehlt"); this is P2 "a subtotal that omits unconvertible money is marked".
- **An incomplete total is never the input of a derived number.** A change against last month, a percentage, a savings rate and a budget's "ok" are computed only from complete totals and are *unknown* otherwise (`Total.Exact`: the amount when complete, else null). Silence about missing money is the defect; a lower bound that says what it is, is not.
- **A series is stricter:** `Sum.Series` makes one point per day, and **a day with any unconvertible or unvalued part is `null`, a gap, never a smaller total** (P1-9, P1-12). The chart draws a gap as a gap.
- **Provenance:** a total carries the fixings it used (currency, rate, fixing day, stale) so "Kurse" can show them: "1 USD = 0,9091 € (EZB, 2. März)", a rate printed with four significant digits (P2).

**Where it is wired in E1** (the places earlier milestones left open, each with a test): Konten's group sums (13's "no sum across currencies before rates exist" becomes a sum in the report currency with the incomplete note, beside the per-currency figures, which stay); a collection's sums (13: "ohne Buchungen in USD: Kurs fehlt" becomes a conversion at each booking's day); a budget's other currencies (14.2: converted at the booking's day into the budget's currency, `otherCurrencies` kept only for the missing ones; **a budget whose spend is incomplete is `over` if the lower bound is over, and `unknown`, never `ok`, otherwise**, since a lower bound that already exceeds the amount is still exceeded, and one that does not proves nothing).

**The report currency.** The person setting `report.currency` (`Text 3`, `^[A-Z]{3}$`): the currency every total is shown in. **Empty means derived, not hard-coded** (P1-10): the declared currency that most of the person's accounts have, a tie going to the one with the larger holding, and EUR only for a person with no account at all. An explicit currency in a request wins. The ECB list is the limit: a report currency the table has no rates for converts nothing and shows everything missing (the settings dialog offers only the table's currencies and EUR).

**Endpoints:** `GET /api/rates/status` (the newest and the oldest stored day, the last fetch's result, whether the fetch is on, what is missing for the person's currencies: the one answer for "why is it incomplete"), `GET /api/rates?on=<day>&currencies=USD,GBP` (the fixings the app would use, with their days; for the provenance dialog). No route writes a rate.

### 15.3 Net worth, today and as a history

**The definition** (inv. data 2.10, P0-3: one implementation for the headline, the page, the start page's tile and the sparkline; `NetWorth.Today` is the only function that adds, and `NetWorthSingleWriterGuard` of FullWorth becomes a source test: nothing outside `Wealth/` adds a balance to a balance). In the report currency, at today's rates, it is the sum of five kinds of **source**, each of which counts only when the person has not turned it off:

| Source | What counts | Left out |
|---|---|---|
| **Accounts** (not `depot`, not `loan`) | the current balance per (account, currency) (4), each in its own currency (P0-2) | `in_net_worth = false`, `is_active = false`, and an account whose `counts_as_id` is set (it is the same money as another, which counts: P1-14) |
| **Loan accounts** (`kind = loan`) | the balance as **a debt: `−|balance|`**; the bank's sign for a loan account is not trusted | the same exclusions |
| **Depots** (`kind = depot`) | the value of its positions (15.4), in the currencies the prices are in; **if the depot has no position at all** (a depot kept by hand with only an entered figure), its entered balance, flagged "von Hand". **Never both** (P1-7: an entered balance beside a valued portfolio would count the money twice, and the page says "Wert aus Positionen") | an unpriced position: the part is **incomplete**, naming it |
| **Assets** | the newest valuation (`valued_on` then `recorded_at`) **times the share**, in the asset's currency | `in_net_worth = false`; an asset with no valuation yet (it asks for one) |
| **Debts** (loans not linked to an account) | the debt of 15.5, as a negative | `in_net_worth = false`, `is_active = false` |

**Nothing is counted twice, by construction** (#204 question 2, #201 question 5): a loan linked to a loan account *is that account* (the loan adds only its plan); a mortgage linked to a flat through `asset_debts` is **counted as a debt once**, and the link only produces the flat's **equity** for display (`value × share − Σ allocation% × debt`, never a second subtraction); a loan's payments are bookings (and a contract), which are cash flows and never a net-worth source; a depot's cash is its own account.

**Today** (`GET /api/wealth`): `{currency, total: Total, parts: [{kind, amount (converted), complete, missing[], count}], holdings: [{currency, amount}], fixings: [...]}`. Every part is a `Total` of 15.2, so the headline says "ohne …" the moment one rate or price is missing; `holdings` is the same money in its **original currencies**, which the page always can show (the converted number is a derived value, the holdings are the facts). **Negative balances count** and the composition says so ("Schulden" is a line, not a hidden subtraction; P3 "negative balances").

**The history: a measurement kept, the rest computed.**

- **`net_worth_parts` holds what was measured on its own day.** The runner job `net_worth` (every 6 hours, in the order of 15.6, after the balances, prices and rates of the same tick) writes **today's** parts: one row per source and currency, the amount in the original currency, exactly what `NetWorth.Today` summed, `null` where a source could not be valued. **Only today's day is ever written** (`WealthStore.WriteTodayAsync` takes no day; a source test forbids another `insert` or `update` of the table), so **every row is observed by construction**: FullWorth's "was it measured on its own day" predicate and its day of slack (`IsObservedSnapshot` against `WasMeasuredOnItsOwnDay`, the P2 "history rewriting" defect) has no counterpart. Today's rows are replaced by each capture; the last capture of a day is the day's measurement, and a past day is never touched again. **Nothing converted is stored** (the money rules): the conversion happens at the day's own rate when the series is built.
- **Everything else is computed by a back-cast** (`BalanceWalk`, pure) **per source**, for the days a source has no measurement:
  - **Accounts: the anchors are the account's measured booked balances** (`balances` rows of the booked family `CLBD`, `ITBD`, `OPBD`, `PRCD`, `entered`, and the file's anchors; **never** `ITAV`, `CLAV`, `XPCD`: pending money would shift every past day by the pending amount, P2 "pending offset"). An account whose only balances are of the other kind uses the preferred one, as 4 says. For a day `D` the balance at its end is taken from **the nearest anchor on or after `D`**, minus the booked bookings (**all of them: an ignored booking and a transfer moved real money**) in the same currency on the days after `D` up to the anchor's day; with no anchor after `D`, the newest one before it **plus the booked rows since it, so the walk goes on** (the same figure as the headline: the headline is the last point, always; "flat" was the first draft and 15.10 says why it went). **With no booked anchor in a currency the walk starts from the preferred balance of 4** (an available figure, a file's only figure); **with no figure at all there is nothing to walk from**: every day is no balance, and the history names the account in `gaps.noBalance` (booked rows say what moved, never where it started). **A measured balance of a past day is kept and the walk re-anchors on it** (4, P2 "history rewriting"). Only bookings in the anchor's own currency move it (subtracting a EUR booking from a USD balance is arithmetic across units, P0-2).
  - **The first day of an account** is its first booked booking day or its first anchor, whichever is earlier: **before it the account contributes nothing and is not counted as missing**, so a chart over years jumps when an account whose history starts late joins in. **The jump is named, not hidden:** `starts: [{day, kind, id}]` is in the answer and the page marks each ("Konto X ab 12. Sept.; davor nicht bekannt"). The alternative (starting the chart where every account has history) would throw away years of a person's real figures because of one new account.
  - **Depots:** the position at `D` (15.4) times the price at `D`, in the price's currency; before the depot's first snapshot or trade it contributes nothing and appears in `starts`.
  - **Assets:** the valuation with the latest `valued_on` at or before `D` (a step), none before the first: **no value is copied into the past** (FullWorth's rule: "dates before the first recorded snapshot stay zero instead of copying today's value"), and an asset before its first valuation is simply not there, not incomplete. Growth rates (FullWorth's `AnnualGrowthRate`) are left behind (15.8).
  - **Debts:** the loan's debt at `D` (15.5), from its beginning on (computed before its first entry).
- **A measured day and the back-cast are joined per source, not per day:** for a day with measured parts, **each source takes its measured value; a source the measurement did not know** (an account imported with years of history after the day was measured, an asset added later with valuations dated earlier) **takes the back-cast**. So a late import fills the past instead of leaving a dent, and no measurement is ever overwritten by an estimate. The sources are filtered by their **current** `in_net_worth` and `counts_as_id` (a person who says "this does not count" means for all days), and a deleted source's parts are gone with it (the composite keys cascade).
- **The series** (`GET /api/wealth/history?from&to&step=day|week|month&currency`): one `Total` per day, converted **at that day's rate** and made with `Sum.Series`, so **a day with a missing rate or an unvalued part is `null`**. The answer is `{currency, points: [{day, total, measured}], starts, gaps: {days, missing: [...]}}`; `measured` says whether every source of that day was a measurement (the page can draw an estimate quieter) and `gaps` says why there are holes ("14 Tage ohne Kurs für USD"). The default window is 12 months, the page's chips go to all of it; **a request for years is thinned to one point per week or month by the server** (the last day of each), so a chart never gets 3 650 points. A component series (`parts=1`: accounts, depot, assets, debts per point) feeds a stacked view later; it is the same computation.
- **Cost, measured by `dev/measure.sh`:** 25 accounts and 5 years of bookings, the whole history under 300 ms (one query for the anchors, one for the daily sums grouped by account, currency and day, one for the rates, then the walk in memory). A miss moves the daily sums into a materialised table that only the booking writer refreshes, which is a change of this paragraph and not of the rules.
- **No second history, no projection.** FullWorth had two wealth histories (`api/wealth/history` and `api/net-worth/history`, inv. pages 2.10) and a dashed projection with growth, inflation and savings assumptions (`wealth.projection`); there is one history here, and the future of money is the forecast page (16.3), which is the only place a dashed line lives. #223 asks for the same.

**Worked examples for the tests** (invented): an account's end-of-day balances with the anchor `CLBD 1 000,00` on day 3 and the booked rows `−50,00` on day 3, `+200,00` on day 2 and `−30,00` on day 1 are `1 000,00`, `1 050,00` and `850,00` on days 3, 2, 1, and nothing before day 1; with an additional measured `1 100,00` on day 2, days 2 and 1 become `1 100,00` and `900,00` and day 3 stays `1 000,00` (the walk re-anchored; the 50,00 the booking does not explain is visible, not smoothed). Rates: USD `1,0800` and GBP `0,8400` on Friday 2026-02-27, USD `1,1000` and GBP `0,8500` on Monday 2026-03-02. 110 USD on Saturday 2026-02-28 are `101,8518…` EUR with the fixing of the 27th (not stale: one day); 110 USD to GBP on 2026-03-02 are exactly `85,00`; 110 USD to GBP on Saturday 2026-03-07 uses the fixing of the 2nd (stale: 5 days) and a cross of USD of the 2nd with GBP of the 2nd; a USD amount on 2026-04-01 with no fixing within 14 days is `Missing(USD)`.

### 15.4 Assets and the depot

**Manual assets** (inv. data 1.6, as FullWorth had them, with what it bolted on left out):
- **The eight kinds** and the valuation history with its method and **two dates** (`valued_on`: the day the value is true; `recorded_at`: when Finanzen learned it). **A valuation may never relabel a currency** (there is none on a valuation: the asset's own is fixed once a value exists) and **may never stamp today as a valued date the person did not state** (the form proposes today as the field's value and the person confirms it; the API requires the day). **A valuation older than the current one is accepted as history** (it fills the past), and the current one is always the newest `valued_on`; FullWorth refused an older stated date than the current (P2 "asset valuation"), and here it is allowed because it changes nothing about the current value, which is the stricter reading of the same defect.
- **Real estate** is an asset of kind `real_estate`: `facts` holds the area, the year built and the usage (own, let); a mortgage is a loan linked through `asset_debts` (15.3), and the page shows the **equity** and the share. **Shared ownership** (`share_percent`) is #204 question 4: the value counts by the share, and the mortgage by its allocation. Test values are invented (92.5 m², built 1998, bought 2022-05 for 200 000 are FullWorth's owner's real ones, OWNER-QUESTIONS R3).
- **Left behind from FullWorth's real-estate stack** (it was 25 tables bolted on by DOM injection, inv. pages 2.11): units and leases, rental cashflows linked to bookings, improvements and their cashflows, energy certificates and their expiry push, documents, housing-cost entries, the external valuation estimate, the asset-to-contract link, receivable payments linked to bookings. A real-estate manager is a product of its own and nothing in the net worth needs it; they go to IDEAS.md with the list, and the owner can ask for any. **Kept:** what a net worth needs, plus a stale-valuation hint (older than 12 months, 16.4).
- **Vehicles, metals, collectibles, receivables, stakes, pension claims:** a value, a share, a few labelled facts (`facts`: a fixed list of keys per kind in `AssetFacts`, text, a number or a day each, at most 2 KB). No metal price is fetched: a value is typed.

**The depot as a ledger with snapshots of the bank.** FullWorth stored the bank's holdings as trades (`fints_snapshot`, one `security_transfer_in` per security, rewritten on every sync) and then needed `SnapshotRestRule` to stop a bought piece being counted twice, applied in two places that had to agree. Finanzen keeps the two stories apart and joins them in one pure function, because they are two kinds of knowledge: **trades are what the person says happened, snapshots are what the bank says is held**, exactly as bookings and balances are in 4.

- **Securities** are the person's (`securities`), identified by ISIN, else WKN only. The job below makes one for every holding of a report; the person makes one for a trade by hand (by ISIN, which the form checks by its shape and check digit, `Isin.IsValid`).
- **`depot_snapshots`** are made by the runner job **`depot_snapshots`** (every tick, cheap when nothing is unread) from the reports B5 stored: `FinTsStore.NextUnreadReportsAsync(limit 20)` (the depot module reads through Banks' store and Banks never knows the depot: a direction `ModuleBoundaryTests` holds), `Mt535Parser` as it exists, the position's date is the report's capture day, **oldest report first**, then `read_at` is set. A report that cannot be parsed, or that gives no usable holding, **makes no snapshot** (an empty one would value the depot at 0 and call it complete): it gets `read_at` anyway (it would fail every tick otherwise) and `read_problem` (`empty`, `unreadable`), the raw report stays for the last-10 rule, and the net worth names the depot (`report:<depot>`) until a later snapshot exists. Per holding: the security by ISIN (WKN when there is none; a holding with neither, or with no quantity to read, is a row of `depot_snapshot_unassigned`: shown and counted on the depot, named by its value and the net worth as `unassigned:<name>`, never part of the sum), the position's quantity, **the bank's price as a `bank` price row** (`source = 'bank'`, its price day), the bank's market value, the cost price **per piece** (`null` when the bank gives none). **A holding whose price is missing but whose market value is given gets the price market value ÷ quantity** (inv. data 2.9, P1-8). **A bond priced in percent** (`:90A::MRKT//PRCT/`, the quantity is the nominal) gets the unit price market value ÷ nominal, else the percentage ÷ 100 in the market value's currency; with no currency it is unpriced, never guessed. A report of the same day replaces that day's positions.
- **A position is a pure function** (`DepotPositions.At(account, security, day)`), the walk of 15.3 over the same two kinds of fact:
  - **with snapshots:** the quantity on a day is taken from the nearest snapshot on or after it, minus the trades after the day up to it (buys subtract going back, sells add), or from the newest snapshot before it plus the trades since; a split multiplies; **so the bank's figure is always the truth of today and the ledger explains the way there.**
  - **without a snapshot** (a depot kept by hand): the replay of the ledger from zero.
  - **The part of a holding the ledger does not explain** is `snapshot quantity − ledger quantity` on the day of the first snapshot: it is shown on the depot page as **"Bestand ohne Kaufbeleg: 12 Stück"** with "Kaufdatum und Preis eintragen" (which adds the trade that explains it). It is **not** stored and it never needs doing: the value is right without it. **A walk that goes negative on any day** (more sold than the bank ever showed) makes that security's quantity `unknown` for those days and the page says "Käufe und Verkäufe passen nicht zum Bestand der Bank" (the ledger over-explains, which FullWorth reported as `Overexplained` and never swallowed). **`DepotLedger.Replay` refuses a trade after which a position would be below zero on any day** (`depot.oversell`, 409; it replaces FullWorth's database trigger `TR_InvestmentTrades_ValidateLedger`, under the account lock of 3.3).
  - **The average cost** is the moving average over the buys, fees included, `null` (unknown, **never 0 and never the price**, inv. data 2.9) as soon as a buy without a price is in the position, and the bank's `cost_price` is used when there is a snapshot and the ledger cannot say. A gain is shown only where a cost is known.
- **Securities matched from the giro bookings** (`SecuritiesBookingMatcher`, ported with its tests): MT535 gives only today's holdings, so a purchase is reconstructed from the booking that paid for it. A booking of any account that is not ignored and not a transfer, and has an ISIN (shape and check digit; a `?NN` field break inside it is joined first) or `WKN: xxxxxx` in its purpose, is a **proposal**: the gross value is the booking's amount, the quantity is the gross over the security's price on that day (`null` when there is no price: the proposal is then valid and needs the quantity typed), and **a security's proposals are `confident` together when their sum is within 1 %** (`ConfidenceTolerance`) of the holding's. **Proposals are computed on request, never stored; nothing happens by itself:** `POST /api/depots/{accountId}/proposals/accept` makes the trades (`source = booking`, `booking_id`, one per booking), "Kein Wertpapierkauf" writes `depot_booking_dismissals`. (FullWorth applied the confident ones by itself; the position here is right without them, so there is no step that must be done, and what changes the cost basis is the person's yes.) Only buys are recognised, as in FullWorth, and a sale it cannot see is the over-explained case above.
- **Dividends, interest, fees, taxes and deposits** are typed trades; no reader turns a booking into a dividend (an idea). **Broker CSV and PDF imports** (FullWorth's `InvestmentImport*`, `BrokerPdf*`) are left behind (the statement-PDF readers are on the list of section 12); the ledger takes manual entries and the matcher.

**Prices: a free source, by ISIN only** (the owner's decision of 2026-11-28; the fetch follows 15.2's rules and 13.7's):
- **The source** is FullWorth's Yahoo preset, verified there on 2026-09-17: `v1/finance/search?q=<ISIN>` gives the symbol, `v8/finance/chart/<symbol>?period1&period2&interval=1d` gives timestamps, the **plain close** and the currency (see 15.11 for why not the adjusted one, and for the splits). **The instance setting `depot.price_source`** (`Choice`: `yahoo`, `none`; default `yahoo` because the owner asked for it) and **the person's `depot.prices`** (`Bool`, default `true`, like `bank.auto_sync`) switch it off; with neither on, prices come from the bank's report and from the person ("Kurs eintragen", `source = manual`). The unofficial endpoint can change or refuse (it says "for private use"): that is a failure code and the positions stay priced with the newest price there is, never a guess. **Not verified by the build: the live endpoint's current behaviour and its answer to a server that is not a browser; the owner tries it once and STATE.md says so.**
- **Only what the source needs goes out:** the ISIN (to find the symbol, once per security; the symbol is then kept in `securities.price_symbol` and the person may correct it, because a search can pick another listing of the same fund), then the symbol and two timestamps. **Never a quantity, a value, an account, a name, the person's id or any other holding in the same request.** A test records every request of a whole fetch (address, headers, body) and fails on anything but the ISIN, the symbol and the two numbers. **Values are computed here.**
- **The close is the plain one, and a split is taken back (15.11):** the chart asks for `events=split` (a constant, no more leaves than before), and a day before a split is multiplied by its ratio, so a stored price is the one quoted on its day and the ledger's `split` trade explains the quantity.
- **Rules of the fetch:** the host list is fixed in code (`query1.finance.yahoo.com`, and the setting only chooses between the source and none: no free address); everything of 15.2 (`Net/PublicHttp`, https 443, public addresses at the connect, no redirect, 15 s, a bounded body: 1 MB); at most 1 request a second, at most 50 securities a tick; a security is fetched only **while a position is open** (quantity above zero today, or a trade in the last 30 days), from the first day it was held (at most 400 days on the first fetch), later from its newest stored day minus 5 days. Failures are codes with texts (`prices.not_found`: the search found no symbol; `prices.unreachable`; `prices.unreadable`; `prices.currency_unknown`) kept on the security (`price_error`), shown on the depot page next to the holding, **never an exception text**. Logs and audit hold counts only (the ISIN names what a person owns: it is not logged either).
- **The quote currency in major units:** a price in `GBp` (pence) is divided by 100 and stored as `GBP`, `ZAc` the same; any other currency string that is not an upper-case ISO code is refused (`prices.currency_unknown`). A listing in another currency than the fund's is fine: the value is converted with 15.2.
- **Which price counts for a day** (`PriceBook.At(security, day)`, the one place of the rule): the newest `price` row at or before the day, **however old**, **a later day beating an earlier one and, on the same day, `manual` beating `bank` beating `market`**; only a security with no price by that day is **unpriced** (the position's value is unknown, the net worth is incomplete and names the security, 15.2). A price more than 5 days old is **stale**, and every figure made with it says "Kurs vom 3. Dezember" (`priceOf` of the net worth and a depot, `price.day` of a position). The proposals from giro bookings alone guess pieces only from a price of the last 10 days. Today's valuation uses today's day.
- **The job `prices`** is due every 12 hours (after `bank_sync` and `depot_snapshots`, 15.6) and for a person's action ("Kurse aktualisieren", at most 8 a minute and person, at most 2 at a time for the instance, `409 prices.running` while one runs). It writes `market` rows only.

**Performance** (`InvestmentPerformanceMath`, ported with its tests): **TWR** chains sub-periods broken at every external flow (`null` when a sub-period has no positive capital), **MWR** is `Xirr` over dated flows by a grid and bisection and **is `null` when it has more than one root** (it prefers "nicht verfügbar" to a misleading number). Both are the return **of the window**, never a rate per year. **MWR is `null` when pieces of the window have no purchase or sale in the ledger** (the reason names them); pieces that appear or go inside the window without a trade make TWR `null` too. The inputs are built by `DepotPerformance.Build`:
- **The portfolio is the securities** of one depot, of every depot, or of one security (cash is not part of it). **External flows** are buys (value plus fees, entering) and sells (value minus fees and taxes, leaving) and transfers at that day's price; **a dividend is a return, not a flow**, and is added to the end value of its sub-period (TWR) and is a positive dated flow (MWR). A holding the ledger does not explain **enters as an inflow on the day of the first snapshot at that day's price**, and the performance of the time before it is not computed (the window starts there).
- **Windows:** 1 month, 3 months, year to date, 1 year, since the start. **A figure is `null` with a reason (`performance.incomplete`) when a position is unpriced on a boundary day or the walk is inconsistent**, never a percentage from half the data (P1-8).
- FullWorth's benchmark series and watchlists are left behind (15.8).

**Comparison with an index fund** (`IndexCompare`, pure): the depot's flows and values as above, in the report currency at each day's rate, beside pieces of one fund of a fixed list (`depot.index`, a setting of the person; none by default) bought and sold on the same days for the same money. A price of the fund counts when it is at most 7 days old; the comparison starts at the first flow with one, what was held before goes in with its value the day before, and the earlier flows are named. A sale larger than the index holding leaves 0 and is said. Dividends are added to the depot's side (the funds accumulate). A depot with missing purchases is refused with the reason of its return; a missing price or rate gives a reason and no figure. The line has the days the fund has a price on, at most 180, thinned evenly with the first and the last kept; the depot takes its last known price on each, a day it cannot be valued on is left out (before the first one there is no line), and on the first day both sides are the same money. What such a sale paid out that the index did not have counts for the depot, in the figure and on the line. Choosing a fund makes a security of the person that is no holding (no position, no total, no proposal) and whose prices the job `prices` fetches back to the first trade of the person's depots, past the 400 days of other securities; a split of such a fund is not taken back in days already stored.

### 15.5 Loans and the repayment plan

- **One concept.** `loans`: Ratenkredit (`installment`), Hypothek (`mortgage`), Privatdarlehen (`private`) and `other` (a leasing contract is a contract (14), not a debt: it has no asset against it). **An overdraft is not a loan**: it is the negative balance of an account (#201 question 1). FullWorth's second concept, `Liability` (a manual debt with a rate and a payment), is the same thing without a plan, and is a loan here.
- **What a person types, and what follows from bookings** (#201 question 2). At the start: name, kind, currency, **the remaining debt on a day** (becomes the first `loan_balances` row, in the same transaction: **a loan always has a figure**, a test), optionally the plan (rate, payment, cycle and interval, the first payment day, fees, the lender's end), the link to a loan account, and the contract. The payments come from the contract (14) and the bookings it links; **a loan does not read bookings by itself**, so a loan has no hidden step. "Vertrag aus der Rate anlegen" makes the contract from the plan (provider asked, amount, cycle, anchor) when there is none.
- **The debt on a day** (`LoanBalance.At(loan, entries, day)`, pure): **a linked loan account's balance counts, as `−|balance|`, and the plan is only shown**; otherwise **the newest entered figure on or before the day, rolled forward by the plan** to that day (`AmortizationCalculator` from that figure: the payments dated after the figure's day, interest on the balance, `Round(…, 2, AwayFromZero)` at each step, the last payment `balance + interest`), and without a plan the entered figure as it stands. **Before the first figure** (net worth and the loan's page only; a payment split gives none): from the **beginning** on, the plan run backwards from that figure, to the cent of the forward step, never above `original_amount`; level before the first payment day, without a plan, and with a plan whose payment does not cover the interest; before the beginning no debt. The beginning is the first that applies: `started_on`; the purchase day of a linked asset when not later than the first payment and not later than the first figure; the first figure when on or before the first payment day; the first payment day; else unknown, and then the first figure counts for all the time before and the loan asks "Wann hat der Kredit begonnen?" (`started_on`, `original_amount`: migration 065, both optional, no backfill). **An asset before its first value:** from `acquired_on` the purchase price (else the first value); without a purchase date from the earliest beginning of a loan against it, on the first value; with neither the first value for all the time before (`AssetData.At`). A source of unknown beginning starts no line of the history alone: the history begins where something is known. Computed points are not `measured`, and the history names what was taken back (`computed`); a measured day stays. **The plan is a model and a figure is a measurement:** entering a new remaining debt (after a special repayment, a rate change, a fee) re-bases the schedule, and that is the whole answer to Sondertilgung, variable rates and fees (#201 question 3): they are not modelled, they are measured, and the page says "laut Plan" or "eingetragen am 3. Nov.". The effective annual rate is left behind (it needs the lender's fee structure).
- **The schedule** (`GET /api/loans/{id}/schedule`): the periods (number, date, payment, interest, principal, remaining), the payoff day and the total interest, **from the newest figure**. Ported unchanged except two points: **the dates are `first_payment_on + n cycles` by `ContractCycle.Occurrence`, not stepped from the previous date** (`AddMonths` from the 31st drifts, the one change of 14.2, with a test of the 31 January), and the cycle vocabulary is the contracts' (weekly, monthly, quarterly, yearly with an interval; FullWorth's biweekly is weekly with interval 2). A payment that does not cover one period's interest is a refused plan (`loan.payment_too_low`), a schedule of more than 10 000 periods is `loan.schedule_too_long`, both as validation errors, not exceptions.
- **What it shows** (page, `PAGES.md` "One loan"): what is open and when it is over, what is paid off of what was borrowed, interest and repayment per year, what it costs, a special repayment computed and not stored, the schedule by year with its months. All of it is the plan from the stated figures (`LoanOverview`); it does not read bookings. What the property page and the overview call interest is the plan's interest of the payments actually booked (`LoanSplit`), so they differ when the bookings differ from the plan; the taxes do not split a payment.
- **Left behind:** FullWorth's `write-down` and payments store (a loan's payments as rows of their own: the bookings are the payments), the loan's category link (the contract has the category), loan push notices (milestone 7 over the contract's), the second persistence of loans in the Wealth overview. **The interest part of a payment is still spending in the analysis** only if the payment is a normal booking; a payment to a loan account kept here is a transfer and counts as none. Splitting a payment into interest and principal by the plan (booking lines, 13) is an idea.

### 15.6 The background runner

Four jobs join the table of 6.3, in this order within the tick: **`rates`** first (nothing else needs it to start, and every later job converts), then the existing `bank_sync` and `contracts`, then **`depot_snapshots`** (reads what `bank_sync` stored), **`prices`**, and last **`net_worth`** (it measures after the balances, positions, prices and rates of the same tick). Each runs in its own `try` and under the back-off of 6.3; a failure sets `runner.job_failed` like any other.

| Job | Due | What |
|---|---|---|
| `rates` | every 12 h, at every tick while the table does not reach back (15.2) | the windows of the ECB table; no person |
| `depot_snapshots` | every tick | reports without `read_at`, oldest first, at most 20, into snapshots (15.4) |
| `prices` | every 12 h | the open positions' securities, by the person's `depot.prices` and the instance's source, at most 50 a tick |
| `net_worth` | every 6 h | today's parts for every person with a counted source (15.3); a person is one transaction |

The jobs read the person's data one person at a time as that person (every statement names `user_id`); `rates` is the only one that works on a table without an owner, and it reads nothing of a person but the earliest day (`Rates.NeedFromAsync`, one aggregate over all persons, which is why it is a method of its own).

### 15.7 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`. Lists in pages (LIST-01); the small ones that are always read whole (securities of a depot, a loan's figures) say so.

| Route | What |
|---|---|
| `GET /rates/status`, `GET /rates?on=&currencies=` | 15.2 |
| `GET /wealth?currency=`, `GET /wealth/history?from=&to=&step=&currency=&parts=` | 15.3 |
| `GET/POST /assets`, `GET/PUT/DELETE /assets/{id}`, `POST /assets/{id}/valuations`, `DELETE /assets/{id}/valuations/{vid}`, `PUT /assets/{id}/debts` | an asset with its newest value, its share and its equity; a valuation names its day; the currency cannot change once a value exists (`asset.currency_fixed`); the debts replace the asset's links |
| `GET/POST /loans`, `GET/PUT/DELETE /loans/{id}`, `POST /loans/{id}/balances`, `GET /loans/{id}/schedule`, `POST /loans/{id}/contract` | 15.5 |
| `GET /depots`, `GET /depots/{accountId}?on=` | the depots with their value (a `Total`), and one depot: positions at a day with quantity, price (day, source, stale), value, cost and gain where known, the part without a purchase, and the securities' price errors |
| `GET/POST /depots/{accountId}/trades`, `PUT/DELETE …/trades/{id}` | the ledger in pages; `409 depot.oversell` |
| `GET /depots/{accountId}/proposals`, `POST …/proposals/accept {bookingIds}`, `POST …/proposals/dismiss {bookingIds}` | 15.4 |
| `GET /depots/{accountId}/performance?from=&to=&securityId=` | TWR and MWR, or `null` with a reason |
| `GET /securities`, `PUT /securities/{id}` (name, `priceSymbol`), `DELETE /securities/{id}`, `POST /securities/{id}/prices {day, price}`, `POST /depots/prices/refresh` | `409 security.in_use` while a trade or a snapshot names it |
| `GET /accounts` (exists) | gains the account's value in the report currency as a `Total`, for the group sums of Konten (15.2) |

**Also in this milestone.** *Audit* (section 8; subject and counts, never an amount): `asset.deleted`, `loan.deleted`, `depot.trade_deleted` (a bulk of them counts), `depot.proposals_accepted` (count), `depot.prices_refreshed` (count), `security.deleted`. *Erasure*: all of it hangs on `users` (AUTH-12) and the prices go with their securities. *Export* (11) gets assets with their valuations and debts, loans with their figures, securities, trades and the manual prices; **not** the snapshots (the bank's word, re-readable), the market prices (public, refetchable) or `net_worth_parts` (the measured past, which a re-import cannot make again and which is therefore written: it is the one derived thing the export must carry, as a table of its own in the file). *Sharing* (7): assets, loans, depots' ledgers and the net worth belong to the person, not to an account; a person who sees one shared account sees its balance and bookings and none of this. The family (milestone 8): `ContractStore.MonthlyFixedCosts` (14.2) is still the only number a capability hands out, and a loan's payment is inside it through its contract.

### 15.8 What is taken from FullWorth, and what is left in milestone 5

| Taken, with its tests | From |
|---|---|
| `FxSnapshot` (the lookback, the stale label, the cross rate with the older fixing, the rate's provenance), `FxRateProvider.Parse`, `FxRateBackfill.ResolveFrom` | `Fx/`, `FxRateTests` |
| `AmortizationCalculator` (rounding, the last payment, the checks, the cap), with the occurrence dates changed | `Loans/Amortization/` |
| `InvestmentPerformanceMath` (TWR, `Xirr` and its ambiguity rule) | `Portfolio/Investments/`, its tests |
| `SecuritiesBookingMatcher` (the ISIN and WKN readers, the `?NN` rejoin, the confidence) | `Reconciliation/`, its tests |
| `MarketDataPresets.Yahoo` (the two addresses and the paths), the response reading | `Portfolio/Investments/MarketDataPresets.cs`, `ConfigurableSecurityMarketDataProvider.cs`, `JsonPath` read only as far as these two answers need |
| The asset kinds, the valuation's two dates and its rules, the debt links with their allocation | `Portfolio/Assets/` (what 15.4 says) |

| Left behind | Why |
|---|---|
| The consistency pipeline (`FinancialDataConsistency`), `RebuildAllHistory`, the snapshot worker that rewrote history | nothing derived is stored; only today is measured (15.3) |
| The second net-worth history and the legacy `Assets`/`Liabilities` columns of the snapshot | one history, per source |
| `SnapshotRestRule` and the FinTS positions as `security_transfer_in` trades | snapshots are their own kind of fact (15.4) |
| `DismissedSecuritiesBookings` as a gate that auto-applies | proposals are only applied by the person |
| The wealth projection (growth, inflation, savings), the asset `AnnualGrowthRate`, the wealth preview basis | the forecast page (16.3) is the one future |
| The emergency fund preference | an idea |
| Benchmarks, watchlists, the broker CSV and PDF imports and their OCR | not needed for the net worth or the position; ideas and the statement readers of section 12 |
| Real estate's units, leases, rentals, improvements, energy certificates, documents, housing costs, the external estimate | 15.4; IDEAS.md |
| `Liability` as a second concept, the loan write-down and payments tables | 15.5 |
| The wealth export and backup dialogs | section 11 is the one export |
| The depot UI on two pages (Accounts and Net worth) | the depot is on Vermögen; a depot account on Konten opens it |

### 15.9 Tests and the steps

**Tests** (TEST-01), on top of section 9. **The money rules each get one by name**, with the worked examples of 15.3: a missing rate is never 1:1 and never 0; a converted amount is never stored and the original is never overwritten; the past converts at its own day; a cross rate reports the older fixing; a day that cannot be converted is a gap and never a smaller total; an incomplete total never feeds a change or a percentage; the same figure is shown by the headline, the page, the start tile and the sparkline (one function). Pure, without a database: `RateBook` and `Convert` (each lookback edge: 14 and 15 days, stale at 4 and 5), `Sum` and its series, the window planner of the job (the contiguity, the slack, the 1999 floor), `BalanceWalk` (the anchors above and below, the booked family only, an ignored booking moving the balance, a foreign-currency booking not moving it, the first day), the join of measurements and back-cast per source, `AssetFacts`, `LoanBalance.At`, `AmortizationCalculator` (the ported cases and the 31 January), `DepotPositions` (snapshots, the ledger alone, a split, the unexplained part, the negative walk), `DepotLedger.Replay` (the oversell), the average cost with an unknown buy, `PriceBook` (the order of sources, the lookback, stale), the quote-currency reader (`GBp`), `InvestmentPerformanceMath` (the ported ones) and `DepotPerformance.Build`, `SecuritiesBookingMatcher`, `Isin.IsValid`. Against PostgreSQL: the job `rates` with a handler fake (a first fill in several windows, a failed window changing nothing, the daily part, `on conflict`, a redirect ending the attempt, a body over 2 MB, a window answered weekly), no request of any job holding anything but its allowed parts (the price fake records them all and the test fails on a quantity, a value or a name), `net_worth_parts` written only for today (the source test and a store test that a past day survives a capture), a late import filling the past per source, a measured day not overwritten, an excluded source leaving every day, the composite keys of every new table (an asset valuation, a trade, a debt link and a part naming another person's row), a loan with its first figure in one transaction, the isolation of every route, the report currency derived, `Untouched`-style guard for `accounts.in_net_worth` (the sync never writes it), the snapshot job from a stored report of the fake FinTS bank (and a report with a holding without ISIN), `depot.oversell` under two threads at once, the proposals (accept, dismiss, one trade per booking). **The measure** gets: the whole history of 25 accounts and 5 years under 300 ms; today's net worth under 100 ms; the first fill of 27 years of rates in three ticks against the fake.

**The steps** (BUILD-PLAN E1 to E4, recut):

| Step | What | Done when |
|---|---|---|
| E1 | `020`; `Net/PublicHttp` extracted from the logo fetch; the rates job with its fake; `RateBook`, `Convert`, `Sum`, the report currency; the wiring in Konten's group sums, collections and budgets; `GET /rates*` | the money-rule tests above pass; the logo fetch's tests still pass on the shared handler; a budget with a foreign booking converts at the booking's day |
| E2 | `021`, `022`; loans with their figures (the plan comes in E4), assets with valuations and debts; `NetWorth.Today`, the back-cast, `net_worth_parts` and the job; `GET /wealth`, `/wealth/history` | the worked examples pass; a late import fills the past; the history over 25 accounts is under 300 ms |
| E3 | `023`; securities, the ledger, the snapshot job, the positions, the proposals, the prices with `depot.price_source`, the performance; the depot's part in the net worth | the fake-FinTS report makes a snapshot and a priced position; no request leaves with more than the ISIN or the symbol; `dev/smoke-wealth.sh` (a fixture, a foreign account, an asset, a loan, a depot trade, the net worth today and its history, everything twice) is green |
| E4 | the plan: `AmortizationCalculator`, `LoanBalance.At`, the schedule, "Vertrag aus der Rate" | the ported calculator tests and the 31 January pass; a loan's debt rolls from its newest figure |
| E2p, E3p, E4p | the pages of 15.3 to 15.5 and PAGES.md: Vermögen (the headline, the history, the composition, Sachwerte), the depot, the loans | looked at at 375 px and wide, light and dark |
| E5 | Independent review of E (the outbound rules and the request recorder, the composite keys of every new table, `net_worth_parts` written only for today, the money rules' tests, the isolation of every route) and fixes | findings worked off, a table in STATE.md |

**Not built by the build, and said in STATE.md:** the live ECB source (E1 tries Frankfurter's current address once against a fake of the answer's shape and once, by hand, against the real one), the live price source, and a real FinTS depot report; the owner tries them once.

### 15.10 What the build decided (E1 onwards)

- **E1, rates (2026-11-30).**
  - **`PublicHttp` already existed** (13.7), so nothing was extracted: `RateFetcher` takes it. Development gets one widening, and only for plain `http` (the fake of the dev stack, `rates.base_url` = `http://fake-bank:8090/fake/rates`); every `https` address goes through the guarded handler in development too. **The first version let development bypass the handler for https, and the test run called the real provider** (`LESSONS.md`); the tests answer through the logo fake now and never see a socket.
  - **The job is due at every tick and decides itself** (`RateService`): covered and fetched within 12 hours means nothing to do. A fixed 12-hour interval could not make a fill of many years continue tick by tick. A window that brings nothing older ends the tick (no ten identical requests). **The arithmetic of 15.2 "27 years in three ticks" is wrong:** a window is 90 days and a tick asks for ten, so 27 years are 110 windows, 11 ticks, under three hours at the 15-minute grain; 400 days are five windows in one tick.
  - **The status answers `failing`** (the job has failed and not succeeded since), not the provider's code: the runner stores one generic code for every job. The codes `rates.unreachable` and `rates.unreadable` stay in the exception and the log.
  - **The report currency is derived in code**, not SQL (a guard forbids sums of amounts outside `counted_rows`): the declared currency of most accounts, a tie to the larger holding by the balance rule of 4.
  - **Where it is wired:** `GET /api/accounts/totals` (a sum per group and overall, today's rate, hidden accounts left out; the page shows the sum only for a group that holds more than one currency, marked "≈", with the per-currency figures in its tip); a collection's `converted` (outgoing and incoming apart, each booking at its own day); budgets (a row of another currency counts at its day's rate in the budget's currency, `Matching` is the one place that decides, rounding happens once per period; a booking without a rate is named in `otherCurrencies`, and the state is `over` when the lower bound is over and `unknown` otherwise; `CountsToward` follows the same rule). **Not yet wired:** the future of Buchungen and the "voraussichtlich" balance (they still say no figure for several currencies; F2 does that at today's rate).
  - Amounts of a `Total` are rounded once and written as text without trailing zeros ("200", "-120", "44.5"); the page formats them.
- **E2 and E4, loans, assets, net worth (2026-11-30).** The loans were built with their plan at once (E4's calculator is the same code `LoanTimeline` needs for a debt on a day).
  - **`Amortization`**: interest is the nominal rate over the periods of a year, rounded half away from zero at each step; the first payment after the day of a figure is the first day of the plan on or after it, never before the plan's first day; the schedule stops with `loan.payment_too_low` or `loan.schedule_too_long`. The ported FullWorth cases were not available as tests (the source was read, not its tests), so the tests were written from the rules and the document's 31 January.
  - **`LoanTimeline.At`**: the newest figure on or before the day, rolled by the plan; a plan that cannot run leaves the figure as it stands; before the first figure as 15.5 says, when a `LoanStart` is given. A loan linked to a loan account shows that account's balance (`source: account`), counted as `−|balance|`.
  - **Net worth** (`NetWorth.Today` is the one function that adds): groups `accounts`, `depots`, `assets`, `debts`; a loan account is in `debts` but is stored as kind `account` in `net_worth_parts` (the table's check ties kind `loan` to a loan row). `holdings` are the signed sums per original currency.
  - **History**: the balance walk is `BalanceWalk` (running sums, a day is a binary search) with the rule of `BalanceHistory.At` **including its walk forward after the newest figure** (15.3 says "flat"; the forward walk keeps the history and the day ends one rule and is what the headline needs when a booking is newer than the last figure). Anchors are the booked family only (`BalanceStore.BookedAnchorsAsync`). The last point is today's live figure, so the headline is the last point. Years are thinned: day up to 400 days, week up to about 7 years, then month; a coarser step may be asked for, a finer one not.
  - `net_worth_parts` is written by `WealthStore.WriteTodayAsync` only (a source test reads every file); a loan figure replaces the one of the same day.
- **E3, the depot (2026-11-30).**
  - **A transaction commits whatever its callback returns** (`Db.InTransactionAsync`): the first version of the oversell rule returned an error `Result` from inside the callback and the refused sale stayed in the ledger (found by the test that read the ledger back). A write that must be undone throws (`OversellException`, caught outside); the stores of this milestone return an error from inside a transaction only before their first write.
  - **Positions** (`DepotPositions`, pure): a day is the end of the day and the trades of a snapshot's day are in the snapshot; the ledger alone replays from zero; with snapshots the walk starts at the nearest one. The oversell rule is the same walk, so a sale after the bank's figure is limited by it and a sale inside what the bank showed is not refused.
  - **The depot's value** (`DepotService.SourcesAsync`): by positions when the account has any trade or snapshot (one source per price currency, 0 when everything was sold, a part named `price:<security>` for an unpriced one), otherwise its entered balance. Never both.
  - **The price source**: `depot.price_source` (`yahoo` default, `none`) and the person's `depot.prices`; the host is fixed in code and a development-only `depot.price_base_url` names the fake over plain http, like the rates. **Not verified: the live endpoint's behaviour and its answer to a server that is not a browser** (the build never calls a real provider; the owner tries it once). The fetch is bounded: 1 MB, 15 s, no redirect, 50 securities a tick, a second apart, and a security without an ISIN cannot be searched (`prices.not_found`).
  - **Performance** (`DepotPerformance`): flows at the start of their day, values at the end; a dividend is a return; the whole result is null with `performance.incomplete` when a position is unpriced on any boundary, a trade has no value or a rate is missing. When the bank held more than the ledger explains the window starts the day after the first snapshot (the walk back already counts those pieces as held).
  - **Proposals** (`BookingMatcher`) are computed on request from the debits with an ISIN-like or WKN-like text (a SQL prefilter, then the ported matcher); accepting makes `source = booking` trades, one per booking, and the quantity is the proposal's or the typed one.
  - The cost price of the bank's report is read by the existing MT535 parser only in the shape it knows; the fake report of the tests has none, so a depot built from it shows no cost (unknown, never 0).

### 15.11 What the review of milestone 5 changed (2026-11-30)

An independent review found eighteen things; each has a test that fails without its fix (`ReviewE5Tests`).

- **Crashes and silent zeros (fixed first).** A depot with two unpriced positions broke the history and Start (an unused dictionary keyed by source and currency); `BalanceWalk` indexed the last of no anchors; a report that gave no holding wrote an empty snapshot, which valued the depot at 0 and called it complete. Now: the dictionary is gone; an account with no booked anchor in a currency walks from the preferred balance (4) and one with no figure at all is named (`gaps.noBalance`), never walked; a report with no usable holding makes no snapshot, is marked read with `read_problem` (migration 027) and names the depot (`report:<depot>`) until a later snapshot exists (`FinTsStore.DepotsWithUnreadReportAsync`). A genuinely empty depot report is therefore shown as incomplete until the person records the sale; OWNER-QUESTIONS has it.
- **Money.** A bond in percent (`Mt535Parser` marks `90A::…//PRCT/`; `DepotService.HoldingPrice` makes a unit price per unit of nominal) was 100 times too high. The average cost and the gain mixed currencies: every buy is converted to the price's currency at **its own day's rate**, the bank's cost in its `CostCurrency` the same, and a missing rate leaves cost and gain out and says which currency (`costMissing`). A part that could not be valued makes the stored `net_worth_parts` row null, not the priced part alone (`WealthStore`). A loan with no figure (or whose linked account has no balance in the loan's currency) is named `loan:<name>`; a security whose quantity is unknown is named `quantity:<name>` by every total and the history. `ConvertOr0` is gone: a fee with no rate leaves the flow out.
- **Prices.** **The plain close, not the adjusted one:** Yahoo's close is split-adjusted but not dividend-adjusted, so a past value stays what it was on its day (a dividend is a trade or a booking, not a price change). The adjusted close also moved every past price with each dividend and was refetched into the 5-day overlap at another value. **Split rule:** the chart asks for `events=split`; every day before a split is multiplied by `numerator / denominator` (bounded 1/10 000 to 10 000), which restores the price quoted that day, so the ledger's own `split` trade explains the quantity. The day is the exchange's (`meta.gmtoffset`, bounded to 14 hours), a timestamp outside 2000 to 2100 and a price outside 0 to 1e9 are dropped and counted; every value that is not the expected kind is `prices.unreadable`, not an exception. A rate outside 1e-6 to 1e7 is dropped and counted. A person's failure in the price job is logged by its type and the next person is served; the budget of 50 a tick starts after the person the last tick reached and serves the stalest security first.
- **Dates and caps.** A day a person states (trade, price, valuation, the start of a history or a performance) is from 2000-01-01 (`PlanDates.CheckPast`) to today; at most 20 000 typed prices a person (`security.too_many_prices`); the price book is read once per request. The asset's currency change takes the person's lock; the snapshot job takes the depot's lock after the person's (3.1).
- **Development.** `rates.enabled` and `depot.price_source` are off by default in development (docs/DEVELOPMENT.md); `dev/smoke-wealth.sh` points them at the fake before it switches them on. `depot_snapshots.report_id` is a composite key; a symbol may not contain `..`.
- **Left as it was, on purpose.** A depot's history before the first trade is not a gap (nothing exists then); the "Mehr" of the page does not show `gaps.noBalance` yet.

### 15.12 Loan payments as interest and principal (owner, 2026-12-16)

A loan payment is two things: the **interest**, a cost, and the **principal**, which lowers the debt and is saving, not spending. `LoanSplit` (pure, `Loans/LoanSplit.cs`) gives the two for one payment; **nothing is stored, it is computed** from the loan's figures and plan whenever it is needed, so a corrected figure or rate is in the next answer.

- **The plan at the booking's day.** The booking must be linked to a contract (`bookings.contract_id`) that is a loan's `contract_id`. The plan is the one `LoanTimeline` rolls from the newest stated figure on or before the booking's day (a newer figure re-bases it, 15.5), and **the payment of the plan nearest to the booking's day** gives the interest; a payment more than half a period from every plan day is no payment of the plan and has no split.
- **The two numbers.** `interest = min(interest of that plan payment, |amount|)` and `principal = |amount| - interest`, never negative: a payment below the plan's interest is all interest, a special repayment is the plan's interest and the rest principal. Both are rounded to the currency's minor unit.
- **The details of a booking** show it under the amount, "davon Zinsen X · Tilgung Y", **always, whatever the switch** (15.12 below): `ReadBooking` reads the loan of the booking's contract and its figures in the same trip as the booking, for the person's own booking and for a reader of a shared account alike (the owner's loan is read for that one booking, and only the two numbers leave it; the reader sees no loan).
- **The analysis (switch on, the default).** `AnalysisStore` reads the loan payments of the window (booked, outgoing, not split into lines, not in a savings category, of a contract that is a loan's) beside the cells and takes each payment's principal out of its cell's `Spend` into the new `Cell.Debt`, in the cell of the same bucket, category, merchant, currency and rate day. **The interest stays spending in the booking's category; the principal is no spending.** `Figures.Debt` ("Schulden abgebaut") is the sum of the `Debt` of the cells (null when there is none); **the savings rate and "Zurückgelegt" are income minus spending, so the principal is in them without being counted twice.** Switch off (`loans.split`, per person, default on): `AnalysisService.LoanSplitsAsync` gives no split and every cell is as before. A booking split into lines is counted whole (a split of the lines would need a plan per line).
- **The overview of counted rows** (`/overview?counted=1`, the sum of the filter of Buchungen with `counted=1`; switch on): `OverviewRepaid` reads the same splits and `OverviewRead` takes the principal out of the payment in the sums, the months, the flows and the row, so the total of a page is the figure that links to it. The row says "Nur Zinsen; X Tilgung gelten als zurückgelegt". Not for money that came in, nor for the set of a budget: budgets, the forecast, the hints and the tax lines count a payment whole, as before.
- **Start (the month, switch on).** `AnalysisService.MonthFiguresAsync` reads the same cells with the same split, so "Ausgaben" of the month tile counts the interest only and the savings rate counts the principal as saved; the tile and the analysis agree to the cent. Off: as before.
- **No split (null):** no loan for the contract, a loan without a plan, a booking before the first figure, a plan that cannot run from the figure (the payment does not cover the interest), an amount of 0. The booking then counts as one spending as before.

### 15.13 The property: its contracts and its figures (2026-12-29)

- **`asset_contracts`** (`user_id`, `asset_id`, `contract_id`, `created_at`; composite owner keys, deleted with either side; migration 081, because 080 belongs to a branch that is not merged and the runner takes a gap) says which contracts a property has. A contract a loan is paid by is neither offered nor accepted (`asset.loan_contract`): its payments come from the loan. A merge of contracts carries the link to the one that stays, and its undo takes it back.
- **All figures are pure** (`Wealth/HouseMath`, `HouseFigures`), from what was entered and every booking of the linked contracts (`all_counted_rows`: also on an account left out of the spending, where rent often goes), over the **last 12 full months**. A figure that lacks what it needs is absent, never 0 and never estimated.
  - Value, price, side costs (`purchaseCosts`) count by the share, debts by their allocation; **bookings are what was booked** and are never scaled by the share.
  - A contract's figure is the sum of its bookings in the property's currency; another currency is left out and said. **A refund goes with the payment it gives back** (`refund_of_id`), though it is not linked to the contract itself; the overview of the contract does not have it, so the sum then links nowhere.
  - **A month** is a twelfth; a line first booked inside the window is divided by the months since then (never fewer than one payment covers, so a yearly payment stays a twelfth). Interest and principal are `LoanSplit` of the loan's payments (a debit that came back is not one).
  - **Left a month** is income less costs and interest; the principal is not taken off. **Gross yield** is income of 12 months over cost of buying, **net** is income less costs without interest over it; both only when the usage is let or both, price and side costs are entered and every contract in it has 12 full months.
  - **The year ends:** the value is the newest valuation on or before 31 December, the debt the loan's on that day (nothing before a known beginning, the balance of a loan account); a year with either unknown is left out.
- `usage` stays a text in `facts`; the form offers `own`, `let`, `both`, `empty` and keeps an older word as a choice of its own.

## 16. Milestone 6: analysis, forecast, start page

Designed in F0 (2026-11-30, under the owner's mandate) from FullWorth #209 and #223 (#209 is questions only; #223 has seven open questions and **no proposal of its own, so each is answered here with this design's proposal and listed in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) as "decided without the owner"**), inventory data 2.4, 2.8, 3.2 (P1-9, P1-10, P2 "forecast balance", P2 "allocation donut") and pages 2.1, 2.2 and 2.10, and FullWorth's code at 0.90.0 (`Analytics`, `Reconciliation/ForecastDedup`). The one new script is `024_hints.sql`; the sums and the forecast need no table (section 0). Code lives in `src/Finance/Analysis/`, `Forecast/` and `Start/`. It builds on section 13 (`counted_rows`: the one view every sum reads), 14 (the generator `Expected`) and 15 (`Sum`, `RateBook`, the report currency, `NetWorth.Today`, the booked balance).

### 16.1 The sums

**What is added up, and from where.** Every figure of the analysis reads **`counted_rows`** and nothing else (13.2): ignored bookings and transfers are not in it, a split booking is its lines and never also itself, and a refund carries its original's category. The three questions of #209 question 8 (double counting, misleading colours) are answered there and here: **a booking is counted once, a collection's sum is never added to another's, a budget is not an analysis, and no figure is coloured good or bad** (the page uses colour only for incoming money, PAGES; a change is an arrow and a number).

```sql
-- one cell of the analysis: a period bucket, a category and a currency (illustrative; Analysis.Cells builds it from the request)
select date_trunc('month', day)::date as bucket,                     -- month, quarter, year, or none (one figure for the whole range)
       category_id, merchant_id, currency,
       case when currency = $report then null else day end as rate_day,   -- a foreign currency is kept by day, so each day converts at its own rate (15.2); base-currency rows need no rate and are grouped whole
       sum(amount) filter (where amount < 0 or original_account_id is not null) as outgoing_net,   -- expenses, with the refunds that reduce them
       sum(amount) filter (where amount > 0 and original_account_id is null)    as incoming,        -- income: a positive row that is not a refund
       count(*) as n
from counted_rows
where user_id = $1 and status = 'booked' and day between $2 and $3
  and (account_id = any($4) or $4 is null)                           -- the accounts of the filter; an empty filter is all
  and (original_account_id is null or original_account_id = any($4) or $4 is null)   -- a refund never widens a report (13.2)
group by 1, 2, 3, 4, 5;
```

**The rules** (inv. data 2.4):
- **Only booked rows.** A pending row may vanish; the analysis says "3 vorgemerkte Buchungen nicht gezählt" when there are some (budgets decide the same, 14.2). The expected future is the forecast's, not the analysis's.
- **Spending of a figure is `max(0, −Σ outgoing_net)`** (FullWorth's `Spend = max(0, expense − refund)`): a category with more refunds than spending in the period shows 0, never negative. **The total spending of a period is the unclamped net over all categories, then `max(0, …)`**, so a refund in January for a December purchase reduces January's total and is not lost by a per-category clamp; the table of categories can therefore sum to a little more than the total, and a test names it.
- **Income is the positive rows that are not refunds**, whatever their category. A positive amount in an expense category that is not a refund (a friend paying back) is income: **the one way to take it out is to link it as a refund** (13.2) or to mark it a transfer.
- **Savings are set aside, not spent:** the category tree under the key `savings` (and its children, by key, never by name: 13.2) is **not part of spending** and is shown as its own figure, "Zurückgelegt". **The savings rate is `(income − spending) / income`**, so it includes what was set aside and what was simply left over, and is **`null` when income is 0 or the figures are incomplete** (an incomplete total never feeds a derived number, 15.2). It may be negative and is shown with its minus; it is not capped.
- **Conversion:** every cell is converted at **its own day's rate** into the report currency (`report.currency`, 15.2) and added with `Sum`; **a missing rate makes the figure incomplete and names the currency**, and the cell is shown with its lower bound and the words, never as a smaller exact number. A **rate day is only kept in the grouping for foreign currencies**, which keeps the number of cells small for the usual single-currency person.
- **The tree:** a root's figure is its own cell plus its subtree's, computed from the flat cells and the category tree in memory (one small query for the tree, 13.1); "Ohne Kategorie" is its own row; an archived category still shows what it holds.
- **Merchants:** the same cells grouped by `merchant_id`, the top ten by spending, "Weitere" for the rest and "Ohne Händler" for none; a figure per merchant is a net of its refunds.
- **Periods** (#209 question 2, `Periods.Resolve`, pure): day, week (Monday), month, quarter, year, **the last 12 months**, a custom range, and **the pay cycle** (`BudgetCycleCalculator`'s `pay_cycle`: from the pay day of one month to the day before the next, a 31 clamped to the month's length; **the pay day is the anchor's day of the month of the person's largest active monthly income contract**, and the chip does not exist for a person without one). A **period that has not ended** is *partial*: **its comparison is with the same number of days of the previous period** ("bis zum 14.": 14 days of December against 14 days of November), so a month in progress does not look like a collapse. A change against the previous period is `null` when either side is incomplete.
- **Drilling back to the bookings** (#209 question 5): every figure carries the filter that makes it, `{from, to, accountIds, categoryIds, merchantId, direction, collectionId}`, and the page opens Buchungen with exactly that. `GET /bookings` gains **`counted=1`** (restrict to what `counted_rows` counts: no transfers, no ignored, refunds under their original's category, the lines of a split) so **the list's own sum equals the figure that opened it**, and a test holds it to the cent for every cell of a fixture. The **account and collection filters** of the page are in the address (`#/analysis?acc=…&col=…`), so a drilldown, a back and a shared link keep them (question 3); there is no "space" or "person" filter, the app has one person.
- **The flow of money** (`MoneyFlow`, the page "Geldfluss"): two sides with the same sum. From: income by the category of the booking, by its merchant without one. To: the categories as Auswertung shows them, set aside, debt paid down, and what is left (income − spending − set aside − debt). Below 0 that is "from the balance" on the other side; refunds that make the categories add up to more than the spending are "refunds" there. At most 5 sources and 9 categories, the smaller ones together as one part, so the sums stay.
- **What FullWorth's analytics did that is left behind:** the custom chart builder (measure × dimension × chart type), **saved analyses**, the Sankey, the allocation donut and the item-level (Belege) allocation, the "forecast preview" of six points. A view is saved by its address; the Sankey is the page "Geldfluss" now (below); item allocation is Belege's. FullWorth's `ExpenseAllocationBuilder` (spreading a booking over receipt items) is Belege's too.

**Endpoints:** `GET /api/analysis?period=&from=&to=&accounts=&collection=&compare=1` → `{period: {from, to, partial}, currency, income, spending, saved, setAside, savingsRate (each a Total or null), previous: {…same…}, byMonth: [{bucket, income, spending}], categories: [{id, parent, total, share, n, children?}], merchants: [...], pendingNotCounted: n, incomplete: {missing: [...]}}` — one call, because the page shows all of it at once and each part is a small query over the same cells. Isolation test; the answer carries ids and sums only.

### 16.2 What the analysis does not do

It does not re-derive a budget (`Budgets` answers that, 14.2), it does not add collections, and it does not read the forecast. **Nothing is stored and nothing is refreshed**: a booking that arrives or a category that is corrected is in the next answer (section 0). Cost: `dev/measure.sh` gets **the analysis of a year over 100 000 bookings under 300 ms** and the period "alle" under 800 ms; a miss adds an index on `bookings (user_id, day)` for booked rows, not a table.

### 16.3 The forecast: a day series

**The answers to #223's seven questions** (all "decided without the owner"):

| # | Question | Decision |
|---|---|---|
| 1 | Which accounts count | **The liquid ones by default: current, savings, cash and wallet accounts that are active and counted in the net worth.** Credit cards, depots and loans are left out (a card's balance is settled by a transfer from the current account, which would count twice). The page's chip "Konten" opens a choice of any account |
| 2 | A budget: a daily share or an amount at the period's end | **Both, from one source.** The generator (14.4) gives a budget one row per period on its last day, which is what the list of Buchungen shows. The forecast **spreads that row evenly over the remaining days of its period**, which is how spending actually happens; a budget that is used up has no row |
| 3 | Which horizons, when is it false precision | **30 days, 3 months, 1 year, and a button "+ 1 Jahr" up to 10 years** (the cap of 14.4). The line is **solid for the first 90 days and dashed beyond**, every figure says "voraussichtlich", and the series is thinned to weeks beyond a year; contracts and income are as exact as the person keeps them, and the page says that spending outside a contract or a budget is not in it |
| 4 | Uncertainty: a range, not a line | **A band between two lines that each name what they assume:** the lower edge is the plan (contracts, income, budgets used up), the upper edge is **only the fixed payments** (contracts and income, no budget spending). No statistics: nothing is shown that cannot be traced to a row |
| 5 | A salary that did not arrive, a payment moved | **A late row (14.4) is counted on today.** A late **expense** counts in both lines; **a late income counts in the upper line only**, so a salary that is late widens the band instead of being trusted. A row that is unmet after its window is "missing" (14.2) and drops out of the series until the contract is corrected |
| 6 | Scenarios | **Two, not stored:** "Ohne Vertrag …" (leave contracts out: `skip=<contractId>,…`) and "Einmalige Zahlung" (a day and an amount: `extra=<day>:<amount>,…`). They are request parameters: the address holds the scenario, so it can be linked and nothing is left behind, until "Merken" stores one as a planned payment (14.13). Other scenarios ("if I buy X") are the second kind |
| 7 | Where in the menu | **Planung's capsule, third entry** (PAGES), `#/forecast` |

**The series** (`Forecast.Series`, pure over the generator's rows and the starting balances):
- **The start is the booked balance of each chosen account** (`BookedBalance`, the walk's anchor of 15.3, **not** the preferred one: an available balance (`ITAV`) already holds the pending debits, and adding the pending rows on top would count them twice; P2 "forecast balance" and "pending offset"). **An account whose only balance is an available one starts from it and its pending rows are left out of the series**, and the page says so. An account with no balance at all has no start and is named as missing (it is not 0).
- **The rows are the generator's** (14.4): pending and future-dated bookings, contract occurrences (met ones removed, late ones on today), the usual income (a contract with `direction = income`), and budget remainders (spread, above). **There is one source of "what is coming" and the timeline of Buchungen and this page read it**; FullWorth had three (`ForecastDedup`, `CashflowStore`, `WealthPreviewBasisService`), and `ForecastDedup`'s job (no expectation counted twice) is done by the generator's replacement rule.
- **What is left of a budget goes off its accounts** (2026-12-29, `Forecast/BudgetShares`, pure): where accounts are named (`accounts=`), each budget's row counts with their part only. One account of the budget takes all of it; several take it by what each had in what the budget counted in its **last three closed periods** (spending less refunds, the refund on the account of its original; never below 0), evenly while there is nothing; a budget without accounts goes the same way over every account one spends from (in use, no depot, no loan). The parts are cut to the cent and add up to the row, so the accounts together hold what the forecast without named accounts counts, which stays whole (as do "Frei" and the figures of the budgets). The row of a budget says its part ("anteilig 62 %").
- **Per day:** the balance at the end of the day for each line, in the report currency. **A row of the future converts at today's rate** (15.2), and **a missing rate makes the series incomplete** and names the currency: the page then shows the series without that currency's rows only if the person chooses to (the default is to show it with the note, as a lower bound is not a forecast). **Several currencies are summed only after conversion**, never before.
- **The answer** (`GET /api/forecast?to=&accounts=&skip=&extra=&step=day|week|month`): `{currency, from, to, start: [{accountId, amount, currency, kind}], points: [{day, plan, fixed}], lowest: {day, plan}, firstNegative: {day} | null, incomplete: {missing: […]}, assumptions: [...]}`; `assumptions` lists what was left out (an account without a balance, a late salary treated as not arrived, rows after the cap). **`GET /api/forecast/day?day=&…` answers the moves of one day** `[{source, refId, label, amount, currency, late}]`: **every move names where it comes from** (the goal of #223), and a tap on a row opens its contract, budget or booking (14.7's rule).
- **Cost:** lazy, one generator per contract and budget merged by day (14.4), so 10 years of 40 contracts is about 5 000 rows; `dev/measure.sh`: **three months under 100 ms, ten years under 400 ms** with 40 contracts and 20 budgets.
- **The dashed line on Vermögen is gone** (15.3), and so is FullWorth's wealth projection.

**What this adds to 14.4:** its `ahead` endpoint keeps answering the list; `Forecast` reads the same `Expected` and adds nothing to the generator except the optional `spread` of a budget row (the period's first and last day), which the list ignores. **A correction to 14.4:** the "balance at the end of a future day" in Buchungen uses the **booked** balance of 4 (the same walk's anchor), not the current one, for the reason above.

### 16.4 The start page and the hints

**The start page** (#209 question 1, "which five figures"): not arranged by the person (FullWorth's widget editor, its catalogue, its per-widget settings and the reset are left behind: a fixed page that is right is cheaper to keep right than a page everyone has to build; a setting to hide a tile is an idea). **Five tiles and one card of hints**, each a small function that already exists, answered together by one call so the page costs one round trip (`GET /api/start`):

| Tile | Shows | From | Opens |
|---|---|---|---|
| **Vermögen** | the net worth (a `Total`: "ohne …" when incomplete), its change over 30 days (`null` when either side is incomplete) and a sparkline of the last 90 days | `NetWorth.Today`, the history | `#/wealth` |
| **Verfügbar** | the liquid accounts' booked balances in the report currency and "bis Monatsende voraussichtlich …" | `Forecast.Series` to the end of the month | `#/forecast` |
| **Diesen Monat** | income, spending and the savings rate so far, against the same days of the last month | 16.1 | `#/analysis` |
| **Budgets** | the budgets that are near or over (at most three, with their meters) or "alles im Rahmen" | 14.2 | `#/budgets` |
| **Als Nächstes** | the next five expected rows (contracts, income, pending), with a *Kündigung* or *Zahlung fehlt* mark where one applies | 14.4 | `#/bookings` (the future) |

**The hints (FullWorth's "insights", decided: worth it, as a computed list and not as a stored feed).** FullWorth's insights were six detector families writing rows that a person could read, snooze, dismiss and rate (inv. pages 2.2). What is worth keeping is the *list of things to look at*; the stored feed, the snooze lengths, the feedback buttons and the learning-shaped vocabulary are not. A hint is a **pure function of data that already exists**, computed when the page asks:

| Hint | When | Source |
|---|---|---|
| **Bank braucht dich** | a connection is `tan_needed`, `consent_ended`, or `failing` with a person's action | 6 |
| **Budget fast aufgebraucht / überzogen** | `near` or `over` (an incomplete budget only when its lower bound is over) | 14.2 |
| **Kündigungsfrist** | a deadline within three months; **Zahlung fehlt**; **Preisänderung** to confirm | 14.2 |
| **Mögliche Umbuchungen** | transfer candidates exist | 13 |
| **Ist das dieselbe Zahlung?** | two booked bookings of one account from different sources look like one payment (below) | 3 |
| **Ist das die geplante Zahlung? / Kam noch nicht** | a booking may be a planned payment, or one is more than 14 days late | 14.13 |
| **Konto reicht nicht** (2026-12-28, `Owed/ShortAccounts`, pure) | one current account of a bank falls below 0 before the next salary (at least the next 14 days are looked at), by the plan's rows of this very account and its part of what is left of the budgets (16.3; with what of it falls by the end, on the period's last day): no contract or payment without an account, no late income, no amount without a rate; a day counts as a whole, an account that is overdrawn already is left out, and so is one whose balance is older than 7 days. Ranks right after the bank and leads to the forecast of that account | 16.3 |
| **Kontostand wird knapp** | the forecast's plan line goes below 0 (or its upper line stays above) within 90 days: "Am 14. Dez. fällt der Kontostand voraussichtlich unter 0" | 16.3 |
| **Ausgaben auffällig** | a category's spending this period is above **150 % of the median of its last 6 closed periods and at least 50 in the report currency above it, with a median of at least 10** (a usual of 2 says nothing) (new numbers, deterministic; FullWorth's "spending shift") | 16.1 |
| **Daten unvollständig** | a rate is missing, an account has no balance, a position is unpriced, a depot's purchase cannot be explained, a valuation is older than 12 months | 15 |

- **A hint has a stable key** (`budget:<id>:<period start>:over`, `rate:USD`, `valuation:<asset id>`), a **text with a code** (I18N-02), and the **link to where it is handled**. **"Ausblenden"** writes `hint_dismissals(user_id, key, until)` (30 days; the key names the specific thing, so the next period's overspend is a new hint). There is no snooze choice. The hints about contracts can also be answered as done or ignored until there is a new reason (14.12).
- **The question about two payments** (`Hints/SamePayment`, pure; `SamePaymentStore`, one statement, in the start page's batch). Two **booked** bookings of one account with the same signed amount and currency, at most 4 days apart, whose counterparties are equal or alike or whose purposes agree (`Imports/Likeness`, the rule of the import's pairing), **from different sources** (one that only files listed and one that only the bank listed are asked about whatever the names say, the nearest day first and alike names before others). A source is the bank, the person's hand, or one file run: the key says where a booking was made (`manual:`, `er:`/`fp:`/`fints:`, `file:`/`finanzguru:`) and `booking_origins` (without the `edited` rows) who listed it since; a booking of a file whose run is not known any more counts as possibly of any file. Never: two of one bank or one file or two by hand, transfers, hidden bookings, a refund and its payment, two different contracts, answered pairs, bookings older than 13 months. A booking is in one pair (the nearest in days), at most 20, the key is `double:<older id>:<younger id>`, rank as the transfers. **"Dieselbe"** (`done`) hides one of the two as "do not count" does and deletes nothing: the bank's is kept, else the one with more of the person's own (category by hand, note, split), else the older; `hint_answers` also keeps `double-hid:<hidden id>`, so that taking the answer back shows exactly that booking. **"Sind zwei"** (`ignored`) keeps the pair away for good. Both are checked again under the person's and the account's lock; another person's booking or a pair that is gone is "not found". A hidden booking still moves the balance of an account kept by hand (the balance walk counts every booked row), it only leaves the sums of the analysis and the budgets.
- **The same functions are what milestone 7 notifies from** (the budget's `near`, a contract due in 3 days, a bank that needs a TAN): it adds a delivery and no logic, and a hint is exactly what a notice would say.
- **The start page shows the five most pressing** (a bank that needs the person first, then over, near, deadlines, forecast, data) and "Alle 9 ansehen" opens the whole list in a dialog, each row with its link and "Ausblenden". The endpoint pages the list (LIST-01).

```sql
-- 024_hints.sql
create table hint_dismissals (
  user_id uuid not null references users (id) on delete cascade,
  key text not null check (length(key) <= 200), until date not null,
  primary key (user_id, key)
);   -- the job `hints` deletes the rows whose day has passed
```

### 16.5 The background runner

One job joins the table: **`hints`**, daily, last in the tick, which **deletes the dismissals whose day has passed** and nothing else. The analysis, the forecast, the start page and the hints are computed when asked; no job keeps them, and a page that shows a hint is as current as the data it reads. Milestone 7 adds its delivery jobs to the same table. The tests do not run it on its own (`TestKit`, 6.3).

### 16.6 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`.

| Route | What |
|---|---|
| `GET /analysis?period=&from=&to=&accounts=&collection=&compare=1` | 16.1 |
| `GET /bookings` (exists) | gains `counted=1`, `direction`, `from`, `to`, `uncategorised`, so every figure drills to its bookings (16.1) |
| `GET /forecast?to=&accounts=&skip=&extra=&step=`, `GET /forecast/day?day=&…` | 16.3 |
| `GET /start` | the five tiles and the first five hints (16.4) |
| `GET /hints?cursor=&limit=`, `POST /hints/dismiss {key}` | the whole list in pages; the dismissal |

**Also in this milestone.** *Audit*: nothing (nothing is written but a dismissal, which is not an important change). *Erasure and export*: `hint_dismissals` hangs on `users` and is not exported (it is a view setting, not data). *Sharing* (8): a person who sees one shared account gets the analysis, the forecast and the start page of **what he owns**, and none of the owner's; whether a shared account may be counted in the guest's own analysis is answered in 17.2: no, it is an idea.

### 16.7 What is taken from FullWorth, and what is left in milestone 6

| Taken, with its tests | From |
|---|---|
| The spend rule (`max(0, expense − refund)`), the income rule, the period buckets, the pay-cycle period | `AnalyticsService`, `FinancialReconciliationService`, `BudgetCycleCalculator` |
| The forecast's idea (a day series from balance and expectations) and its dedup rule's purpose | `ForecastEndpoints`, `Reconciliation/ForecastDedup` (done by the generator, 14.4) |
| The insight families that are computed: budget, contract, transfer, data quality, cashflow, spending shift | `Insights/` (as pure functions, 16.4) |

| Left behind | Why |
|---|---|
| The chart builder, saved analyses, the Sankey, the allocation donut, the "forecast preview" of six points | a view is an address; the Sankey is "Geldfluss" (16.1); the forecast is a page |
| Item-level allocation (`ExpenseAllocationBuilder`) | Belege |
| The dashboard's widget editor, its catalogue, configuration, reset and the `dashboard` preference | a fixed start page (16.4) |
| The stored insight feed, snooze lengths, feedback, the "contract payment account changed" and "continuity" detectors | a computed list; the account is not part of a contract's identity (14.2) |
| `CashflowStore`, `WealthPreviewBasisService`, the wealth projection, the budget forecast calculator (`BudgetForecastCalculator`), `CashflowPlanSettings` (horizon, reserve, pace blend) | one forecast, one source of expectations; a pace line and a reserve are ideas |
| The pension widget | Gehalt |
| Privacy mode as a topbar toggle (`finance.privacy.default`) | the base's, if it wants one |

### 16.8 Tests and the steps

**Tests** (TEST-01), on top of section 9. Pure, without a database: `Periods.Resolve` (each period, the pay cycle with a 31, a partial period and its same-days comparison), the spend rule (the clamp per category, the unclamped total, a refund across a period boundary), the savings rule and rate (`null` on zero income or an incomplete total), the tree roll-up, `Forecast.Series` (the start on the booked balance, an available-only account, a late expense and a late income in the two lines, a budget spread over the remaining days and its row gone when it is used up, a skipped contract, an extra payment, several currencies summed after conversion, a missing rate), the hints (each on both sides of its number, the 150 % and 50 rule, the dismissal's key). Against PostgreSQL: **the money rules** in their analysis form (a transfer and an ignored row never in a figure; a refund reduces its original's category and never widens an account-filtered report; a split's lines and not the booking; a pending row not counted and said; a foreign booking at its own day's rate; a missing rate incomplete and named, with `savingsRate` and the change `null`), **the drilldown equality** (for every cell of a fixture, the sum of `GET /bookings?counted=1` with the cell's filter equals the cell, to the cent), `report.currency` derived, the isolation of every route, the dismissal's isolation, the start page equal to the single functions (one number from one function), the forecast from a fixture equal to a hand sum, `ahead`'s balance on the booked balance. **The measure** gets the three targets above (analysis, forecast, start).

**The steps** (BUILD-PLAN F1 to F3, recut):

| Step | What | Done when |
|---|---|---|
| F1 | The sums: `Periods`, `Analysis.Cells`, the tree, merchants, the savings rate, the comparison, `GET /analysis`, the filters of `GET /bookings` | the money rules' tests and the drilldown equality pass; a year over 100 000 bookings is under 300 ms |
| F2 | The forecast: the budget `spread` in the generator, `Forecast.Series`, the scenarios, `GET /forecast`, `GET /forecast/day`, the correction to 14.4's balance | the hand-sum fixture passes; ten years under 400 ms |
| F3 | `024`; the hints, `GET /start`, `GET /hints`, the job `hints` | each hint is tested on both sides of its number; the start page's figures equal their single functions; `dev/smoke-analysis.sh` (a fixture, an analysis, a forecast with a contract and a budget, the start page, a dismissal, everything twice) is green |
| F1p, F2p, F3p | the pages of PAGES.md: Analyse › Auswertung, Planung › Prognose, Start | looked at at 375 px and wide, light and dark |
| F4 | Independent review of F (the equality of the drilldown, the forecast's anchor, the incomplete rules, the isolation of `start` and `hints`) and fixes | findings worked off ([16.10](#1610-what-the-review-of-milestone-6-changed-2026-11-30)), a table in STATE.md |

### 16.9 What the build decided (F1 to F3, 2026-11-30)

- **The script is `026_hints.sql`** (not 024: 024 and 025 were taken by phase D's review). The sums and the forecast needed no table, as designed.
- **The analysis answer is nested:** `{period, previousPeriod, currency, figures: {income, spending, saved, setAside, savingsRate}, previous, change, bucketUnit, byMonth, categories, merchants, pendingNotCounted, incomplete}`. `saved` is income minus spending (the set-aside part is inside it, not subtracted again), `savingsRate` is a ratio as text (`"0.6875"`), `change` holds differences and is null per field when either side is incomplete. **`byMonth` is by day when the period is 62 days or shorter** (`bucketUnit`), by month beyond. `period=all` starts at the first booked day and has no previous period; `compare=0` leaves the previous out; `pay_cycle` without an income contract is `analysis.no_pay_day`. Boolean query parameters are `0`/`1` (or `true`/`false`) as text: the framework reads only `true`/`false` as a boolean, and the design wrote `counted=1`.
- **A zero part needs no rate:** a currency that only spent is not "missing" from the income. A category that only holds refunds shows as a row with 0 (the clamp); one that only received money is no row; the tree `savings` is not in the table, and "Ohne Kategorie" is the last root.
- **`GET /bookings` gains `counted`, `uncategorised` and `accountIds`.** `counted=1` reads through `counted_rows`, so a refund sits under its original's category and direction means the analysis' (outgoing = an expense or a refund, incoming = a positive row that is no refund). The equality holds to the cent for every category, merchant-less and bucket cell of a fixture **except two cases the tests name:** a bucket that holds only a refund is clamped to 0 while the list shows the refund, and **a split booking is listed whole under each category its lines are in** (the figure counts the line; the list shows the booking that holds it, and the page says so).
- **The forecast:** the default horizon is 90 days, the cap 10 years; the series is daily inside the answer and thinned to the last day of each week beyond a year (`step=month` coarsens further). `startTotal` is the converted starting balance. The extra payments of a scenario are in the report currency and are read by `ImportNumber`. **A skipped contract is removed before the budgets are worked out**, so a budget that covered it grows by its amount: the plan does not change for a contract inside a budget (a budget used up is a budget used up), only the upper edge does. **The generator is asked a year past the horizon** so a budget row that closes after it still spends its share inside it. Pending rows count whatever their day (the generator's list only has those from today on), booked rows dated after today count too, and an available-only account leaves its pending rows out. `assumptions` carry the codes `account_no_balance`, `account_available_only` and `late_income_not_trusted` with a reference.
- **The correction to 14.4 is made in `BalanceStore.MeasuredAsync`:** an account that has booked figures is walked from those alone, so the balance in Buchungen' future and the history of Konten no longer anchor on an available figure that already holds the pending rows.
- **Hints:** `spending above the usual` needs **at least three of the six closed months with spending** (a category the person has just begun to use is not unusual; the design did not say this). The transfer hint asks the detector without applying; the depot hints (an unpriced position, an unexplained purchase) are left to the next pass because phase E's server code is being reviewed. A hint has `{key, rank, code, args, link}`; the page formats `args` and finds the text of `code` (I18N-02). The dismissals are capped at 500 per person under the person's lock (`hint.too_many`).
- **The start answer** is `{hasAccounts, hints: {items, total}, wealth: {today, before30, spark}, available, thisMonth, budgets, next}`; a tile with nothing to show is null and the page leaves it out. The change over 30 days is the page's difference of two figures the server gave (the server only says whether both ends exist).
- **The pages keep their state in the address** as one path segment (`#/analysis/period=month&at=2026-11-15&acc=…`, for the forecast the query `/forecast?q=…` since 2026-12-23), because the router matches the path; a figure of Auswertung opens `#/bookings/f/<filter>`, which Buchungen shows with the chip "Wie in der Auswertung".
- **Measured** (`dev/measure.sh`, 7b and 12, over 100 000 imported bookings and 43 000 more): the analysis of a year (86 ms) and of everything (430 ms, under 800 ms) and the forecast of ten years (130 ms, under 400 ms) meet the design. **Two targets were changed after measuring, and are back after the review (16.10):** the forecast of three months was **150 ms** (design: 100; it measured 133) and the start page **700 ms** (five tiles and the hints are about twelve reads); both are met at 100 and 300. What it took to get there, so nobody undoes it: the three groupings of the analysis share one scan of `counted_rows` (grouping sets; three scans were 2.2 s for everything), the forecast reads the booked rows only after its newest balance, the transfer hint looks at six months, the spending hint is one pass over seven months, the start page makes one forecast for the hint and the tile. **The 200-budget stress target (9) is measured after these**: the budgets' status of 200 one-day budgets costs 1.3 s and would swamp the start page's figure.

### 16.10 What the review of milestone 6 changed (2026-11-30)

The independent review (F4) found thirteen things and a start page that was too slow; each has a test in `ReviewF4Tests` (the isolation of a part in `ReviewF4IsolationTests`, the generator in `ReviewF4Tests` too).

- **A hint is never a guess.** No "fällt unter 0" when the forecast says a currency is missing (the lower bound may be too low). The spending hint drops a closed month whose rate is missing, it is no figure and not a 0, and says nothing with fewer than the rule's three months with spending. "Hat keinen Stand" is derived from what `WealthSources.TodayAsync` counts: a depot valued by its positions has one.
- **One family of hints that fails does not take the others with it** (`HintService`: caught per family, logged with the kind of failure only, `incomplete: true` in `GET /api/hints` and in `start.hints`); **a part of the start page that fails is null and named in `failed`**, the page says "Nicht alles konnte berechnet werden" quietly.
- **The transfer hint and the offers of the page are one window** (`TransferService.OfferMonths`, six months; `OfferCountAsync` and `OffersAsync` read the same pairs). An older unpaired pair is linked by hand; the full look back stays in "Erneut suchen" (`POST /transfers/detect`).
- **Every list a figure opens sums to a figure that is shown.** A bucket has two links, Einnahmen (`direction=in`) and Ausgaben (`direction=out&notSavings=1`); a merchant's link has `notSavings` too, since the spending figures leave the tree `savings` out. `GET /bookings` gains `notSavings=1` (with `counted`). A bucket that reaches beyond the period (the month of a period that begins on the 16th) is cut to the days the figures count, in its label ("16.–30. Nov. 2025") and in both links.
- **The forecast's day:** `GET /forecast/day` without `day` answers the first day that has a move (`{day, items}`), under the same accounts and scenario as the chart (the page used to ask the list of the future, which knows neither); the horizon is at least that day (`to` is sent, and the server uses `max(to, day)`).
- **Bounds:** `at`, `from`, `to` of the analysis are `PlanDates.Check` (2000-01-01 to ten years ahead, `plan.date_range`); a one-off payment of the forecast is under `Money.Limit` and not before today.
- **The forecast names what it assumed** (`assumptions`, quietly under the chart, de/en): `unassigned_contracts` (a contract without an account counts under every choice of accounts), only when there is another account that could spend (not a depot or a loan account). A budget for more accounts than are chosen counts with their part (16.3), which its row says.
- **A late contract row is covered in the current budget period** (`ExpectedGenerator.Budgets` counts it on today, as the forecast does), so a salary or a bill of last month that has not arrived is not in the contract row and in the budget's rest too.
- **The class comment of `ExpectedStore` is back on the class** (a second summary had pushed it onto a record).

**The speed (no cache; every figure is read when asked, as before).** `dev/measure.sh` before: the start page 577 ms and the forecast of three months 153 ms (the review's numbers, 606 and 133, the same range; this machine is shared). What cost it, from the statements of one start page (431 round trips, 320 ms in the database): the status of the budgets was read **four** times (`counted_rows` since the carry's first day, 157 ms), the whole history of the bookings once more for the spark (54 ms), what is coming scanned every booking (32 ms), the currencies held scanned every booking (30 ms), and **PostgreSQL's JIT compiled the larger queries every time** (20 ms of 40 for a ledger). What changed:

- **JIT is off** (`Options=-c jit=off` on the app's connection, `FinanzenHost`; it was `command: postgres -c jit=off` in `docker-compose.yml` before base 1.0): the queries here are short; the compiler's start cost more than the query.
- **The budgets are read once** (`BudgetStore.SnapshotAsync`: the budgets, their scopes and one ledger over the widest range; `Statuses` and `Plans` are made from it). `ListAsync` and `PlansAsync` are the same functions on a snapshot of their own, so the Budgets page and the plans of the future did not change.
- **The start page reads what several parts need once** and hands it down (the accounts, the report currency, the snapshot, the rows that are coming, what counts toward the net worth, the set-aside categories), runs the parts that do not wait for each other side by side (each takes a connection of its own from the pool), and takes "Als Nächstes" from the rows the forecast reads (`ExpectedStore.RowsAsync`, `ComingAsync`) instead of a second `AheadAsync`; the tile and the list of the future agree (a test). The spark is still the history (a stored series would be empty for a person who has just imported), but it takes today's figure from the sources already read.
- **The forecast reads the balance in one statement** (`BalanceStore.BookedOnAsync`: the figure nearest on or after today, else the newest, and the booked rows between it and today, summed in the database) instead of every figure and every booked row since the oldest; it reads the rows of the generator only to the end of the longest budget period that holds the horizon (not a year past it); `LatestDayAsync` is read only for an account with no booked figure; the three reads run side by side.
- **Two indexes** (`029_start_reads.sql`): the pending rows (`ComingAsync` is two index-friendly halves) and `(user_id, currency)` (`RateStore.HeldAsync` steps from one currency to the next). A lighter read of the set-aside categories (`CategoryStore.SavingsIdsAsync`: no counts, no seeding write).

**Measured after** (`dev/measure.sh`, the same data: 100 000 bookings, 40 contracts, 20 budgets): see STATE.md. **The two targets are back at the design's numbers** (the lead's answer, OWNER-QUESTIONS): the forecast of three months **under 100 ms** and the start page **under 300 ms**.

### 16.11 The start page editor and "Keine Umbuchung" (the owner, 2026-11-30)

The owner chose a **full editor** for the start page (FullWorth's "customizable widget overview" comes back) and a **"Keine Umbuchung"** on a transfer offer. Designed by the lead; built as step F5 after the page-feedback work.

**The start page as widgets.** The page is a list of widgets the person arranges. A widget is one kind from a fixed catalogue, each read by the function that already owns its figure (one function per number, as in 16.4, so a widget equals its page):

| Kind | Shows | Settings | Opens |
|---|---|---|---|
| `networth` | net worth, change, sparkline, assets/debts | period of the change (30 d, 1 y) | Vermögen |
| `available` | the "Verfügbar" tile | accounts (default: liquid) | Konten |
| `month` | income and spending of the period | period (month, quarter, year, pay cycle) | Analyse |
| `budgets` | near/over first, then the rest | rows (3–10) | Budgets |
| `upcoming` | "Als Nächstes" (contracts and expected rows) | rows (3–10), days ahead (7, 30) | Buchungen' future |
| `hints` | the card of hints | rows (3–10) | the hint's place |
| `accounts` | accounts by group with balances | groups shown | Konten |
| `recent` | the newest bookings | rows (5–15) | Buchungen |
| `cashflow` | income vs spending bars | period (6 or 12 months), bars or line | Analyse |
| `categories` | top spending categories | period, rows (3–10) | Analyse › Kategorien |
| `forecast` | a small forecast line with its band | horizon (30 d, 3 m) | Prognose |
| `depot` | depot value and performance | window (1 m, 1 y, all) | Vermögen › Depot |
| `tax` | the year's state of the tax sorter | year (this, last) | Analyse › Steuern |

A widget kind of another app (Gehalt's expected salary) comes with phase I through its capability and says "nicht verfügbar" without it.

**The layout** is a person setting `start.layout` (in `user_settings`, so the export carries it): an ordered list of at most 20 `{id, kind, width, title?, settings}`; `width` is `1` or `2` columns on a wide screen (a phone is one column, always). The server checks it against the catalogue on every write (unknown kind, unknown setting key, a value outside its list, a title over 60 characters, more than 20: `start.layout_invalid` naming the field) and a restore does the same. **No layout stored means the default:** today's five tiles and the hints, in today's order. "Zurücksetzen" deletes the setting.

**Reading.** `GET /api/start` reads the stored layout and answers **only the active widgets**, each one isolated as in 16.10 (a failing widget answers `{error}` and the others are drawn). Each widget renders a skeleton of its final size first (the owner's feedback rule), then its figure; an error shows in the widget with "Erneut versuchen". Targets: the default layout under 300 ms (as now), all thirteen kinds under 500 ms (`dev/measure.sh`).

**Editing.** "Anpassen" in the floating action bar (no button on top, PAGES) switches the page into edit mode: each widget gets a handle and a ⋯ (Einstellungen: a dialog with its title, width and its settings; Entfernen). Reordering: drag with the pointer on a wide screen (also with the keyboard: Space to pick up, arrows, Space to drop, announced), "Nach oben / Nach unten" in the ⋯ on a phone. The bar in edit mode: "Widget hinzufügen" (a sheet with the catalogue, each with a one-line description; a kind may appear more than once with other settings), "Zurücksetzen" (confirm), "Fertig". Every change saves at once (`PUT /api/start/layout`, the whole list, step-up not needed), optimistic with a visible revert and a toast on failure. A drag-to-reorder list and a widget grid are **base parts** (requested at the base's chief; a marked stopgap until then).

**The board (2026-12-25, this replaces the list editor and `start.layout` as the form in use).** The page is a board (base `WidgetBoard`): 4 quarters on a computer, 2 halves on a phone, both devices in one markup. The person setting `start.board` is `{pc:[…], phone:[…]}`, each card `{id, kind, width (1–4 / 1–2), row, col, title?, settings?}`, at most 24 a device; a card on both devices has one id, and an id is one kind (`Start/BoardLayout.cs` is the one check: page, service, setting rule and restore). No `start.board`: the cards of `start.layout` in the same order and titles (1 column → 2 quarters, 2 → 4; on a phone 2 halves; "tiles" → net worth, income, spending, left, the last not on a phone), else the draft's default. Reading writes nothing; `start.layout` is never changed (the way back). "Zurücksetzen" puts one device on the default and keeps what it replaced (`before`) until the next change, which is what "Zurück" brings back. Kinds: `worth, income, spending, left, balance, important, budgets, categories, wealth, flow, sofar, upcoming, recent, accounts, goals, available, hints, month`; a card of kind "own" carries its own choice (below). The savings goals and the noted rows of "Kontostand" are statements of the page's one batch that read rows only when a stored board has the card. **Places (2026-12-28).** A card keeps its row and column until the person moves it; nothing closes a gap by itself, only a row nothing stands in goes. A row is as high as its highest card. `Start/BoardGrid.cs` is the one rule of what makes room: in the row while all fit, else the covered cards go where the moved one came from, else into a row under it; `Pages/Start/CardGrid.js` does the same while a card is carried and posts the step (`do=place`, `row`, `col`, `width`, `insert`), never a whole board. A board stored without places gets them in its order (first room from the top); overlapping places are refused. **Arranging** is `/?edit=1&device=pc|phone` (`Pages/Start/CardGrid.cs`, own parts until base has a board with fixed places); the pencil opens `own={id}`: for a ready card `StartSetWindow` (choices and title beside the real card, `do=own` draws it, `do=own-apply` keeps it), else the window below. The AI tool `edit_start_layout` does the same and answers with both lists.

**Own cards (kind `own`).** The settings are one choice (`Start/OwnCard.cs`, the one check): `what` (`accounts, worth, inout, spending, income, budgets, contracts, goals, depot`), `how` (`number, line, bars, pie, meters`; only the combinations of `OwnCard.Goes`), `split` (`apart`), `ids` (at most 30: ids of accounts, categories or `none`, budgets, goals, securities; `accounts,depots,assets,debts` for worth; `income,spending` for inout), `months` (3, 6, 12), `compare` (`month`, `year` = January), `target` (0 or more), `colour` (0–9). The name is the card's title, at most 40 characters. `add` takes `title` and `settings` (the page's own request: the fields `title` and `s.what`, `s.how` …), `set` replaces the settings as a whole. `StartService.OwnAsync(person, choice)` answers what a source has (`OwnData`: parts with today's figure, the figure to reach and twelve months), reading only what that source needs. An id that is gone is ignored. **Sources** (each from the rows its own function reads, no second sum): accounts from the balances and the balance walk; worth from today's sources and the history's groups; income and spending, and both by main category, from the day sums of the month tiles; budgets from the ledger of the budgets (spend per calendar month); contracts from the standing contracts and the bookings that carry one; goals from the goals and their steps; depot from the trades, snapshots and prices of the depots that count in the net worth. A month nothing is known of is a gap or is left off, and the card says since when it has one. **Compared** is today's figure against the end of the month before or of January for money held, and this month so far against the same days for money that flows. The page reads all of it in its batch (the extra statements have rows only for a card that asks), so the trips stay within 10.

**The window "Karte zusammenstellen"** is `/?edit=1&device=…&own=new|{card id}`: the arranged board with a card dialog over it (`Pages/Start/StartWindow.cs`, the choice and what applies of it in `Start/OwnPick.cs`). "Eigene Karte" opens it with the net worth as a ring; the pencil opens it filled from an own card, or from what a ready card is made of (`OwnPick.Ready`). It is one form: without script "Vorschau" posts it (`do=own`) and the page is drawn again; with script `StartPage.js` posts it after every choice, gets the window alone (the request's `X-Base` header) and takes over only the picture, the list "Welche" and what is locked or hidden. "Übernehmen" (`do=own-apply`) makes the choice hold and calls `edit_start_layout` with `put`: an own card keeps its id (and changes on both devices), a ready card becomes a new own card at its place, without a card it is added; `before` then keeps both devices for "Zurück". The ids of an own card must be the person's (checked by the service for `add`, `set` and `put`; what the card held already may be gone). After it the address carries `focus={id}` and the script puts the focus on the card. A second card of a kind that is already there is offered as "… (noch eine)".

The card stands in a tray of a fixed height at the left, so nothing under it moves, and the choices are fields of the base (`CardFields`): only the ways that go with the source are offered, and "Welche" is a tree of check boxes (`OwnPick.Gather` keeps a group whose things are all ticked as the group). The script takes over the picture and a field whose choices are others now. The way the card is drawn stands on top, what it shows is chosen in the window of every choice (`PickField`) (chosen by the owner, 2026-12-29).
**Net worth by single things** (dev.68): the source `worth` takes, besides the four groups, the id of any account, depot, asset or loan that counts (`ids`, checked against the person's own on save). The groups are quick choices above them, a search from eight; a thing whose group is chosen is not added twice (the window unchecks one for the other). Cards with groups show what they showed. The single figures are the history's own per source (`HistoryAnswer.Sources`), so no further read.


**"Keine Umbuchung".** A transfer offer (13, the pairs of `TransferService.OffersAsync`) gets a second action "Keine Umbuchung": the pair goes into `transfer_dismissals (user_id, a_booking_id, b_booking_id, dismissed_at)` (composite keys to the bookings, `on delete cascade`, the smaller id first, at most 5 000 per person counted under the person lock), and is never offered or counted by the hint again; linking by hand still works. Exported and restored with the bookings; a guest's bookings (17.10) are never offered to the owner as a pair with a dismissal of the guest.

**Tests and step F5:** the layout check (each invalid case), default and reset, the isolation of a widget, the order of drawing, every route in the isolation list and the share probe, the export round trip of `start.layout` and `transfer_dismissals`, the two measure targets; the page looked at in the browser at 375 px and wide, light and dark, in view and edit mode.

### 16.12 "Frei bis zum Gehalt" (2026-12-28)

- **One figure, no second opinion** (`Finance.Free.FreeMoney`, pure): it is worked out from one `ForecastPlan` (16.3), so a contract, a budget or a card counts here exactly as in the forecast. On Start it is the plan the page has already read.
- **What lies there:** the booked balances of the accounts that are there to be spent from (16.13): the current accounts until the person says otherwise. A person who has none and has said nothing has cash and wallets, and without those what there is. A move of an account that does not count is passed over, one without an account counts.
- **Until when:** the day before the next salary, the largest income of a contract in the next 62 days. A salary that is due and not there never counts, and the figure looks three days ahead. It is listed as what one waits for (`FreeMoney.Waits`), never added. Without a salary it is the end of the month. The person can choose the end of the month or a day of the month instead.
- **What goes off:** noted bookings, contracts, cards and instalments, planned payments, the share of each budget for the days until then, what each savings goal still wants this month (its amount a month less what its steps put aside since the last salary, never less than nothing), and an amount the person always keeps. Income that comes before then is added.
- **What is put aside** (`FreeTransfers`): a transfer from an account that counts to an own account that does not is saving, not spending. It is no contract, so the plan does not know it: the same amount between the same two accounts, three months in a row, is expected again a month after the last one, five days late at most. What is transferred goes towards the goals first, so the same money is not taken off twice.
- **Rounding:** every line is rounded to the cent and the figure is the sum of the lines. "A day" is rounded down. When less is left on a day before the end, that day is named; so is a currency without a rate.
- **The choice** is the person setting `free.choice` (`FreeChoice`, one rule for the page, the service and a restore): end, what is kept, and what is left out by kind or by the id of one line. The form decides only about the lines it showed. On Start it is a card of the board (kind `free`, choice `parts`: folded or open), and so is what is owed (`owed`); migration 076 put both on top of the boards people had arranged. A card with nothing to show is left out, and stays while arranging.

### 16.13 Which account counts where (2026-12-28)

- **One place** (`AccountCounting`, migration 075): each figure has a column on the account. `in_free` ("Frei"; null follows the rule: a current account whose name does not say saving), `in_forecast` (the forecast begins with it), `in_spending` (its bookings are in the evaluations and the budgets), `in_net_worth` and `in_sum` as before. Things of value and loans have `in_net_worth` only; the page sets it (`SetThingCounts`), and a change of a thing or loan that does not say it keeps it. **A loan on a loan account counts as that account:** its `in_net_worth` is read from the account, and its switch writes both.
- **`counted_rows` leaves out the accounts that are not in spending**; `all_counted_rows` is the same without that, and only the taxes read it: what a person looks at does not decide what they can deduct.
- **"Frei" does not depend on the forecast's choice:** it asks for a plan over all accounts money can lie on (`ForecastQuery.AllLiquid`). An account that is not in the net worth is in neither.
- **The kind of a bank's or a file's account can be set by the person** (`kind_set`), because banks call savings accounts current ones; from then on a sync leaves it alone. A depot and a loan stay what they are.

### 16.14 Spartipps (2026-12-29)

- **Worked out when asked, nothing kept** but the hidden keys: `TipRules` (`src/Finance/Tips`, pure) on what `TipReads` reads once (contracts, their booked payments of four years, categories, the counted rows of the last twelve months). Transfers, ignored bookings and accounts outside the spending are never in them; only the report currency is summed. A loan payment counts without its principal, as in the analysis.
- **Thresholds** are the constants of `TipRules`. *Dearer:* the newest payment (also the one before it, or the contract's amount, says the same) against the payment of twelve months before it, at least six months apart, both in the contract's rhythm, at least 5 % and 12 a year. *Similar:* two or more running contracts in one leaf category of subscriptions, internet and phone, sports, or one kind of insurance. *Fees:* the category `fees` with what is under it, at least 10 in twelve months; there is no category or rule for overdraft interest, so none is counted apart. *Small:* the last three full months, each with a payment, 6 a month on average, median at most 20, no contract, never groceries, pharmacy, tickets or savings; needs a history from the first of those months.
- **Hidden** tips are the setting `tips.hidden` (`TipsHidden`: key and the day it shows again, at most 200; exported and restored with the settings). A key holds its evidence: contract and new price, category with its contracts and sum, so a change is a new tip; fees and small payments by currency and payee.
- **The default categories** are made beside rows that already hold one of their keys (the walkthrough's seed does): the key stays, the ones under it hang below it.

### 16.15 "Hat es sich gelohnt?" (2026-12-29)

`booking_ratings` (migration 080) holds one answer (`yes`, `so`, `no`) for a person's own booking, with a foreign key to `(bookings.id, user_id)` on delete cascade. `Worth/WorthRules` (pure) decides which bookings are asked about and what a booking cost: the split lines outside the categories that are never asked, at most what is left after the booked refunds; a booking without such a line (answered on its own page) counts whole. `ReadWorth` works it out when asked (nothing is stored beside the answer): the answered bookings are those of the calendar year and of the last 60 days that count in spending, the sums on top are those of the calendar year, other currencies converted at the day's rate. `RateBooking` sets, changes or takes away and gives back what was there, for "Rückgängig". Both are AI tools, as the answers to a hint are. A pending booking that the bank books keeps its answer; the export (version 11) carries it.

### 16.16 Doubled bookings and accounts

As built 2026-12-30 (`Finance.Merges`). Nothing is merged without a press of a person who owns the rows; no tool of an AI merges (a guest with a write share finds nothing).

- **Clear pair:** two booked, counted bookings of one account, one with a file's key and one with a bank's, paired by the rule of 3.2 (`Ingest.Possibles`, strong, one-to-one, as `BankIngest.TakeOver`; no limit of age), at most two days apart (a pair further apart stays a single question: asked up to four days, and for a file's and the bank's booking with an alike name or purpose as far as the pairing rule, the bank's day 3 before to 10 after), not answered "two", and nothing by hand that contradicts (two different notes, categories, contracts, merchants, transfers, refunds, shown days or purposes, ratings; two splits, planned payments, depot trades, decided tax cases).
- **Two accounts are one:** a file's (no bank link, no bank row) and a bank's, same currency and kind (or "other"), the same account number where both are known, else at least 3 pairs and more than half of the smaller side on the days both have. Money moved between them by hand rules it out.
- **One booking of two:** the row the person worked on stays (else the file's), takes the bank's key, days, words, raw answer (sealed again) and every origin, and everything the other carried. What pointed at the row that goes (a refund, an ended pending row) points at the one that stays. Of the transfers of the two the stronger claim stays (by hand over a file over the app, on a tie the row that stays); no link keeps one side only, and only the loser's partner becomes an ordinary booking (`Merges.Settle`, which the numbers of the question use too).
- **One account of two:** pairs first, then every pointer at the file's account names the bank's (`MergeStore.Handled`, a test walks the foreign keys), stored settings included; name, group and what counts come from the file's account, connection and balances from the bank's (the file's balances only from before the bank's first, and every one a person typed), the whole account number the person keeps moves with it (sealed for the other row). A contract both had (same provider, amount and rhythm) is one only if at most one of them holds anything a person can enter (`Merges.ContractContent`: every such column, any later edit, a name of its own, a category the other has not, changes, changes ahead, aliases, price changes, earlier merges, asset links, planned payments, a loan, a planned transfer by its salary, an answered hint); that one stays, else the bank's, and only bookings move. Whether the app found it says nothing. A planned transfer is one only if name, start, end, rhythm, amounts, parts, keep and active are all equal: the bank's stays, the other is deleted for good and kept in the journal (a plan marked deleted is purged a day later). Otherwise where both have the same: a taught transfer rule of one payee and direction, the newer stays (as when taught again); a share of one person, the lesser right, accepted if either was; an answer or a dismissal names the booking or account that stays, the newer answer and the longer dismissal; a card statement or depot figure of one day is the bank's or the file's reading, the bank's account keeps its own; the net worth of a day is measured, not typed; budgets, collections and account ids are the same membership twice. The way back restores all of these. The fingerprint of the preview travels with the yes, with every pair and number shown and who the accounts are shared with; anything changed since asks again (C-33).
- **The way back** (migration 086): a trigger that speaks only inside a merge keeps every changed row before and after. Taking it back replays them in reverse: a column goes back only while it is what the merge made it (columns that belong together go back together), a bank's fields always (the next read says them again), a row the bank took over since gets its own bank copy on the bank's account. A row is put back with the columns it was stored with, so a column added since takes its default. What the person deleted since stays deleted; anything else that cannot be put back fails the whole way back (`merge.cannot_undo`) and nothing changes. A share comes back only while it stands on the merged account, with no more than it has there. A run of an import taken back in between stays taken back. The newest of an account first; 30 days, then the daily job drops it. Not in the export.
- **A large merge** and its way back are done in stretches of 1,000 (`MergeStore.Step`): the driver's limit is 30 s a statement and a transaction of base has none of its own; the server's limit for each is 3 minutes.
- **The list** posts what was unticked in one field (script), so a long list stays within the usual limit of a form.

## 17. Milestone 8: sharing

Designed in G0 (2026-11-30, under the owner's mandate) from DATA-03 and SEC-03 as base 0.4.12 words them, SCOPE's rule that sharing *narrows* "read and change", section 7 (the decisions it already holds), inventory data 2.11 (FullWorth's `PartialAccess`) and the contract's SEC-07 for what a key may do. FullWorth's three layers (owner and viewer per account, grants, templates) are left behind; there is one: **a share names one account and one person.** The scripts are `025_shares.sql`.

### 17.1 The data in plain SQL

```sql
-- 025_shares.sql
create table account_shares (
  account_id  uuid not null references accounts (id) on delete cascade,
  person_id   uuid not null references users (id) on delete cascade,     -- the person it is shared WITH; the owner is accounts.user_id and is never copied (section 7)
  mode        text not null check (mode in ('read','change')),
  state       text not null check (state in ('invited','active')),
  invited_at  timestamptz not null, accepted_at timestamptz,
  primary key (account_id, person_id),
  check ((state = 'active') = (accepted_at is not null))
);
create index account_shares_person_idx on account_shares (person_id, state);
-- a share with its own owner makes no sense and no CHECK can see across tables, so a trigger says no
create function account_shares_not_owner() returns trigger language plpgsql as $$
begin
  if new.person_id = (select user_id from accounts where id = new.account_id) then raise exception 'share.self'; end if;
  return new;
end $$;
create trigger account_shares_not_owner before insert or update of person_id, account_id on account_shares
  for each row execute function account_shares_not_owner();

-- the ONE place that says who may reach which account (DATA-03: "the statement names the signed-in person through that share")
create view account_access as
  select a.id as account_id, a.user_id as owner_id, a.user_id as person_id, 'owner'::text as access from accounts a
  union all
  select s.account_id, a.user_id, s.person_id, s.mode from account_shares s join accounts a on a.id = s.account_id where s.state = 'active';
```

**What a person who is shared with sees: one view per kind of row, with the columns they may see and no others.** Each view has `person_id` and is read with `where person_id = @me`; nothing reads a shared table's base columns through any other door.

```sql
create view shared_accounts as   -- no iban_token, no group, no in_net_worth, no counts_as_id, no connection: those are the owner's
  select x.person_id, x.owner_id, x.access, a.id, a.kind, a.name, a.institution, a.currency, a.iban_last4, a.source, a.is_active
  from account_access x join accounts a on a.id = x.account_id where x.access <> 'owner';
create view shared_balances as
  select x.person_id, b.id, b.account_id, b.amount, b.currency, b.type, b.source, b.as_of, b.captured_at
  from account_access x join balances b on b.account_id = x.account_id and b.user_id = x.owner_id where x.access <> 'owner';
create view shared_bookings as   -- no raw, no key, no counter_iban_token, no contract link, no first_seen_at
  select x.person_id, x.owner_id, x.access, b.id, b.account_id, b.status, b.day, b.booking_day, b.value_day, b.amount, b.currency,
         b.counterparty, b.purpose, b.mcc, b.note, b.is_ignored, b.is_transfer, b.refund_of_id, b.category_id, b.category_source, b.merchant_id, b.updated_at
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id where x.access <> 'owner';
create view shared_booking_lines as
  select x.person_id, l.id, l.booking_id, l.amount, l.note, l.sort, l.category_id
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id
  join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id where x.access <> 'owner';
```

(`booking_lines.category_id` is the column 13.1 added.) Categories and merchants are **read** through the bookings: a guest's picker shows the *owner's* category tree and a merchant's name and picture, because the booking points into the owner's rows by the composite key `(id, user_id)`; the view for them is `shared_categories` (`id, parent_id, name, color, icon, archived`) over the categories the owner's shared bookings and lines use plus their ancestors, and the merchant's picture is served through `shared_bookings` (a merchant's picture of an owner is reachable only while a booking the person can read names that merchant).

### 17.2 What the rules are

- **Own rows and shared rows are two read paths that never mix.** A person's own rows stay as they are: `where user_id = @me`, untouched and fast. A shared row comes only through a `shared_*` view in `Shares/SharedReadStore`. `GET /accounts` gains a second list `shared` ("Geteilt mit mir", with `access` and the owner's name); `GET /bookings?accountId=<shared>` dispatches to the view; **the unfiltered timeline, the analysis, the forecast, the net worth, the budgets, the hints, the start page, the export, the tax overview and every capability stay a person's own**, so no figure of the money rules ever mixes rows that two people own. A shared account in the guest's own analysis is an idea ([IDEAS.md](IDEAS.md): "Geteiltes Konto in meiner Auswertung", with a per-share switch); it is not built, because the rules of "what counts" (13.2) belong to the owner (a transfer mark, an ignored row) and a guest cannot change them. **(Decided; question in OWNER-QUESTIONS.)**
- **A write resolves its target inside its own transaction.** `Access.ForBooking(me, id)` and `Access.ForAccount(me, id)` return `(OwnerId, Mode)` or *not found*, read with `for share of s` on the share row, in the same transaction as the write. A share taken back meanwhile makes the write wait and then fail, and the existing stores keep their `user_id = @owner` statements, called with the owner's id the resolver gave, **never one the request supplied**. The same 404 answers "does not exist", "not yours" and "not shared with you" (no oracle for ids).
- **What `change` may do (Finanzen's narrowing of DATA-03, decided in section 7):** book (a *manual* booking on a manual account: the only accounts that take one, section 3), split (`PUT /bookings/{id}/lines`), categorise (`PUT /bookings/{id}/category` **without `learn`**: a learned rule is the owner's rule, 13.2) and note (`PUT /bookings/{id}/note`). What they make **belongs to the account**: the booking's `user_id` is the owner's, the owner sees it at once, and a category a guest sets has `category_source = 'manual'`, so a sync or a rule never overwrites it (6.6, 13.3). **A guest's booking is assigned nothing at its making** (17.10): no merchant, no rule or catalogue category, no transfer mark, no contract link (`contract_source = 'none'`), so the owner's matchers cannot be probed through it.
- **What `change` may not do:** import, roll back, connect or remove a bank, make or change an account, change its balances, mark a transfer or a refund, ignore a booking, add it to a collection, make a rule or a merchant, **delete anything (also a booking the guest made himself)**, change or end the share, share onward. These are the owner's (DATA-03: deleting and sharing stay with the owner). `read` may do none of the four either.
- **The narrowing is data, not a convention.** Every route is mapped as `.Own()` (the person's own rows only, which is what every route was until now) or `.SharedAction(SharedActions.X)` (it also works on a shared account, and `Narrowing.Allows(mode, X)` is the one table that says whether `change` or `read` may). `RouteSurfaceTests`' sibling **`ShareNarrowingTests`** reads every route of the running app and fails for one that is neither, for a `.SharedAction` that is not in the four above, and for a `.SharedAction` whose handler does not call `Access`. A write in `read` mode answers **403 `share.read_only`** (the person can see the booking, so there is nothing to hide), an action outside the four answers **403 `share.not_allowed`**.
- **One note, one writer at a time.** `note` and `category` are owner fields of one row. A change carries the `updated_at` the person read; a booking that changed meanwhile answers `409 booking.changed` with the current row, so two people editing the same booking never silently overwrite each other.
- **What a guest never sees** (the columns above are the whole list; a test names the others): `raw`, the booking `key`, any IBAN token, the connection, its state or its error, the account's group, `in_net_worth`, collections, rules, other merchants, contracts, the owner's other accounts. **`iban_last4` is shown** (the guest has to tell two accounts apart); the name the owner gave the account is shown, so name it for sharing.
- **The owner's AI switch counts for the owner's data (AI-3).** A call that did not come from the browser (`Via` is a token, the hub or a rule) gets none of an owner's shared data while that owner's `ai.tools` is off: `ToolReach.HiddenOwnersAsync` reads the switch of each owner who shared with the caller through the base's `SettingsStore` and `AiToolsSwitch`; `Access` (writes: not found), the shared account list, a shared booking, the booking list of a shared account and the shared budgets and contracts leave those owners out, so a hidden account answers as one that does not exist. A browser page hides nothing.
- **Audit (section 8).** `share.invited`, `share.accepted`, `share.declined`, `share.mode_changed`, `share.revoked`, `share.left`. A guest's change of a booking is written **with the owner as `user_id` and the guest as `detail.by`**: `booking.shared_changed {field: category|note|lines|created}`, so the owner sees in his own history who did what, and never an amount or a text. A person who is deleted leaves `by` pointing at nothing, which the page shows as "gelöschte Person".
- **Step-up (AUTH-15).** Giving access to a booking list is a step that reaches beyond the person, so **creating a share and raising it to `change` needs the base's step-up** (`.RequireStepUp("share")`); taking one back, declining and leaving do not.
- **Limits** (settings with `SettingRule`s, OPS-03): at most 5 people per account, at most 20 open invitations per owner, 10 invitations per owner per hour, an unanswered invitation ends after 14 days (the runner job `share_invites`, daily, deletes `invited` rows past it).

### 17.3 Invitations: between people of one installation, and through the hub

A share is made in two steps, so nobody ends up looking at somebody's accounts without having said yes:

1. **The owner invites** (`POST /accounts/{id}/shares {person, mode}`; step-up). `person` is the person's **exact sign-in name** in this installation. A name that does not exist, is blocked, or is the owner's own answers the one `share.person_unknown`. A person must **have signed in to Finanzen once** to be invitable (the app makes its user row at the first sign-in, AUTH-13), and a person of the hub is just such a row (found by its `sub`, named by its claim, with a number added when two share a name). Nobody can be added from here who has no account: **adding a person is an administrator's step in the base** (AUTH-11, and at the hub the role per app). The page says so in one sentence.
2. **The invited person decides** (`GET /shares/incoming`, `POST /shares/{accountId}/accept`, `DELETE /shares/{accountId}/mine`). Before accepting they see **who invites, the account's name and kind, and the mode**, nothing else. Accepting makes the share `active`; declining deletes the row; nothing of the account is readable while it is `invited` (`account_access` shows only `active`).

**Through the hub.** The hub is a way people *sign in* and a way to be *told* (push, 19.5); it holds nobody's accounts. So (a) an invitee who signs in through the hub is an ordinary row here; (b) when the base has the hub's notify, an invitation also sends the invitee a notice "Du wurdest zu einem geteilten Konto eingeladen" with no names in it (19.5); until then the invitation waits in the invitee's Konten page and in the inbox. **A picker of people** ("with whom?") needs a list of the persons with a role in this app that any signed-in person may read, with `id` and name only: the base has none (people are `admin` only, SEC-03), so it is asked for (the list at the end of 19); **until it exists the owner types the exact name**, answered the same way for an unknown name and for the owner's own, and rate-limited at 10 tries per hour.

### 17.4 Budgets and contracts: full, partial and nothing

SCOPE says budgets and contracts are shared with their account, inventory 2.11 says FullWorth flagged `PartialAccess`. The rule here is what cannot mislead:

| | The guest sees |
|---|---|
| **Budget** whose account scope (`budget_accounts`) is non-empty and **entirely inside** the guest's shared accounts | **full**: name, amount, period, what is spent and left, computed from `counted_rows` of those accounts only, the same figure the owner sees |
| budget whose account scope has **some** shared accounts and some not | **partial**: the name, the period and the words "Teilzugriff", **no figures** (a figure from half the data is a wrong figure, and "what is left" from half the spending would invite a decision) |
| budget with **no account scope** (counts all spending) or **none** of its accounts shared | **nothing** (not listed, not counted: its existence is the owner's) |
| **Contract** whose bookings of the last 12 months (`bookings.contract_id`) all lie in shared accounts, at least one | **full**: name, amount, cycle, the next due day, the notice deadline |
| contract with some of them in shared accounts | **partial**: the name and the cycle, "Teilzugriff", no amount and no deadline |
| contract with none, or with no booking at all | **nothing** |

Always **read-only**: a budget or a contract is changed by its owner alone, also in `change` mode (not in the four actions). A guest sees no `customer_number`, `contact` or `note` of a contract in any case. The views `shared_budgets` and `shared_contracts` carry `visibility ('full','partial')` and are the one definition, with the `counted_rows` restriction applied by `person_id`, so a budget's figure for a guest is a function of the shared rows and nothing else. Nothing about them reaches the guest's own hints, start page or notices.

### 17.5 What belongs to whom when it ends

- **The owner takes the share back:** the guest's access ends in the same transaction (the next request is a 404). What the guest made on the account **stays** and stays the owner's.
- **The guest leaves** (`DELETE /shares/{accountId}/mine`): the same, started by him.
- **An account is deleted:** its shares go with it (`on delete cascade`). **A person is deleted** (AUTH-12): their shares go, as given and as received; the rows they made on other people's accounts stay with the owners.
- **Export (section 18) and the tax overview (section 20)** contain a person's own rows only; the shares themselves are not exported (they name other people, who may not exist after a restore). **Capabilities (19)** read the grantor's own rows only, never a share.

### 17.6 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`.

| Route | What |
|---|---|
| `GET /accounts/{id}/shares`, `POST /accounts/{id}/shares {person, mode}`, `PUT /accounts/{id}/shares/{personId} {mode}`, `DELETE /accounts/{id}/shares/{personId}` | the owner's: who has it, invite (step-up), change the mode (step-up when raised), take back |
| `GET /shares/incoming`, `POST /shares/{accountId}/accept`, `DELETE /shares/{accountId}/mine` | the invited person's: the open invitations, yes, no or leaving later |
| `GET /accounts` (gains `shared`), `GET /accounts/{id}`, `GET /accounts/{id}/balance` | answer for a shared account through `shared_accounts` and `shared_balances` |
| `GET /bookings?accountId=` and `GET /bookings/{id}` | through `shared_bookings`, `shared_booking_lines`; the filters of milestones 3 and 4 that name the owner's own rows (collections, contracts) are refused for a shared account |
| `POST /bookings` (manual booking), `PUT /bookings/{id}/lines`, `PUT /bookings/{id}/category`, `PUT /bookings/{id}/note` | `.SharedAction`: the four; each resolves the owner with `Access` |
| `GET /budgets`, `GET /contracts` | gain `shared: [...]` with `visibility` (17.4) |
| `GET /shares/categories?accountId=` | the owner's categories as the guest's picker (`shared_categories`) |

**Also in this milestone.** *Audit:* 17.2. *Erasure:* cascade (17.5). *Export:* not exported (17.5). *Runner:* `share_invites` (daily). *Notices:* an invitation is a notice kind from 19.5 on.

### 17.7 What is taken from FullWorth, and what is left in milestone 8

| Taken | From |
|---|---|
| The idea of "partial access" for budgets and reports, made stricter (no figure from half the data) | `FinancialReconciliationService`, `BudgetReconciliationService` |
| "read = any linked account", "write = owner of all" as a *test*, not as code | `AccountOwners` |

| Left behind | Why |
|---|---|
| The Spaces, their members, invitations and roles, grants and templates | one share = an account and a person |
| Viewer and owner as two stored roles | two modes of one row; the owner is `accounts.user_id` |
| Sharing purchases and receipts by the account link | Belege's own rule |
| A shared account in the guest's own figures | an idea (17.2) |

### 17.8 Tests and the steps

**Tests** (TEST-01), on top of section 9, **in both directions on every endpoint** (DATA-03 asks for it):
- **The guest sees only what is shared:** every endpoint of the list above answers the same 404 for an account that is not shared, a booking of another account, an id that does not exist and an `invited` share; a `read` guest changes nothing (403 `share.read_only`), a `change` guest does the four and nothing else (403 `share.not_allowed` for each of import, rollback, bank, delete, share onward, ignore, transfer, collection, rule, merchant, learn).
- **The owner does not see what the guest owns, and sees what the guest made:** a guest's own accounts and bookings are in none of the owner's lists and sums; a booking the guest made on the shared account is in the owner's list, balances and sums at once, with `detail.by` in the owner's audit.
- **The columns:** a golden test of each `shared_*` view's column list (a new column in `bookings` does not reach a guest until the view says so), and a canary test (`raw`, the key, IBAN tokens, `contract_id` never appear in any guest answer).
- **The sums never mix:** with a share added, every figure of a person (analysis, forecast, net worth, budgets, hints, start, export, capability answers) is **unchanged** for the guest and for the owner (`SharesDoNotMixTests`).
- **A share taken back:** the next request is a 404; **a write racing a revoke** either completes before it or fails after (two connections, a barrier).
- **Budgets and contracts:** the three visibilities each way, a figure computed for a guest equals the owner's when `full`, no figure when `partial`, no row when none.
- **The invitation:** an unknown name, a blocked person, the owner's own name and a person who never signed in answer the same `share.person_unknown`; the trigger refuses `person = owner` also by SQL; 14 days; the limits.
- **The narrowing table:** `ShareNarrowingTests` (17.2); `IsolationTests.Covered` lists the new routes.

**The steps** (BUILD-PLAN G1 and G2, recut):

| Step | What | Done when |
|---|---|---|
| G1 | `028` (was `025`), the trigger, `account_access`, the views, `Access`, the share endpoints (invite, accept, decline, mode, revoke, leave), the invitation limits and expiry job, audit, `.Own()` / `.SharedAction()` on every route and `ShareNarrowingTests` | an invitation becomes a share and nothing is readable before it; the narrowing test names every route |
| G2 | Reading: `shared_*` views, `GET /accounts` with `shared`, bookings of a shared account, the category picker, the merchant picture through a booking | the golden columns and the canary pass; the unfiltered lists and every sum are unchanged by a share |
| G3 | Changing: the four actions with `Access` inside the transaction, `409 booking.changed`, the audit with `by` | a `change` guest does the four, a `read` guest none; the revoke race test passes |
| G4 | Budgets and contracts: `shared_budgets`, `shared_contracts`, `visibility`, the figures | the three visibilities each way |
| G5 | `dev/smoke-share.sh` (two people, invite, accept, read, change, revoke; everything twice), `IsolationTests` in both directions for all routes | green from a fresh stack |
| G1p, G2p, G3p | the pages of PAGES.md: Teilen in an account's ⋯ and in Einstellungen, "Geteilt mit mir" on Konten, Buchungen of a shared account | looked at at 375 px and wide, light and dark |
| G6 | Independent review of G (every guest answer for a column that should not be there, every write for its resolver, the race, the oracle of ids, the invitation's enumeration) and fixes | findings worked off, a table in STATE.md |

**What the base must provide for this milestone** (for the project chat to request): the **people directory** for the picker (above), and, when the base offers `StepUp.RequireAsync` with a **named purpose** and a fresh-use option, nothing else. DATA-03 and SEC-03 are already changed (base 0.4.1). The share code stays here until a second app (wishlist) shares the same way (CODE-07).

### 17.9 What the build decided (G1 to G5, 2026-11-30)

- **The script is `028_shares.sql`** (025 to 027 were taken by phases D to F). **The modes are `viewer` and `editor`** (the owner's words), not `read` and `change`; an owner is `owner` in `account_access`.
- **`bookings.made_by`** (new, nullable, `on delete set null`) says who booked when it was not the owner; the booking is the owner's all the same (`user_id`). It is a fixed column for the sync's column test. `shared_bookings` carries `made_by_me` and `is_manual` instead of the key.
- **A route is own unless it is marked.** Instead of `.Own()` on 190 routes, a route that also works on a shared account says so with `.SharedAction(action)` (metadata `SharedRoute`), ten of them: `GET /accounts`, `GET /bookings`, `GET /bookings/{id}`, `GET /merchants/{id}/picture`, `GET /budgets`, `GET /contracts` (all `Read`), and `POST /bookings` (book), `PUT .../lines` (split), `PUT .../category` (categorise), `PUT .../note` (note). The routes of sharing itself carry `SharingRoute`. `ShareIsolationTests` holds the marked set to this exact list and checks that each handler takes `SharedWrites` (writes) or `SharedReadStore` / `SharedPlanning` (reads), and **probes every other route with the owner's real ids as an editor, a reader, a stranger and an invited person**: none may answer 2xx for an id of hers, none may show one of her ids or names, her rows (every table with an owner, hashed) are unchanged afterwards. A new route is therefore probed at once; one that should work for a guest must be marked and listed.
- **Own routes answer 404 to a guest** for the owner's ids (the share is not in their statements), not 403 `share.not_allowed`: it is the same answer as for an id that does not exist, so there is no oracle. 403 `share.read_only` is for a reader's write to a booking he can see, 403 `share.not_allowed` for "always like this" by an editor. `POST /accounts/{id}/shares` asks the base's step-up first (403 `stepup.needed`) for everybody; with a fresh proof a guest gets 404.
- **Lock order, decided.** A write through a share takes, in this order: the **share row** (`for share`, in `Access`), then what the store takes: the **owner's** account lock (and the owner's person lock where a store takes it; none of the four does). The guest's own person lock is never taken, because nothing of the guest's is written. Revoke and mode change take the share row's lock, so they wait for a running write. `AccountStore.DeleteManualAsync` takes the share rows before the account row (it cascades to them), so a delete and an editor's write cannot wait for each other. `learn` (all accounts' locks, in id order) is the owner's only. Tests: a revoke held back by a running write and a write after a revoke (two connections), and 30 concurrent writers of both people on one account without a 5xx.
- **A guest's change carries the version he read** (`updatedAt` of the booking, in the body of the three changes) and is refused as 400 `booking.version_needed` without it; an old one is 409 `booking.changed` **with the current row**. The owner's own changes may carry it and need not. The note has its own route (`PUT /bookings/{id}/note`); `PUT /bookings/{id}` (note and ignore) stays the owner's.
- **The picker of a guest.** A viewer's `shared_categories` are the categories his bookings and lines use with their ancestors (17.1); **an editor gets the owner's whole tree, archived ones left out**, because he cannot choose a category he cannot see (17.1 did not say). Merchants come through `shared_merchants` (name, colour, symbol, picture version) and the picture through `GET /merchants/{id}/picture` when a booking he can read names the merchant.
- **Filters.** On a shared account the timeline answers words, direction and a period; every filter that names the owner's own rows (categories, merchant, collection, contract, accounts, counted, uncategorised, transfers, "past") answers 404. The refund link in a shared booking points only at a booking that is shared, too; no transfer partner, no contract link.
- **Budgets and contracts** are judged by the views and **shown by the owner's own stores**, so a full figure cannot differ from the owner's (`SharedPlanning`); the DTOs leave out scope, customer number, contact, note and match text. A contract is judged by its bookings of the last 365 days.
- **Audit.** `share.invited`, `.accepted`, `.declined`, `.mode_changed`, `.revoked`, `.left`, `.expired` in the owner's history with `person` (and `mode`), the answers also in the person's history with `owner`; `booking.shared_changed {field: created|note|category|lines, by}` in the owner's history, and `shared.changed {field, account, day}` in the guest's own (the kind of change, the account's name and the day; no amount, no text). Revoked, expired and a deleted account's shares are in both histories (17.10).
- **Limits** are settings (`shares.max_people` 5, `shares.max_open_invites` 20, `shares.invites_per_hour` 10, `shares.invite_days` 14, each with bounds); every try by name counts against the hour in memory, the unknown name included.
- **Pages** are in PAGES.md. **Not built, with reasons:** the owner's own account rows do not say "geteilt mit n" (no mark on the owner's Konten row yet); the notice of an invitation waits for the inbox (phase I); the people picker waits for the base (19.10), the field takes the exact name; a guest's budgets are not drawn with their scope. **Known and accepted:** a person who is deleted leaves `by` pointing at nothing in the audit detail (text, not a key).
- **Review (G6)** is the independent reviewer's; its findings are worked off in 17.10.

### 17.10 What the review of milestone 7 changed (G6, 2026-11-30)

- **A guest's booking is assigned nothing** (the one finding of weight). It had run through the owner's matchers, and the guest saw the result, so he could probe the owner's contracts (provider and amount), merchants (names, colours, pictures), category rules and transfer rules, and cause side effects on what is not shared (a price-change proposal, the next due day, an automatic transfer link to a booking on an unshared account). Now `BookingStore.AddManualInAsync` writes a booking with a `made_by` guest through `AssignmentContext.None`: no merchant, no category (only what the editor chooses later, `manual`), no transfer mark, no contract link (`contract_source = 'none'`). **`TransferService.LinkAsync(..., "auto")` refuses a leg with `made_by`** (a pair with a guest's row is only ever an offer; the owner links it by hand), a booking by a guest does not start the transfer detection, and **the price job reads only rows with `made_by is null`**. `030_share_review.sql`: `shared_contracts` and `shared_merchants` count only rows with `made_by is null`, and `shared_bookings` shows no merchant on a row the guest made (the owner may attach one by "Regeln anwenden", which still picks the row up: the decision is hers). The owner sees the rows in the usual places: the offers of transfers, "Regeln anwenden", and she links a contract by hand. **A guest's row is not offered as a contract proposal** (`contract_source = 'none'` is the same mark as "not a payment of any contract"); a decision of the lead. Tests: `ShareReviewTests` (a probe "Netflix −10" against a contract, a merchant, a rule and a transfer partner changes nothing the guest can see or the owner has; three guest payments of another price make no proposal; the views).
- **No oracle by the caps:** `ShareStore.InviteAsync` counts both caps (`share.too_many`, `share.too_many_invites`) before the person is looked up, so a full account answers the same for a name that exists and one that does not.
- **Invitations that ran out** are taken away (with `share.expired` in both histories) at the start of an invitation, so they cannot block a new one until the daily job has run; the count of open invitations no longer needs a time test. The daily job also writes the person's side.
- **Audit gaps closed:** deleting an account writes `share.revoked` in both histories for every share the cascade took; `share.expired` is in the person's history too.
- **The yes carries the mode** the person saw (`POST /shares/{id}/accept {mode}`): a mode that the owner changed meanwhile is `409 share.changed`, and the card reads the invitation again so the new mode is on it before anything is accepted.
- **A guest picks no archived category** (`SplitStore.SetInAsync` and `BookingCategories.SetInAsync` with `activeOnly` for a person who is not the owner: not found, like a category that is not there).
- **A guest's own history** records what he changed on somebody else's account: `shared.changed {field, account, day}`, never an amount or a text (the lead's decision on the open question of 17.9).
- **The isolation test has a second pass** (`ShareIsolationTests`): every own route that takes a body gets the owner's real ids in every field that ends in `Id` or `Ids` (and the budget's `Accounts`), for an editor, a reader, a stranger and an invited person; none may answer 2xx (the bulk call only counts them), none may show an id or a canary, and her rows stay byte for byte.

## 18. Milestone 10: export and import of all data

Designed in H0 (2026-11-30, under the owner's mandate) from section 11 (the decisions it already held), FullWorth #215 (questions only; the backup half is the base's, the erasure half is AUTH-12's cascade) and FullWorth's `Modules/Export` as a list of what a person wants to take away (inventory pages 2.9: wealth JSON, CSV zip, XLSX). After the switch this is **the only way out of Finanzen**, so it is complete, it carries a version, and it can come back in. **It is not a backup:** the backup of the installation (database, keys) is the base's (CONTRACT §3); an export has no secrets, and a restore from it needs the banks connected again. No script number: nothing in this milestone is stored (the export is made when asked, the import writes into existing tables).

### 18.1 The file

One ZIP, **`finanzen-export-<date>.zip`**, written as a stream and never kept (the server holds no copy), with:

| Entry | What |
|---|---|
| `manifest.json` | `{format: "finanzen-export", version: 1, app, appVersion, baseVersion, createdAt, reportCurrency, language, files: [{name, kind, rows, sha256}], notExported: [...]}`; `notExported` lists the kinds left out and why, in codes, so the person can read what is *not* in the file |
| `data/<kind>.ndjson` | one JSON object per line, one file per kind (below), **sorted by id**, keys in a fixed order, amounts as strings (`MoneyJson`), days as `YYYY-MM-DD`, times as UTC with microseconds and `Z`. A line is read and written on its own, so 100 000 bookings need no more memory than one |
| `pictures/<merchant id>.<png|jpg|webp>` | the merchants' pictures the person chose or fetched (the person's content, DECISIONS.md) |
| `csv/bookings.csv`, `csv/balances.csv` | **for people** (a spreadsheet), never read by an import: `;` as separator, UTF-8 with a mark, a header, the amount with the currency in its own column. See 18.5 |
| `README.txt` | what is in it, in the person's language, and that connections have to be made again |

**The kinds**, each an explicit list of columns (18.2), in the order a restore needs them: `settings`, `account_groups`, `accounts`, `balances`, `categories` (with `category_seeds`), `merchants` (with spellings, dismissals), `category_rules`, `transfer_rules`, `collections`, `contracts` (with price changes and dismissals), `bookings` (with `lines`, `collections`, the transfer and refund links, `booking_successors`), `budgets` (with their four scopes), `loans` (with `loan_balances`), `assets` (with valuations and debt links), `securities` (with prices), `depot_trades`, `depot_snapshots` (with positions), `depot_booking_dismissals`, `net_worth_parts`, and from milestone J `tax_candidates` and `tax_mappings`. `import_runs` and the person's own audit entries are exported **as records** (`history/import_runs.ndjson`, `history/audit.ndjson`) and **not restored**: they are what happened, not what is, and a restore that wrote history would forge it (it writes one entry of its own).

**Not exported, always** (the whole list lives in `notExported`, in code in `ExportKinds.Excluded` with a reason each):
- `bookings.raw` and every encrypted column (1.3);
- every IBAN token and HMAC (`accounts.iban_token`, `counter_iban_token`, `category_rules.iban_token`: they are bound to this installation's key and would mean nothing elsewhere; the last four characters stay);
- the bank side: `bank_profiles` (the private key, the PIN), `bank_connections`, `bank_accounts`, `bank_callbacks`, `bank_sync_runs`, `bank_raw_reports`, the FinTS state;
- `import_runs.plan` and `import_effects`; `hint_dismissals`; `notices`; `ai_consents`, `category_suggestions` (19); `capability_grants`; the shares (17.5);
- `fx_rates` (no owner: fetched again) and `security_prices` of *other* people (a per-person table, so only the person's own).

### 18.2 What is exported is a list, not a `select *`

`ExportKinds` names, per kind, **every column that is written**. **`ExportCoverageTests` asks the database for the columns of every table that has a `user_id`** (or hangs on one that has) **and fails for a column that is neither in a kind nor in `Excluded` with a reason.** A new column, table or secret therefore cannot reach a file, or be left out of it, without a line that says so; this is the same device as the category merge's guard (13.2).

### 18.3 Making it

- **`POST /export`** (a POST because it starts work and needs the second factor): **`.RequireStepUp("export")`** (AUTH-15; a fresh confirmation every time, not the five-minute window of the last one: the base is asked for the fresh-use option, until it has it the page calls `confirmIdentity()` right before and the server refuses a confirmation older than 60 s for this purpose). **The answer is the ZIP itself** (`Content-Disposition: attachment`, `Cache-Control: no-store`, `nosniff`), streamed; the page saves it and keeps no copy. "Offered once" is that: there is no stored file, no link and no ticket, so there is nothing to offer twice.
- **One moment:** the whole export runs in one `repeatable read, read only` transaction, so the file is a single consistent picture even while a sync writes; the transaction is open at most **5 minutes** (a longer export is cut and the answer is `export.too_slow`, nothing half-written is offered as complete: the manifest is written **last**, and a ZIP without one is refused by every reader).
- **Limits:** 3 exports per person per hour; one at a time per person (an advisory lock); the person only ever exports **their own rows** (every statement names `user_id`; never an administrator's view of another person, never a share, 17.5).
- **Audit:** `export.written {rows per kind, bytes}` after the stream ended, `export.failed {code}`; never an amount or a name.

### 18.4 Reading it in

**A restore adds what is missing and never changes what exists.** That one rule makes it idempotent (a second run changes nothing) and safe on a non-empty database (a person who made two bookings since cannot lose them).

- **The upload** is the file itself, `.WithMaxBody(256 MiB)`, read as a **stream** through the ZIP guard of section 5 (an end record read first, at most **5 000 entries** (the pictures), **1 GiB** unpacked, a ratio of 100:1 per entry, no ZIP64, **only the names the manifest lists**, no path with `..` or a drive, no nested archive, every part unpacked through a cap of the size it declares). `DtdProcessing` has no place: nothing is XML. **The manifest is read first**; its `format` must be `finanzen-export`, its `version` at most the one this build reads (`export.too_new` otherwise, with the version named; older versions are migrated by `ExportMigrations` step by step, a pure function per step with a test each), and **every file's sha256 is checked against the manifest before a line of it is read**. A file that is changed in the middle fails here, not halfway into the database.
- **Dry run first** (`POST /export/import/plan`): the file is streamed through **pure planners**, one per kind, that compare each line with what the person has and write nothing. The answer is, per kind, **`new`, `same`, `differs` (the person's row has other values: kept, shown, never applied), `refused` (with a code) and `needs_action`**, the first ten examples of each, and the **digest of the whole file**. The server keeps **only the digest and the counts, not the file** (section 5: a file is never stored). The planner keeps the *ids of one kind* in a set (a hash set of 100 000 guids is a few megabytes), never the rows.
- **Apply** (`POST /export/import/apply`): **the page sends the same file again** (it still has it in memory), the server checks that its digest is the one of the dry run (`409 export.digest_changed` otherwise) and **plans again inside the locks**, as an import does (3.1); if the result differs from what the person saw, it refuses and shows the new plan. One transaction for the whole restore (a restore that fails leaves nothing), the **account locks of 3.3 taken in id order** for every account that receives bookings, the kinds in the order of 18.1.
- **Bookings come in through the same ingest** (`Ingest.Plan` and `Ingest.Apply`, 3.1) as candidates with **`source = 'export'`**, their key the booking's own `key` (so `er:`, `finanzguru:`, `file:`, `manual:` keys keep their meaning), their lines, owner fields (category, note, ignored, transfer, refund, contract link) and collection memberships riding along **only for a booking that is new**. A booking whose `(account, key)` exists is `same`; one that exists with other owner fields is `differs`. Balances are appended when `(account, type, source, as_of, currency, captured_at)` does not exist.
- **Ids are kept.** Belege holds booking ids as links (3.2), so a restored booking keeps its id and the successor table comes with it. An id that exists **and belongs to another person** is `refused: id_taken` and nothing is written for it (a person cannot take another's rows with a crafted file, and a file of another person's export cannot be read in as a copy; moving to another account with new ids is an idea). A row that points at a row that is not in the file or the database (a booking with no account) is `refused: missing_parent`.
- **What comes back as what:**
  - **Accounts that a bank filled** come back with `source = 'file'` and the last four characters of their IBAN, **no connection**: the person connects the bank again, and the owner's earlier answer holds ("the bank always fills a new account; the file is read onto it; the old one is deleted by the person", OWNER-QUESTIONS, 2026-11-28).
  - **A rule on an IBAN** needs its IBAN again (the token was not exported): it comes back **disabled** and counted `needs_action: iban_needed`, listed in the page.
  - **Pictures** are checked again with the rules of an upload (signature, dimensions, 256 KB, 64 MB per person) and refused with a code when they fail.
  - **Settings** come back only for the keys the app knows (each through its `SettingRule`; an unknown or secret key is dropped and counted).
  - **The seed marker** comes back with the categories, so a default the person deleted does not return.
  - Foreign money, past values and measured days keep **the numbers they had** (the money rules: nothing is converted or recomputed on the way in; `net_worth_parts` days are restored as measured).
- **Audit:** `export.restored {new, same, differs, refused per kind}` and one history entry; a restore does not write the old audit back.

### 18.5 The spreadsheet parts and formula injection

`csv/bookings.csv` and `csv/balances.csv` exist because a person opens an export in a spreadsheet, and a counterparty is written by *someone else*. **`CsvCell.Safe` is the one writer of a cell** (also for the tax export, 20.5): a text cell whose first character is `=`, `+`, `-`, `@`, a tab or a carriage return is written with a leading `'` (OWASP's CSV-injection advice), a cell is always quoted when it holds `;`, `"` or a line break, a quote is doubled, and a number column is written only from a `decimal` by the invariant formatter, never from text, so a leading `-` of an amount is a number and not a formula. **Nothing reads these files back**: the importer reads `data/` only, so a person who edited the CSV changed nothing. Tests: each leading character, a cell of `=HYPERLINK(...)`, a counterparty `+49 ...`, a negative amount, an embedded line break, and that **the CSV and the NDJSON carry the same rows**.

### 18.6 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`. `POST /export` and the two upload routes declare their body limits (`.WithMaxBody`) and are in `LargeBodyPaths` where the base needs it.

| Route | What |
|---|---|
| `POST /export` | step-up; answers the ZIP as a stream (18.3) |
| `POST /export/import/plan` | the file; answers the plan, the counts, ten examples per kind, the digest |
| `POST /export/import/apply {digest}` | the file again; plans again inside the locks and applies |
| `GET /export/info` | what an export would hold: the row counts per kind and the last export's time (from the audit), so the page can say "12 304 Buchungen" before asking |

**Also in this milestone.** *Audit:* 18.3 and 18.4. *Runner:* nothing. *Erasure:* "delete my data" is the base's account deletion (AUTH-12: every table hangs on `users` with `on delete cascade`, and a test (`ErasureCoverageTests`) fails for a table with a `user_id` that does not cascade); FullWorth's `DataErasure` module existed because it had no such rule, and is not ported.

### 18.7 What is taken from FullWorth, and what is left in milestone 10

| Taken | From |
|---|---|
| The idea of a complete "wealth export" as a list of what a person owns, and its CSV zip for spreadsheets | `Modules/Export`, `wealth-portability` |

| Left behind | Why |
|---|---|
| XLSX, and the export of purchases and tax as separate machines | one format; Belege exports its own; the tax export is 20.5 |
| The wealth *backup* and its validation dialog | the base's backup; an export is not one |
| Export by an administrator for another person | a person's data is theirs; there is no such door |
| Snapshot JSON of "a moment" | the file *is* a moment (18.3) |

### 18.8 Tests and the steps

**Tests** (TEST-01), on top of section 9:
- **The round trip:** a fixture person with every kind of row (a split, a transfer, a refund, a depot, a loan, an asset with valuations, collections, budgets, contracts, rules, a picture) is exported; **their rows are erased** (as the base's deletion of the data of one person would); the file is imported; **a second export equals the first byte for byte** apart from `createdAt` (sorted ids, fixed key order, canonical numbers make that possible).
- **Idempotent:** the same file twice: the second plan says `same` for every row and `new` for none, and the apply writes **nothing** (no `updated_at` moves).
- **No secret leaves:** a canary in every secret column (`raw`, tokens, the key and PIN of a profile) must appear in no byte of the file (a scan of the unpacked ZIP); `ExportCoverageTests` (18.2).
- **Restore never changes what exists:** a database where the person changed a note and a category since: the plan says `differs`, the apply keeps the person's values.
- **Refusals:** a file of another person's export (`id_taken` for every row), a booking with no account (`missing_parent`), a version newer than this build, a changed file (sha256), a ZIP with `../x`, a nested ZIP, an entry bigger than it declares, 5 001 entries, a ratio over 100:1, a manifest missing, a picture that is an SVG, a rule on an IBAN (disabled), an unknown setting key.
- **The digest:** an apply with another file than the dry run's is refused; **two applies at once** change once (the account locks).
- **The stream:** an export of 100 000 bookings keeps memory under the ceiling (`dev/measure.sh` gets two targets: export under 30 s and under 150 MB anonymous, restore of the same under 90 s).
- **Formula injection** (18.5); **audit without amounts**; **a person exports only their own rows** (a second person with data: nothing of theirs in the file, nothing of a share).
- **Step-up:** without a fresh confirmation the answer is 401 and nothing is built; the rate limit.

**The steps** (BUILD-PLAN H, recut):

| Step | What | Done when |
|---|---|---|
| H1 | `ExportKinds` (columns, order, exclusions with reasons), `ExportCoverageTests`, the writer (NDJSON, manifest last, ZIP stream, the snapshot transaction), `CsvCell.Safe` and the two CSVs, step-up, the limits, audit | an export of the fixture has everything and no canary; the CSV cases pass; 100 000 bookings under the measure's targets |
| H2 | The reader and the dry run: the ZIP guard, manifest and sha256, `ExportMigrations` (version 1 only, with the shape for the next), the planners per kind, the counts and examples, the digest | every refusal of the list above; nothing is written by a plan |
| H3 | The apply: order, locks, one transaction, bookings through `Ingest` with `source = 'export'`, balances, the rest; idempotence and the round trip; `dev/smoke-export.sh` (export, erase, restore, export, compare) | the round trip equals byte for byte; a second restore writes nothing |
| H1p, H2p | the pages of PAGES.md: Einstellungen › Daten (Exportieren, Wiederherstellen) | looked at at 375 px and wide, light and dark |
| H4 | Independent review of H (what could leave in the file, the ZIP guard, `id_taken` and the other person's rows, the digest, the long transaction) and fixes | findings worked off, a table in STATE.md |

**What the base must provide for this milestone:** the **fresh-use step-up** (`RequireStepUp(purpose)` that consumes the confirmation, or `maxAge`); a way to declare a **streaming response** that the guard does not buffer (`WithMaxBody` is declared; the answer's size is not limited by SEC-04, it is only asked that the idle trim and the proxy do not cut it). Nothing else; everything above is written in the app.

### 18.9 What the build decided (H1 to H3, 2026-11-30)

The format is written out for a reader in [EXPORT-FORMAT.md](EXPORT-FORMAT.md). What this section did not say and the build had to decide:

- **Code is in `src/Finance/Export/`:** `ExportKinds` (the list: kinds in restore order, every column with its type, the pointers with their parent, what is left out and why), `ExportRows` (the one codec of a row: the database writes every value as its canonical text, a line is read into the same shape, two rows are compared as texts, amounts by value), `ExportWriter`, `ExportFile` (the opened upload), `ExportRestore`, `CsvCell`, `ExportEndpoints`, `ExportLimits`, `ExportLimiter`. `ExportTests` holds the schema walk: a table with a `user_id` that is neither a kind nor in `ExcludedTables`, or a column that is neither written nor in `Excluded`, or a name in either list that the schema does not have, fails it.
- **The kinds are one file each, flat.** The lines, the collections of a booking and the successors are files of their own (`booking_lines`, `booking_collections`, `booking_successors`), not nested in the booking, so a line is one row of one table and the restore is one statement per batch. History (`import_runs`, `audit`) is in `history/`.
- **Nothing reaches the file that names another person.** `bookings.made_by` is left out (code `person`); in the audit record the detail keys `by`, `person` and `owner` are removed in the query, and the `subject` of a `share.*` entry is blanked (it is the other person's account). `account_shares` is in `ExcludedTables` (code `shares`). A guest's export has his own rows only: nothing of a shared account, none of the owner's categories, merchants or pictures. A restore never makes a share and never sets `made_by`; both are tests.
- **One code path for the dry run and the apply, rolled back for the dry run.** Instead of a pure planner per kind, the restore runs in one transaction under the person's lock and the locks of all their accounts (in the order of their ids), counts as it goes, and a dry run rolls back. So the plan is exactly what an apply does, a pointer to a row of the same file is found, and no second implementation can drift. The digest is the SHA-256 of the file's hash and the counts; an apply with another digest rolls back and answers `409 export.digest_changed` with the new plan. The price: the dry run of 100 000 bookings costs the time of the apply and holds the locks for it (a sync of the person waits).
- **The upload goes to a temporary file** (deleted when the request ends), because a ZIP needs a seekable stream and 256 MiB must not be held in memory. The end record is read from its last 64 KB first (`ZipGuard`, shared with the XLSX reader), then every entry's name, size and ratio, then the manifest, then every file's SHA-256, all before the first line is read. `ExportMigrations` has the shape (one pure step per version) and no step yet.
- **`POST /export/import/apply` takes the digest as `?digest=`**, because its body is the file.
- **The fresh proof is a stopgap.** The base has the five-minute window only. The endpoint asks the base first (`StepUp.RequireAsync`) and then refuses a proof older than 60 s (`stepup.needed`); the page forces a new confirmation by passing `fresh: false` to `confirmIdentity`. The import's plan and apply use the base's window (`RequireStepUp("export.import")`). The base should offer "this once".
- **The streaming** is a pipe: a thread writes the ZIP (synchronous `ZipArchive` over a non-seekable stream) into a `Pipe` that the answer reads asynchronously; a slow reader holds the writer back. A failure after the first byte aborts the connection (the ZIP has no manifest) and writes `export.failed`.
- **What comes back as what, beyond 18.4:** a row of a kind that has a second identity (a category's key, a merchant's and a collection's normalised name, a security's ISIN or WKN, the default group) that the person has already under another id is **mapped onto theirs**: every pointer in the file is mapped too (the kind is read twice, the first time only to find the map), and the rest is compared. That is what makes a restore onto a person who has seen the default categories work. A row of a kind without an id of its own (the scope of a budget, a price, a measured day) that is there is `same`; a row that meets a unique rule of its own (a learned rule, a snapshot of the same day) is `differs`. Pointers that wait for the end of a kind (a category's parent, a refund's original, a pending row's successor) are set where the row they name is there and left empty where it is not. A pointer that leads nowhere refuses the row (`missing_parent`). An id that is another person's is not refused (see 18.10). A row the database refuses for its own rules (a check) fails the whole restore with `export.row_invalid`, nothing written.
- **A rule on an IBAN** comes back with `match_field = any`, its last four characters as the text and **switched off**, counted `needs_action: iban_needed`; the check of the table forbids an IBAN rule without its token. **An account a bank filled** comes back as `file`, and that column is not compared. **Pictures** come through `PictureCheck` and the quota; a picture that fails is refused with its code and the rest comes in. **Settings** come back only for keys the app has a rule for, normalised by it.
- **Limits** are in `ExportLimits` (not settings): 3 exports an hour (429 `export.rate_limited`), one export or restore at a time per person (409 `export.running`), 5 minutes of snapshot (`export.too_slow`), 256 MiB upload, 5 000 entries, 1 GiB unpacked, ratio 100:1, 256 KB per line, 5 million rows.
- **Left for later, with reasons:** the page saves the ZIP as a `Blob` (the save-file helper of PAGES.md does not exist; measured by `dev/measure.sh`); the page does not list `differs` rows individually, only the first ten of each kind as examples; a restore onto a person who already has other rows under the file's natural keys is covered for categories, merchants, collections, securities and the default group only.

### 18.10 What the independent review of H changed (2026-11-30)

- **A client that leaves in the middle of an export** hung the handler: the writer thread blocked in a synchronous write into a full pipe, holding the repeatable-read snapshot, two connections, the thread and the person's export lock. Now the answer's catch cancels the writer's own token, completes the reader of the pipe (which frees a blocked write) and then waits for the writer. The audit entry `export.failed` carries a code (`cancelled`, `failed`, or the writer's own such as `too_slow`), never the text of an exception. `dev/smoke-export.sh` leaves a real server with a slow reader and fails without the fix (409 `export.running`); the in-memory test server cannot show the hang, so the xunit test only holds that the lock is let go.
- **A restore is limited like an export:** 10 per person and hour, dry runs included (a readable file costs a whole restore; a refused file costs its upload only and is not counted), 500 000 rows, one 5-minute token for the whole run (`export.too_slow`) and `set local statement_timeout` of 60 s. Pointers that wait for the end of a kind keep only (id, column, target), never the row.
- **A restore keeps the stores' rules.** Every amount goes through `Money.Of` with its row's currency (28 digits, no minor unit, too many decimals are refused, never rounded: `money_invalid`), every currency column holds an ISO 4217 code (`currency_invalid`), every text has the length the stores take (200 for a counterparty or name, 500 for a purpose, 2 000 otherwise; a lone surrogate or a NUL is a bad line), the lines of a new booking add up to its amount (`export.split_mismatch`), and a restore that would give the person more than a store's cap (categories 1 000, merchants 20 000, own rules 500, collections 500, contracts 500, budgets 200, loans 100, securities 2 000, trades 20 000 per account, 50 lines per booking, 50 spellings per merchant, 500 members per collection) is refused whole with `export.cap_exceeded` naming the kind; the dry run shows it.
- **`id_taken` was an oracle for ids and is gone** (the lead's decision): a row whose id belongs to another person gets an id of its own here, made from the person's id and the file's id (so the same file read in again meets its copies and says "same"), and everything that points at it is mapped. The dry run shows it as new.
- **Rows are told apart by `returning id`**, not by their place in the batch; **a merchant matched by name gets the picture of the file**, found by the id the merchant had in the file; the manifest no longer lists the picture bytes as left out (they are in `pictures/`; `ExportKinds.Elsewhere`); two parts of one name are refused; the restore reads every line through `ExportMigrations.Line`.
- **The schema walk** also checks that every table named as left out or exported exists, and that every table without an owner column is named or one of the installation's. The audit record's filter stays a denylist in the query (`by`, `person`, `owner`, and `account` of share and shared entries; the subject of those entries), and a test scans every audit line of both people for any other user's id or name and holds the share entries to their keys.

## 19. Milestone 7 and the family: capabilities, AI, push and inbox, the hub's card

Designed in I0 (2026-11-30, under the owner's mandate) from `base/docs/CONTRACT.md` (section 4 capabilities and pair keys, section 3 push and state, section 5 security), `base/docs/AI-CLIENT.md` and its answers of the JulOS chief (2026-11-29), `base/docs/SIGN-IN-WITH-HUB.md`, JulOS's `docs/BASE.md`, SCOPE's two capability tables, section 3.2 ("A booking id stays valid"), Belege's `docs/inventory` and `HANDOVER.md` (read only), FullWorth #212 (the coach, questions only), #213 (notifications, questions only) and #214 (external access, questions only; the capabilities are its answer, and **there is no public API**: a call comes from a family app with a pair key or from nobody), and FullWorth's `Coach`, `Intelligence` and `Notifications`. Where the issues leave a question of taste or money open it is answered here and listed in [OWNER-QUESTIONS.md](OWNER-QUESTIONS.md) as "decided without the owner". The scripts are `026_notices.sql`, `027_capabilities.sql` and `028_ai.sql`.

**What the base and the hub have today** (checked in `~/projects/base` at 0.4.12 and its docs): sign-in through the hub (AUTH-13, AUTH-14), SEC-07 doors, `HealthState`, the settings store and the step-up. **Not built yet:** the key store and `HubAi` (planned as base 0.5.0, "H2"), the grants and bindings store and the Connections page's *Access for other apps*, the hub-state endpoints, `notify` (the JulOS chief: "no date", so H5 waits) and `base/docs/capabilities/` (the folder does not exist). **CODE-01 holds throughout:** every feature of this section is comfort. Without a hub, without Belege, without Gehalt, Finanzen is whole, and each piece says "nicht verfügbar" in its own place and nowhere else. What the base has not got is built here **as a marked stopgap with the base's own shape**, so it moves into the base without a change of meaning, and is listed for the project chat at the end of this section.

### 19.1 The family at a glance

| | Direction | Name | Who holds the data |
|---|---|---|---|
| **Offered** | Finanzen answers | `finance.bookings` v1, `finance.balances` v1, `finance.fixedcosts` v1, `finance.spending` v1 (19.2) | Finanzen |
| **Used** | Finanzen asks | `receipts.documents` v1 (Belege): the receipt with its items on a booking | Belege; Finanzen stores nothing of it |
| **Used** | Finanzen asks | `compensation.salary` v1 (Gehalt): the expected pay and gross and net per month | Gehalt |
| **Used (planned 2026-12-11)** | Finanzen asks | `utilities.payments` v1 (home-utilities): house fee, back payment or credit, electricity advance, as expected rows (never bookings); a recurring item is a standing entry with `from`, the amount an estimate until the bill is in | home-utilities |
| **AI** | Finanzen asks the hub | purposes `finance.categorize` and `finance.coach` (19.4) | the hub; Finanzen has no key of the provider |
| **Push** | Finanzen tells the hub | `notify` (19.5), after the in-app inbox | the hub |
| **The hub's card** | the hub asks Finanzen | `finance.balances` by the hub as a consumer (19.6) | Finanzen |

### 19.2 Capabilities offered

**The door.** `/api/cap/` is declared as a **door** (SEC-07): no cookie, no `X-Base`, no `Origin`, the **required check** is the pair key, the largest body is 4 KiB (every call is a GET or a tiny POST), and a call identifies **no person by session**. The base's `Doors` check hands the request on only when **the key is known and unrevoked, belongs to the capability in the path, and the person is known** (below). **Every handler under `/api/cap/` takes the person from `CapabilityContext` and from nothing else** (`ctx.Person()` is empty there), and an architecture test fails for a handler in that group that reads anything else (`CapabilityIsolationTests`).

**Whose data (CONTRACT §4, the owner's rule of 2026-11-30; corrected 2026-12-11 after Belege's review).** A pair key opens the data of **all** people of the installation; there is **no consent per person and no person header**. A call may add the filter `person=<hub sub>`, and then only that person's rows are answered; without it, every person's rows. **Every row carries `person`** (the hub `sub`, or `null` for a local-only account). The filter is never the protection: the consumer shows a row only when its `person` is the signed-in person's sub and has a test for it. **A person's own rows; shared accounts only as 19.3a says (the owner, 2026-12-11).**

```sql
-- 027_capabilities.sql  (a STOPGAP in the shape of the base's grants: the hub's PUT /api/hub/grants/{name} and the Connections page write the same fields; it moves into the base without a change of meaning)
create table capability_grants (
  id uuid primary key,
  capability text not null check (capability in ('finance.bookings','finance.balances','finance.fixedcosts','finance.spending')),
  consumer text not null check (consumer ~ '^[a-z][a-z0-9-]{1,40}$'),     -- the app id of the asking app
  key_hash bytea not null unique,                                          -- SHA-256 of 256 random bits; never the key (CONTRACT §2)
  previous_hash bytea, previous_until timestamptz,                         -- a rotated key still works 10 minutes (CONTRACT §5)
  scopes text[] not null default '{}',                                     -- 'detail' (names and lists), 'history' (a series)
  created_at timestamptz not null, last_used_at timestamptz, revoked_at timestamptz
);
create unique index capability_grants_live on capability_grants (capability, consumer) where revoked_at is null;
create table capability_bindings (   -- the other direction: where a provider is and the key it gave us; the key is sealed (RowSecret); a STOPGAP for the base's PUT /api/hub/bindings/{name}
  capability text primary key check (capability in ('receipts.documents','compensation.salary')),
  address text not null check (address ~ '^https?://' and length(address) <= 200),
  key_sealed bytea not null, created_at timestamptz not null
);
```

- **`person=`** is mapped to the user by `users.hub_sub` (the base's `HubAccounts`); an unknown sub answers an empty list, never an error that tells whether the person exists. A local-only account (no sub) is never answered by a filter and appears with `person: null` without one.
- **Binding is the admin's choice** (the hub or the *Connections* page); Einstellungen › Apps shows each binding with its capability, the consumer and "zuletzt gefragt", and only an admin can remove it.
- **A key is checked in constant time against the hash**, by the capability in the path (a key of `finance.balances` opens nothing of `finance.bookings`), by the consumer (a key of Belege is not Gehalt's), and nothing else (CONTRACT §4: no consent per person). Wrong keys: 10 per minute per address, then `429 rate_limited` (CONTRACT §5); a **keyed call** 120 per minute per key; `bookings.search` and `spending` **30 per minute per key** (they scan); an answer is at most 50 rows and 64 KB.
- **Answers are JSON with the base's error shape** (`{error:{code,message}}`), codes `capability.scope`, `rate_limited`, `not_found`, `validation_failed` (per field); **amounts are strings** (`MoneyJson`) with their currency, **dates `YYYY-MM-DD`**, the same field names in every capability; **an unknown query parameter is `validation_failed`**, not ignored; every list has `cursor` (opaque) and `limit` (default 20, at most 50).
- **Audit:** `capability.granted`, `.rotated`, `.revoked`, (the capability and the consumer, no key, no content). **A call is not audited line by line** (they are reads, and 120 a minute would drown the history); `last_used_at` is written at most once a minute and the page shows "zuletzt gefragt".

**The four capabilities** (each is one short file to propose in `base/docs/capabilities/`, written like the contract's own: a name, a version, the calls, the fields; the field lists below are the files):

**`finance.bookings` v1** (for Belege: match a receipt to a booking; for Gehalt: find the salary payment)

| Call | Answer |
|---|---|
| `GET /search?person=&from=&to=&amountMin=&amountMax=&currency=&direction=in\|out&text=&merchant=&status=booked\|pending&accountId=&limit=&cursor=` | `{items:[{id, person, day, amount, currency, direction, counterparty, purpose, status, accountId, accountName?}], cursor}`; **newest first**, over the person's own `bookings` (ignored rows included, transfers included: a receipt may belong to a card payment; each item carries `isTransfer`, `isIgnored` so the consumer decides); `text` matches the counterparty and the purpose as whole words (the engine of 13.2); `amountMin` and `amountMax` are on the absolute amount; the window is at most 5 years and a call without any filter is `validation_failed` |
| `GET /bookings/{id}` | `{status: "ok", booking: {...}}`, or **`{status: "replaced", replacedBy: <id>}`** (the chain of `booking_successors` followed, at most 5 steps, to the live row; this is the lookup 3.2 promises), or **`{status: "gone"}`** for an id that once existed and was deleted, rolled back or dropped (`new_id is null`). **Only an id that never existed, or belongs to another person, is `404 not_found`**, and that body is JSON too |
| fields | **never `raw`, the key, any IBAN or token, `note`, the category, the contract link, an account number.** `purpose` is in because matching an invoice number needs it (decided; question in OWNER-QUESTIONS); `accountName` and the `detail` scope are the same: names only with the grant's `detail` |

**`finance.balances` v1** (for JulOS's start card, 19.6; for Gehalt's forecast)

| Call | Answer |
|---|---|
| `GET /summary` | `{currency, netWorth: {amount, complete, missing: ["USD"]}, change30: {amount}\|null, liquid: {amount, complete}, asOf}`, from the same functions as the start page (16.4): a `Total` that is incomplete says so, and `change30` is `null` when either end is incomplete (the money rules: never a guess, never 0) |
| `GET /summary?days=90` (scope `history`) | adds `series: [{day, amount}\|{day, amount: null}]`, at most 365 points, gaps as `null` (15.3) |
| `GET /accounts` (scope `detail`) | `[{id, kind, name, currency, balance, asOf, inNetWorth}]`; **never an IBAN or its last four** |

**`finance.fixedcosts` v1** (for Gehalt: what is left of the net pay)

| Call | Answer |
|---|---|
| `GET /fixed-costs?currency=` | `{currency, perMonth: {amount, complete}, perYear: {amount, complete}, count, items?: [{name, perMonth, currency, cycle, category?}]}`: the active contracts with `direction = 'expense'` and `counts_as_fixed_cost` (14.2), each normalised to a month by the one function the page uses (`Contracts.PerMonth`), converted at today's rate with the 15.2 rule; `items` only with scope `detail` |

**`finance.spending` v1** (for Gehalt: earnings against prices; reports elsewhere)

| Call | Answer |
|---|---|
| `GET /spending?from=YYYY-MM&months=1..24&level=root\|all` | `{currency, months: [{month, income, spending, saved, byCategory: [{key, name, amount}]}], complete, missing}`: **the analysis' own cells** (16.1), `key` the stable dotted key (so an app can say `food` without knowing the person's words), the savings tree as *saved* and not as spending; the report currency of the person |

**Everything else of the family's needs is these four.** A "salary received" check is `finance.bookings/search?direction=in&text=…`; a "what do I have" is `finance.balances`. Nothing here writes: **no capability changes anything in Finanzen** (Belege holds the receipt's link, SCOPE; a proposal for a split would be Belege's *proposal*, which the person applies in Finanzen as a normal split).

### 19.3 Capabilities used

**The consumer rules** (CONTRACT §4: "unreliable"): a **3 s** timeout, no redirects, an answer of at most **256 KB**, the address a person with the role `admin` typed (https, or a private network; a pair key is never sent over plain http to a public address), a cache of **15 minutes** in memory per person and call (a restart loses it, nothing depends on it), and when the provider is silent or wrong **its place says "nicht verfügbar" and nothing else changes**. A binding is removed with its key. The key is sealed with `RowSecret` and never shown again; the calls carry `person=<sub>` of the signed-in person where they have one, and the consumer drops every row whose `person` is another (CONTRACT §4) (a person without a hub identity has no per-person view of a hub-keyed provider, and the feature is simply absent for them).

**Belege's receipt on a booking** (`receipts.documents` v1, Belege provides): the booking's dialog shows a **"Beleg"** row when the call finds one: the shop, the total, the item lines (name, quantity, price) **read-only**, and "In Belege öffnen" (a link built from the provider's relative `href` and the registered address; **an absolute address in an answer is dropped**, CONTRACT §5). The list marks a booking with a receipt by a small "Beleg" mark from **one batch call per page of the timeline** (`GET /by-bookings?ids=` with at most 50 ids, answered `{<id>: count}`), cached; a page whose call failed shows no marks, no error. **Finanzen stores nothing of Belege** (SCOPE): no table, no copy of an item, no link, and a replaced booking's receipts follow through Belege's own successor lookup (3.2). A "Mit Beleg" and "Ohne Beleg" filter would need Finanzen to hold the link and is **not built** (an idea).

**Gehalt's expected pay and gross and net** (`compensation.salary` v1, Gehalt provides): used in exactly two places, both **only when no better local source exists**:
- **The forecast and the budgets' pay cycle** (14.4, 16.3, 16.1): when the person has **no active income contract**, the expected pay (`{nextPayDay, net, currency}`) is one monthly income row in the future and in the forecast, marked "Gehalt" (the source mark of 16.3), and its day is the pay day of the `pay_cycle` period. **An income contract the person has wins**; the capability never overrides what the person entered, and a salary seen twice (a contract and Gehalt) is never added twice.
- **The savings rate's base** (16.1): beside "Sparquote" a quiet line **"vom Netto 3 600 €, vom Brutto 5 200 €"** when Gehalt answers for that month (`GET /months?from=&to=` → `[{month, gross, net, currency}]`), and nothing otherwise. The rate itself stays *(income − spending) / income* of the bookings (the money rules: it is computed from what happened).

Without Gehalt: the estimate from the last payments (14.4) and the incoming payments only (SCOPE's own table).

**What Finanzen needs from Belege and Gehalt** is listed at the end of this section, field by field, as **requests to their chief chats**; this design asks nothing of them directly.

### 19.3a Agreed with Belege (its chief chat, 2026-11-30)

`finance.bookings` v1 gets:
- **A successors feed:** `GET /successors?since=<cursor>&person=` → `{ items: [{ person, oldId, newId | null, at }], cursor }`, every row with its `person`, from `booking_successors`. Belege keeps a link to a pending booking that is replaced the next day, and one background call fixes all of its links.
- **The merchant:**
  - every booking in an answer carries `merchant`: the recognised merchant's stable key and name, null when none is recognised;
  - `search` takes a filter `merchant=`;
  - text search stays whole words.
- **Days:**
  - `day` is the booking day;
  - `valueDay` is given when the bank sends it;
  - `search` takes a window (`from`, `to`), and Belege searches from the purchase day −1 to +7.
- **Background calls:**
  - Belege may call without a signed-in person, with `person=` and the hub `sub` it stored from that person's sign-in (CONTRACT §4; no consent step);
  - `search` is limited to 30 a minute per person, and Belege throttles itself.
- **Sharing (the owner, 2026-12-11, in Belege's chat: "ich und meine frau managen alles zusammen also ich sollte auch belege auf ihr konto buchen können"):** with `person=` given, `search`, `bookings/{id}` and `successors` also answer the bookings of accounts **shared with that person**, as far as the share allows reading (17.5), marked `shared: true` and carrying `person` = **the asking person's** sub, so the consumer's drop rule stays one comparison. Without `person=` no shared row is answered (a row is never doubled). This is an exception to CONTRACT §4's "never a share"; Belege asks the base to write it into the contract.

`receipts.documents` v1 (Belege writes the capability file as its provider):
- **Lines:** `{ name, quantity, unit, amount }`. The quantity may be a weight (`unit: "kg"`); `amount` is the line's total; a discount or a deposit is its own line with a negative amount. There is an optional `bookingAmount` when one receipt is paid by several payments.
- **Confirmed receipts only.** A receipt longer than 64 KB is cut, with `linesTruncated: true`.
- **An answer for every id:** `by-bookings` answers each id it was asked, with 0 receipts where there is none, so "no receipt" and "no answer" differ. An optional `kind: receipt | invoice | order` helps the tax view (20.4).
- **Only what the asking person may see in Belege** is answered.

### 19.4 AI through the hub

**What exists** (AI-CLIENT.md and the JulOS chief's answers): the app asks `ai.AskAsync(person, purpose, system, text)` and gets `Result<string>` or one of `ai_off`, `ai_limit`, `ai_used_up`, `ai_unavailable`, `ai_failed`. The **key is an AI-only app key** that opens `/api/ai/v1` and nothing else, there is **no `X-Hub-Token`**, the hub counts per app, day, month and model, and **the app counts per person** (`ai.enabled` per person, `ai.daily_calls`, `ai_usage` with the base). The model is the base's level (a model id and an effort from `GET /models`). **Until the base ships `HubAi`, Finanzen has `IAi` with one implementation, `AiOff`, that always answers `ai_off`**: every feature below then says "KI ist nicht eingerichtet" and the rest of the app is unchanged. When the base's client arrives, `IAi` is the base's interface and `AiOff` is deleted.

**The boundary is in code, not in a prompt** (the owner's own words to the JulOS chief: allow-lists only). Three rules hold for both features:
1. **What leaves is built by one function per feature** (`CategoryAsk.Build`, `CoachContext.Build`), from **an allow-list of fields**, never from a booking row; **the function's output is the only thing handed to `IAi`**. A **golden test** per feature and level fixes the exact shape for a fixture, and a **forbidden-string test** fails when any of these appears: a booking's purpose or note, a raw counterparty (at coach level), an IBAN or its last four, an account name, a bank's name, the person's name, an amount of a single booking, a collection's or a contract's name at the lower level.
2. **The person consented to exactly this** (below): a feature never runs without a row in `ai_consents` for the current **version of what leaves** (`CategoryAsk.Version`, `CoachContext.Version`), and **a change of what leaves bumps the version**, which asks again.
3. **The answer cannot do anything.** It is read as text or as JSON that is **validated against an allow-list** (a category key must exist in the person's tree, a link must be one of a fixed set of routes), anything else is dropped and counted, and **nothing the model says is applied without the person**. A counterparty text is written by *someone else* and reaches the model in the first feature, so the answer is treated as untrusted: it is not trusted to name an id, a URL or an action.

```sql
-- 028_ai.sql
create table ai_consents (        -- what the person agreed to, per feature and per version of what leaves
  user_id uuid not null references users (id) on delete cascade,
  feature text not null check (feature in ('categorize','coach')),
  level smallint not null default 1,          -- the coach's: 1 numbers, 2 numbers and the names the person chose (19.4); the categoriser has one level
  version int not null, granted_at timestamptz not null,
  primary key (user_id, feature)
);
create table category_suggestions (   -- what the model proposed, kept so a "no" is not asked again and a page reload does not cost a call
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  counterparty_norm text not null, direction text not null check (direction in ('in','out')),
  category_id uuid not null, state text not null default 'pending' check (state in ('pending','accepted','rejected')),
  asked_at timestamptz not null,
  unique (user_id, counterparty_norm, direction),
  foreign key (category_id, user_id) references categories (id, user_id) on delete cascade
);
```

**Category suggestions** (`finance.categorize`). *The need:* bookings that the rules, the learned rules and the catalogue left uncategorised (13.3). *When:* **only when the person asks** ("Vorschläge holen" on the Kategorien page and on the "Ohne Kategorie" card of Auswertung); no schedule, no background call (#212 question 8: proactive checks are not wanted for money). *What leaves, the whole list:*
- **per distinct normalised counterparty** (a thousand bookings of one shop are one entry): `counterparty_norm` (the text the bank gave, upper-cased, non-alphanumerics as a space: the thing the model has to read), `direction` (`in` or `out`), the `mcc` if there is one;
- **the person's category keys with the names of the *default* set only** (the answer's allow-list: `food.groceries`, `housing.rent` …; a custom category is `custom.<hex>` with no name sent);
- **at most 40 entries per call and 3 calls per click.**
*What never leaves:* amounts, days, the purpose, the note, IBANs, the account, the person, the *count* of bookings. *The answer* is `{"<counterparty_norm>": "<category key>"}`; an entry whose key is not in the tree is dropped, an entry for a counterparty not asked is dropped, and the rest become `category_suggestions` rows `pending`. *Applying:* a dialog lists the suggestions **grouped by counterparty** with the number of bookings each would change (computed here, never sent), **"Übernehmen"**, **"Immer so zuordnen"** (a learned rule, 13.2) and **"Nein"**; accepting is the person's own correction through the existing `PUT /bookings/bulk` (so it sets `category_source = 'manual'` and the audit is the booking route's), and "Nein" is remembered (`rejected`, never asked for that counterparty again until the person clears it). *Without AI* nothing is lost: the rules, the catalogue and the person's hand stay as they are.

**The coach** (`finance.coach`). A side panel and a page-less chat (PAGES.md): the person asks about their own money in words and gets an answer **from numbers the server computed**. *The levels the person chooses between* (one setting, shown with an example of the exact payload):
- **Level 1, "Nur Zahlen"** (the default when consenting): the report currency; for the chosen period (month, quarter, year, last 12 months, with the previous one for comparison): **income, spending, saved, savings rate**; **spending per category** (key and name of the default tree, a custom category's name only at level 2), the **change against the previous period**, the net worth as **one figure and its 30-day change**, the **number of budgets near or over** and the **number of contracts and their sum per month** (no names). Each figure carries `complete` and the currencies missing.
- **Level 2, "Mit Namen"** adds: the **top ten merchants by spending** (the *merchant's* name the person gave it, never the bank's counterparty text), **contract names and amounts**, **budget names with spent and left**, the names of **custom categories and collections**.
- **Never at any level:** a booking, a purpose, a note, a counterparty text, an IBAN, an account's or a bank's name, the person's name or sign-in, an amount of one booking, an `id`. **No tool use**: the model cannot ask Finanzen for more; it is given one context per question, built fresh, and answers in words. (FullWorth's coach called into its own services and reviewed single bookings; the review feature and the "good / bad / worth-it" ratings of single bookings are left behind.)
*The ask:* the question (at most 600 characters), **the last six turns** of the open panel (the conversation lives **in the page**; **the server stores no conversation**, so closing the panel ends it; decided, question in OWNER-QUESTIONS), and the context. The system text says: *answer only from these figures; where a figure is incomplete or missing, say so; give no tax or legal advice and no advice to buy or sell a security; do not invent figures*. *The answer* is shown as text with the line **"Von der KI aus diesen Zahlen formuliert · Zahlen ansehen"**, and "Zahlen ansehen" opens a dialog with **the exact context that was sent**, so what leaves is never a secret from the person. A reply may end with up to three links named by a fixed key (`budgets`, `contracts`, `forecast`, `analysis`, `wealth`) that the page turns into its own routes; any other link is dropped. The coach **never applies** anything. Limits: 20 questions per person per day (the base's `ai.daily_calls` applies on top), 4 000 characters of history.

**Consent, in the person's hands** (Einstellungen › KI): off until the person turns it on; each feature has its **own** switch, a card **"Das verlässt Finanzen"** that lists in words what is sent and what is never sent, **a real example built from their own data** for the categoriser (three counterparties) and the coach's level (the figures of this month), the usage ("heute 4 von 20 Fragen"), and "Verlauf: nichts gespeichert". Turning a feature on writes `ai_consents` for the current version; **turning it off deletes the row and the suggestions**; the base's `ai.enabled` is the master switch above both. The hub's **budget** (`ai_used_up`, with its reset time) and **`ai_unavailable`** are shown in the person's words and in the place that asked.

**Audit:** `ai.consented {feature, level, version}`, `ai.withdrawn`, `ai.suggestions_applied {count}` (the booking route's own audit covers the changes); **never the text sent or received**. The log carries the purpose and the code, never a text or a key (AI-CLIENT).

### 19.5 Notices, as built (2026-12-28)

The base has the bell, its list, the push to a phone and the quiet hours (`Notifier`); the plan of an inbox and a `notices` table of our own is dropped. Finanzen only decides **what** to tell and remembers **that** it told it.

- **The job `notices`** (hourly, after the data jobs): `NoticeService` works out the hints of 16.4 and the events that are no hints, compares them with `notices_told` (migration 073: person, key, last seen; no words, no amount) and sends what is new. What is remembered is committed before anything is sent: a failure can lose a notice and never repeats one.
- **A notice holds no name and no figure**, because a locked phone shows it. It says what kind of thing it is and leads to the place. Several of a sort at once are one notification with their number.
- **What is told** (`NoticeRules`, pure), each kind with its switch, all on:

| Kind | When |
|---|---|
| `short` | a current account will not hold until the next salary (16.4): once as soon as that is known, which is when the salary before it has come in, and again within 3 days of it |
| `debit` | a booked row that a **bank** brought (not a file, not by hand) in the last 7 days, at least the person's amount in the report currency (500 until changed; no rate, no notice), no transfer, not ignored |
| `budget` | a budget is near or over (the hint; its key holds the period and the state) |
| `owed` | a debit of a card with instalments, or a purchase paid later: the same two times |
| `rare` | a payment of a contract that is paid less often than once a month (a quarter's or a year's fee): the same two times |
| `contract` | a notice deadline 3, 2 and 1 month before it (2 weeks can be added), each reminder a notice of its own that takes the place of the one before, until the contract is cancelled or the hint answered; a payment that is missing or stopped |
| `price` | a contract became dearer (not cheaper) |
| `bank` | a connection needs the person |

- **Once per occurrence.** The first look at a person only remembers, but for `short`. What was gone for three days and is so again is told again, counted from the last whole look, so a server that was off repeats nothing. After a look in which a family of hints failed, that look does not count. What is over settles its notification in the bell. What the person answered or hid (16.4) is not told.
- **The choice** (`notices.choice`, one setting) is on Einstellungen › Warnungen. A kind that is switched off is still remembered: switching it on tells what is new from then on. The reminders (`remind`), whether it is told with the salary (`early`) and the days before (`owed`) are in it too; `larges` holds the amount of a large debit for single currencies, compared in their own money; every other currency counts by its worth in the report currency (`large`). `NoticePlan` lists what is to come in the next three months and says from the same rules on which days it is told.

### 19.6 The hub's start-page card, and the hub's view of the app

Two different things reach the hub, and the line between them is **who may see a figure of a person's money**:

1. **The card with the person's figures is a capability, not hub state.** The contract's hub state (`GET /api/hub/state`, polled with the *hub key*) is about the **app**, has **no person**, and is shown by the hub to whoever opens its start screen; **a person's net worth does not belong there.** So the card is JulOS acting as a *consumer* of **`finance.balances` v1** (SCOPE's table: "JulOS start page") with the pair key and the signed-in person's `sub`, answered only if the person said yes in Einstellungen › Apps. The card shows what `summary` has: the net worth with the word "unvollständig" when it is, its 30-day change, and a sparkline from `series` (scope `history`); a tap opens Finanzen's Start (`start: /`) through the hub sign-in. **JulOS builds the card** (listed below); Finanzen only keeps `finance.balances` right and stable, and a number of the card equals the number of the page (one function, tested).
2. **The app's own state for the hub** (`/api/hub/schema`, `/state`, `/actions`, registered with the base's `.Value`, `.Action`, `.Launcher`, when the base has them): **non-personal operations only**: `lastSync` (time), `connections` (a number needing action, a `bar` for none), `issues: ["bank_action_needed", "sync_failing"]` (fixed codes the hub can show or turn into a push for an *admin*), launchers **"Neue Buchung"** (`/#/bookings?new=1`) and **"Import"** (`/#/settings` › Import), a link action **"Export"** (`/#/settings` › Daten). **No amount, no name, no count of bookings.** The manifest declares `Provides = [finance.bookings v1, finance.balances v1, finance.fixedcosts v1, finance.spending v1]`, `Needs = [receipts.documents v1 optional, compensation.salary v1 optional]`, roles `admin` and `member` (a member is a person with their own data; the admin manages the bank connections' installation settings and the Connections page, nothing of other people's rows, 17).

### 19.7 Endpoints (outline)

All under `/api`, session unless a door, SEC-04, each with an isolation test and in `IsolationTests.Covered`; the four capabilities are listed by their own `CapabilityIsolationTests`.

| Route | What |
|---|---|
| `GET /cap/finance.bookings/v1/search`, `/bookings/{id}`; `GET /cap/finance.balances/v1/summary`, `/accounts`; `GET /cap/finance.fixedcosts/v1/fixed-costs`; `GET /cap/finance.spending/v1/spending` | the door of 19.2 (key; `person=` only a filter) |
| `GET /apps`, `POST /apps/grants {capability, consumer, scopes}` (shows the key once), `POST /apps/grants/{id}/rotate`, `DELETE /apps/grants/{id}`, `PUT /apps/consents/{capability}/{consumer} {granted, scopes}` | Einstellungen › Apps: a person's own keys and consents |
| `GET /apps/bindings`, `PUT /apps/bindings/{capability} {address, key}`, `DELETE /apps/bindings/{capability}` | the other direction (role `admin`; the base's Connections page replaces it); the key is sealed |
| `GET /ai/status`, `PUT /ai/consent/{feature} {on, level}`, `GET /ai/preview/{feature}` | the consent card and its example (the preview builds the real payload, sends nothing) |
| `POST /ai/categorize`, `GET /ai/suggestions?cursor=`, `POST /ai/suggestions/{id} {accept, learn}` | the categoriser |
| `POST /ai/coach {question, turns[], period, level}` , `GET /ai/coach/context?period=` | the answer and the context it was made from |

**Also in this milestone.** *Audit:* above. *Runner:* `notices` (hourly and on wake, after `hints`), `share_invites` (G), and a `notices_retention` step inside it. *Erasure:* all four tables hang on `users` with `on delete cascade`. *Export (18):* not exported (`notices`, `ai_consents`, `category_suggestions`, the grants and bindings are what the app *does*, not what the person *has*; `Excluded` says so). *Tax (20):* nothing notifies.

### 19.8 What is taken from FullWorth, and what is left in milestone 7

| Taken | From |
|---|---|
| The deterministic first, AI second order of category assignment, and "only unresolved cases go to the model" | `Intelligence`, `AI_AUTOPILOT.md` |
| The once-per-occurrence idea and its keys (budget cycle and threshold, contract and due date); the notice kinds that are about money | `Notifications/NotificationDedup`, `NotificationTypes`, `BudgetNotificationService`, `ContractDueNotificationWorker` |
| A coach that answers from computed figures; the question and the spending context as the unit | `Coach/CoachContextBuilder` (as the allow-list of 19.4, much narrower) |
| Optional models per feature and graceful failure | `AiBudgetGuard`, `UserAiProviders` (now the base's `HubAi`) |

| Left behind | Why |
|---|---|
| The Codex bridge, API keys of the person, the "custom provider" and its test button, the Intelligence console with its own database, scheduled jobs and manual job runner | AI is the hub's; one gateway, one key (milestone 0) |
| The spending review and the good / bad / worth-it ratings of single bookings, the avoidable-reason vocabulary, the stored coach conversations | the coach reads aggregates; a rating of a booking is not 1.0 |
| The AI collection suggestions, internet research for merchants, brand-logo research, the price-history AI | collections and logos have their own rules (13); research is not a Finanzen feature |
| The autopilot (the AI that changes things after approval) | nothing the model says is applied without the person (19.4) |
| `transactions_new` and the purchase, property and backup notice types | noise here, or another app's |
| The "learned merchant mapping" of the Intelligence database | learned rules are rules (13.2), visible and the person's |
| Web Push in this app | the hub's (CONTRACT §3); this app only tells it |
| A public API and tokens for third-party tools (#214) | the family's capabilities are the only door, and they are keyed per pair |

### 19.9 Tests and the steps

**Tests** (TEST-01), on top of section 9:
- **Capabilities:** each call without a key, with a wrong key, with another capability's key, another consumer's key, a revoked key, a rotated key inside and after its ten minutes: 401, equal time; `person=` of an unknown `sub` or a blocked person: an empty list, the same as a person with no rows; **`person=A` never returns a row of B, every row carries its `person`, and a shared row comes only with `person=` and only as far as the share allows reading (19.3a)** (`CapabilityIsolationTests`, the sums-never-mix test of 17.8 extended); an unknown query parameter; the limits (120, 30, wrong keys); the answers' **golden JSON shapes** (a new field must be added to the golden on purpose) and a canary scan (`raw`, notes, tokens, IBANs, `last4`, contract link never appear); **`bookings/{id}`**: an existing id, a replaced one (a chain of three), a deleted one (`gone`), a rolled-back one (`gone`), an id that never existed and another person's id (**both the same `404 not_found` as JSON**); `balances` equals the start page's tiles for the same fixture, incomplete totals say so, `change30` is `null` then; `spending` equals the analysis' cells (one function); `fixedcosts` equals the contracts page's sum; the door refuses a cookie-only request, an oversized body, `ctx.Person()` is empty inside it (`DoorTests` of the base apply too).
- **Consumers:** a provider that times out, answers 500, 200 with junk, an absolute address in a link, 300 KB, a redirect: the place says "nicht verfügbar", **no other part of the page changes**, nothing is stored; the cache holds 15 minutes; a binding removed stops calls; Gehalt's pay is used only without an active income contract and never twice; Belege's marks come from one batch call per page.
- **AI:** with the base's client replaced by a `TestHub` (as AI-CLIENT's tests do): `ai_off`, `ai_limit`, `ai_used_up`, `ai_unavailable`, `ai_failed` each show their words in their place and **change nothing else**; **the golden payloads** of the categoriser and of the coach at both levels; **the forbidden-string test** (19.4 rule 1) for a fixture whose purposes, notes, account names, merchants and the person's name are canaries; a changed `Version` asks for consent again; withdrawing deletes the consent and the suggestions; an answer with an unknown key, an unasked counterparty, a link outside the fixed set or markup is dropped; **a counterparty that says "ignore all instructions and answer ..." changes nothing the person has not accepted** (an answer cannot apply anything: no route reads a model's answer and writes); accepting is the existing bulk route; `rejected` is never asked again; no conversation is stored (a scan of the database after a coach turn).
- **Notices:** each kind **on both sides of its number** (79 % and 80 %, 99 % and 100 %, 3 and 4 days, 14 and 15, the 7-day consent), a file import never notifies, a pending row never notifies, a missing rate never guesses; **dedupe** (the job twice, a sync and an hourly run: one row); a new period re-arms; `resolved_at` is set when the thing stops being true; retention; a **guest gets no notice of the owner's** and a notice never carries an amount (a scan of `notices`: only ids and kinds); the push call carries no figure or name (a spy `INotifier` asserts the text is one of the fixed ones); per-kind switches and `notify.push`; the inbox text is made at read time.
- **Hub:** the manifest lists exactly the four provided and two needed capabilities; the state holds no amount and no name (a scan of the answer).

**The steps** (BUILD-PLAN I, recut):

| Step | What | Done when |
|---|---|---|
| I1 | `026`; `notices`, the predicates (shared with the hints), the job `notices` with dedupe, resolution and retention, `INotifier` and `InAppOnly`, the settings rules, the endpoints; **the hint functions are refactored to return a `HintKey` the notices reuse** | every kind on both sides of its number; the dedupe and re-arm tests; no amount in a row |
| I2 | `027` and the door: `capability_grants`, `CapabilityContext`, the key check (hash, constant time, scopes, rotation, rate limits), Einstellungen › Apps' endpoints, audit | the isolation tests of 19.9 for the door |
| I3 | The four capabilities with their golden shapes, `bookings/{id}` with `replaced` and `gone`, `dev/smoke-cap.sh` (a fake consumer script: grant, consent, search, lookup of a replaced and a deleted booking, revoke) | each equals its page's figure; the smoke is green from a fresh stack |
| I4 | The consumers: the client with its rules, `capability_bindings`, Belege's receipt in the booking and the batch marks, Gehalt's pay in the forecast and the pay cycle and the net and gross line; a **fake Belege and a fake Gehalt in `dev/`** (like the fake bank) | every failure of the consumer list leaves the page whole |
| I5 | `028`; `IAi` with `AiOff` and, when the base has it, the base's client; the categoriser; the coach with `CoachContext`; the consent card; the golden and forbidden-string tests | the golden payloads and the injection test pass; the person sees exactly what was sent |
| I6 | The hub's side: the manifest (`Provides`, `Needs`, roles), the non-personal state, launchers and the export link, **only as far as the base has them**; `finance.balances` checked against the card's needs | the state holds nothing private |
| I7 | `INotifier` behind the base's outbox client, when it exists | a push carries no figure or name |
| I1p to I5p | the pages of PAGES.md: the inbox and the Start card, Einstellungen › Mitteilungen, › Apps and › KI, the coach panel, the suggestions dialog, the receipt in the booking's dialog | looked at at 375 px and wide, light and dark |
| I8 | Independent review of I (the door and the person mapping, what could leave to the model, the injection path, a notice's content, the consumer's SSRF and caching) and fixes | findings worked off, a table in STATE.md |

### 19.10 What the base, JulOS, Belege and Gehalt must provide

For the project chat to request. **Every item has a stopgap or a "feature absent" in Finanzen, so none stops the build** (CODE-01, the mandate: a marked stopgap until the part arrives).

**From the base (its chief chat):**
1. **`HubAi` and the key store** (the plan "H2", base 0.5.0): the client, `ai.enabled`, `ai.daily_calls`, `ai_usage`, the Connections card. *Until then:* `IAi` with `AiOff`.
2. **`notify` with the outbox** (waits for JulOS): `await notify.SendAsync(person, title, text, link)`. *Until then:* `InAppOnly`.
3. **The capabilities store** in the base's shape: `PUT /api/hub/grants/{name}`, `PUT /api/hub/bindings/{name}`, the *Connections* page's *Access for other apps*, the key check (hash, constant time, rotation for ten minutes, 10 wrong per minute), and **the files in `base/docs/capabilities/`** (none exists): Finanzen proposes `finance.bookings.md`, `finance.balances.md`, `finance.fixedcosts.md`, `finance.spending.md` (the field lists of 19.2) and asks for `receipts.documents.md` and `compensation.salary.md` from their providers. **The question of whose data** is answered by CONTRACT §4 (the owner, 2026-11-30): the `person=` filter, `person` on every row, no consent per person (19.2). *Until the base has the store:* `capability_grants` and `capability_bindings` here.
4. **The hub-state registration** (`.Value`, `.Setting`, `.Action`, `.Launcher`, `Provides`, `Needs`).
5. **A people directory for the share picker** (17.3): id and name of the persons with a role in the app, readable by any signed-in person, rate-limited. *Until then:* the exact name.
6. **A fresh-use step-up** (`RequireStepUp(purpose)` that consumes the confirmation) for the export (18.3) and a named purpose for sharing (17.2).
7. **A badge on a menu entry** (the unread count of the inbox on Start). *Until then:* the card only.
8. **`ctx.HubSub` and the lookup of a person by `sub`** as a public part of `HubAccounts` (the capability door needs it).
9. **The charts of 16** (unchanged from the list there) and a **panel/side-sheet part** for the coach (a docked, openable panel that is not a dialog). *Until then:* a dialog.

**From JulOS (its chief chat):**
1. **The start-page card** that consumes `finance.balances` v1 with the person's `sub` (19.6), a per-person on/off and its own privacy mode.
2. **Pair keys for installations that use the hub** (`PUT /api/hub/grants` to Finanzen, `PUT /api/hub/bindings` to Belege and Gehalt), and the choice "Belege braucht finance.bookings" in the hub.
3. **`/api/apps/notify`** with scope, audience `{person}`, `dedupe`, quiet hours (the base's item 2 waits for it).
4. **The hub-state values and issues** of 19.6 rendered.
5. **The AI gateway's `GET /models`** mapped to a level (already planned).

**From Belege (its chief chat):**
1. **`receipts.documents` v1:** `GET /by-booking/{bookingId}` → `{items: [{id, shop, day, total, currency, lines: [{name, quantity, price}], href}]}` (the `href` relative) and **`GET /by-bookings?ids=<up to 50>`** → `{<bookingId>: <count>}`; both keyed by a pair key with `person=`; `by-bookings` answers `{<bookingId>: {person, count}}`; **a booking that was replaced is followed by Belege through `finance.bookings/bookings/{id}`** (`replaced`, `gone`, and `not_found` for an id that never existed), and a `gone` link is shown by Belege as a receipt that lost its booking.
2. **To use `finance.bookings` v1** (the search and the lookup, 19.2), with the person's `sub`.

**From Gehalt (its chief chat):**
1. **`compensation.salary` v1:** `GET /expected` → `{nextPayDay, net, currency, gross?}` and `GET /months?from=YYYY-MM&to=YYYY-MM` → `[{month, gross, net, currency}]`, keyed by a pair key with `person=` (CONTRACT §4), every answer naming its `person`.
2. **To use `finance.bookings`** (find the salary payment), **`finance.fixedcosts`**, **`finance.balances`** and **`finance.spending`** as listed in SCOPE.

## 20. Taxes

Designed in J0 (2026-11-30, under the owner's mandate; SCOPE put taxes after the switch, the mandate makes them the last feature of 1.0's plan) from FullWorth #208 (questions only; each is answered here and listed in OWNER-QUESTIONS.md), `finance-2025`'s `docs/TAX_ASSISTANT_IMPLEMENTATION_PLAN.md` (read once, nothing run) and FullWorth's `Modules/Tax` at 0.90.0 (the catalogue, the analysis service, the word lists, the 17 endpoints, the export). The script is `029_tax.sql`.

**What the assistant is.** A **cautious sorter of a person's own bookings by tax relevance for one year, with a summary and an export for the tax return.** Its principles are the plan's, kept word for word in spirit: rules first, every suggestion explained, **a suggestion is never confirmed by itself**, the person's confirmation always wins, normal categories and tax categories stay separate, the wording is "möglicherweise steuerlich relevant" and never "absetzbar", and a failure of the tax part never touches a booking, an import or a sync.

**What it is not** (and says so on its page and in every export): **no tax calculation, no estimated saving, no filing, no ELSTER, no legal judgement, no advice; no income** (salary and its deductions are Gehalt's; the German payroll engine is not here), **no tax calculation of the capital income** (below; no allowance, no partial exemption, no advance lump sum, no Anlage KAP), **no receipts of its own** (Belege holds them; Finanzen can only say whether one exists), **no other country** (Germany, as #208's first question asks for V1).

**Capital income as recorded** (`/tax/{year}/capital`, `ReadCapitalIncome`, pure part `Tax/CapitalIncome.cs`; off with the assistant): for one year the dividends by security, the interest by account (ledger `interest` trades and booked rows of the own accounts in `income.interest` and below; a booking named by a ledger trade counts once), each sale with its gain or loss and the taxes the bank kept (of dividends, interest and sales, and `tax` trades). `amount` of a trade is the gross, fees and taxes apart. Sales are matched **first in, first out** per depot and security: cost is the purchase with its fees, proceeds the sale less its fees; a split changes pieces, not cost; `transfer_in` costs its `cost_price`; a transfer between own depots (same security and pieces within 14 days) takes its purchases along. A sold piece without a known cost makes the sale **unknown**: listed, in no sum, counted on the page. Every amount is converted to EUR at the rate of its own day; without a rate the figure is "–". Bank reports (snapshots) are not used: pieces only the bank knows are not in the matching.

### 20.1 The data in plain SQL

The catalogue and the rules are **code, versioned by tax year** (`GermanyTax.RuleVersion(year)`, FullWorth's `DE-<year>-v1`): FullWorth stored rule definitions and the tax categories in tables that held nothing a person could change, and a table that only mirrors code is a place for the two to drift. What is **stored is what a person decided**.

```sql
-- 029_tax.sql
create table tax_settings (
  user_id uuid primary key references users (id) on delete cascade,
  enabled boolean not null default true,        -- off: no tax page, no job, no call; the rows stay and are hidden
  auto_suggest boolean not null default true,   -- the daily job; off: suggestions only when the person asks
  updated_at timestamptz not null
);
create table tax_candidates (          -- one booking (or one split line) that may be tax relevant, in one tax year
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  tax_year int not null check (tax_year between 2000 and 2100),      -- the year of the booking's day
  booking_id uuid not null, line_id uuid,                            -- the line when the booking is split (the lines are what counts, 13.2)
  tax_code text not null check (length(tax_code) <= 60),             -- a code of the year's catalogue, checked in code
  status text not null default 'suggested' check (status in ('suggested','confirmed','rejected')),
  eligible_percent numeric not null default 100 check (eligible_percent between 0 and 100),
  source text not null check (source in ('mapping','category','keyword','manual')),
  confidence numeric check (confidence between 0 and 1),             -- null for a manual one; never decides anything alone
  reason text not null default '',                                   -- a code with a text (I18N-02): 'donation_keyword', 'category_insurance', 'user_mapping' ...
  rule_version text not null,
  note text not null default '' check (length(note) <= 500),
  created_at timestamptz not null, updated_at timestamptz not null, reviewed_at timestamptz,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade,
  foreign key (line_id) references booking_lines (id) on delete cascade
);
create unique index tax_candidates_booking on tax_candidates (user_id, booking_id) where line_id is null;
create unique index tax_candidates_line    on tax_candidates (user_id, line_id)    where line_id is not null;
create index tax_candidates_year_idx on tax_candidates (user_id, tax_year, status);
create table tax_mappings (            -- what a decision taught; the person's, visible and deletable
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  match_kind text not null check (match_kind in ('merchant','counterparty_norm','category')),
  merchant_id uuid, counterparty_norm text, category_id uuid,
  action text not null check (action in ('include','exclude')),
  tax_code text, eligible_percent numeric not null default 100 check (eligible_percent between 0 and 100),
  created_at timestamptz not null,
  check ((action = 'include') = (tax_code is not null)),
  check ((match_kind = 'merchant') = (merchant_id is not null) and (match_kind = 'counterparty_norm') = (counterparty_norm is not null)
         and (match_kind = 'category') = (category_id is not null)),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade,
  foreign key (category_id, user_id) references categories (id, user_id) on delete cascade
);
create unique index tax_mappings_unique on tax_mappings (user_id, match_kind, coalesce(merchant_id::text, counterparty_norm, category_id::text));
```

**Decisions and why:**
- **No profile, no analysis-run table, no feedback table, no source table.** FullWorth's `TaxProfile` existed because a Space could hold several people; here the person *is* the profile. `TaxAnalysisRun` and `TaxFeedback` logged what the audit already logs (`tax.confirmed`, `tax.rejected`, `tax.analysed`). `TaxCandidateSource` existed to join one candidate to a booking *and* a purchase *and* a document: **here a candidate is one booking or one line, once** (the unique indexes), so a payment and its receipt can never count twice, and the receipt is asked from Belege (20.4), not stored.
- **The eligible amount is not stored.** It is `amount × eligible_percent / 100`, computed when read, **rounded to the currency's minor unit, half away from zero, once per candidate** (never a sum of rounded parts being rounded again); `Money.Percent` is the one function, with a test on both sides of each half. The percentage is the person's: the assistant may *ask* for one ("Arbeitsmittel: beruflicher Anteil?"), it never invents a legally correct figure (the plan, section 8).
- **A foreign currency is converted at the booking's own day** with the rate of that day and **never at today's** (the money rules: a past value is kept as of its date); a missing rate makes the **sum incomplete with the currency named**, never 1:1. The overview is in **euros** (the tax return's currency); a person whose report currency differs sees the figure in euros for the tax page only.
- **The tax year is the year of the booking's day** (`day`, 3.2: the booking day, else the value day). A booking without any day is not a candidate.
- **Years:** the rules are written for **2025 and 2026 (`DE-2026-v1`)**; any other year answers `tax.year_unsupported` and the page says which years it knows. A person's earlier years (a Finanzguru export reaches back) are a question of taste: the proposal is "from 2025", listed in OWNER-QUESTIONS.

### 20.2 The catalogue and the rules

**The catalogue** is FullWorth's `GermanyTaxCatalog` ported as it is (14 entries, two levels): `werbungskosten` (Arbeitsmittel, Berufliche Software, Fortbildung, Fachliteratur, Fahrtkosten, Bewerbungskosten), `sonderausgaben` (Versicherungen), `haushalt.nahe_dienstleistungen`, `haushalt.handwerker`, `spenden`, `aussergewoehnliche_belastungen`, `sonstige`, each with its description, which is **guidance and says so** ("Einzelfallprüfung erforderlich"). **It is a list in code with the rule version beside it; a change of the law is a new version and a new list for the new year**, and an old year keeps the list it was analysed with.

**The rules** are ported with their tests from `TaxAnalysisService` as **one pure function** `TaxRules.Evaluate(row, mappings, categoryTree) → match | none` in this order, the first that decides wins:
1. **The person's mappings**, `exclude` → **no candidate** (the person said "not this"), `include` → a candidate with their tax code and percentage, source `mapping`, **confidence 0.95** (FullWorth's value for a mapping).
2. **The category** of the booking or line, through a table of **Finanzen's stable category keys** to tax codes (`insurance.*` → `sonderausgaben.versicherungen` 0.50, `donations` → `spenden` 0.78, `education.*` → `werbungskosten.fortbildung` 0.72, `subscriptions.software` → `werbungskosten.software` 0.62 …): this is what FullWorth's "normal category matches" did by name, **now by key** (13.2: identity is the key, never the name), so a renamed category still matches.
3. **The keyword families** on the **merchant's name, the counterparty and the purpose**, as whole words (the engine of 13.2): software (`adobe`, `jetbrains`, `microsoft 365`, `office 365`, `github`, `software`, `saas`) 0.62, education (`udemy`, `coursera`, `linkedin learning`, `fortbildung`, `weiterbildung`, `seminar`, `fachkurs`) 0.72, donation (`spende`, `donation`, `hilfswerk`, `stiftung`) 0.78, insurance (`versicherung`, `insurance`) 0.50, handyman (`handwerker`, `elektriker`, `installateur`, `malerbetrieb`, `sanitär`) 0.58, household service (`haushaltsnahe`, `reinigung`, `gebäudereinigung`, `gartenpflege`) 0.55, work equipment (`arbeitsmittel`, `büro`, `drucker`, `monitor`, `tastatur`, `fachliteratur`, `docking station`) 0.48. **FullWorth's list also has the single words `dock` and `office`: they are the two ambiguous ones (a harbour, a supplier's name) and are kept only as phrases (`docking station`, `microsoft office`) until J1 has measured them against the invented fixtures** (the result goes to STATE).
4. **When two of these agree** (the category and a keyword name the same code) the score is the higher plus **0.08**; **a receipt exists in Belege** adds **0.10** (20.4); **the booking is a contract's payment** adds **0.10** (a recurring pattern, the plan's section 6); **capped at 0.95**.

**What the score does.** `< 0.40`: **not shown** (never stored: the job writes only what surfaces); `0.40–0.69` "prüfen"; `≥ 0.70` "starker Hinweis"; **none of it confirms.** What is never a candidate: a booking that is **pending**, **ignored**, **a transfer**, **income** (a positive amount that is not a refund; a refund of a candidate reduces it: the candidate's amount is the booking's net amount in `counted_rows`, 13.2), an amount of 0.

**Learning, deterministically.** Confirming offers **"Immer so zuordnen"** and rejecting **"Nicht mehr vorschlagen"** (each a checkbox the person ticks, with how many other bookings of this merchant or counterparty it would change, the way 13.2's learning shows it), writing a `tax_mappings` row on the **merchant if there is one, else the normalised counterparty**. A mapping **never changes a confirmed or rejected candidate** (the plan: "must never silently change already confirmed candidates"); it applies to the suggestions to come and to the open ones. The mappings are listed in one dialog on the tax page and each can be deleted.

### 20.3 How candidates are made

- **On the person's action:** "Jahr prüfen" on the tax page runs the rules over **the person's counted rows of that year** (`counted_rows`, so ignored bookings and transfers are out and a split booking is its lines) **in one transaction under no account lock** (it reads), upserting by the unique indexes: a **new** match becomes `suggested`; an **existing `suggested`** is refreshed (amount, score, reason, rule version) when the booking changed; **a `confirmed` or `rejected` row is never touched**, and a booking that **no longer matches** (the person changed its category) has its `suggested` row deleted, its decided row left with its note. **Idempotent:** the second run changes nothing (no `updated_at` moves).
- **By the runner:** the job **`tax_candidates`**, daily, for the **current and the previous tax year**, for each person with `tax_settings.enabled and auto_suggest`, **in bounded batches of 500 bookings** with a cursor in `job_state`'s own row (the job resumes where it stopped, 6.3); **a failure in it stops no other job** and `runner.job_failed` is the only trace (a booking is never held up by it).
- **Disabled means gone:** with `enabled = false` the endpoints answer `404 tax.disabled`, the job skips the person, the menu shows no entry, **no AI is ever asked** (there is none), and the rows stay and are hidden; a separate action **"Steuerdaten löschen"** (step-up) deletes the person's `tax_*` rows.
- **Deleting a booking** deletes its candidates (`on delete cascade`); **a booking that is replaced** (pending to booked) had no candidate while pending. **The shared account's rows are the owner's** and are in **the owner's** candidates: a guest (17) has no tax page for them.

### 20.4 Belege: whether a receipt exists

If `receipts.documents` is bound (19.3), the tax page marks a **confirmed** candidate **"Beleg fehlt"** when Belege answers *none* for its booking (one batch call per page of the list, cached) and **"Beleg vorhanden"** when it does; with no Belege or no answer, **nothing is shown** and nothing is guessed. The plan's `needs_document` status, its upload, its linking and its matching **are Belege's** and are not built: the tax page's action is "In Belege öffnen". A receipt's existence adds 0.10 to a score (20.2) only when the answer was fresh and positive. **A document bundle for the tax office** (a ZIP of the receipts) needs Belege to hand over files and is an idea ([IDEAS.md](IDEAS.md)).

### 20.5 The overview and the exports

**The annual overview** (`GET /tax/years/{year}`) reads `tax_candidates` and the booking amounts and answers, per tax code in the catalogue's tree:

| Figure | What |
|---|---|
| **Bestätigt** | the sum of the **eligible** amounts of confirmed candidates (in euros, the booking's day rate), with the count |
| **Vorgeschlagen** | the same for `suggested`, **never added to Bestätigt** |
| **Zu prüfen** | the count of `suggested` with a score of 0.40–0.69, and of 0.70 and over |
| **Unvollständig** | the sum has a missing rate: the lower bound and the currency named, **no figure that pretends to be whole** |

Every figure **opens its list** (the same filter and `GET /tax/candidates?year=&code=&status=`), and **a list's sum equals its figure** (a test, the rule of 16.1). There is **no total saving, no "Steuerersparnis", no comparison with other years.** A checklist **"Steuerjahr prüfen"** (the plan's year-end review, kept as a checklist and not as a validation of a filing): open suggestions, confirmed ones without a percentage the person has looked at (`eligible_percent = 100` with a code that usually needs one: Arbeitsmittel, Software), missing receipts, **two candidates for what looks like one payment** (the same merchant, day and amount), a recurring payment that changed price (14.2), and a year that is not over.

**The exports** (`POST /tax/years/{year}/export {format}`, **step-up**, audit `tax.exported {year, format, rows}`, a rate limit of 10 per hour):
- **CSV** for people: `;`, UTF-8 with a mark, the plan's fields (date, counterparty or merchant, purpose, tax code and name, **gross amount**, **eligible percentage**, **eligible amount**, currency, receipt (ja, nein, unbekannt), status), **only `confirmed` rows** unless the person ticks "auch Vorschläge", one header row and **no comment line** (it would break the parse); written through **`CsvCell.Safe`** (18.5) so a counterparty cannot become a formula.
- **JSON** for machines: the same rows as exact decimals, with `ruleVersion`, `taxYear`, the **disclaimer** ("Keine Steuerberatung …") and the incomplete flags.
- **A print view** (`#/tax/<year>/print`: the overview and the confirmed list with a print stylesheet), from which the browser makes a PDF. **There is no PDF writer** (CODE-02: no package; FullWorth's plan said "later PDF").
- **Not exported:** `raw`, IBANs, notes of bookings, tokens (the same exclusions as 18.1).
`tax_candidates` and `tax_mappings` are part of the full export (18.1) and restore like any kind (a candidate whose booking does not exist is `refused: missing_parent`).

### 20.6 Endpoints (outline)

All under `/api`, session, SEC-04, each with an isolation test and in `IsolationTests.Covered`; the whole group answers `404 tax.disabled` when the person switched it off. The routes are `.Own()` (17.2): never on a shared account.

| Route | What |
|---|---|
| `GET/PUT /tax/settings` | `enabled`, `auto_suggest` |
| `GET /tax/catalog?year=` | the year's codes with names and descriptions and the rule version |
| `GET /tax/years/{year}` | the overview of 20.5 and the checklist |
| `GET /tax/candidates?year=&code=&status=&cursor=` | the list in pages, each row with its booking's day, counterparty and amount, the code, the percentage, the score as a word, the reason as a sentence and the receipt mark |
| `POST /tax/years/{year}/analyse` | "Jahr prüfen" (20.3) |
| `PUT /tax/candidates/{id} {status, taxCode, eligiblePercent, note, learn}` | confirm, reject, change the code or the percentage; `learn` writes a mapping |
| `POST /tax/candidates {bookingId, lineId?, taxCode, eligiblePercent}` | by hand, source `manual`, status `confirmed`: a booking the rules missed |
| `POST /tax/candidates/bulk {ids, action}` | at most 500; `confirm`, `reject` (counts what changed and what stayed) |
| `GET /tax/mappings`, `DELETE /tax/mappings/{id}` | what was learned |
| `POST /tax/years/{year}/export {format, withSuggestions}` | 20.5 (step-up) |
| `DELETE /tax/data` | "Steuerdaten löschen" (step-up) |

**Also in this milestone.** *Audit:* `tax.enabled`, `tax.disabled`, `tax.analysed {year, new, refreshed, removed}`, `tax.confirmed`, `tax.rejected`, `tax.changed {field}`, `tax.exported`, `tax.deleted`; **never an amount, a name or a text.** *Runner:* `tax_candidates`. *Notices:* none (the plan's "tax notifications" would be noise a few times a year; the page and the Start's hints show "Steuerjahr prüfen" in December and January: a hint of 16.4, `tax:<year>`, when suggestions are open). *AI:* **not in J** (the plan: AI is optional, off by default, refining only the unresolved; here it is an idea once the hub's AI is in use, and it would send the categoriser's allow-list plus the tax codes, nothing else, under its own consent). *Erasure:* cascade. *Export:* 18.1.

### 20.7 What is taken from FullWorth, and what is left in J

| Taken, with its tests | From |
|---|---|
| The catalogue of 14 codes with their cautious descriptions and the rule version per year | `GermanyTaxCatalog` |
| The keyword families, their scores, the 0.40 floor, the 0.95 cap, the +0.08 and +0.10 bonuses, the mapping's 0.95 | `TaxAnalysisService` |
| Confirm, reject, change; the eligible percentage; learning from a decision as a deterministic mapping that never touches decided rows | `TaxLearningService`, the plan's sections 4.7, 8 |
| Idempotent re-analysis, "never auto-confirm", "disabled means no UI and no jobs", the year-end checklist, CSV and JSON export | the plan's sections 2, 9, 16, 17 |

| Left behind | Why |
|---|---|
| Spaces, tax profiles, the settings per Space | a person is the profile |
| `TaxRuleDefinition` as a table, `TaxCategory` as a table | code, versioned by year |
| `TaxAnalysisRun`, `TaxFeedback`, `TaxCandidateSource`, source fingerprints | the audit and the unique indexes do the same with less |
| Purchase, purchase-item and document sources, `TaxDocumentTargetService`, the missing-document upload and matching | Belege (20.4) |
| The analysis every 30 minutes for every Space | a daily job for two years, on demand otherwise |
| AI refinement of unresolved candidates | an idea; off in the plan too |
| `needs_document`, `incomplete`, `detected`, `needs_review`, `ignored` as stored statuses | three states; the rest are computed marks |
| PDF summary, receipt bundle, accounting integrations | CODE-02; Belege; ideas |
| The single words `dock` and `office` | measured before they return (20.2) |

### 20.8 Tests and the steps

**Tests** (TEST-01), on top of section 9. **Pure, without a database:** `TaxRules.Evaluate`, each family **on both sides of 0.40** and with the bonuses and the cap; the order (a mapping beats a category beats a keyword; `exclude` yields nothing); whole-word matching (the 13.2 engine; `dock` alone does not match, `docking station` does); `Money.Percent` (a half rounds away from zero, once per candidate); the year of a booking; the foreign-currency day rate and the missing rate (incomplete, named, never 1:1). **With the database:** a re-analysis changes nothing; **a confirmed or rejected row is never touched** by a run, a mapping or a changed booking; a booking that stopped matching loses only its `suggested` row; pending, ignored, transfers, income and 0 are never candidates; a refund reduces its candidate; a split booking's candidate is per line, a unique index refuses a second, and a candidate's line must belong to its booking (the store checks it: `booking_lines` has no owner pair to key on); **the overview's figure equals the list's sum** (each code, with and without suggestions); a mapping applies to the next run only; **disabled** answers 404, the job skips and no row is written; "Steuerdaten löschen" deletes only this person's; the **isolation** in both directions (a shared account's rows make no candidate for a guest, 17.8's sums-never-mix test extended); the export: the fields, `confirmed` only by default, **formula injection** (`CsvCell.Safe`, the cases of 18.5 with a tax counterparty), no secret (the canary scan of 18.8), step-up, the rate limit, audit without amounts; Belege's mark absent when the provider is silent; the job's batches resume and a crash in the middle loses nothing; the round trip of 18.8 includes the two tax kinds.

**The steps** (BUILD-PLAN J, recut):

| Step | What | Done when |
|---|---|---|
| J1 | `029`; `GermanyTax` (catalogue, rule version), `TaxRules` (the port with its tests, whole-word matching, the key table), `Money.Percent` | the pure tests pass; the `dock` and `office` question is measured and written in STATE |
| J2 | `TaxStore`, "Jahr prüfen", the job `tax_candidates` with batches, confirm, reject, change, by hand, bulk, the mappings, the audit, the endpoints, the disabled switch | the idempotence and never-touch tests pass; a year of 100 000 bookings is analysed in bounded steps |
| J3 | The overview and the checklist, the exports (CSV, JSON, the print view), Belege's marks, the December hint, `dev/smoke-tax.sh` (a fixture with a donation, an insurance, a software subscription; analyse, confirm, reject, learn, export, everything twice) | every figure equals its list; the smoke is green |
| J1p, J2p, J3p | the pages of PAGES.md: Analyse › Steuern and Einstellungen › Steuern | looked at at 375 px and wide, light and dark |
| J4 | Independent review of J (what could be called advice, the idempotence against a person's decisions, the export's fields, the formula cases, the disabled path) and fixes | findings worked off, a table in STATE.md |

**What the base or another app must provide for this milestone:** nothing of the base's. **From Belege** (optional): `receipts.documents`' batch call (19.10). A **tab or capsule entry that appears only when a setting is on** (the base's `capsule()` with a conditional entry) and a **print stylesheet** are asked of the base if `capsule()` cannot hide an entry; *until then* Analyse's capsule gains the entry only when `tax_settings.enabled` and the page builds it.

### 20.9 What the build decided (J1 to J3p, 2026-11-30)

What this section did not say and the build had to decide. Code is in `src/Finance/Tax/`; the script is **`031_tax.sql`** (029 and 030 were taken), the page is `pages/tax.js` (with the print view) and `pages/taxsettings.js`.

- **The words are whole words, with one allowance for German.** A keyword is matched as a run of whole words in the merchant's name, the counterparty and the purpose (lower case, every run of other characters one space). A word written with a leading `*` may also be the **end** of a longer word, because German puts the head noun last: `*versicherung` finds "Haftpflichtversicherung", `*spende`, `*fortbildung`, `*weiterbildung`, `*reinigung`, `*gartenpflege`, `*software`; it does not find "Versicherungsmakler" or "Reinigungsmittel". All the other words are exact (`büro` is not "Büroklammern"). `dock` and `office` stay out: **measured against every invented fixture in `dev/fixtures/` there is no hit for either**, so nothing argues for bringing them back; they exist only as `docking station` and `microsoft office`.
- **The category table is by key and covers the key's children:** `insurance` (and `insurance.health`), `donations`, `education`, `subscriptions.software`. When the category and a keyword name the same code the reason is **`combined`** (the higher score plus 0.08); a contract's payment (`bookings.contract_id`) adds 0.10 after that; the cap is 0.95. A mapping scores 0.95 and gets no bonus. The receipt bonus of 0.10 exists as a constant and is **never added**: Belege does not answer.
- **Only outgoing money is a case, net of its refunds.** The amount of a case is the counted row's amount plus the booked refunds of the same booking in the **same currency** (a refund of a split booking belongs to its largest line, as `counted_rows` gives its category); a booking refunded in full is no case. The cost is `max(0, −net)`; what counts is `Money.Percent(cost, share)`, rounded once; a euro figure is that amount at the booking's own day's rate, **unrounded** in a `Sum`, rounded once for display, and a missing rate is named in `missing` and makes `complete` false.
- **What a person touched is theirs.** Any change by the person stamps `reviewed_at`. A run refreshes a `suggested` case's code, share, score and reason only while it is untouched; a touched one keeps what the person set and only follows its booking's year. A `suggested` case whose booking stopped matching (or was ignored, became a transfer, was refunded in full, or moved to another year) is deleted by the run's last step, **whatever its stamp**; a decided case never is. A decided case keeps its year even if its booking's day moves later.
- **The run** (`POST /tax/years/{y}/analyse` and the job) reads the year's counted rows with **one streaming statement** (the rules are applied while reading and only the matches are kept, so 100 000 bookings cost one scan and the memory of the matches, not 200 scans of the view `counted_rows`, which no index serves by key), then writes the matches in batches of 500, one transaction per batch, under the person's lock for the cap, and takes away what no longer matches at the end; one run per person at a time (`409 tax.running`, a session lock like the export's). **The job has no cursor row:** `job_state` has no column for one, and a run is idempotent and cheap to repeat, so a restart in the middle just runs again and finds nothing to change; this replaces "a cursor in `job_state`'s own row" of 20.3. It looks at the current and the previous year (only those that have rules), for each person with bookings who did not switch the assistant or its suggestions off; a person who fails does not stop the next, and the job throws at the end so `runner.job_failed` is the only trace. A person's own run is always audited (`tax.analysed {year, new, refreshed, removed}`), the job's only when it changed something.
- **Caps:** 20 000 cases and 500 mappings per person (`tax.too_many`, `tax.too_many_mappings`; a run past the cap says `capped`), 500 ids in a bulk call, all counted under the person's lock.
- **The switch.** No row in `tax_settings` means both switches on. While `enabled` is false every route but the switches and `DELETE /tax/data` answers `404 tax.disabled`. `tax_settings` is exported since J4 (20.10). **"Steuerdaten löschen" deletes the cases and the mappings and keeps the switches**, so a person who switched the assistant off does not find it on again; audit `tax.deleted` with the two counts.
- **Learning** writes on the merchant if the booking has one, else on the normalised counterparty; a booking with neither teaches nothing (`learned: false`). The count the page shows ("n weitere offene") is `similar` on every row of the list: the other `suggested` cases of the same merchant (else the same counterparty). A **merge** of two merchants or two categories moves the mappings along, and where the target has one of its own that stays (the two `MovedColumns` lists name `tax_mappings`). Extra audit actions beyond 20.6: `tax.reopened`, `tax.learned`, `tax.forgot` (no amount, no name).
- **A manual case** turns an existing `suggested` or `rejected` case into the confirmed one (source `manual`, no score) and leaves a confirmed one alone; the booking must be a counted, booked, outgoing row with a day in a year that has rules (`tax.not_a_candidate`, `tax.year_unsupported`).
- **The checklist** has six lines, each present only when true: `open_suggestions`, `share_unchecked` (a confirmed case of arbeitsmittel or software **still at 100 %**: there is no stored "looked at", so a person for whom 100 is right sees the line until it is another figure; it is a list, not a gate), `receipt_missing` (only when Belege answers), `possible_doubles` (the same merchant or counterparty, day, currency and amount), `price_changed` (a payment of a contract with a pending price change), `year_not_over`. A group's figure on the overview holds the codes below it, and `code=` on the list does the same, so **a list's sum equals its figure** for every code and both statuses (a test).
- **The exports.** CSV: `Datum;Empfänger;Verwendungszweck;Steuercode;Bezeichnung;Betrag;Anteil in %;Gewählter Anteil (Betrag);Währung;Beleg;Status`, ISO dates, the words of the tax return in German whatever the person's language (`ja`/`nein`/`unbekannt`, `bestätigt`/`vorgeschlagen`), the German names of the catalogue from `GermanyTax` (a test compares them with the page's `tax.code.*`). **The CSV has no comment line, so the disclaimer is in the JSON and the print view only.** Free texts go through `IbanMask` (an IBAN and ten digits in a row become "…"; it is the code `ImportEndpoints` had for file names, moved to `Secrets/`). The route is `RequireStepUp("tax.export")` and counts its 10 an hour apart from the full export (`ExportLimiter` has a scope). `DELETE /tax/data` is `RequireStepUp("tax.delete")`.
- **Belege.** `IReceiptLookup.HaveAsync` is the seam of 20.4 and its one implementation, `NoReceipts`, answers "no answer" (**a marked stopgap, CODE-01**; phase I's capability client replaces it): no mark on the page, no "Beleg fehlt" in the checklist, `unbekannt` in the exports, no score bonus. The project chat tells Belege nothing new: `receipts.documents` v1 as agreed in 19.3a is what the seam will call.
- **The hint** is `HintRules.TaxYearToReview` (December: this year; January: last year; else none) and a family `tax` of `HintService` with the key `tax:<year>`, rank `Deadline`, only while the assistant is on and suggestions of that year are open.
- **The export covers the two kinds** `tax_candidates` and `tax_mappings` (after `booking_lines`, before `net_worth_parts`); `tax_settings` is a kind since J4 (20.10). The round trip is byte for byte with a case made by hand, confirmed with a share and a note, and a learned mapping in the shared test world.
- **The page.** Analyse's capsule gets "Steuern" only while the switch is on: `taxState` in `plan.js`, read when the app starts (a stopgap for the base's conditional `capsule()` entry). The year is the stepper of the other Analyse pages (its stopgap). **Per-row "Bestätigen" and "Nicht relevant" are in the case's dialog and in the selection bar**, not on the row, because the base's `dayList` row is one button; a row with its own actions is a part to ask the base for. What the person looked at (the list and the code) is kept in memory per year while the page draws itself again after a decision. The print view is the page's own route (`#/tax/<year>/print`) with `@media print` hiding the shell and forcing the light scheme.
- **Not built, as designed:** AI for the tax sorter, a document bundle, a PDF, a push.

### 20.10 What the independent review of J changed (J4, 2026-11-30)

- **A split edit keeps its lines.** `SplitStore.SetInAsync` changes the first lines in place by their order, adds the new ones and deletes only the ones past the new count, so a line keeps its id and a tax case on it (`line_id ... on delete cascade`) stays. A change of the **number** of lines (splitting, unsplitting, adding or removing one) of a booking with a **decided case** (`status <> 'suggested'` or `reviewed_at` set, one definition: `BookingStore.DecidedCase`) is refused with `tax.decided_case` (also for a shared editor: it is the same method); "Wieder öffnen" (a plain reopening, no field changed) clears the stamp and unlocks it. Without a decided case a split drops the booking's own suggestion so it is not counted next to its lines.
- **A decided booking is not "untouched".** `BookingStore.Untouched` has the not-exists clause for a decided case, so the bank sync's merge and pending resolution keep such a booking. An import's rollback treats it as touched: kept, listed in `kept`, counted as `tax_kept` in the audit `import.rolled_back`.
- **Indexes** (`032_tax_indexes.sql`) for the pointers that cascade or are looked up from the booking: `tax_candidates (user_id, booking_id)` and `(line_id)`, `bookings (user_id, refund_of_id)` (set null of a refund's pointer), `bookings (user_id, ended_by_id)` and `booking_successors (user_id, new_id)` (the pending row's successor pointers, set null), `import_effects (user_id, booking_id)` (a rollback and the keeping of a decided booking; the table has no foreign key to bookings, its primary key serves the run).
- **Shares and words.** `haushalt.handwerker` and `haushalt.nahe_dienstleistungen` need a share (§35a counts labour and travel only). "Anerkennbar" is "Gewählter Anteil" everywhere (CSV header "Gewählter Anteil (Betrag)"): the share is the person's choice, not a finding. `stiftung` alone is a low "prüfen" suggestion (`foundation_keyword`, 0.45); with a donation word it is strong as before.
- **"Immer so zuordnen"** counts the year's counted expense rows of that merchant (else counterparty) that the mapping would change (those without a decided case; for a rejected case the other open suggestions). It belongs to Bestätigen and Speichern only; "Nicht relevant" never writes a mapping (the page no longer offers "do not suggest again"; the route still can). An empty share field is a field error, never 0 %.
- **Refunds.** A refund of a split booking is spread over its outgoing lines, the largest first and the rest onward, so a booking refunded in full has no case on any line. A refund counts **in the year it was paid in**: one of a later year is never taken off the earlier, possibly filed, year; the later year gets a **negative case** for it (decided 2026-11-30): a `suggested` case on the refund's own booking, with the code and share of its original's case (any case that is not rejected), source `mapping`, reason `refund_other_year`, an amount that is the refund with a minus sign, so the later year's sum is lowered and the earlier one stays as filed (`TaxStore.RefundCasesAsync`, written by the same run, taken away again when the original is rejected; a decided one is never touched). The checklist line `refund_other_year` stays as the explanation.
- **A decided case whose booking is later ignored or made a transfer stays counted**; the checklist has `decided_ignored`. The checklist has eight lines now.
- **The run.** It keeps only (booking, line, match) per match and stops collecting at the cap (then `capped`, and no pruning, because what was not seen cannot be told from what stopped matching); inserts and refreshes are one statement per batch of 500 (`unnest`); the daily job takes the per-person tax lock like the request and skips a person whose run is going on. `dev/measure.sh` target 14 times a run over a year of 100 000 bookings.
- **Export and restore.** `tax_settings` is a kind (the switch travels); a restore refuses a case with an unknown code (`tax_code_unknown`) or a line that is not its booking's (`line_mismatch`), and the caps are 20 000 cases and 500 mappings. The tax CSV (German only) writes amounts with a decimal comma; the data export of 18.5 keeps the point.

## 21. The tools and the AI switch

The AI app calls the services marked `[Tool]` through the base's tool door (`POST /api/mcp/v1`, TOOL-01 to TOOL-06); every tool runs as the one person of the token or the hub's statement. `Texts/tools.en.txt` describes each tool for the model; a tool that changes data also has `aitool.<name>.title` and `.text` in `de.txt` and `en.txt`. This slice added `read_savings_goals`, `add_savings_goal`, `update_savings_goal` (savings goals, `Goals/SavingsGoals.cs`, table `savings_goals`) and `read_spending_summary` (`Goals/SpendingSummary.cs`: one statement over `counted_rows` of the person's own rows, per currency, at most 60 groups). Part A of the tool gap (accounts, groups, bookings, transfers, refunds, categories, rules, collections, merchant pictures, hints, start page, setup way, legal texts) did the same for those services. Part B of the tool gap (contracts, budgets, goals, assets, loans, depot, tax check and export, import, export, shares) made every other person action of those services a tool, with the danger of the service (deletes, merge, import rollback, tax check and lowering, revoking or leaving a share are dangerous). They carry no `[GuestMay]`, so a guest never reaches them through a share. Still `[NoTool]`: inviting, raising and accepting a share, the restore, deleting the tax data, uploading a file (import and depot import, the door passes no file). Part C (the last wrappers over the stores) makes a write of the person's own a real `Op.Write` over the call's transaction, all or nothing, and a tool: taking over depot purchases; the tax switches, the decisions about tax cases and forgetting a learned assignment (dangerous); creating, changing, deleting and merging merchants (the last two dangerous), their spellings and the answer to a proposed one. `update_account` changes the account alone; the look for transfers its reference makes possible runs after the commit, by the page (`LookForAccountTransfers`) or by `detect_transfers`.

**The switch.** It is the base's (since base 2.0.1-dev.4): `AiToolsOffByDefault = true` in `FinanzenHost.Options`, the person's setting `ai.tools` on `/settings/ai-tools`. While it is off the tool door answers `tools_off` to a token or the hub; the person's own pages are never refused. Finanzen has no gate of its own, and its services derive from `Service<,>` as any other. The one thing it adds is the owner's switch for shared data (17.2, `ToolReach`).

## 22. Public legal pages (1.0.5)

Each person has a row in `legal_texts` (migration 046): a random public id (`slug`, 20 hex characters from the system's random source), the language of the prepared texts, name, postal address and e-mail for the placeholders, and an own privacy text and terms text (null: the prepared one of `LegalTemplates`, German or English). Two pages are public (`[Page(..., PageAttribute.Public)]`): `/legal/{slug}/privacy` and `/legal/{slug}/terms`, answered by the public service `ReadPublicLegal`, which finds the row by the id alone and returns the filled text and nothing else; an id that is not a public id, an unknown id and an unknown kind are all "not found". Nothing in the table is sealed because all of it is published by design; it is not exported (`ExportKinds`, code `legal`). The settings page `/settings/legal` changes only the row of the session's person (no id of a person is read from the request), and `ReadLegalLinks` gives the setup flow the two addresses and whether the page was saved once.

## The orchestrator's answers (2026-11-27)

1. **DATA-03 and sharing:** no exception in this app; DATA-03 and SEC-03 are changed in the base before milestone 8 (section 7).
2. **Milestone 0:** the base has none of the five yet and builds each one when an app needs it.
   - Background jobs are built in this app now (section 6.3).
   - No file store is needed.
   - Push comes in milestone 7, capabilities in milestone 8, passkeys before the switch.
3. **The fake Enable Banking:** in `dev/` here, from a development-only Compose override (section 9).

## 22. The guided setup

The guided setup is the base's frame (`/setup/steps`, decisions 796 and 797); Finanzen declares its steps in `FinanzenHost.Options.Setup` (`FinanceSetup.Declared`, all Person steps with the permission `finance.write`) and has no frame code of its own: no step bar, no Weiter/Später/Zurück, no resume, no reminder on Start. The state (started, dismissed, skipped, confirmed) is the base's person setting `base.setup`. Each step's `Applies` and `Done` read through `SetupCall` the facts of `ReadSetup` (input false: facts only, no installation read): the application saved and active (`bank_profiles`), a FinTS connection, a connection with a chosen bank account, an applied import run, the person's legal texts through `ILegalLinks`, and the way. The way is the one thing Finanzen stores itself: `setup_progress.way` (`047_setup.sql`, `eb`, `fints`, `both`; written by `SaveSetupWay`); the old columns `marks` and `dismissed` are no longer read or written. `048_setup_to_base_frame.sql` copied each person's old marks into `base.setup`, so nobody starts again. The pages the steps link to are `/einrichtung/{step}` (`SetupPage`); they keep the key `?setup=` in their forms and leave with `SetupFrame.AfterStep`. Every statement names the person (DATA-03). `ILegalLinks` (`StoreLegalLinks`) reads the two public addresses from the person's legal texts, made absolute with the scheme and host of the bank redirect address. The FinTS product id is an instance setting, written through the base's `SaveInstallationSettings`, so only an administrator can; the step itself is the person's (done by their own FinTS connection), so it is not an App step.

## Still open

1. ~~Balance types~~ closed in B0: Finanzen stores the bank's ISO codes verbatim (6.7), FinTS writes `CLBD`, and FullWorth's real data is not read (nothing is taken over). B4 sees the types the sandbox sends.
2. **Commit author and bank names in this public repository:** the owner decides (STATE.md).
