-- Merchants (ARCHITECTURE 13.1): made by the person, recognised by their spellings.
create table merchants (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  name text not null, name_norm text not null,
  color smallint check (color between 0 and 9), icon text,
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, name_norm), unique (id, user_id)
);
create table merchant_spellings (                 -- every bank text that means this merchant; its own name is one of them
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  merchant_id uuid not null, spelling_norm text not null check (spelling_norm <> ''), created_at timestamptz not null,
  unique (user_id, spelling_norm),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create index merchant_spellings_merchant_idx on merchant_spellings (user_id, merchant_id);
create table merchant_pictures (                  -- the person's picture or the fetched logo: one slot; apart from merchants so a list never reads the bytes
  merchant_id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  content_type text not null check (content_type in ('image/png','image/jpeg','image/webp')),
  bytes bytea not null check (octet_length(bytes) <= 262144),
  sha256 bytea not null,
  width int not null check (width between 1 and 1024), height int not null check (height between 1 and 1024),
  source text not null check (source in ('upload','fetched')), source_host text,
  created_at timestamptz not null,
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
create table merchant_dismissals (                -- "gehört vielleicht dazu: Nein"
  user_id uuid not null references users (id) on delete cascade,
  merchant_id uuid not null, spelling_norm text not null, primary key (merchant_id, spelling_norm),
  foreign key (merchant_id, user_id) references merchants (id, user_id) on delete cascade
);
