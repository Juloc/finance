-- Loans (ARCHITECTURE 15.1, 15.5): a debt with an optional repayment plan, and the remaining debt as stated (a measurement). One concept: a manual liability is a loan without a plan.
create table loans (             -- a debt with an optional repayment plan: one concept (FullWorth had "loans" and "liabilities")
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, kind text not null check (kind in ('installment','mortgage','private','other')),
  currency char(3) not null check (currency ~ '^[A-Z]{3}$'),
  account_id uuid,               -- the loan account kept here (kind 'loan') whose balance IS the debt; then no entered figure is needed (15.5)
  contract_id uuid,              -- the contract that expects the payments (14): the future reads the payments from there, never from the loan
  in_net_worth boolean not null default true,
  interest_rate numeric check (interest_rate between 0 and 100),   -- nominal, percent a year
  payment numeric check (payment > 0), cycle text check (cycle in ('weekly','monthly','quarterly','yearly')), interval int not null default 1 check (interval between 1 and 52),
  first_payment_on date,         -- the plan: rate, payment, cycle and this day, all four or none; the days are this day + n cycles (ContractCycle.Occurrence, no drift)
  ends_on date,                  -- what the lender says; information, the plan computes its own end
  fees numeric not null default 0 check (fees >= 0),
  is_active boolean not null default true,
  note text not null default '' check (length(note) <= 2000),
  created_at timestamptz not null, updated_at timestamptz not null,
  check ((interest_rate is null) = (payment is null) and (payment is null) = (cycle is null) and (cycle is null) = (first_payment_on is null)),
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)  on delete set null (account_id),
  foreign key (contract_id, user_id) references contracts (id, user_id) on delete set null (contract_id)
);
create unique index loans_one_per_account on loans (account_id) where account_id is not null;
create table loan_balances (     -- the remaining debt as stated: a measurement, append-only like balances; the plan rolls forward from the newest
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  loan_id uuid not null, as_of date not null, amount numeric not null check (amount >= 0),
  note text not null default '', captured_at timestamptz not null,
  unique (loan_id, as_of),       -- a second figure for the same day replaces the first
  foreign key (loan_id, user_id) references loans (id, user_id) on delete cascade
);
