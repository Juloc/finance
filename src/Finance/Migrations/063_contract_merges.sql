-- Two contracts of one provider can both be found by another one after a merge (ARCHITECTURE 14.2): an alias belongs to a contract, not to the person alone.
alter table contract_aliases drop constraint contract_aliases_pkey;
alter table contract_aliases add primary key (user_id, contract_id, provider_key);

-- What a merge changed, so that it can be taken back: the rows as they were (contracts, aliases, price changes, changes, earlier merges, the loan and the link of every booking that moved). Undo data, not in the export.
create table contract_merges (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  contract_id uuid not null,
  snapshot jsonb not null,
  created_at timestamptz not null, undone_at timestamptz,
  unique (id, user_id),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade
);
create index contract_merges_contract_idx on contract_merges (user_id, contract_id, created_at desc);
