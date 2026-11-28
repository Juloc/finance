-- Bank connections (ARCHITECTURE 1.2, 6.1). Every table belongs to a person and every pointer carries the owner too, as in 001.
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
  -- what the choice "new account" needs and the session lists (B2): the account's currency as the bank states it (null: it states none, or XXX),
  -- the kind the bank gives it, and its IBAN as the token and the last four characters, never in the clear
  currency char(3) check (currency ~ '^[A-Z]{3}$'), cash_account_type text, iban_token bytea, iban_last4 text,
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
