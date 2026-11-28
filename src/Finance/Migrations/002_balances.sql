-- Balances are append-only snapshots with their source, type and day; the current balance is chosen when it is read, never stored (ARCHITECTURE 4).
create table balances (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  amount numeric not null, currency char(3) not null check (currency ~ '^[A-Z]{3}$'),
  type   text not null,          -- ISO 20022 codes as the bank sends them: CLBD, ITBD, CLAV, ITAV, XPCD, … ; 'entered' for a person's figure
  source text not null check (source in ('manual','file','enable_banking','fints')),
  as_of  date not null,          -- the day the figure is true for; a future day is refused
  note   text not null default '',
  captured_at timestamptz not null,
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index balances_account_idx on balances (account_id, currency, as_of desc, captured_at desc);
