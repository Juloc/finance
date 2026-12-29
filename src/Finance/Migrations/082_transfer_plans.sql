-- Planned transfers (14.17): how money moves between a person's own accounts, once or regularly. The app only counts them; it never moves money. 080 is taken by a branch that is not merged yet.
create table transfer_plans (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  name text not null,
  from_account_id uuid not null,
  currency text not null,
  kind text not null check (kind in ('after_income', 'day', 'weekly', 'once')),
  income_contract_id uuid,
  delay_days int not null default 0 check (delay_days between 0 and 31),
  day_of_month int check (day_of_month between 1 and 31),
  weekday int check (weekday between 1 and 7),
  once_on date,
  starts_on date not null,
  ends_on date,
  keep_amount numeric not null default 0 check (keep_amount >= 0),
  is_active boolean not null default true,
  -- set by "delete"; "undo" clears it, and a deleted plan goes for good a day later
  deleted_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  unique (id, user_id),
  foreign key (from_account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (income_contract_id, user_id) references contracts (id, user_id) on delete set null (income_contract_id)
);
create index transfer_plans_owner_idx on transfer_plans (user_id, from_account_id);

create table transfer_plan_parts (
  user_id uuid not null references users (id) on delete cascade,
  plan_id uuid not null,
  sort int not null,
  to_account_id uuid not null,
  currency text not null,
  kind text not null check (kind in ('fixed', 'percent', 'rest')),
  amount numeric check (amount > 0),
  percent numeric check (percent > 0 and percent <= 100),
  primary key (plan_id, sort),
  check ((kind = 'fixed') = (amount is not null)),
  check ((kind = 'percent') = (percent is not null)),
  foreign key (plan_id, user_id) references transfer_plans (id, user_id) on delete cascade,
  foreign key (to_account_id, user_id) references accounts (id, user_id) on delete cascade
);
create unique index transfer_plan_parts_one_rest on transfer_plan_parts (plan_id) where kind = 'rest';
create index transfer_plan_parts_account_idx on transfer_plan_parts (user_id, to_account_id);
