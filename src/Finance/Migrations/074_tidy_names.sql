-- "Aufräumen", the merchants (ARCHITECTURE 13.14): bank texts that mean one shop. What the AI said is kept until it is asked again; name null: these texts were asked about, whatever came of it.
create table tidy_name_offers (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  name text check (length(name) between 1 and 100),
  spellings text[] not null,
  created_at timestamptz not null
);
create index tidy_name_offers_user_idx on tidy_name_offers (user_id);

-- One group that was taken and its way back: the merchant, whether the step made it, and the spellings the step gave it. The merchant is no foreign key on purpose: one that is deleted or merged later must not be held by a record of the past.
create table tidy_name_steps (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  batch_id uuid not null,                 -- what was taken with one press goes back with one press
  created_at timestamptz not null,
  name text not null,
  merchant_id uuid not null,
  made boolean not null,
  spellings text[] not null,
  texts int not null,                     -- how many of the bank's texts were put together, as the page said
  undone_at timestamptz
);
create index tidy_name_steps_user_idx on tidy_name_steps (user_id, created_at desc);
