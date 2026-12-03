-- "Keine Umbuchung" (ARCHITECTURE 16.11): a pair of bookings the person said is no transfer is never offered again and never counted by the hint of the start page; linking it by hand still works.
-- The smaller id comes first, so a pair is one row whichever leg it was offered from; both legs cascade with their bookings; a person has at most 5 000 (counted under the person's lock).
create table transfer_dismissals (
  user_id uuid not null references users (id) on delete cascade,
  a_booking_id uuid not null, b_booking_id uuid not null,
  dismissed_at timestamptz not null,
  primary key (a_booking_id, b_booking_id),
  check (a_booking_id < b_booking_id),
  foreign key (a_booking_id, user_id) references bookings (id, user_id) on delete cascade,
  foreign key (b_booking_id, user_id) references bookings (id, user_id) on delete cascade
);
create index transfer_dismissals_user_idx on transfer_dismissals (user_id);
create index transfer_dismissals_b_idx on transfer_dismissals (b_booking_id);
