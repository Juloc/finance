-- "Geplante Zahlung" (ARCHITECTURE 14.13): one single payment a person knows of before it is on a statement. The day is known (planned_on) or only its month (planned_month, the first of it); the amount is without a sign.
-- It is open while it is not dropped and no booking met it: a booking that is deleted later clears the link, so the payment is open again whatever `state` says.
create table planned_payments (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  direction text not null check (direction in ('expense','income')),
  amount numeric not null check (amount > 0),
  currency text not null,
  is_about boolean not null default false,
  planned_on date, planned_month date,
  name text not null check (length(name) between 1 and 120),
  account_id uuid, category_id uuid, contract_id uuid,
  note text not null default '',
  state text not null default 'open' check (state in ('open','met','dropped')),
  booking_id uuid,
  met_source text check (met_source in ('auto','manual')),
  met_at timestamptz,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  check ((planned_on is null) <> (planned_month is null)),
  check (planned_month is null or extract(day from planned_month) = 1),
  check (booking_id is null or state = 'met'),
  foreign key (account_id, user_id)  references accounts (id, user_id)   on delete set null (account_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete set null (category_id),
  foreign key (contract_id, user_id) references contracts (id, user_id)  on delete set null (contract_id),
  foreign key (booking_id, user_id)  references bookings (id, user_id)   on delete set null (booking_id)
);
create index planned_payments_user_idx on planned_payments (user_id, state);
create index planned_payments_contract_idx on planned_payments (contract_id) where contract_id is not null;
-- a booking meets one planned payment at most
create unique index planned_payments_booking_idx on planned_payments (user_id, booking_id) where booking_id is not null;

-- "Geändert ab" for a day to come (ARCHITECTURE 14.14): what a contract costs, or which account pays it, from that day on. The contract keeps the amount of today until the day; the daily job then makes the change and deletes the row.
-- An empty amount or account means that it stays as it is; an account that is deleted leaves the rest of the change.
create table contract_changes_ahead (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  contract_id uuid not null,
  day date not null,
  amount numeric check (amount > 0),
  account_id uuid,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  unique (contract_id, day),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete cascade,
  foreign key (account_id, user_id)  references accounts (id, user_id)  on delete set null (account_id)
);
create index contract_changes_ahead_user_idx on contract_changes_ahead (user_id);
