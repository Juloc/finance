-- The bookings of an account and their split lines (ARCHITECTURE 1.1, 3.2).
create table bookings (
  id            uuid primary key,
  user_id       uuid not null references users (id) on delete cascade,
  account_id    uuid not null,
  key           text not null,     -- identity (ARCHITECTURE 3.2)
  status        text not null check (status in ('booked','pending')),
  booking_day   date,              -- may be missing; never replaced by the time of an import or sync (O-1)
  value_day     date,
  amount        numeric not null,  -- signed, in the original currency; never overwritten by a conversion
  currency      char(3) not null check (currency ~ '^[A-Z]{3}$'),
  counterparty  text not null default '',
  counterparty_norm text not null default '', -- upper case, non-alphanumerics as one space (inv. data 2.6)
  counter_iban_token bytea,
  purpose       text not null default '',
  mcc           text,
  note          text not null default '',      -- owner field
  is_ignored    boolean not null default false, -- owner field
  transfer_id   uuid,                          -- the two legs of a transfer between own accounts share it
  refund_of_id  uuid,
  raw           bytea,                         -- the source row, encrypted (ARCHITECTURE 1.3); for later repair, never sent to a browser
  first_seen_at timestamptz not null,
  updated_at    timestamptz not null,
  day           date generated always as (coalesce(booking_day, value_day)) stored,
  unique (account_id, key), unique (id, user_id),
  foreign key (account_id, user_id)   references accounts (id, user_id) on delete cascade,
  foreign key (refund_of_id, user_id) references bookings (id, user_id) on delete set null (refund_of_id)
);
create index bookings_timeline_idx on bookings (user_id, day desc nulls last, id desc);

-- split lines: when a booking has lines, reports read only the lines, never the booking and its lines (inv. data 2.4)
create table booking_lines (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  booking_id uuid not null,
  amount numeric not null, note text not null default '', sort int not null default 0,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
