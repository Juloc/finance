-- What the AI proposes for the payees of "Aufräumen" (ARCHITECTURE 13.13). A proposal changes no booking; the person takes it or not. category_id null: it was asked and had no answer, so it is not asked again for a while.
create table tidy_offers (
  user_id uuid not null references users (id) on delete cascade,
  payee text not null check (length(payee) between 5 and 400),      -- PayeeKey
  category_id uuid,
  created_at timestamptz not null,
  primary key (user_id, payee),
  foreign key (category_id, user_id) references categories (id, user_id) on delete cascade
);
create index tidy_offers_category_idx on tidy_offers (category_id, user_id);

-- the steps that were taken with one press go back with one press
alter table tidy_steps add column batch_id uuid;

-- the bookings of this account are never sent to the AI
alter table accounts add column ai_hidden boolean not null default false;
