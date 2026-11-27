# Architecture

Status: **draft, written 2026-11-27, not yet read by the orchestrator.** Nothing in here is built. The repository becomes public (MIT), so everything here is written as if anyone reads it. The input is [SCOPE.md](SCOPE.md) and [INVENTORY.md](INVENTORY.md); a reference like *(inv. data 2.3)* points to the inventory section a decision comes from.

## 0. In one page

- **One owner per row.** Every table that holds money data has a `user_id`: the person it belongs to. Sharing (milestone 8) adds one table, `account_shares`, and one way of reading through it (section 7). Everything else stays plain DATA-03.
- **One way in.** Files, Enable Banking and FinTS all produce *candidates*. One ingest step turns candidates into bookings and balances: it recognises each booking by its key, compares, shows a dry run when a person started it, and writes in one transaction (section 3). FullWorth had four import flows and three ways to connect a bank (inv. pages 5); Finanzen has one of each.
- **Money is a pair.** An amount is `numeric(20,2)`, or `numeric(24,10)` for quantities and prices, always with its currency code beside it. A conversion is computed when it is read, with the rate of the day, and says when it could not convert (section 2). Nothing is ever stored converted.
- **Balances are measured, not kept up to date.** A balance is an append-only snapshot with its source, type and date. The current balance is chosen by one rule in one place (section 4).
- **Owner fields beat synced fields.** A sync never changes what a person set: the name, hidden, counted in the net worth, the category, the note, a link (inv. data 3.3).
- **No data from FullWorth.** Finanzen starts empty (SCOPE). FullWorth is a **reference for rules and quirks**, not a source of data. Code that holds a hard-won rule (the number parser, the pending pairing, the transfer detection, the contract cycle, the repayment plan, the MT940 reader, FinTS) is ported deliberately, with its tests, not rewritten from memory.
- **Background work** (bank sync, rates, notices) needs the base's background jobs (milestone 0). Until they exist, milestone 1 needs none: everything there is started by a person.

## 1. The data in plain SQL

The people come from the base (`users`). The names are English and final; FullWorth's double vocabulary (`Finance*` against `FullWorth*`, inv. data P3) is not repeated. Ids are UUID version 7 (`Ids.New()`), and time comes from `TimeProvider` (CODE-05). A *day* is a `date`, and a moment is a `timestamptz`.

### 1.1 Milestone 1

```sql
-- 002_accounts.sql
create table account_groups (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, sort int not null default 0, is_default boolean not null default false
);
create unique index account_groups_one_default on account_groups (user_id) where is_default;

create table accounts (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  group_id      uuid references account_groups (id) on delete set null,
  kind          text not null check (kind in ('current','savings','credit_card','wallet','cash','depot','loan','other')),
  name          text not null,                 -- the person's name for it; a sync never changes it
  institution   text not null default '',
  currency      char(3) not null,              -- declared currency; balances carry their own (P0-2)
  iban_token    bytea,                         -- keyed hash of the IBAN (lookup), never the IBAN itself (inv. data 2.11)
  iban_last4    text,
  source        text not null check (source in ('manual','file','enable_banking','fints')),
  is_active     boolean not null default true, -- owner field
  in_net_worth  boolean not null default true, -- owner field
  counts_as_id  uuid references accounts (id), -- "this is the same money as": counting only, moves nothing (O-4/O-5)
  created_at timestamptz not null, updated_at timestamptz not null
);
create index accounts_user_idx on accounts (user_id);

-- 003_balances.sql: append-only; the current balance is chosen, not stored
create table balances (
  id uuid primary key, user_id uuid not null, account_id uuid not null references accounts (id) on delete cascade,
  amount numeric(20,2) not null, currency char(3) not null,
  type   text not null,          -- ISO 20022 codes as the bank sends them: CLBD, ITBD, CLAV, ITAV, XPCD, … (section 4)
  source text not null check (source in ('manual','file','enable_banking','fints')),
  as_of  date not null,          -- the day the figure is true for; a future day is refused
  note   text not null default '',
  captured_at timestamptz not null
);
create index balances_account_idx on balances (account_id, currency, as_of desc, captured_at desc);

-- 004_bookings.sql
create table bookings (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  account_id    uuid not null references accounts (id) on delete cascade,
  key           text not null,     -- identity: er:… fp:… fints:… finanzguru:… file:… manual:… (section 3.2)
  status        text not null check (status in ('booked','pending')),
  booking_day   date,              -- may be missing; never replaced by the time of the sync (O-1)
  value_day     date,
  amount        numeric(20,2) not null,  -- signed, in the original currency; never overwritten by a conversion
  currency      char(3) not null,
  counterparty  text not null default '',
  counterparty_norm text not null default '', -- upper case, non-alphanumerics as one space (inv. data 2.6)
  counter_iban_token bytea,
  purpose       text not null default '',
  mcc           text,
  note          text not null default '',      -- owner field
  is_ignored    boolean not null default false, -- owner field
  transfer_id   uuid,                          -- the two legs of a transfer between own accounts share it
  refund_of_id  uuid references bookings (id) on delete set null,
  raw           bytea,                         -- the provider's row, encrypted (SecretBox); for later repair, never shown
  first_seen_at timestamptz not null,
  updated_at    timestamptz not null,
  day           date generated always as (coalesce(booking_day, value_day)) stored,
  unique (account_id, key)
);
create index bookings_timeline_idx on bookings (user_id, day desc nulls last, id desc);

-- split lines: when a booking has lines, reports read only the lines, never the booking and its lines (inv. data 2.4)
create table booking_lines (
  id uuid primary key, user_id uuid not null, booking_id uuid not null references bookings (id) on delete cascade,
  amount numeric(20,2) not null, note text not null default '', sort int not null default 0
);

-- 005_imports.sql: every run is kept; what it made can be taken back
create table import_runs (
  id uuid primary key, user_id uuid not null, account_id uuid references accounts (id) on delete set null,
  format text not null check (format in ('csv','xlsx','mt940','camt','pdf','finanzguru')),
  file_name text not null, file_sha256 bytea not null,
  state text not null check (state in ('previewed','applied','rolled_back','failed')),
  counts jsonb not null,         -- new, enriched, same, probably_same, refused (with reasons)
  created_at timestamptz not null, applied_at timestamptz
);
create table import_effects (    -- what a run created or changed: the rollback reads this, nothing else
  run_id uuid not null references import_runs (id) on delete cascade, user_id uuid not null,
  booking_id uuid not null, effect text not null check (effect in ('created','enriched')), before jsonb,
  primary key (run_id, booking_id)
);
create table import_sources (    -- "this account in the file is that account here", remembered per person
  user_id uuid not null, format text not null, source_key text not null, account_id uuid not null references accounts (id) on delete cascade,
  primary key (user_id, format, source_key)
);

-- 006_fx.sql: one table for everybody (rates are public facts; DATA-03 is about rows of a person)
create table fx_rates (day date not null, currency char(3) not null, per_eur numeric(24,10) not null, primary key (day, currency));
```

Categories, rules, merchants and collections (milestone 3), contracts and budgets (4), assets, depot and loans (5), notices (7) and shares (8) each get their scripts in their milestone, designed in this file before they are built. Their shapes follow the inventory (inv. data 1.4–1.6). One thing is fixed already: **a depot position is derived from a ledger of trades and never stored**. A FinTS depot report becomes a *position snapshot* of its own, in a table of its own, instead of FullWorth's `fints_snapshot` trades with a rest rule (inv. data, open question 3).

## 2. Money in code

| Piece | What | Taken from |
|---|---|---|
| `Money(decimal Amount, string Currency)` | the pair; adding two of different currencies does not compile into a sum, it fails | new |
| `ImportNumber.Parse(text, ThreeDigitTail)` | separators decide, never a culture. Both present: the last one is the decimal mark. One repeated: grouping. One with exactly three digits after it: the caller decides (money = grouping, price and quantity = decimal). A trailing minus is a debit. Malformed text fails and names the text | FullWorth `Validation/ImportNumber.cs`, with its tests |
| `ImportDate.Parse(text)` | `dd.MM.yyyy`, `yyyy-MM-dd`, `dd.MM.yy`, invariant; the Finanzguru reader uses it too (in FullWorth it still used a culture, inv. bank 6) | FullWorth `ImportDate` |
| `Fx.Convert(money, toCurrency, day)` | `Converted(amount, rate, fixingDay)` or `Missing(currency)`. Cross rates through EUR give the **older** fixing day. Up to 14 days back; older than 4 days counts as *stale* | FullWorth `FxSnapshot` (inv. data 2.1) |
| `Sum` | a total of converted parts carries `Complete` or `Incomplete(missing currencies)`. A day that cannot be converted is **unknown**, never a smaller total (P1-12) | new, after P2 "subtotals" |

**Each money rule of SCOPE.md has a test**, and so does every rule of inv. data 3.2 that milestone 1 touches: P0-1, P0-2, P0-4, P1-6, P1-8, P1-11, O-1, O-2, the P2 balance and currency items. The tests are named after the rule, for example `A_missing_rate_marks_the_total_incomplete_and_never_counts_as_zero`.

## 3. How a booking comes in

### 3.1 One path for every source

```
source (file reader | Enable Banking | FinTS)
   -> candidates: account reference, key material, day(s), Money, counterparty, purpose, status, raw
   -> Ingest.Plan(person, candidates)      pure: compares with what is stored, nothing written
        new | same | enriches | probably same (shown unselected) | refused (reason code)
   -> a person started it?  show the plan (dry run), wait for "apply"
   -> Ingest.Apply(plan)                   one transaction: bookings, lines, balances, import_effects
```

- **A file import is always a dry run first**, and it can be repeated: a second run of the same file changes nothing (`same`), and a newer file only adds.
- **A bank sync applies without asking**, because nothing a person set can be lost: owner fields are never in the `update` (section 0).
- **A rollback** reads `import_effects`. It deletes what the run created and puts back what it enriched, unless a person changed that booking since; then it is kept and named.

### 3.2 Identity: the key

| Source | Key | Note |
|---|---|---|
| Enable Banking with `entry_reference` | `er:<entry_reference>` | the bank's `transaction_id` is never an identity (inv. data 3.3) |
| Enable Banking without | `fp:<sha256(account, status, booking day, value day, amount, currency, counterparty, purpose)>` | re-keyed to `er:` when the reference appears later |
| FinTS (MT940) | `fints:<sha256 of the exact material>` | the material is fixed once and pinned by a test: in FullWorth a changed newline made history double (inv. bank 5) |
| Finanzguru | `finanzguru:<Buchungs-ID>` | |
| Other files | `file:<sha256(account, day, amount, currency, counterparty, purpose, n)>` | `n` counts identical rows in the same file: two real equal payments on one day are two bookings |
| By hand | `manual:<id>` | only on manual accounts |

**The same payment from two sources.** A Finanzguru export read onto an account that a bank also fills is matched by its meaning: the same day, amount, currency and counterparty. It *enriches* the bank's booking (category, transfer, split) and does not add a second one (inv. data 2.7).

**Pending and booked.** A pending row is resolved two ways (O-2, inv. data 2.3):
1. On a *complete* sync, pending rows the bank no longer reports disappear. Rows with something a person added are kept and marked.
2. When a bank keeps reporting a pending row after it booked, the pair is matched by the same amount to the cent and the same currency, the booking 0 to 10 days after the pending one (never before), and the same first word (at least three letters) of the counterparty. The replaced key is remembered, so it does not come back.

Both rules are ported as pure functions together with FullWorth's tests (`PendingSupersession`).

## 4. Balances

- **Which balance is current:** per (account, currency) the latest `as_of`, then the latest `captured_at`, then the type order `ITAV > CLAV > CLBD > ITBD > XPCD > others`. Types are kept as the bank sends them (ISO 20022 codes). FullWorth's order used names (`interimAvailable` …) that Enable Banking does not send (inv. bank 8); **this is checked against FullWorth's real data before milestone 2**, with the owner's yes. The headline currency of an account is its declared one, otherwise the largest holding (P1-6).
- **What the figure means** (available, booked, expected, entered) is derived from the type in one place and shown beside it (P2 "balance meaning").
- **History:** the latest booked balance is the anchor, and the history walks back through booked rows in the same currency. A measured balance of a past day is kept, and the walk re-anchors on it (P2 "history rewriting"). A day without a rate is unknown.
- **The Finanzguru "balance check"** (inv. data, open question 4) is defined as one thing: the export's `Kontostand` becomes an anchor (`source = 'file'`) **only if it recomputes** from the bookings (previous balance + amount). Otherwise the account has no figure yet and says so, instead of showing a wrong one. Linking a Finanzguru account to a bank account is an explicit step a person chooses, with a dry run. It is not done automatically by three heuristics.
- **An account without any balance** is not incomplete. It has no figure yet and offers "Kontostand eintragen" (P0-4: an import must never need a hidden manual step).

## 5. Files

| Format | Reader | Notes |
|---|---|---|
| CSV | own; UTF-8, and **cp1252 when the bytes are not valid UTF-8** (German bank files; `CodePagesEncodingProvider` comes with .NET) | columns mapped once per bank layout and remembered (`import_sources`) |
| XLSX (Finanzguru) | own: `System.IO.Compression` + `System.Xml`, no package (CODE-02); first sheet; at most 100 000 rows | headers by name (`Buchungstag`, `Betrag`, `Währung`, `Buchungs-ID`, `Referenzkonto`, `Analyse-Hauptkategorie`, `Analyse-Umbuchung`, `Split-Typ`, `Referenz-Original-ID`, `Kontostand` …), splits become `booking_lines` and must add up to the original (inv. data 2.7) |
| MT940, CAMT.053 | ported from FullWorth | `1.234` in MT940/CAMT is a decimal number (`ThreeDigitTail.Decimal`) |
| PDF statements (C24, Ikano) | `pdftotext -layout` in the image; the figures are recomputed and not believed, and **if they do not reconcile to the cent, nothing is preselected** | this needs `poppler-utils` in the image; OCR (`tesseract`) is not needed for statements |

## 6. Bank connections (milestone 2; design in outline, details before the milestone)

- **Enable Banking:** a client of its own: a JWT signed RS256 with .NET's `RSA` (CODE-03: a primitive of the platform), one application per person (owner, 2026-11-27), its private key stored with `SecretBox`. The client's behaviour is taken over **with its numbers** (inv. bank 3, 7):
  - calls one after another, at least 1 000 ms apart;
  - a 429 is never retried, and the connection rests for 360 min;
  - a 408 or 5xx is retried at most twice, waiting up to 30 s;
  - the first read uses `strategy=longest`, later reads go 7 days back, at most 250 pages per account;
  - a consent lasts up to 365 days, or 90 when the bank names none.
- **FinTS (ING, depot):** FullWorth's own code is ported, with a `TimeProvider` instead of `DateTime.Now` (CODE-05). The PIN stays in the encrypted connection. History is at most 90 days per sync. A TAN request is a state of its own with its own action (P1-13).
- **Schedule:** each connection at most every 360 min, and the job looks every 15 min. These are settings (OPS-03) whose limits **live in the setting rule**, so the form cannot accept a value the code later ignores (inv. bank 2).
- **One account failing does not stop its connection.** Connection errors (rate limit, consent ended) do (P2).

## 7. Sharing and DATA-03 (in the data model from milestone 1, built in milestone 8)

The owner's decision: single accounts, one person, read-only or editable (#232). FullWorth has three layers (owner and viewer per account, grants, templates), and Finanzen has one:

```sql
create table account_shares (
  account_id uuid not null references accounts (id) on delete cascade,
  owner_id   uuid not null references users (id) on delete cascade,  -- = accounts.user_id
  person_id  uuid not null references users (id) on delete cascade,
  can_edit   boolean not null default false,
  primary key (account_id, person_id)
);
```

Reading something shared goes through **one view per kind of row** (`visible_bookings` and so on). Each view is the owner's rows plus the rows of accounts shared with that person, and every statement still names the signed-in person (`where viewer_id = $1`). Writing names the owner, or for an editable share the person through `account_shares`. Budgets and reports that span accounts flag *partial access* when a shared person sees only some of them (inv. data 2.11).

DATA-03 says "every statement names the `user_id` of the owner". The proposal is to **widen the rule in the base**: "every statement names the signed-in person, as the owner or as the person a share names", with a test helper that proves a person without a share sees nothing. Other apps will want sharing as well. Until the base decides, milestone 1 only has the column and the views, and no endpoint shares anything.

## 8. Test setup and measurement

- **No real data, ever, in development.** `dev/fixtures/` holds invented files, one per format, built from FullWorth's test builders (`FinanzguruWorkbook`, the invented statement PDFs, MT940/MT535 samples). Before copying, every file is checked for real names; public sample IBANs only (inv. bank 9).
- **A fake Enable Banking** in `dev/` (like Caddy's fake DNS provider) answers the API with fixture accounts, pending rows that later book, a 429 and an ended consent. FinTS is tested against recorded and invented answers. The providers' sandboxes are tried once per milestone.
- **Smoke scripts** per milestone in `dev/` run against the app in Docker (`dev/smoke.sh`: import each fixture, dry run, apply, apply again (nothing changes), roll back, balances as expected).
- **`dev/measure.sh` with fixed targets**, reading `/proc` and printing PASS or FAIL:

  | Target | Limit |
  |---|---|
  | Idle CPU | below 0.1 % |
  | Memory | below 120 MB anonymous |
  | PostgreSQL | below 100 MB |
  | Import of 100 000 Finanzguru rows | under 60 s |
  | Booking list over 100 000 rows, first page | under 100 ms |

## 9. Milestone 1 in detail

The slices come in order. Each ends in something that runs:

| Slice | What | Done when |
|---|---|---|
| 1a | `Money`, `ImportNumber`, `ImportDate`, `Fx` with ported tests; the FullWorth fixtures checked and copied | the money-rule tests pass |
| 1b | Migrations 002–006, the stores for accounts, balances, bookings, `fx_rates` and the job-less rate fetch (a button for now) | a manual account with a balance and bookings; the list in pages (LIST-01) |
| 1c | `Ingest.Plan` / `Apply`, the keys, pending pairing, rollback | the pure tests and one against a real PostgreSQL |
| 1d | the readers: CSV (with cp1252), MT940, CAMT, PDF, Finanzguru XLSX with splits and the balance check | `dev/smoke.sh` imports each fixture twice with the same result |
| 1e | the pages of milestone 1, **after the owner has chosen the drafts**: accounts, an account with its bookings, the import with its dry run | looked at at 375 px and wide, light and dark |
| 1f | `dev/measure.sh`, the list for the security review in STATE.md | all PASS, review done and its findings worked off |

## 10. What is taken from FullWorth, and what is left

**Ported, with its tests:** `ImportNumber`, `ImportDate`, `PendingSupersession`, `TransferDetection` and `TransferRules` (milestone 3), `ContractCycle` and contract detection (4), `AmortizationCalculator` (5), `BudgetCarryOverCalculator` (4), `InvestmentPerformanceMath` (5), the MT940, CAMT and statement-PDF readers, the Finanzguru reader, FinTS, the Enable Banking client's behaviour.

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

## Open points (for the orchestrator's read-through)

1. **DATA-03 and sharing** (section 7): widen the rule in the base, or a decision here?
2. **Balance types** (section 4): FullWorth's real balance types are read once with the owner's yes before milestone 2.
3. **Milestone 0:** which of background jobs, push, files, passkeys and capabilities the base builds first. Finanzen needs background jobs first (milestone 2).
4. **The fake Enable Banking:** in this repository (`dev/`), or in the base for every app that talks to a bank? Proposal: here, since no other app talks to a bank.
