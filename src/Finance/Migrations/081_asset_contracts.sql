-- "These contracts belong to that property": its costs and income are read from the bookings of the linked contracts (15.13). 080 is taken by a branch that is not merged yet.
create table asset_contracts (
  user_id uuid not null references users (id) on delete cascade, asset_id uuid not null, contract_id uuid not null,
  created_at timestamptz not null default now(),
  primary key (asset_id, contract_id),
  foreign key (asset_id, user_id) references assets (id, user_id) on delete cascade,
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade
);
create index asset_contracts_contract_idx on asset_contracts (user_id, contract_id);
