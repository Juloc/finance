-- The one-time fill of old bookings without a category and its way back (ARCHITECTURE 13.3): a run is what one pass changed for a person (one open run at a time, like an import run), its effects are the bookings it
-- changed with what it set, so "Rückgängig" can take back exactly those that are still as the fill left them. The category is not a foreign key on purpose: a category the person deletes or merges later must not be held by a record of the past.
create table category_fills (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  created_at timestamptz not null,
  closed_at timestamptz,
  closed_by text check (closed_by in ('undone', 'dismissed')),
  check ((closed_at is null) = (closed_by is null)),
  unique (id, user_id)
);
create unique index category_fills_one_open on category_fills (user_id) where closed_at is null;

create table category_fill_effects (
  run_id uuid not null,
  user_id uuid not null,
  booking_id uuid not null,
  category_id uuid,                       -- what the fill set (null: it only marked an Umbuchung)
  category_source text,
  marked_transfer boolean not null default false,
  primary key (run_id, booking_id),
  check (category_id is not null or marked_transfer),
  foreign key (run_id, user_id) references category_fills (id, user_id) on delete cascade,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
create index category_fill_effects_booking_idx on category_fill_effects (user_id, booking_id);
