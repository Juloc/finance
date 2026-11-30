-- "Ausblenden" of a hint (ARCHITECTURE 16.4): the key names the specific thing (a budget and its period, a currency), so the next period's overspend is a new hint.
-- A view setting, not data: it is not exported. The job `hints` deletes the rows whose day has passed.
create table hint_dismissals (
  user_id uuid not null references users (id) on delete cascade,
  key text not null check (length(key) <= 200),
  until date not null,
  primary key (user_id, key)
);
create index hint_dismissals_until_idx on hint_dismissals (until);
