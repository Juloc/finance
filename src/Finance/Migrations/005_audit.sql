-- What changes something important (ARCHITECTURE 8). The detail names the subject and counts: never a secret, never an amount.
create table app_audit (
  id uuid primary key, user_id uuid references users (id) on delete set null,
  at timestamptz not null, action text not null, subject uuid, detail jsonb not null default '{}'
);
