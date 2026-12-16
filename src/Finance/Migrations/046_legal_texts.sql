-- The person's own privacy text and terms text (Einstellungen › Rechtstexte), published at fixed public addresses so they can be named in an application at a bank interface provider.
-- privacy and terms are null while the person uses the prepared text of their language; name, address and e-mail fill its placeholders. slug is the random, public id in the address (never the e-mail or the user id).
-- Nothing here is sealed: everything in this table is published by design. reviewed_at is set when the page was saved once.
create table legal_texts (
  user_id     uuid primary key references users (id) on delete cascade,
  slug        text not null unique check (slug ~ '^[0-9a-f]{20}$'),
  lang        text not null default 'de' check (lang in ('de','en')),
  name        text not null default '' check (length(name) <= 200),
  address     text not null default '' check (length(address) <= 500),
  email       text not null default '' check (length(email) <= 200),
  privacy     text check (length(privacy) <= 20000),
  terms       text check (length(terms) <= 20000),
  reviewed_at timestamptz,
  updated_at  timestamptz not null default now()
);
