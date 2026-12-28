-- What a person was told about (ARCHITECTURE 19.5): one row per occurrence, with no words and no amount. The row 'run' is the last whole look at the person.
create table notices_told (
  user_id uuid not null references users (id) on delete cascade,
  key text not null check (length(key) between 1 and 200),
  seen_at timestamptz not null,
  primary key (user_id, key)
);
