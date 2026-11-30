-- The depot (ARCHITECTURE 15.1, 15.4): a ledger of what the person says happened (trades) and, apart from it, what the bank says is held (snapshots). A position is the replay of both, never stored.
create table securities (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  isin text check (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'), wkn text check (wkn ~ '^[A-Z0-9]{6}$'),
  name text not null,
  price_symbol text check (length(price_symbol) <= 24),    -- what the price source calls it, found by the ISIN once (15.4); the person may correct it
  symbol_checked_on date, price_error text,               -- ours: 'prices.not_found', 'prices.unreachable', ...; null when the last try went well
  created_at timestamptz not null,
  check (isin is not null or wkn is not null),            -- a holding without ISIN is allowed (P1-8), one without any identifier is not
  unique (id, user_id)
);
create unique index securities_isin on securities (user_id, isin) where isin is not null;
create unique index securities_wkn on securities (user_id, wkn) where isin is null and wkn is not null;
create table security_prices (   -- per person on purpose: a shared cache of ISINs would say that somebody holds them
  user_id uuid not null references users (id) on delete cascade,
  security_id uuid not null, day date not null,
  source text not null check (source in ('market','bank','manual')),
  price numeric not null check (price > 0), currency char(3) not null,    -- the quote currency, in major units (15.4: GBp is divided by 100)
  primary key (security_id, day, source),
  foreign key (security_id, user_id) references securities (id, user_id) on delete cascade
);
create table depot_trades (      -- THE LEDGER. A position is the replay of it, never stored (1.1)
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, security_id uuid,             -- null for a deposit, a withdrawal or an account-wide fee
  type text not null check (type in ('buy','sell','dividend','interest','fee','tax','deposit','withdrawal','transfer_in','transfer_out','split')),
  day date not null,
  quantity numeric check (quantity > 0),                  -- pieces; for 'split' the factor (2 = two for one)
  price numeric check (price > 0), amount numeric check (amount >= 0),     -- unsigned: the direction is in the type; amount is the gross value of the trade
  fees numeric not null default 0 check (fees >= 0), taxes numeric not null default 0 check (taxes >= 0),
  currency char(3) not null,
  cost_price numeric check (cost_price > 0),              -- the bank's or the person's price paid per piece; null = unknown, never 0, never the price
  source text not null check (source in ('manual','booking','file')),
  booking_id uuid,               -- the booking of the account that paid for it (type 'buy' from a proposal); one trade per booking
  note text not null default '' check (length(note) <= 500),
  created_at timestamptz not null,
  check ((type in ('buy','sell','transfer_in','transfer_out','dividend','split')) = (security_id is not null)),
  check (type not in ('buy','sell','transfer_in','transfer_out','split') or quantity is not null),
  unique (id, user_id),
  foreign key (account_id, user_id)  references accounts (id, user_id)  on delete cascade,
  foreign key (security_id, user_id) references securities (id, user_id) on delete restrict,
  foreign key (booking_id, user_id)  references bookings (id, user_id)  on delete set null (booking_id)
);
create unique index depot_trades_booking on depot_trades (booking_id) where booking_id is not null;
create index depot_trades_idx on depot_trades (account_id, security_id, day);
create table depot_snapshots (   -- what the BANK said the depot held on a day (MT535): a measurement, like a balance; the ledger is the person's story
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  account_id uuid not null, as_of date not null, report_id uuid unique, captured_at timestamptz not null,
  unique (account_id, as_of), unique (id, user_id),      -- a later report of the same day replaces that day's positions
  foreign key (account_id, user_id) references accounts (id, user_id) on delete cascade,
  foreign key (report_id) references bank_raw_reports (id) on delete set null
);
create table depot_snapshot_positions (
  snapshot_id uuid not null, user_id uuid not null references users (id) on delete cascade, security_id uuid not null,
  quantity numeric not null check (quantity > 0),
  price numeric, price_currency char(3), price_day date,       -- the bank's price, as it sent it
  market_value numeric, value_currency char(3),
  cost_price numeric, cost_currency char(3),                   -- per piece (FinTsHolding.CostPrice)
  primary key (snapshot_id, security_id),
  foreign key (snapshot_id, user_id) references depot_snapshots (id, user_id) on delete cascade,
  foreign key (security_id, user_id) references securities (id, user_id) on delete restrict
);
create table depot_booking_dismissals (   -- "this booking was not a purchase of a security"
  user_id uuid not null references users (id) on delete cascade, booking_id uuid not null, at timestamptz not null,
  primary key (user_id, booking_id),
  foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade
);
alter table bank_raw_reports add column read_at timestamptz;      -- the depot job has made its snapshot from it (15.4); the report stays for the last-10 rule of 6.9
