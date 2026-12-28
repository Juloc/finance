-- What a credit card statement says beside its bookings (ARCHITECTURE 14.15): its days, its totals, the next debit, and its rows about instalment purchases ("RATE merchant (n/N)" and "RATENKAUF, N MONATE").
-- The statements are what is kept; card_plans is made from them anew after each import, so the order in which they are read makes no difference. Of the account the bank collects from only the token and the last four characters stay.
create table card_statements (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  starts_on date not null, ends_on date not null check (ends_on >= starts_on),
  currency text not null,
  owed_before numeric not null, owed_after numeric not null,
  debit_on date, debit_amount numeric check (debit_amount > 0),
  debit_token bytea, debit_last4 text,
  import_run_id uuid,
  read_at timestamptz not null,
  unique (id, user_id),
  unique (account_id, ends_on),
  check ((debit_on is null) = (debit_amount is null)),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index card_statements_user_idx on card_statements (user_id, account_id, ends_on);

create table card_statement_rows (
  user_id uuid not null references users (id) on delete cascade,
  statement_id uuid not null, sort int not null,
  kind text not null check (kind in ('rate','start')),
  merchant text not null,
  amount numeric not null check (amount > 0),
  paid int, months int not null check (months between 1 and 999),
  day date,
  interest numeric check (interest >= 0),
  primary key (statement_id, sort),
  check (kind <> 'rate' or paid between 1 and months),
  check (kind <> 'start' or day is not null),
  foreign key (statement_id, user_id) references card_statements (id, user_id) on delete cascade
);
create index card_statement_rows_user_idx on card_statement_rows (user_id);

-- One purchase that is paid in instalments. total: what it cost, when a statement said so; booking_id: the purchase itself, when it is known.
create table card_plans (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  merchant text not null,
  currency text not null,
  rate numeric not null check (rate > 0),
  paid int not null, months int not null,
  interest numeric check (interest >= 0),
  total numeric check (total > 0),
  first_seen date not null, last_statement date not null,
  is_open boolean not null,
  booking_id uuid,
  sort int not null,
  unique (id, user_id),
  check (paid between 1 and months),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete set null (booking_id)
);
create index card_plans_account_idx on card_plans (user_id, account_id);
create index card_plans_booking_idx on card_plans (booking_id) where booking_id is not null;
