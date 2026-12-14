-- Every identification a bank gives for an account, not only its IBAN (an e-mail of a PayPal account, the account number with the bank code, a depot number,
-- another provider id), so a file that names an account by one of them (Finanzguru's "Referenzkonto") finds it. Each is the keyed HMAC of IbanToken with a kind
-- prefix ("email:", "acct:", "num:", "other:"), never the value; the last four characters are for display. Additive: nothing existing changes.
create table account_ids (
  user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null,
  kind text not null check (kind in ('iban', 'email', 'acct', 'depot', 'account', 'other', 'pan')),
  token bytea not null,
  last4 text,
  created_at timestamptz not null,
  primary key (account_id, token),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade
);
create index account_ids_token_idx on account_ids (user_id, token);

-- when the ids of a bank account were read from the bank (the details of Enable Banking, the account list of FinTS): a refresh reads them once for an account that has none
alter table bank_accounts add column ids_read_at timestamptz;
