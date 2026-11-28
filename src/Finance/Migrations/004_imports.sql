-- Every import run is kept; what it made can be taken back (ARCHITECTURE 3.1). Written by the ingest of slice 1c.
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
