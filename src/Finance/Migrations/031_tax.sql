-- Taxes (ARCHITECTURE 20.1): what a person decided about their own bookings for a tax year. The catalogue and the rules are code, versioned by year; only the decisions are stored.
create table tax_settings (
  user_id uuid primary key references users (id) on delete cascade,
  enabled boolean not null default true,        -- off: no tax page, no job, no call; the rows stay and are hidden
  auto_suggest boolean not null default true,   -- the daily job; off: suggestions only when the person asks
  updated_at timestamptz not null
);
create table tax_candidates (          -- one booking (or one split line) that may be tax relevant, in one tax year
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  tax_year int not null check (tax_year between 2000 and 2100),      -- the year of the booking's day
  booking_id uuid not null, line_id uuid,                            -- the line when the booking is split (the lines are what counts, 13.2)
  tax_code text not null check (length(tax_code) <= 60),             -- a code of the year's catalogue, checked in code
  status text not null default 'suggested' check (status in ('suggested','confirmed','rejected')),
  eligible_percent numeric not null default 100 check (eligible_percent between 0 and 100),
  source text not null check (source in ('mapping','category','keyword','manual')),
  confidence numeric check (confidence between 0 and 1),             -- null for a manual one; never decides anything alone
  reason text not null default '',                                   -- a code with a text (I18N-02): 'donation_keyword', 'category_insurance', 'user_mapping' ...
  rule_version text not null,
  note text not null default '' check (length(note) <= 500),
  created_at timestamptz not null, updated_at timestamptz not null, reviewed_at timestamptz,
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade,
  foreign key (line_id) references booking_lines (id) on delete cascade
);
create unique index tax_candidates_booking on tax_candidates (user_id, booking_id) where line_id is null;
create unique index tax_candidates_line    on tax_candidates (user_id, line_id)    where line_id is not null;
create index tax_candidates_year_idx on tax_candidates (user_id, tax_year, status);
create table tax_mappings (            -- what a decision taught; the person's, visible and deletable
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  match_kind text not null check (match_kind in ('merchant','counterparty_norm','category')),
  merchant_id uuid, counterparty_norm text, category_id uuid,
  action text not null check (action in ('include','exclude')),
  tax_code text, eligible_percent numeric not null default 100 check (eligible_percent between 0 and 100),
  created_at timestamptz not null,
  check ((action = 'include') = (tax_code is not null)),
  check ((match_kind = 'merchant') = (merchant_id is not null) and (match_kind = 'counterparty_norm') = (counterparty_norm is not null)
         and (match_kind = 'category') = (category_id is not null)),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade,
  foreign key (category_id, user_id) references categories (id, user_id) on delete cascade
);
create unique index tax_mappings_unique on tax_mappings (user_id, match_kind, coalesce(merchant_id::text, counterparty_norm, category_id::text));
