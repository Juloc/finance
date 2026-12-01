-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1. One statement (the command has a parameter).
-- Made-up data only (SEC-06). The size of the decision of the move to base 1.0 (docs/MOVE-1.0.md, point 11): 25 accounts with 100 000 bookings in all (4 000 each).
-- M2 adds the runs of the import (the list "Bisher": sixty runs, five of them taken back, each with an upload of its own). M0 had accounts, their group and the bookings; M1 adds the categories on two thirds of them, a balance for every account and forty pending rows of the next three weeks. Every step of the move that builds a list adds its rows here (budgets 20, contracts 40, ...); a page that asks in a loop or draws everything is red.
with grp as (
  insert into account_groups (id, user_id, name, sort, is_default) values (gen_random_uuid(), $1, 'Konten', 0, true) returning id
), acc as (
  insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at)
  select gen_random_uuid(), $1, (select id from grp), 'current', 'Konto ' || g, 'Musterbank', 'EUR', 'manual', now(), now()
  from generate_series(1, 25) g returning id
), cat as (
  insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
  select gen_random_uuid(), $1, 'seed.c' || g, 'Kategorie ' || g, g % 10, 'cart', g, false, now(), now() from generate_series(1, 10) g returning id
), figures as (
  insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at)
  select gen_random_uuid(), $1, id, 1000, 'EUR', 'CLBD', 'manual', date '2026-11-30', now() from acc returning 1
), coming as (
  insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
  select gen_random_uuid(), $1, (select id from acc limit 1), 'p' || g, 'pending', current_date + (g % 20) + 1, -(g % 50) - 1, 'EUR', 'Vorgemerkt ' || g, 'VORGEMERKT ' || g, 'Zahlung ' || g, now(), now()
  from generate_series(1, 40) g returning 1
), runs as (
  insert into import_runs (id, user_id, upload_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at, applied_at)
  select gen_random_uuid(), $1, gen_random_uuid(), (select id from acc order by id limit 1), (array['csv', 'mt940', 'camt', 'finanzguru'])[1 + n % 4], 'Umsätze ' || n || '.csv', '\x00'::bytea, null, null,
         case when n % 12 = 0 then 'rolled_back' else 'applied' end, '{"new": 40, "enriched": 2, "same": 5, "probably_same": 0, "kept": 0, "balances": 1, "refused": {}}'::jsonb, now() - n * interval '1 day', now() - n * interval '1 day'
  from generate_series(1, 60) n returning 1
)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select gen_random_uuid(), $1, acc.id, 'k' || n, 'booked', date '2026-11-30' - (n % 1500), ((n % 977) - 400) / 4.0, 'EUR',
       'Händler ' || (n % 300), 'HANDLER ' || (n % 300), 'Einkauf Nr. ' || n,
       case when n % 3 = 0 then null else (select id from (select id, row_number() over (order by id) rn from cat) c where rn = n % 10 + 1) end,
       case when n % 3 = 0 then null else 'rule' end, now(), now()
from acc cross join generate_series(1, 4000) n;
