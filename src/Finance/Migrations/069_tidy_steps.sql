-- One step of "Aufräumen" and its way back (ARCHITECTURE 13.12): which bookings got another category, what they had before, and the rule the step taught (with what that rule said before; null: it is new).
-- Categories and rules are not foreign keys on purpose: one that is deleted or merged later must not be held by a record of the past.
create table tidy_steps (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  created_at timestamptz not null,
  name text not null,                     -- who was paid, as the page named it
  category_id uuid,
  rule_id uuid,
  rule_before uuid,
  undone_at timestamptz,
  unique (id, user_id)
);
create index tidy_steps_user_idx on tidy_steps (user_id, created_at desc);

create table tidy_step_bookings (
  step_id uuid not null,
  user_id uuid not null,
  booking_id uuid not null,
  before_id uuid,
  before_source text,
  after_id uuid,
  after_source text,
  primary key (step_id, booking_id),
  foreign key (step_id, user_id) references tidy_steps (id, user_id) on delete cascade,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
create index tidy_step_bookings_booking_idx on tidy_step_bookings (user_id, booking_id);
