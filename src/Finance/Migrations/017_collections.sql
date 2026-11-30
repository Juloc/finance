-- Collections, transfers and refunds (ARCHITECTURE 13.1). A collection is a second assignment beside the category: a list of bookings, not a place money is counted.
create table collections (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, name_norm text not null, note text not null default '',
  color smallint check (color between 0 and 9), icon text,
  starts_on date, ends_on date check (ends_on is null or starts_on is null or ends_on >= starts_on),
  status text not null default 'active' check (status in ('active','completed','archived')),
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, name_norm), unique (id, user_id)
);
create table booking_collections (
  user_id uuid not null references users (id) on delete cascade,
  collection_id uuid not null, booking_id uuid not null, added_at timestamptz not null,
  primary key (collection_id, booking_id),
  foreign key (collection_id, user_id) references collections (id, user_id) on delete cascade,
  foreign key (booking_id, user_id)    references bookings (id, user_id)    on delete cascade
);
create index booking_collections_booking_idx on booking_collections (user_id, booking_id);
create index booking_lines_booking_idx on booking_lines (booking_id);

create table transfer_rules (         -- what a confirmed transfer taught: this counterparty on this account, in this direction, goes to that account, or to none of mine
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, counterparty_norm text not null check (counterparty_norm <> ''), direction text not null check (direction in ('in','out')),
  target_account_id uuid,             -- null: an account that is not kept here (cash, a savings account elsewhere): still a transfer, never spending
  updated_at timestamptz not null,
  unique (user_id, account_id, counterparty_norm, direction),
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (target_account_id, user_id) references accounts (id, user_id) on delete cascade
);
create table refund_dismissals (      -- "nicht diese Ausgabe"
  user_id uuid not null references users (id) on delete cascade,
  refund_id uuid not null, original_id uuid not null, primary key (refund_id, original_id),
  foreign key (refund_id, user_id) references bookings (id, user_id) on delete cascade,
  foreign key (original_id, user_id) references bookings (id, user_id) on delete cascade
);

create view counted_rows as           -- what every sum reads (ARCHITECTURE 13.2 "Counted rows"): budgets, collections, later the analysis
  select b.user_id, b.id as booking_id, l.id as line_id, b.account_id, b.day, b.status, l.amount, b.currency,
         l.category_id, b.merchant_id, null::uuid as original_account_id
  from bookings b join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id
  where not b.is_ignored and not b.is_transfer
  union all
  select b.user_id, b.id, null, b.account_id, b.day, b.status, b.amount, b.currency,
         case when b.refund_of_id is null then b.category_id else orig.category_id end, b.merchant_id, orig.account_id
  from bookings b
  left join lateral (select o.account_id, coalesce((select l.category_id from booking_lines l where l.booking_id = o.id and l.user_id = o.user_id
                                                    order by abs(l.amount) desc, l.sort, l.id limit 1), o.category_id) as category_id
                     from bookings o where o.id = b.refund_of_id and o.user_id = b.user_id) orig on b.refund_of_id is not null
  where not b.is_ignored and not b.is_transfer
    and not exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id);
