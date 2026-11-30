-- Categories (ARCHITECTURE 13.1). The key is the identity, never the name: rules and the catalogue name a category by it, the person renames and moves freely.
create table categories (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade,
  key text not null check (key ~ '^[a-z][a-z0-9]*(\.[a-z0-9]+)*$'),
  parent_id uuid,
  name text not null,
  color smallint check (color between 0 and 9),   -- null: the parent's colour, up to the root
  icon text,
  sort int not null default 0,
  is_default boolean not null,                    -- came from the seed
  archived_at timestamptz,                        -- hidden from the pickers, still on the bookings that have it
  created_at timestamptz not null, updated_at timestamptz not null,
  unique (user_id, key), unique (id, user_id),
  foreign key (parent_id, user_id) references categories (id, user_id) on delete restrict
);
create index categories_parent_idx on categories (user_id, parent_id);
create table category_seeds (                     -- the default set is made once per person; a deleted default never comes back
  user_id uuid primary key references users (id) on delete cascade,
  seeded_at timestamptz not null, language text not null check (language in ('de','en'))
);
