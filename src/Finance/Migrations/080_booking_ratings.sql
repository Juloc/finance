-- "Hat es sich gelohnt?": what a person says of an own booking, one answer for each. It goes with the booking.
create table booking_ratings (
  user_id uuid not null references users (id) on delete cascade,
  booking_id uuid not null,
  rating text not null check (rating in ('yes', 'so', 'no')),
  created_at timestamptz not null, updated_at timestamptz not null,
  primary key (user_id, booking_id),
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
