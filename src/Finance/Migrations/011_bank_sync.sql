-- The bank sync (ARCHITECTURE 1.2, 3.2, 6.6). A pending row a person worked on is not deleted when the bank drops it or books it under another key: it is
-- marked, and the person decides. An id that once existed never answers an empty 404: its successor is kept.
alter table bookings
  add column ended_at timestamptz,   -- a pending row a person had worked on: the bank no longer reports it (complete sync) ...
  add column ended_by_id uuid,       -- ... or this booking replaced it (the pairing rule matched, but the row is not untouched)
  add foreign key (ended_by_id, user_id) references bookings (id, user_id) on delete set null (ended_by_id);

create table booking_successors (
  user_id uuid not null references users (id) on delete cascade,
  old_id uuid not null,
  new_id uuid,                      -- the booking that replaced it; null: it is gone (deleted, rolled back, or a pending row the bank dropped)
  account_id uuid,
  old_key text,                     -- a replaced PENDING key: the sync skips a pending row of this key again for 90 days (ARCHITECTURE 6.6)
  at timestamptz not null,
  primary key (user_id, old_id),
  foreign key (new_id, user_id)     references bookings (id, user_id) on delete set null (new_id),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete set null (account_id)
);
create index booking_successors_key_idx on booking_successors (account_id, old_key) where old_key is not null;
