-- Wealth (ARCHITECTURE 15.1, 15.3, 15.4): what is owned and is no account (assets, their valuations, the debts against them) and the one derived thing that is kept: what the runner
-- MEASURED on its own day. Nothing converted is stored.
create table assets (            -- what is owned and is not an account: real estate, a car, metal, a collection, a claim, a stake, a pension claim
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('real_estate','vehicle','precious_metal','collectible','receivable','business_interest','insurance_pension','other')),
  name text not null, currency char(3) not null check (currency ~ '^[A-Z]{3}$'),    -- fixed once a value exists: a valuation can never relabel (P2 "asset valuation")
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
  currency char(3) not null,
  amount numeric,                -- in the ORIGINAL currency, signed as it counts (a debt is negative); null: the source could not be valued that day (a price was missing)
  captured_at timestamptz not null,
  check (num_nonnulls(account_id, asset_id, loan_id) = 1 and (kind in ('account','depot')) = (account_id is not null)
         and (kind = 'asset') = (asset_id is not null) and (kind = 'loan') = (loan_id is not null)),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (asset_id, user_id)   references assets (id, user_id)   on delete cascade,
  foreign key (loan_id, user_id)    references loans (id, user_id)    on delete cascade
);
create unique index net_worth_parts_one on net_worth_parts (user_id, day, kind, coalesce(account_id, asset_id, loan_id), currency);
