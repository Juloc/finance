-- What a booking is assigned (ARCHITECTURE 13.1): a category, a merchant, a transfer mark. category_source says who decided: manual and import are the
-- person's (protected), the rest the app may compute again.
create table category_rules (                     -- the person's rules and what the app learned from a correction: one table, one engine
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  origin text not null check (origin in ('own','learned')),
  priority int not null default 100 check (priority between 0 and 10000),
  is_enabled boolean not null default true,
  match_field text not null check (match_field in ('any','counterparty','counterparty_norm','purpose','merchant','mcc','iban')),
  match_mode text not null default 'contains' check (match_mode in ('contains','equals','starts_with','ends_with')),
  pattern text not null default '' check (length(pattern) <= 200),
  merchant_id uuid,
  iban_token bytea, iban_last4 text,
  direction text not null default 'any' check (direction in ('any','in','out')),
  min_amount numeric check (min_amount >= 0), max_amount numeric check (max_amount >= 0),
  mcc text,
  category_id uuid, mark_transfer boolean not null default false,
  stop boolean not null default true,
  created_at timestamptz not null, updated_at timestamptz not null,
  check (category_id is not null or mark_transfer),
  check ((match_field = 'merchant') = (merchant_id is not null)),
  check ((match_field = 'iban') = (iban_token is not null)),
  check (origin = 'own' or (direction <> 'any' and match_field in ('merchant','counterparty_norm') and category_id is not null)),
  unique (id, user_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete restrict,
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create unique index category_rules_learned_merchant on category_rules (user_id, merchant_id, direction) where origin = 'learned' and match_field = 'merchant';
create unique index category_rules_learned_text on category_rules (user_id, pattern, direction) where origin = 'learned' and match_field = 'counterparty_norm';
create index category_rules_user_idx on category_rules (user_id, priority, created_at, id);

alter table bookings
  add column category_id uuid,
  add column category_source text check (category_source in ('manual','import','rule','learned','catalog')),
  add column merchant_id uuid,
  add column is_transfer boolean not null default false,
  add column transfer_source text check (transfer_source in ('auto','rule','manual','import')),
  add column counter_iban_last4 text;
update bookings set is_transfer = true, transfer_source = 'manual' where transfer_id is not null;
alter table bookings
  add constraint bookings_category_pair check ((category_id is null) = (category_source is null)),
  add constraint bookings_transfer_flag check ((transfer_id is null or is_transfer) and (is_transfer = (transfer_source is not null))),
  add foreign key (category_id, user_id) references categories (id, user_id) on delete restrict,
  add foreign key (merchant_id, user_id) references merchants (id, user_id) on delete set null (merchant_id);
create index bookings_category_idx on bookings (user_id, category_id) where category_id is not null;
create index bookings_merchant_idx on bookings (user_id, merchant_id) where merchant_id is not null;
create index bookings_unpaired_idx on bookings (user_id, day) where transfer_id is null and status = 'booked' and not is_ignored;
alter table booking_lines add column category_id uuid, add foreign key (category_id, user_id) references categories (id, user_id) on delete restrict;
