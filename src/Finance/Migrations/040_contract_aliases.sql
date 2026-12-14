-- "Gehört zu" (ARCHITECTURE 14.2): a contract can be found in the statement by more than one provider. An alias is one more provider key of a contract: the
-- matcher reads it like the contract's own, and a proposal of that provider is not made. One provider key belongs to one contract of a person.
create table contract_aliases (
  user_id uuid not null references users (id) on delete cascade,
  contract_id uuid not null,
  provider_key text not null check (length(provider_key) between 1 and 200),
  created_at timestamptz not null,
  primary key (user_id, provider_key),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade
);
create index contract_aliases_contract_idx on contract_aliases (user_id, contract_id);

-- What "Gehört zu" and "Geändert ab" changed, so that it can be taken back: the old amount, account and end, the alias, and the bookings that the change linked (a JSON list of ids; only those are unlinked).
create table contract_changes (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  contract_id uuid not null,
  kind text not null check (kind in ('attach','change')),
  day date not null,
  old_amount numeric not null, new_amount numeric not null,
  old_account_id uuid, new_account_id uuid, old_ends_on date,
  alias_key text, booking_ids jsonb not null default '[]',
  created_at timestamptz not null, undone_at timestamptz,
  unique (id, user_id),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade
);
create index contract_changes_contract_idx on contract_changes (user_id, contract_id, created_at desc);
