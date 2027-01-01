-- The holder a bank names for an account: a booking whose other side is this name is a move between the person's own accounts.
alter table bank_accounts add column holder_name text not null default '';

-- The one look through the whole history after the update, per person, and the pairs it linked, so they can be shown and taken back (ARCHITECTURE 13.2). Rows of a pair that was taken apart stay and are not shown.
create table transfer_runs (
  user_id uuid primary key references users (id) on delete cascade,
  ran_at  timestamptz
);
create table transfer_run_pairs (
  user_id        uuid not null references transfer_runs (user_id) on delete cascade,
  transfer_id    uuid not null,
  out_booking_id uuid not null,
  in_booking_id  uuid not null,
  primary key (user_id, transfer_id)
);

-- A person's answer to "Ist das eine Umbuchung?" for one counterparty of one account and direction: 'marks' (it is, also without a partner) or 'no' (it is not, never asked again); null: learned from a linked pair.
alter table transfer_rules add column answer text check (answer in ('marks', 'no'));
