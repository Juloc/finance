-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1. One statement (the command has a parameter).
-- Made-up data only (SEC-06). The size of the decision of the move to base 1.0 (docs/MOVE-1.0.md, point 11): 25 accounts with 100 000 bookings in all (4 000 each).
-- M0 has what exists: accounts, their group and the bookings. Every step of the move that builds a list adds its rows here (budgets 20, contracts 40, ...); a page that asks in a loop or draws everything is red.
with grp as (
  insert into account_groups (id, user_id, name, sort, is_default) values (gen_random_uuid(), $1, 'Konten', 0, true) returning id
), acc as (
  insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at)
  select gen_random_uuid(), $1, (select id from grp), 'current', 'Konto ' || g, 'Musterbank', 'EUR', 'manual', now(), now()
  from generate_series(1, 25) g returning id
)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select gen_random_uuid(), $1, acc.id, 'k' || n, 'booked', date '2026-11-30' - (n % 1500), ((n % 977) - 400) / 4.0, 'EUR',
       'Händler ' || (n % 300), 'HANDLER ' || (n % 300), 'Einkauf Nr. ' || n, now(), now()
from acc cross join generate_series(1, 4000) n;
