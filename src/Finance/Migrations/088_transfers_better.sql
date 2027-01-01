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

-- What a leg was before it was linked, when it was a transfer already (marked by the person, a rule or a file): taking the link apart puts exactly that back.
create table transfer_marks (
  user_id    uuid not null references users (id) on delete cascade,
  booking_id uuid not null,
  source     text not null check (source in ('manual', 'rule', 'import')),
  primary key (user_id, booking_id)
);

-- When this came: "Alle zurücknehmen" knows only links made from then on.
create table transfer_since (at timestamptz not null);
insert into transfer_since (at) values (now());

-- The bookings one answer on the page changed, so its undo puts exactly those back (unless the person changed them since).
create table transfer_answer_rows (
  user_id    uuid not null references users (id) on delete cascade,
  answer     uuid not null,
  booking_id uuid not null,
  partner_id uuid,
  set_at     timestamptz not null,
  primary key (user_id, answer, booking_id)
);
