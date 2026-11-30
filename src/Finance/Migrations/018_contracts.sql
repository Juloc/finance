-- Contracts (ARCHITECTURE 14.1): a payment that comes back, matched to bookings by provider and currency, never by account. Nothing is stored for the future:
-- the expected payments are computed when read, so there is no row to drift from the contract.
create table contracts (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  direction text not null default 'expense' check (direction in ('expense','income')),
  name text not null,
  provider_key text not null,        -- Counterparty.ProviderKey(name): what a booking's counterparty is matched with
  amount numeric not null check (amount > 0),   -- the magnitude of one payment
  currency char(3) not null check (currency ~ '^[A-Z]{3}$'),
  cycle text not null check (cycle in ('weekly','monthly','quarterly','yearly')),
  interval int not null default 1 check (interval between 1 and 52),
  anchor_on date not null,           -- a day a payment was or will be made; the days are anchor + n cycles, counted from here (no drift at month ends)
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
  check ((notice_value is null) = (notice_unit is null)),
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)   on delete set null (account_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete set null (category_id)
);
create index contracts_user_idx on contracts (user_id) where is_active;

create table contract_dismissals (   -- "Nein" to a proposal
  user_id uuid not null references users (id) on delete cascade, provider_key text not null, currency char(3) not null, dismissed_at timestamptz not null,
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
  add foreign key (contract_id, user_id) references contracts (id, user_id) on delete set null (contract_id);   -- a SET NULL cannot clear the source too: deleting a contract clears it first, in the same transaction
create index bookings_contract_idx on bookings (user_id, contract_id, day desc) where contract_id is not null;
