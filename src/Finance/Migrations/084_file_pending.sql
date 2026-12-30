-- A later file books a pending row of a file, or no longer lists it (ARCHITECTURE 3.2): the rollback needs what the row was.
alter table import_effects drop constraint import_effects_effect_check;
alter table import_effects add constraint import_effects_effect_check check (effect in ('created','enriched','named','booked'));
create table import_dropped (    -- a pending booking a run took away, with what made it, so the rollback puts it back; goes with its run or account
  run_id uuid not null, user_id uuid not null references users (id) on delete cascade, account_id uuid not null,
  booking_id uuid not null, row jsonb not null, effects jsonb not null, origins jsonb not null,
  primary key (run_id, booking_id),
  foreign key (run_id, user_id) references import_runs (id, user_id) on delete cascade,
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index import_dropped_account_idx on import_dropped (account_id, user_id);
