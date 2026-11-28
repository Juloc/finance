-- The accounts of a person and the groups they sort them into (ARCHITECTURE 1.1). Every row has its owner, and every pointer to another row
-- carries that owner too: (group_id, user_id) and (counts_as_id, user_id) can only name a row of the same person, even with a guessed id.
create table account_groups (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, sort int not null default 0, is_default boolean not null default false,
  unique (id, user_id)
);
create unique index account_groups_one_default on account_groups (user_id) where is_default;

create table accounts (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  group_id      uuid,
  kind          text not null check (kind in ('current','savings','credit_card','wallet','cash','depot','loan','other')),
  name          text not null,                 -- the person's name for it; a sync never changes it
  institution   text not null default '',
  currency      char(3) not null check (currency ~ '^[A-Z]{3}$'),  -- declared currency; balances carry their own (P0-2)
  iban_token    bytea,                         -- HMAC-SHA256 of the normalised IBAN (ARCHITECTURE 1.3), never the IBAN
  iban_last4    text,
  source        text not null check (source in ('manual','file','enable_banking','fints')),
  is_active     boolean not null default true, -- owner field
  in_net_worth  boolean not null default true, -- owner field
  counts_as_id  uuid,                          -- "this is the same money as": counting only, moves nothing (O-4/O-5)
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (id, user_id),
  foreign key (group_id, user_id)     references account_groups (id, user_id) on delete set null (group_id),
  foreign key (counts_as_id, user_id) references accounts (id, user_id)       on delete set null (counts_as_id)
);
create index accounts_user_idx on accounts (user_id);
