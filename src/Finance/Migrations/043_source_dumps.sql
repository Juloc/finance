-- "Always keep all data from the banks and the imports": the original of every import file and every answer of a bank, sealed (RowSecret 'source_dumps', 'body', id),
-- kept until the person deletes it or the account or the person goes. Deleting a bank connection does not delete its answers: connection_id and bank_account_id are plain
-- ids with no foreign key on purpose. body is the text as it arrived (an import file as Base64).
create table source_dumps (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('import_file','eb_transactions','eb_balances','fints_statement')),
  account_id uuid,
  connection_id uuid, bank_account_id uuid,
  scope uuid not null default '00000000-0000-0000-0000-000000000000',   -- bank_account_id, or the nil id: what the dedupe is per
  format text not null, name text not null default '',
  received_at timestamptz not null,
  body bytea not null,
  body_mac bytea not null,
  size integer not null,
  unique (id, user_id),
  unique (user_id, kind, scope, body_mac),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index source_dumps_account_idx on source_dumps (user_id, bank_account_id, kind, received_at) where bank_account_id is not null;

alter table import_runs add column source_id uuid;
alter table import_runs add foreign key (source_id, user_id) references source_dumps (id, user_id) on delete set null (source_id);

alter table bank_sync_runs drop constraint bank_sync_runs_trigger_check;
alter table bank_sync_runs add constraint bank_sync_runs_trigger_check check (trigger in ('auto','manual','connect','replay'));

-- Where each booking came from and in which state: one row per source that touched it (kind, effect, the run, the original, the version that wrote it, for an edit the names of the fields).
create table booking_origins (
  id uuid primary key,
  booking_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  at timestamptz not null,
  kind text not null check (kind in ('bank','file','manual','replay')),
  effect text not null check (effect in ('created','enriched','confirmed','edited')),
  import_run_id uuid,
  sync_run_id uuid,
  source_id uuid,
  version text not null default '',
  fields text[],
  foreign key (booking_id) references bookings (id) on delete cascade,
  foreign key (import_run_id, user_id) references import_runs (id, user_id) on delete set null (import_run_id),
  foreign key (source_id, user_id) references source_dumps (id, user_id) on delete set null (source_id)
);
create index booking_origins_booking_idx on booking_origins (user_id, booking_id, at desc);
create index booking_origins_run_idx on booking_origins (user_id, import_run_id) where import_run_id is not null;

-- the history of the bookings that exist: one 'created' row each, from what is known
insert into booking_origins (id, booking_id, user_id, at, kind, effect, import_run_id, version)
select gen_random_uuid(), b.id, b.user_id, b.first_seen_at,
  case when e.run_id is not null then 'file' when a.source in ('enable_banking','fints') then 'bank' else 'manual' end, 'created', e.run_id, ''
from bookings b
join accounts a on a.id = b.account_id and a.user_id = b.user_id
left join import_effects e on e.booking_id = b.id and e.user_id = b.user_id and e.effect = 'created';
