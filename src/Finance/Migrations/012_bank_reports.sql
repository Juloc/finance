-- FinTS (ARCHITECTURE 1.2, 6.9). A depot report of the bank (MT535) is kept as the bank sent it, for the investments milestone; nothing reads it before.
create table bank_raw_reports (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  kind text not null check (kind in ('mt535')),
  body bytea not null,              -- RowSecret('bank_raw_reports', 'body', id)
  body_sha256 bytea not null, captured_at timestamptz not null,
  unique (account_id, body_sha256),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);

-- One FinTS bank per person: the profile is one bank, and a second connection to it would read every booking twice under two bank accounts.
create unique index bank_connections_one_fints on bank_connections (user_id) where provider = 'fints';
