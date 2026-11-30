-- Budgets (ARCHITECTURE 14.1): what a person means to spend in a period, over a scope of bookings. Nothing is stored of what was spent or carried: both are
-- computed from counted_rows when asked, so a corrected booking is in the next answer and history is never rewritten.
create table budgets (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, amount numeric not null check (amount >= 0), currency char(3) not null check (currency ~ '^[A-Z]{3}$'),
  period text not null check (period in ('weekly','biweekly','monthly','quarterly','yearly','pay_cycle','custom')),
  anchor_on date,                    -- weekly, biweekly: a day a period starts (none: Monday 2024-01-01); pay_cycle: its day of the month is the pay day; custom: the first day
  length_days int check (length_days >= 1),             -- custom only
  starts_on date, ends_on date,      -- before and after these days nothing is counted
  carry text not null default 'off' check (carry in ('off','positive','full')),
  carry_start text not null default 'first' check (carry_start in ('first','this_period','from_date')), carry_from date,
  is_active boolean not null default true,
  created_at timestamptz not null, updated_at timestamptz not null,
  check ((period = 'custom') = (length_days is not null)), check ((carry_start = 'from_date') = (carry_from is not null)),
  check (period not in ('pay_cycle', 'custom') or anchor_on is not null),
  unique (id, user_id)
);
-- the scope: a booking counts when it matches every kind that has rows, and any row of that kind; a budget with no rows counts all spending
create table budget_categories  (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, category_id uuid not null, include_children boolean not null default true, primary key (budget_id, category_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (category_id, user_id) references categories (id, user_id) on delete restrict);
create table budget_accounts    (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, account_id uuid not null,    primary key (budget_id, account_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade);
create table budget_merchants   (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, merchant_id uuid not null,   primary key (budget_id, merchant_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade);
create table budget_collections (user_id uuid not null references users (id) on delete cascade, budget_id uuid not null, collection_id uuid not null, primary key (budget_id, collection_id),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade, foreign key (collection_id, user_id) references collections (id, user_id) on delete cascade);
