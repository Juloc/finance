-- "Erledigt" and "Ignorieren" of a hint (ARCHITECTURE 16.4): the person's answer, per person. It stands until it is taken back; the key names the reason (a deadline with its day, a price with its
-- amount, a payment with the day it was missed), so a new reason is a new key and shows again. "Ausblenden" for 30 days stays what it is (hint_dismissals). This is what a person decided, so it is exported.
create table hint_answers (
  user_id uuid not null references users (id) on delete cascade,
  key text not null check (length(key) between 1 and 200),
  answer text not null check (answer in ('done', 'ignored')),
  answered_at timestamptz not null,
  primary key (user_id, key)
);

-- A proposed contract is answered in contract_dismissals (per provider and size, which finds it again when its amount moves a little): which of the two answers it was. Every "Nein" so far was an "ignored".
alter table contract_dismissals add column answer text not null default 'ignored' check (answer in ('done', 'ignored'));
