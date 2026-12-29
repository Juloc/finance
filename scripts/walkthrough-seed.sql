-- Rows for the walkthrough (base/tools/walkthrough.sh) and the README pictures (dev/screenshots.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06): invented banks, merchants and amounts. The pages of the move (docs/MOVE-1.0.md) add their rows here as they come.
insert into account_groups (id, user_id, name, sort, is_default)
select '00000000-0000-7000-8000-000000000101', u.id, 'Konten', 0, true from (select id from users order by created_at limit 1) u;

insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000020' || n)::uuid, u.id, '00000000-0000-7000-8000-000000000101', (array['current', 'savings', 'credit_card'])[n],
       (array['Girokonto', 'Tagesgeld', 'Kreditkarte'])[n], 'Musterbank', 'EUR', 'manual', now(), now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000003' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walk' || n, 'booked', date '2026-11-30' - n * 2,
       case when n % 4 = 0 then 1850.00 else -(8 + (n * 7) % 90) - 0.35 end, 'EUR',
       (array['Bäckerei Beispiel', 'Stadtwerke Musterstadt', 'Markthalle', 'Arbeitgeber Beispiel GmbH', 'Buchhandlung am Eck'])[1 + n % 5],
       upper((array['Bäckerei Beispiel', 'Stadtwerke Musterstadt', 'Markthalle', 'Arbeitgeber Beispiel GmbH', 'Buchhandlung am Eck'])[1 + n % 5]),
       'Einkauf Nr. ' || n, now(), now()
from generate_series(1, 24) n, (select id from users order by created_at limit 1) u;
-- one booking the bank booked three days after the payment: its page shows both days
update bookings set value_day = booking_day + 3 where key = 'walk2';

-- M1: categories on most bookings, a balance for each account and two pending rows of the days to come (Konten, Buchungen and the page of a booking).
insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
select ('00000000-0000-7000-8000-0000000004' || lpad(n::text, 2, '0'))::uuid, u.id, 'walk.c' || n, (array['Lebensmittel', 'Wohnen', 'Freizeit'])[n], (n * 3) % 10, (array['cart', 'house-loan', 'ticket'])[n], n, false, now(), now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

update bookings set category_id = ('00000000-0000-7000-8000-0000000004' || lpad((1 + (substr(key, 5)::int % 3))::text, 2, '0'))::uuid, category_source = case when substr(key, 5)::int % 2 = 0 then 'manual' else 'rule' end
where key like 'walk%' and amount < 0;

-- two categories a file import made that the catalogue has already (Kategorien aufräumen): "Shopping" and "Bekleidung", with a few bookings each
insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at)
select ('00000000-0000-7000-8000-0000000004c' || n)::uuid, u.id, 'custom.00000000000' || n, (array['Shopping', 'Bekleidung'])[n], 100 + n, false, now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;
update bookings set category_id = ('00000000-0000-7000-8000-0000000004c' || (1 + (substr(key, 5)::int % 4) / 2))::uuid, category_source = 'import' where key in ('walk1', 'walk3', 'walk5', 'walk7', 'walk9', 'walk11');

insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at)
select ('00000000-0000-7000-8000-0000000005' || lpad(n::text, 2, '0'))::uuid, u.id, ('00000000-0000-7000-8000-00000000020' || n)::uuid, (array[2431.18, 10250.00, -312.45])[n], 'EUR', 'entered', 'manual', date '2026-11-30', now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000f' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkp' || n, 'pending', current_date + n * 3, -(20 * n) - 0.5, 'EUR', 'Vorgemerkt Beispiel ' || n, 'VORGEMERKT BEISPIEL ' || n, 'Zahlung ' || n, now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- M2: the runs of the import ("Bisher": two applied, one taken back), each with an upload of its own; no plan is kept (the page of an upload that is no longer open is walked)
insert into import_runs (id, user_id, upload_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at, applied_at)
select ('00000000-0000-7000-8000-0000000007' || lpad(n::text, 2, '0'))::uuid, u.id, ('00000000-0000-7000-8000-0000000008' || lpad(n::text, 2, '0'))::uuid, '00000000-0000-7000-8000-000000000201', 'csv', 'Umsätze Beispiel ' || n || '.csv', '\x00'::bytea, null, null,
       case when n = 3 then 'rolled_back' else 'applied' end, '{"new": 12, "enriched": 1, "same": 0, "probably_same": 0, "kept": 0, "balances": 0, "refused": {}}'::jsonb, now() - n * interval '1 day', now() - n * interval '1 day'
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

-- M5: two contracts (one that runs, one with a notice deadline near), a budget over the first category with its scope row (Planung and the future in Buchungen).
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, min_term_ends_on, notice_value, notice_unit, auto_renews,
  cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-0000000006' || lpad(n::text, 2, '0'))::uuid, u.id, 'expense', (array['Streaming Beispiel', 'Fitness Beispiel'])[n], (array['STREAMING BEISPIEL', 'FITNESS BEISPIEL'])[n], (array[11.99, 29.90])[n], 'EUR', 'monthly', 1,
       current_date + n * 3, true, true, false, case when n = 2 then current_date + 40 end, case when n = 2 then 1 end, case when n = 2 then 'months' end, false, 'none', '', '', '', now(), now(), (array['Streaming Beispiel', 'Fitness Beispiel'])[n]
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- an ended contract (the closed fold "Beendet" of Verträge)
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, auto_renews,
  cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select '00000000-0000-7000-8000-000000000699', u.id, 'expense', 'Zeitschrift Beispiel', 'ZEITSCHRIFT BEISPIEL', 7.50, 'EUR', 'monthly', 1, current_date - 90, false, true, false, false, 'none', '', '', '', now(), now(), 'Zeitschrift Beispiel'
from (select id from users order by created_at limit 1) u;

insert into budgets (id, user_id, name, amount, currency, period, carry, carry_start, is_active, created_at, updated_at)
select '00000000-0000-7000-8000-000000000a01', u.id, 'Lebensmittel', 350, 'EUR', 'monthly', 'off', 'first', true, now(), now() from (select id from users order by created_at limit 1) u;

insert into budget_categories (user_id, budget_id, category_id, include_children)
select u.id, '00000000-0000-7000-8000-000000000a01', '00000000-0000-7000-8000-000000000401', true from (select id from users order by created_at limit 1) u;

-- Start (docs/plans/START-B.md): rows relative to today so every card of the start page shows. Seven booked rows in this month (one income, four on Lebensmittel to bring the budget to about 85 %, two others) and one pending row in two days.
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000009' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walks' || n, 'booked',
       least(current_date, date_trunc('month', current_date)::date + (n - 1) * 2),
       (array[2450.00, -92.40, -78.15, -71.80, -55.65, -24.90, -41.20])[n], 'EUR',
       (array['Arbeitgeber Beispiel GmbH', 'Markthalle', 'Bäckerei Beispiel', 'Markthalle', 'Bäckerei Beispiel', 'Buchhandlung am Eck', 'Kino Beispiel'])[n],
       upper((array['Arbeitgeber Beispiel GmbH', 'Markthalle', 'Bäckerei Beispiel', 'Markthalle', 'Bäckerei Beispiel', 'Buchhandlung am Eck', 'Kino Beispiel'])[n]),
       (array['Gehalt', 'Wocheneinkauf', 'Brot', 'Wocheneinkauf', 'Brot', 'Buch', 'Kino'])[n],
       case when n between 2 and 5 then '00000000-0000-7000-8000-000000000401'::uuid end, case when n between 2 and 5 then 'manual' end, now(), now()
from generate_series(1, 7) n, (select id from users order by created_at limit 1) u;

insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select '00000000-0000-7000-8000-000000000f03', u.id, '00000000-0000-7000-8000-000000000201', 'walkp3', 'pending', current_date + 2, -34.90, 'EUR', 'Vorgemerkt Beispiel 3', 'VORGEMERKT BEISPIEL 3', 'Vorgemerkt', now(), now()
from (select id from users order by created_at limit 1) u;

insert into savings_goals (id, user_id, name, target, currency, saved, due, created_at, updated_at, icon)
select '00000000-0000-7000-8000-000000000b01', u.id, 'Urlaub', 3000.00, 'EUR', 1240.00, current_date + 300, now(), now(), 'plane'
from (select id from users order by created_at limit 1) u;
insert into savings_goals (id, user_id, name, target, currency, saved, created_at, updated_at, icon)
select '00000000-0000-7000-8000-000000000b03', u.id, 'Notgroschen', 5000.00, 'EUR', 5000.00, now() - interval '200 days', now(), 'shield'
from (select id from users order by created_at limit 1) u;

-- Bank connections (invented banks, never read): three connections fill the first three accounts and two more accounts share one name, so Konten shows
-- the group's one refresh control, the last digits once after a twin's name and a bank account's line (UI round of 1.0.4).
insert into bank_connections (id, user_id, provider, institution, country, state, valid_until, next_run_at, last_ok_at, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000050' || n)::uuid, u.id, 'enable_banking', (array['Musterbank', 'Beispielbank', 'Probebank'])[n], 'DE', 'active', now() + interval '60 days', now() + interval '1 day', now() - interval '2 hours', now(), now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, iban_last4, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000020' || n)::uuid, u.id, '00000000-0000-7000-8000-000000000101', 'current', 'Extra-Konto', 'Probebank', 'EUR', 'manual', (array['1234', '5678'])[n - 3], now(), now()
from generate_series(4, 5) n, (select id from users order by created_at limit 1) u;

update accounts set iban_last4 = '9012' where id = '00000000-0000-7000-8000-000000000201';

insert into bank_accounts (id, user_id, connection_id, identity, provider_uid, display_name, currency, iban_last4, account_id, last_complete_at, last_attempt_at)
select ('00000000-0000-7000-8000-00000000060' || n)::uuid, u.id, ('00000000-0000-7000-8000-00000000050' || n)::uuid, 'walk-identity-' || n, 'walk-uid-' || n, 'Konto ' || n, 'EUR', '9012',
       ('00000000-0000-7000-8000-00000000020' || n)::uuid, now() - interval '2 hours', now() - interval '2 hours'
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

-- Contract proposals (Planung > Vertraege > Vorschlaege): two services that come back every month and a salary whose day and amount move a little (invented).
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-00000000c' || lpad(n::text, 3, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkc' || n, 'booked',
       current_date - (array[95, 65, 34, 4, 93, 63, 32, 2, 120, 90, 60, 31])[n], -(array[9.99, 9.99, 9.99, 9.99, 2.99, 2.99, 2.99, 2.99, 0, 0, 0, 0])[n], 'EUR',
       (array['Streaming Beispiel', 'Streaming Beispiel', 'Streaming Beispiel', 'Streaming Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', '', '', '', ''])[n],
       upper((array['Streaming Beispiel', 'Streaming Beispiel', 'Streaming Beispiel', 'Streaming Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', 'Cloud Speicher Beispiel', '', '', '', ''])[n]),
       'Abbuchung', now(), now()
from generate_series(1, 8) n, (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-00000000c' || lpad((20 + n)::text, 3, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkc' || (20 + n), 'booked',
       current_date - (array[150, 119, 88, 58, 27])[n], (array[2380.00, 2520.00, 2450.00, 2410.00, 2490.00])[n], 'EUR', 'Lohn Muster AG', 'LOHN MUSTER AG', 'Gehalt', now(), now()
from generate_series(1, 5) n, (select id from users order by created_at limit 1) u;
-- Depot aus Datei: a depot kept by a file (invented fund, invented trades, two prices), so Vermögen shows positions and a performance and the import page has a ledger to compare with
insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at)
select '00000000-0000-7000-8000-000000000210', u.id, '00000000-0000-7000-8000-000000000101', 'depot', 'Depot Beispiel', 'Musterbroker', 'EUR', 'manual', now(), now()
from (select id from users order by created_at limit 1) u;
insert into securities (id, user_id, isin, name, created_at)
select '00000000-0000-7000-8000-000000000211', u.id, 'XS0000000017', 'Beispiel-ETF Welt', now() from (select id from users order by created_at limit 1) u;
insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, source, note, created_at)
select ('00000000-0000-7000-8000-0000000002' || (20 + n))::uuid, u.id, '00000000-0000-7000-8000-000000000210', '00000000-0000-7000-8000-000000000211', 'buy', current_date - (n * 45), 10 * n, 100 + n * 5, 1000 * n + 50 * n, 1, 0, 'EUR', 'file', '', now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;
insert into security_prices (user_id, security_id, day, source, price, currency)
select u.id, '00000000-0000-7000-8000-000000000211', d, 'manual', p, 'EUR'
from (select id from users order by created_at limit 1) u, (values (current_date - 200, 98.00), (current_date - 100, 110.00), (current_date, 124.50)) v(d, p);
-- the comparison of that depot with an index: the choice, the fund's security (held by nobody) and a price a week
insert into user_settings (user_id, key, value) select u.id, 'depot.index', '"world"'::jsonb from (select id from users order by created_at limit 1) u;
insert into securities (id, user_id, isin, name, created_at)
select '00000000-0000-7000-8000-000000000212', u.id, 'IE00B4L5Y983', 'iShares Core MSCI World', now() from (select id from users order by created_at limit 1) u;
insert into security_prices (user_id, security_id, day, source, price, currency)
select u.id, '00000000-0000-7000-8000-000000000212', current_date - 7 * n, 'market', 100 - n * 0.6, 'EUR' from generate_series(0, 30) n, (select id from users order by created_at limit 1) u;

-- A loan made from a contract ("Ist ein Kredit"): the contract pays 480.00 a month, the loan has a stated debt of 80 000 two months ago, a rate of 3.5 % and a mortgage's long plan; a second contract is still no loan; an overdraft (invented).
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select '00000000-0000-7000-8000-000000000d01', u.id, 'expense', 'Baukredit Beispiel', 'BAUKREDIT BEISPIEL', 480.00, 'EUR', 'monthly', 1, (current_date - 100)::date, true, true, false, false, 'none', '', '', '', now(), now(), 'Baukredit Beispiel'
from (select id from users order by created_at limit 1) u;
insert into loans (id, user_id, name, kind, currency, contract_id, interest_rate, payment, cycle, interval, first_payment_on, fees, created_at, updated_at)
select '00000000-0000-7000-8000-000000000d11', u.id, 'Baukredit Beispiel', 'mortgage', 'EUR', '00000000-0000-7000-8000-000000000d01', 3.5, 480.00, 'monthly', 1, (current_date - 100)::date, 250.00, now(), now()
from (select id from users order by created_at limit 1) u;
insert into loan_balances (id, user_id, loan_id, as_of, amount, note, captured_at)
select '00000000-0000-7000-8000-000000000d21', u.id, '00000000-0000-7000-8000-000000000d11', current_date - 130, 80000.00, '', now() from (select id from users order by created_at limit 1) u;
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select '00000000-0000-7000-8000-000000000d02', u.id, 'expense', 'Ratenkauf Beispiel', 'RATENKAUF BEISPIEL', 99.00, 'EUR', 'monthly', 1, current_date + 5, true, true, false, false, 'none', '', '', '', now(), now(), 'Ratenkauf Beispiel'
from (select id from users order by created_at limit 1) u;
insert into loans (id, user_id, name, kind, currency, interest_rate, fees, created_at, updated_at)
select '00000000-0000-7000-8000-000000000d12', u.id, 'Dispo Beispiel', 'overdraft', 'EUR', 11.9, 0, now(), now() from (select id from users order by created_at limit 1) u;
insert into loan_balances (id, user_id, loan_id, as_of, amount, note, captured_at)
select '00000000-0000-7000-8000-000000000d22', u.id, '00000000-0000-7000-8000-000000000d12', current_date - 3, 1450.00, '', now() from (select id from users order by created_at limit 1) u;
-- Two payments of that loan (Kreditraten aufteilen): booked a few days after the plan's days and linked to its contract, in the category Wohnen; their pages say "davon Zinsen … · Tilgung …", the analysis counts the interest as spending and the principal as debt paid down (invented).
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, contract_id, contract_source, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-00000000d3' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkl' || n, 'booked', current_date - (array[68, 38])[n], -480.00, 'EUR',
       'Baukredit Beispiel', 'BAUKREDIT BEISPIEL', 'Kreditrate ' || n, '00000000-0000-7000-8000-000000000d01', 'auto', '00000000-0000-7000-8000-000000000402', 'manual', now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- the notice "n Buchungen kategorisiert" (Start and Buchungen): one open fill that categorised three of the rows above by rule
insert into category_fills (id, user_id, created_at)
select '00000000-0000-7000-8000-000000000501', u.id, now() from (select id from users order by created_at limit 1) u;
insert into category_fill_effects (run_id, user_id, booking_id, category_id, category_source, marked_transfer)
select '00000000-0000-7000-8000-000000000501', b.user_id, b.id, b.category_id, b.category_source, false from bookings b where b.key in ('walk1', 'walk3', 'walk5') and b.category_id is not null and b.category_source = 'rule';

-- Budget proposals (Budgets, "Vorschläge"): Freizeit has spending in each of the last six closed months and no budget, so /budgets proposes one
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-00000000e2' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkb' || n, 'booked',
       (date_trunc('month', current_date) - make_interval(months => n))::date + 9,
       (array[-38.50, -52.00, -41.90, -47.30, -44.10, -39.80])[n], 'EUR', 'Kino Beispiel', 'KINO BEISPIEL', 'Kino',
       '00000000-0000-7000-8000-000000000403', 'manual', now(), now()
from generate_series(1, 6) n, (select id from users order by created_at limit 1) u;

-- a booking entered by hand ("manual:" key): its dialog has the field "Betrag" (the bank's bookings above have none)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select '00000000-0000-7000-8000-0000000007a1'::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'manual:walk-hand', 'booked', date '2026-11-28', -23.40, 'EUR',
       'Wochenmarkt Beispiel', 'WOCHENMARKT BEISPIEL', 'Bar bezahlt', now(), now()
from (select id from users order by created_at limit 1) u;

-- Pages that had nothing to show (the walk of every page): two merchants (one with a spelling and a booking), a collection with a booking, an own rule, a flat with a valuation, a tax suggestion and a confirmed one (invented).
insert into merchants (id, user_id, name, name_norm, color, icon, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000f0' || n)::uuid, u.id, (array['Markthalle', 'Bäckerei Beispiel'])[n], (array['markthalle', 'bäckerei beispiel'])[n], n, 'cart', now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;
insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at)
select ('00000000-0000-7000-8000-000000000f1' || n)::uuid, u.id, ('00000000-0000-7000-8000-000000000f0' || n)::uuid, (array['MARKTHALLE', 'BÄCKEREI BEISPIEL'])[n], now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;
update bookings set merchant_id = '00000000-0000-7000-8000-000000000f01' where counterparty_norm = 'MARKTHALLE';
update bookings set merchant_id = '00000000-0000-7000-8000-000000000f02' where counterparty_norm = 'BÄCKEREI BEISPIEL';

insert into collections (id, user_id, name, name_norm, note, color, icon, starts_on, ends_on, status, created_at, updated_at)
select '00000000-0000-7000-8000-000000000f21', u.id, 'Urlaub', 'urlaub beispiel', 'Eine erfundene Sammlung', 3, 'ticket', current_date - 30, current_date + 30, 'active', now(), now()
from (select id from users order by created_at limit 1) u;
insert into booking_collections (user_id, collection_id, booking_id, added_at)
select u.id, '00000000-0000-7000-8000-000000000f21', b.id, now() from bookings b, (select id from users order by created_at limit 1) u where b.key in ('walk1', 'walk2', 'walk3');

insert into category_rules (id, user_id, origin, priority, is_enabled, match_field, match_mode, pattern, direction, category_id, created_at, updated_at)
select '00000000-0000-7000-8000-000000000f31', u.id, 'own', 100, true, 'counterparty', 'contains', 'Markthalle', 'out', '00000000-0000-7000-8000-000000000401', now(), now()
from (select id from users order by created_at limit 1) u;

insert into assets (id, user_id, kind, name, currency, share_percent, in_net_worth, acquired_on, purchase_price, facts, note, created_at, updated_at)
select '00000000-0000-7000-8000-000000000f41', u.id, 'real_estate', 'Wohnung Beispiel', 'EUR', 100, true, current_date - 900, 200000, '{"areaM2": 72, "rooms": 3, "builtYear": 1996, "usage": "let", "purchaseCosts": 21000}', '', now(), now()
from (select id from users order by created_at limit 1) u;
insert into asset_valuations (id, user_id, asset_id, amount, valued_on, recorded_at, method, note)
select ('00000000-0000-7000-8000-000000000f4' || (1 + n))::uuid, u.id, '00000000-0000-7000-8000-000000000f41', 200000 + n * 8000, current_date - (n * 200), now(), 'estimate', ''
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

insert into tax_candidates (id, user_id, tax_year, booking_id, tax_code, status, eligible_percent, source, confidence, reason, rule_version, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000f5' || n)::uuid, u.id, 2026, b.id, 'werbungskosten.fachliteratur', (array['suggested', 'confirmed'])[n], 100, 'keyword', 0.8, 'education_keyword', 'walk', now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u, bookings b where b.key = 'walk' || (n * 2 + 1);
-- the tax assistant is on for the test account, so the pages of a tax year and of a case have something to show
insert into tax_settings (user_id, enabled, auto_suggest, updated_at) select id, true, true, now() from (select id from users order by created_at limit 1) u;

-- Konten, the page of an account and the page of a bank: five current accounts at three banks (one bank waits for a TAN, one consent has ended), the card and the savings at the first bank, noted payments, a year of bookings and the reads
-- of the last days with an error among them (all invented).
insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, iban_last4, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000020' || n)::uuid, u.id, '00000000-0000-7000-8000-000000000101', 'current', (array['Gemeinschaftskonto', 'Haushaltskonto'])[n - 5], (array['Beispielbank', 'Nordbank Muster'])[n - 5], 'EUR', 'manual', (array['3417', '8806'])[n - 5], now(), now()
from generate_series(6, 7) n, (select id from users order by created_at limit 1) u;
update accounts set iban_last4 = (array['4471', '2290'])[right(id::text, 1)::int - 1] where id in ('00000000-0000-7000-8000-000000000202', '00000000-0000-7000-8000-000000000203');
update accounts set in_sum = false where kind in ('savings', 'depot', 'loan', 'other');
update balances set as_of = current_date where id::text like '00000000-0000-7000-8000-0000000005%';
insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at)
select ('00000000-0000-7000-8000-00000000051' || n)::uuid, u.id, ('00000000-0000-7000-8000-00000000020' || n)::uuid, (array[611.40, 1284.05, 742.90])[case n when 4 then 1 else n - 4 end], 'EUR', 'CLBD', 'enable_banking', current_date, now()
from unnest(array[4, 6, 7]) n, (select id from users order by created_at limit 1) u;
insert into bank_connections (id, user_id, provider, institution, country, state, next_run_at, last_ok_at, created_at, updated_at)
select '00000000-0000-7000-8000-000000000504', u.id, 'fints', 'Nordbank Muster', 'DE', 'tan_needed', null, now() - interval '4 days', now() - interval '200 days', now() from (select id from users order by created_at limit 1) u;
update bank_connections set state = 'consent_ended', valid_until = now() - interval '3 days', next_run_at = null, last_ok_at = now() - interval '3 days' where id = '00000000-0000-7000-8000-000000000503';
update bank_accounts set connection_id = '00000000-0000-7000-8000-000000000501' where id in ('00000000-0000-7000-8000-000000000602', '00000000-0000-7000-8000-000000000603');
insert into bank_accounts (id, user_id, connection_id, identity, provider_uid, display_name, currency, iban_last4, account_id, last_complete_at, last_attempt_at)
select ('00000000-0000-7000-8000-00000000060' || n)::uuid, u.id, ('00000000-0000-7000-8000-00000000050' || c)::uuid, 'walk-identity-' || n, 'walk-uid-' || n, 'Konto ' || n, 'EUR', d, ('00000000-0000-7000-8000-00000000020' || a)::uuid, now() - interval '2 hours', now() - interval '2 hours'
from (values (4, 2, '3417', 6), (5, 3, '1234', 4), (6, 4, '8806', 7)) v(n, c, d, a), (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-00000000c1' || lpad(n::text, 2, '0'))::uuid, u.id, ('00000000-0000-7000-8000-00000000020' || (array[3, 6, 6, 7])[n])::uuid, 'walkn' || n, 'pending', current_date + n % 3, (array[-64.10, -38.20, -12.99, -20.55])[n], 'EUR',
       (array['Bahn Beispiel', 'Drogerie Muster', 'Musikdienst Beispiel', 'Tankstelle Muster'])[n], upper((array['Bahn Beispiel', 'Drogerie Muster', 'Musikdienst Beispiel', 'Tankstelle Muster'])[n]), 'Kartenzahlung', now(), now()
from generate_series(1, 4) n, (select id from users order by created_at limit 1) u;
-- a year: every month the salary, the rent, power, insurance and the weekly shopping of the household, and two card payments
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000' || lpad((20000 + m * 20 + k)::text, 5, '0'))::uuid, u.id, ('00000000-0000-7000-8000-00000000020' || acc)::uuid, 'walky' || m || '-' || k, 'booked',
       (date_trunc('month', current_date) - make_interval(months => m))::date + d - 1, amount - case when k > 4 then (m * 7 + k * 3) % 19 else 0 end, 'EUR', who, upper(who), what, cat::uuid, case when cat is null then null else 'rule' end, now(), now()
from generate_series(1, 12) m, (select id from users order by created_at limit 1) u,
     (values (1, 6, 1, -890.00, 'Hausverwaltung Muster', 'Miete', '00000000-0000-7000-8000-000000000402'), (2, 6, 3, -74.00, 'Stadtwerke Musterstadt', 'Abschlag Strom', '00000000-0000-7000-8000-000000000402'),
             (3, 6, 5, 1150.00, 'Haushaltskasse Beispiel', 'Monatlicher Beitrag', null), (4, 7, 15, -38.40, 'Versicherung Beispiel', 'Hausrat und Haftpflicht', null),
             (5, 7, 4, -62.35, 'Markthalle', 'Wocheneinkauf', '00000000-0000-7000-8000-000000000401'), (6, 7, 11, -55.80, 'Markthalle', 'Wocheneinkauf', '00000000-0000-7000-8000-000000000401'),
             (7, 7, 18, -71.10, 'Markthalle', 'Wocheneinkauf', '00000000-0000-7000-8000-000000000401'), (8, 7, 25, -48.90, 'Bäckerei Beispiel', 'Brot und Kuchen', '00000000-0000-7000-8000-000000000401'),
             (9, 3, 9, -34.00, 'Bahn Beispiel', 'Fahrkarte', null), (10, 3, 21, -27.50, 'Kino Beispiel', 'Eintritt', '00000000-0000-7000-8000-000000000403'), (11, 7, 2, 320.00, 'Haushaltskasse Beispiel', 'Beitrag', null)) v(k, acc, d, amount, who, what, cat);
insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result, error_code, counts)
select gen_random_uuid(), u.id, '00000000-0000-7000-8000-000000000501', case when n % 5 = 2 then 'manual' else 'auto' end, date_trunc('day', now()) - make_interval(days => n) + interval '5 hours 3 minutes', date_trunc('day', now()) - make_interval(days => n) + interval '5 hours 3 minutes 9 seconds',
       case when n = 6 then 'failed' when n = 9 then 'partial' else 'success' end, case when n = 6 then 'bank.provider_unavailable' when n = 9 then 'bank.rate_limited' end, jsonb_build_object('new', case when n = 6 then 0 else n % 4 end)
from generate_series(0, 13) n, (select id from users order by created_at limit 1) u;
insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result, error_code, counts)
select gen_random_uuid(), u.id, '00000000-0000-7000-8000-000000000504', 'auto', now() - make_interval(days => n), now() - make_interval(days => n) + interval '4 seconds', case when n < 4 then 'failed' else 'success' end, case when n < 4 then 'bank.tan_needed' end, '{"new": 0}'
from generate_series(1, 6) n, (select id from users order by created_at limit 1) u;
-- what each fetch of the first bank brought: the bookings of its day, noted at the bookings as the import does it, and the figure of the run from the same rows
insert into booking_origins (id, booking_id, user_id, at, kind, effect, sync_run_id)
select gen_random_uuid(), b.id, b.user_id, r.started_at, 'bank', 'created', r.id
from bank_sync_runs r join bookings b on b.user_id = r.user_id and b.status = 'booked' and b.booking_day = r.started_at::date and b.account_id in (select account_id from bank_accounts where connection_id = r.connection_id)
where r.connection_id = '00000000-0000-7000-8000-000000000501' and r.result = 'success';
update bank_sync_runs r set counts = jsonb_build_object('new', (select count(*) from booking_origins o where o.sync_run_id = r.id)) where r.connection_id = '00000000-0000-7000-8000-000000000501';
-- Prognose: a salary and a rent that come every month (with their payments of the last year on the current account), a yearly and a quarterly payment, a second budget, a payment on account that goes out, and a few payments that do not come every month
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, account_id, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-000000000e0' || n)::uuid, u.id, way, who, upper(who), amount, 'EUR', cycle, 1, (date_trunc('month', current_date) + make_interval(months => m))::date + d - 1, true, true, false, false, 'none', '', '', '', '00000000-0000-7000-8000-000000000201', now() - interval '1 year', now(), who
from (values (1, 'income', 'Gehalt Musterfirma', 2480.00, 'monthly', -12, 28), (2, 'expense', 'Miete Musterhaus', 960.00, 'monthly', -12, 2), (3, 'expense', 'Autoversicherung Muster', 412.80, 'yearly', 2, 1), (4, 'expense', 'Rundfunk Muster', 55.08, 'quarterly', 1, 15)) v(n, way, who, amount, cycle, m, d),
     (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, contract_id, contract_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000' || lpad((30000 + m * 20 + k)::text, 5, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkp' || m || '-' || k, 'booked', (date_trunc('month', current_date) - make_interval(months => m))::date + d - 1, amount, 'EUR',
       who, upper(who), what, cat::uuid, case when cat is null then null else 'rule' end, c::uuid, case when c is null then null else 'auto' end, now(), now()
from generate_series(1, 12) m, (select id from users order by created_at limit 1) u,
     (values (1, 28, 2480.00, 'Gehalt Musterfirma', 'Gehalt', null, '00000000-0000-7000-8000-000000000e01'), (2, 2, -960.00, 'Miete Musterhaus', 'Miete', '00000000-0000-7000-8000-000000000402', '00000000-0000-7000-8000-000000000e02'),
             (3, 12, -1400.00, 'Kaufhaus Muster', 'Einkauf', null, null), (5, 17, -1200.00, 'Haushaltswaren Beispiel', 'Einkauf', null, null), (4, 20, -480.00, 'Kreditrate Beispiel', 'Rate', null, '00000000-0000-7000-8000-000000000d01')) v(k, d, amount, who, what, cat, c);
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000' || lpad((30800 + n)::text, 5, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkq' || n, 'booked', current_date - ago, amount, 'EUR', who, upper(who), what, now(), now()
from (values (1, 22, -640.00, 'Reisebüro Beispiel', 'Reise'), (2, 57, -185.40, 'Zahnarzt Muster', 'Rechnung'), (3, 140, 312.00, 'Finanzamt Muster', 'Erstattung'), (5, 40, -3400.00, 'Möbelhaus Muster', 'Küche'), (6, 75, -3100.00, 'Werkstatt Beispiel', 'Reparatur'), (4, 300, -412.80, 'Autoversicherung Muster', 'Jahresbeitrag')) v(n, ago, amount, who, what), (select id from users order by created_at limit 1) u;
insert into budgets (id, user_id, name, amount, currency, period, carry, carry_start, is_active, created_at, updated_at)
select '00000000-0000-7000-8000-000000000a02', u.id, 'Freizeit', 120, 'EUR', 'monthly', 'off', 'first', true, now(), now() from (select id from users order by created_at limit 1) u;
insert into budget_categories (user_id, budget_id, category_id, include_children)
select u.id, '00000000-0000-7000-8000-000000000a02', '00000000-0000-7000-8000-000000000403', true from (select id from users order by created_at limit 1) u;
-- Konten in the colours of its banks (BankLook): four banks people know and one the app does not, so the pictures show both.
update bank_connections set institution = (array['Sparkasse', 'ING', 'DKB', 'Nordbank Muster'])[right(id::text, 1)::int] where id::text like '00000000-0000-7000-8000-00000000050%';
update accounts a set institution = c.institution from bank_accounts b join bank_connections c on c.id = b.connection_id where b.account_id = a.id;
update accounts set institution = 'DKB' where institution = 'Probebank';
update accounts set institution = 'ING' where institution = 'Beispielbank';
update accounts set institution = 'Trade Republic' where kind = 'depot';

-- Buchungen and the page of one booking as the drafts show them: bookings of today and the days before on several accounts, a year of shopping at one place, and categories for the contracts to come. Days are counted from today.
insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000041' || n)::uuid, u.id, 'walk.l' || n, (array['Einkommen', 'Mobilität', 'Abos'])[n], (array[6, 4, 2])[n], (array['coins', 'car', 'tag'])[n], 10 + n, false, now(), now()
from generate_series(1, 3) n, (select id from users order by created_at limit 1) u;

insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, note, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000011' || lpad(row_number() over ()::text, 2, '0'))::uuid, u.id, ('00000000-0000-7000-8000-000000000' || x.account)::uuid, 'look' || row_number() over (), 'booked', current_date - x.ago,
       x.amount, 'EUR', x.who, upper(x.who), x.what, ('00000000-0000-7000-8000-000000000' || x.category)::uuid, 'manual', '', now(), now()
from (values
  ('201', 0, -48.37, 'Markthalle', 'Wocheneinkauf', '401'), ('203', 0, -6.80, 'Bäckerei Beispiel', 'Brot', '401'),
  ('203', 1, -24.00, 'Kino am Park', '2 Karten', '403'),
  ('203', 4, -11.99, 'Streaming Beispiel', 'Monatsabo', '413'), ('201', 4, 4.25, 'Erstattung Markthalle', 'Pfand', '401'), ('201', 4, -24.90, 'Buchhandlung am Eck', 'Geschenke', '403'),
  ('201', 7, 3150.00, 'Arbeitgeber Beispiel GmbH', 'Gehalt', '411'), ('201', 12, -58.00, 'Verkehrsbetriebe Beispiel', 'Monatskarte', '412'),
  ('201', 12, -71.80, 'Markthalle', 'Wocheneinkauf', '401'), ('201', 19, -64.15, 'Markthalle', 'Wocheneinkauf', '401'), ('201', 23, -780.00, 'Hausverwaltung Beispiel', 'Miete', '402'),
  ('201', 26, -58.90, 'Markthalle', 'Wocheneinkauf', '401'), ('201', 33, -81.20, 'Markthalle', 'Wocheneinkauf', '401')
) as x(account, ago, amount, who, what, category), (select id from users order by created_at limit 1) u;

-- the same shop week by week for a year (the monthly columns of its page)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000012' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'lookw' || n, 'booked', current_date - 33 - n * 14, -(40 + (n * 37) % 55) - 0.15, 'EUR', 'Markthalle', 'MARKTHALLE',
       'Wocheneinkauf', '00000000-0000-7000-8000-000000000401', 'manual', now(), now()
from generate_series(1, 22) n, (select id from users order by created_at limit 1) u;

update contracts set account_id = '00000000-0000-7000-8000-000000000201', category_id = '00000000-0000-7000-8000-000000000413' where id = '00000000-0000-7000-8000-000000000601';
update contracts set account_id = '00000000-0000-7000-8000-000000000201', category_id = '00000000-0000-7000-8000-000000000403' where id = '00000000-0000-7000-8000-000000000602';
-- Analyse and Kategorien: more categories with subcategories, merchants, and a year of spending by category, so the picture, "Wofür", "Anders als sonst" and the groups have something to show
insert into categories (id, user_id, key, name, color, icon, sort, is_default, parent_id, created_at, updated_at)
select ('00000000-0000-7000-8000-0000000004' || lpad(n::text, 2, '0'))::uuid, u.id, 'walk.c' || n, name, color, icon, n, false, parent::uuid, now(), now()
from (values (4, 'Mobilität', 4, 'bus', null), (5, 'Versicherungen', 6, 'shield', null), (6, 'Abos', 7, 'play', null),
             (7, 'Strom', null, null, '00000000-0000-7000-8000-000000000402'), (8, 'Internet', null, null, '00000000-0000-7000-8000-000000000402'), (9, 'Restaurants', null, null, '00000000-0000-7000-8000-000000000403')) v(n, name, color, icon, parent),
     (select id from users order by created_at limit 1) u;
insert into merchants (id, user_id, name, name_norm, color, icon, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000a1' || n)::uuid, u.id, name, lower(name), 0, 'tag', now(), now()
from (values (1, 'Hausverwaltung Beispiel'), (2, 'Supermarkt Beispiel'), (3, 'Restaurant Beispiel'), (4, 'Verkehrsbetriebe'), (5, 'Versicherung Beispiel'), (6, 'Streaming Beispiel'), (7, 'Kino am Park')) v(n, name),
     (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, merchant_id, first_seen_at, updated_at)
select gen_random_uuid(), u.id, '00000000-0000-7000-8000-000000000201', 'walka' || m || '-' || k, 'booked', least(current_date, (date_trunc('month', current_date) - make_interval(months => m))::date + d - 1),
       case when k = 1 then amount when k = 2 then amount - (m * 23) % 90 when k = 4 and m = 1 then -96.00 when k = 4 then amount - (m * 11) % 30 when k = 6 and m = 5 then -1930.00 else amount end, 'EUR',
       who, upper(who), what, cat::uuid, case when cat is null then null else 'manual' end, mid::uuid, now(), now()
from generate_series(0, 11) m, (select id from users order by created_at limit 1) u,
     (values (1, 1, -780.00, 'Hausverwaltung Beispiel', 'Miete', '00000000-0000-7000-8000-000000000402', '00000000-0000-7000-8000-000000000a11'),
             (2, 10, -184.32, 'Supermarkt Beispiel', 'Wocheneinkauf', '00000000-0000-7000-8000-000000000401', '00000000-0000-7000-8000-000000000a12'),
             (3, 8, -58.00, 'Verkehrsbetriebe', 'Monatskarte', '00000000-0000-7000-8000-000000000404', '00000000-0000-7000-8000-000000000a14'),
             (4, 12, -49.10, 'Restaurant Beispiel', 'Abendessen', '00000000-0000-7000-8000-000000000409', '00000000-0000-7000-8000-000000000a13'),
             (5, 3, -88.00, 'Versicherung Beispiel', 'Monatsbeitrag', '00000000-0000-7000-8000-000000000405', '00000000-0000-7000-8000-000000000a15'),
             (6, 18, -24.00, 'Kino am Park', 'Karten', '00000000-0000-7000-8000-000000000403', '00000000-0000-7000-8000-000000000a17'),
             (7, 5, -11.99, 'Streaming Beispiel', 'Monatsbeitrag', '00000000-0000-7000-8000-000000000406', '00000000-0000-7000-8000-000000000a16'),
             (8, 2, 3150.00, 'Arbeitgeber Beispiel GmbH', 'Gehalt', null, null),
             (9, 20, -96.40, 'Stadtwerke Musterstadt', 'Abschlag', '00000000-0000-7000-8000-000000000407', null)) v(k, d, amount, who, what, cat, mid);
-- Kategorien: two bookings without a category whose payee has one elsewhere (the suggestion to tap), and two archived categories
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select gen_random_uuid(), u.id, '00000000-0000-7000-8000-000000000201', 'walkn' || n, 'booked', current_date - n, (array[-14.25, -36.00])[n], 'EUR',
       (array['Supermarkt Beispiel', 'Verkehrsbetriebe'])[n], upper((array['Supermarkt Beispiel', 'Verkehrsbetriebe'])[n]), 'Einkauf', now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;
insert into categories (id, user_id, key, name, sort, is_default, archived_at, created_at, updated_at)
select gen_random_uuid(), u.id, 'walk.a' || n, (array['Büro', 'Haustier'])[n], 200 + n, false, now(), now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;


-- Budgets as the draft shows them: two more budgets (Mobilität, Abos), six closed months of spending on both (one month over the limit), and a category no budget counts yet ("Vorschlag")
insert into budgets (id, user_id, name, amount, currency, period, carry, carry_start, is_active, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000a0' || n)::uuid, u.id, (array['Mobilität', 'Abos'])[n - 2], (array[120, 60])[n - 2], 'EUR', 'monthly', 'off', 'first', true, now(), now()
from generate_series(3, 4) n, (select id from users order by created_at limit 1) u;
insert into budget_categories (user_id, budget_id, category_id, include_children)
select u.id, ('00000000-0000-7000-8000-000000000a0' || n)::uuid, ('00000000-0000-7000-8000-00000000041' || (n - 1))::uuid, true from generate_series(3, 4) n, (select id from users order by created_at limit 1) u;
insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
select '00000000-0000-7000-8000-000000000419', u.id, 'walk.l9', 'Sonstiges', 1, 'tag', 20, false, now(), now() from (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000013' || lpad(row_number() over ()::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'lookm' || row_number() over (), 'booked',
       (date_trunc('month', current_date) - make_interval(months => m))::date + d, x.amounts[m], 'EUR', x.who, upper(x.who), x.what, ('00000000-0000-7000-8000-000000000' || x.category)::uuid, 'manual', now(), now()
from (values
  ('412', 11, 'Verkehrsbetriebe Beispiel', 'Monatskarte', array[-94.00, -94.00, -94.00, -138.00, -94.00, -94.00]),
  ('413', 3, 'Cloud Speicher Beispiel', 'Abo', array[-57.00, -57.00, -57.00, -55.00, -53.00, -53.00]),
  ('419', 6, 'Schreibwaren Beispiel', 'Einkauf', array[-92.00, -88.00, -95.00, -84.00, -97.00, -86.00])
) as x(category, d, who, what, amounts), generate_series(1, 6) m, (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000014' || lpad(row_number() over ()::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'lookn' || row_number() over (), 'booked', date_trunc('month', current_date)::date,
       x.amount, 'EUR', x.who, upper(x.who), x.what, ('00000000-0000-7000-8000-000000000' || x.category)::uuid, 'manual', now(), now()
from (values ('412', -36.00, 'Tankstelle Beispiel', 'Tanken'), ('413', -45.01, 'Zeitung Beispiel', 'Abo')) as x(category, amount, who, what), (select id from users order by created_at limit 1) u;

-- Sparziele as the draft shows them: a third goal that is behind its way, and money that came onto the savings account every month
insert into savings_goals (id, user_id, name, target, currency, saved, due, created_at, updated_at, icon)
select '00000000-0000-7000-8000-000000000b02', u.id, 'Fahrrad', 1800.00, 'EUR', 600.00, current_date + 180, now() - interval '180 days', now(), 'bag'
from (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000015' || lpad(m::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000202', 'looks' || m, 'booked',
       least(current_date, (date_trunc('month', current_date) - make_interval(months => m))::date + 14), (array[400, 200, 200, 180, 250, 300])[m + 1], 'EUR', 'Umbuchung Girokonto', 'UMBUCHUNG GIROKONTO', 'Sparen', now(), now()
from generate_series(0, 5) m, (select id from users order by created_at limit 1) u;

-- Verträge as the drafts show them: a contract in every group of the due day, each of the four hints (a deadline near, a payment that is missing, a changed price, a found contract: the proposals above),
-- one that is cancelled and still runs, ended ones and a fitness contract with a price that rose, two years of payments and the facts of its page (invented).
insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
select ('00000000-0000-7000-8000-00000000041' || n)::uuid, u.id, 'walk.v' || n, (array['Wohnen Beispiel', 'Versicherungen', 'Freizeit Beispiel'])[n - 3], (array[5, 3, 1])[n - 3], (array['home', 'shield', 'ticket'])[n - 3], 10 + n, false, now(), now()
from generate_series(4, 6) n, (select id from users order by created_at limit 1) u;
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, ends_on, account_id, category_id, is_active, counts_as_fixed_cost, auto_detected,
  min_term_ends_on, notice_value, notice_unit, auto_renews, cancel_state, cancel_confirmed_on, customer_number, contact, note, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-000000000f0' || x.n)::uuid, u.id, 'expense', x.name, upper(x.name), x.amount, 'EUR', x.cycle, x.every, current_date + x.anchor, case when x.ends is not null then current_date + x.ends end,
       ('00000000-0000-7000-8000-000000000' || x.account)::uuid, ('00000000-0000-7000-8000-000000000' || x.category)::uuid, x.active, true, false,
       case when x.term is not null then current_date + x.term end, case when x.term is not null then 1 end, case when x.term is not null then 'months' end, x.term is not null,
       case when x.cancelled then 'confirmed' else 'none' end, case when x.cancelled then current_date - 5 end, '', '', '', now() - interval '1 year', now(), x.name
from (values
  (1, 'Internet Beispiel', 39.99, 'monthly', 1, 12, null::int, '201', '414', true, 170, false),
  (2, 'Handyvertrag Beispiel', 14.99, 'monthly', 1, 3, null, '203', '413', true, 100, false),
  (3, 'Stadtwerke Strom', 64.00, 'monthly', 1, -40, null, '201', '414', true, null, false),
  (4, 'Haftpflicht Beispiel', 62.00, 'yearly', 1, 75, null, '201', '415', true, null, false),
  (5, 'Sportverein Beispiel', 84.00, 'yearly', 1, 200, 98, '201', '416', true, null, true),
  (6, 'Stadtreinigung Beispiel', 46.00, 'monthly', 2, 45, null, '201', '414', true, null, false),
  (7, 'Kabelanschluss Beispiel', 12.50, 'monthly', 1, -300, -170, '201', '414', false, null, false),
  (8, 'Hörbücher Beispiel', 9.95, 'monthly', 1, -400, -280, '203', '413', false, null, false)
) as x(n, name, amount, cycle, every, anchor, ends, account, category, active, term, cancelled), (select id from users order by created_at limit 1) u;
update contracts set amount = 29.90, category_id = '00000000-0000-7000-8000-000000000416', auto_renews = true, min_term_ends_on = current_date + 40, notice_value = 1, notice_unit = 'months', anchor_on = current_date + 6,
  customer_number = 'FB-0000', contact = 'service@example.com', match_text = 'FITNESS BEISPIEL', created_at = now() - interval '2 years' where id = '00000000-0000-7000-8000-000000000602';
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, contract_id, contract_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-0000000f10' || lpad(n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkv' || n, 'booked', ((current_date + 6) - make_interval(months => n))::date,
       case when n > 11 then -24.90 else -29.90 end, 'EUR', 'Fitness Beispiel', 'FITNESS BEISPIEL', 'Monatsbeitrag', '00000000-0000-7000-8000-000000000602', 'manual', now(), now()
from generate_series(1, 30) n, (select id from users order by created_at limit 1) u;
insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, status, created_at)
select '00000000-0000-7000-8000-000000000f21'::uuid, u.id, '00000000-0000-7000-8000-000000000602'::uuid, 24.90, 29.90, 20.08, (current_date + 6 - interval '11 months')::date, 'confirmed', now() from (select id from users order by created_at limit 1) u
union all select '00000000-0000-7000-8000-000000000f22'::uuid, u.id, '00000000-0000-7000-8000-000000000601'::uuid, 11.99, 13.99, 16.68, current_date - 20, 'pending', now() from (select id from users order by created_at limit 1) u;

-- the course of the three goals: what each said on the 15th of the last months (m months ago); the third goal reached its target six months ago
insert into savings_goal_steps (id, user_id, goal_id, at, saved)
select gen_random_uuid(), u.id, ('00000000-0000-7000-8000-000000000' || x.goal)::uuid, least(now(), date_trunc('month', now()) - make_interval(months => x.m) + interval '14 days 12 hours'), x.saved
from (values ('b01', 6, 720), ('b01', 5, 800), ('b01', 4, 900), ('b01', 3, 1000), ('b01', 2, 1080), ('b01', 1, 1160), ('b01', 0, 1240),
             ('b02', 5, 0), ('b02', 4, 60), ('b02', 3, 180), ('b02', 2, 300), ('b02', 1, 420), ('b02', 0, 600),
             ('b03', 7, 4600), ('b03', 6, 5000)) as x(goal, m, saved), (select id from users order by created_at limit 1) u;

-- Verträge with real-looking faults: payments that stopped (a newspaper paid seven, six and five months ago) and one contract under a new name (a club paid until two months ago, then another name with the same amount) (invented).
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, account_id, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-000000000a3' || x.n)::uuid, u.id, 'expense', x.name, upper(x.name), x.amount, 'EUR', 'monthly', 1, (date_trunc('month', current_date) - make_interval(months => x.since))::date, '00000000-0000-7000-8000-000000000201',
       true, true, false, false, 'none', '', '', '', now() - interval '1 year', now(), x.name
from (values (1, 'Zeitungsabo Beispiel', 8.50, 7), (2, 'Turnverein Beispiel', 18.00, 4), (3, 'Sportgemeinschaft Muster', 18.00, 1)) x(n, name, amount, since), (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, contract_id, contract_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000a3' || lpad((x.n * 100 + x.ago)::text, 4, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkq' || x.n || '-' || x.ago, 'booked', (date_trunc('month', current_date) - make_interval(months => x.ago))::date,
       x.amount, 'EUR', x.name, upper(x.name), 'Beitrag', ('00000000-0000-7000-8000-000000000a3' || x.n)::uuid, 'manual', now(), now()
from (values (1, 'Zeitungsabo Beispiel', -8.50, 7), (1, 'Zeitungsabo Beispiel', -8.50, 6), (1, 'Zeitungsabo Beispiel', -8.50, 5), (2, 'Turnverein Beispiel', -18.00, 4), (2, 'Turnverein Beispiel', -18.00, 3), (2, 'Turnverein Beispiel', -18.00, 2),
             (3, 'Sportgemeinschaft Muster', -18.00, 1)) x(n, name, amount, ago), (select id from users order by created_at limit 1) u;

-- the banner of the guided setup is put away, as a person does it: it would stand on top of every picture
insert into instance_settings (key, value) values ('base.setup', '{"started":true,"dismissed":true,"skipped":[]}'::jsonb) on conflict (key) do update set value = excluded.value;
insert into user_settings (user_id, key, value) select id, 'base.setup', '{"started":true,"dismissed":true,"skipped":[]}'::jsonb from users on conflict (user_id, key) do update set value = excluded.value;

-- one payment twice: entered by hand with a note, and as the bank reads it a day later (the question "Is this the same payment?", flows/same-payment.flow)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, note, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000e0' || n)::uuid, u.id, '00000000-0000-7000-8000-000000000201', (array['manual:walk-twin', 'er:walk-twin'])[n], 'booked', current_date - 4 + n, -12.99, 'EUR',
       'Markt Beispiel', 'MARKT BEISPIEL', '', (array['Geburtstag', ''])[n], now() - (3 - n) * interval '1 minute', now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- PayPal pay later: the purchase in the PayPal account and the bank's debit 30 days after it, marked as the app marks it (flows/pay-later.flow)
insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at)
select '00000000-0000-7000-8000-000000000e50', u.id, '00000000-0000-7000-8000-000000000101', 'current', 'PayPal', 'Beispielanbieter', 'EUR', 'manual', now(), now() from (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, is_transfer, transfer_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000e5' || n)::uuid, u.id, (array['00000000-0000-7000-8000-000000000e50', '00000000-0000-7000-8000-000000000201'])[n]::uuid, 'er:walk-later' || n, 'booked',
       current_date - (array[33, 3])[n], -37.40, 'EUR', (array['Gartenladen Beispiel', 'PayPal Europe'])[n], (array['GARTENLADEN BEISPIEL', 'PAYPAL EUROPE'])[n], '', n = 2, (array[null, 'auto'])[n], now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- planned payments (flows/planned-payment.flow): one with a long name and a large amount that belongs to a contract, one of which only the month is known, one that may be a booking of the account, one that has not come (invented)
insert into planned_payments (id, user_id, direction, amount, currency, is_about, planned_on, planned_month, name, account_id, category_id, contract_id, note, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000b7' || x.n)::uuid, u.id, x.direction, x.amount, 'EUR', x.about, x.day::date, x.month::date, x.name, x.account::uuid, x.category::uuid, x.contract::uuid, x.note, now() - interval '40 days', now()
from (values
  (1, 'expense', 12480.00, true, current_date + 25, null, 'Neue Heizung mit Einbau, Restzahlung nach der Abnahme durch den Betrieb', '00000000-0000-7000-8000-000000000201', '00000000-0000-7000-8000-000000000413', '00000000-0000-7000-8000-000000000601', 'Angebot vom Herbst'),
  (2, 'income', 300.00, true, null, date_trunc('month', current_date) + interval '2 months', 'Rückzahlung Nebenkosten', null, null, null, ''),
  (3, 'expense', 64.90, false, current_date - 2, null, 'Reparatur Fahrrad', '00000000-0000-7000-8000-000000000201', null, null, ''),
  (4, 'income', 85.00, false, current_date - 30, null, 'Verkauf Kinderwagen', null, null, null, '')) x(n, direction, amount, about, day, month, name, account, category, contract, note),
  (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select '00000000-0000-7000-8000-000000000b7a', u.id, '00000000-0000-7000-8000-000000000201', 'er:walk-planned', 'booked', current_date - 1, -64.90, 'EUR', 'Radladen Beispiel', 'RADLADEN BEISPIEL', 'Rechnung 0000', now(), now()
from (select id from users order by created_at limit 1) u;

-- what is known of a contract ahead: it costs more in two months, and later another account pays it (flows/change-contract.flow)
insert into contract_changes_ahead (id, user_id, contract_id, day, amount, account_id, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000b8' || x.n)::uuid, c.user_id, c.id, (date_trunc('month', current_date) + make_interval(months => x.months))::date, x.amount, x.account::uuid, now(), now()
from (values (1, 2, 1010.00, null), (2, 5, null, '00000000-0000-7000-8000-000000000203')) x(n, months, amount, account), contracts c where c.id = '00000000-0000-7000-8000-000000000e02';

-- Two statements of the credit card with six instalment purchases (ARCHITECTURE 14.15), the debit of the newest one taken from the Girokonto. One purchase stands on the card, one name is long, one plan is done.
insert into bookings (id, user_id, account_id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select '00000000-0000-7000-8000-00000000ca01', u.id, '00000000-0000-7000-8000-000000000203', 'walkcard1', 'booked', current_date - 12, current_date - 10, -240, 'EUR', 'Möbelhaus Beispiel', 'MOEBELHAUS BEISPIEL', 'MOEBELHAUS BEISPIEL', now(), now()
from (select id from users order by created_at limit 1) u;

insert into card_statements (id, user_id, account_id, starts_on, ends_on, currency, owed_before, owed_after, debit_on, debit_amount, debit_last4, read_at)
select ('00000000-0000-7000-8000-00000000ca1' || n)::uuid, u.id, '00000000-0000-7000-8000-000000000203', current_date - 67 + n * 31, current_date - 37 + n * 31, 'EUR', (array[-3400, -3150])[n + 1], (array[-3150, -2987.40])[n + 1], current_date - 27 + n * 31, 262.50, (select iban_last4 from accounts where id = '00000000-0000-7000-8000-000000000201'), now()
from generate_series(0, 1) n, (select id from users order by created_at limit 1) u;

insert into card_statement_rows (user_id, statement_id, sort, kind, merchant, amount, paid, months, day, interest)
select u.id, ('00000000-0000-7000-8000-00000000ca1' || n)::uuid, r.sort, 'rate', r.merchant, r.rate, r.paid + n, r.months, null, r.interest
from generate_series(0, 1) n, (select id from users order by created_at limit 1) u,
  (values (0, 'KUECHENSTUDIO BEISPIEL', 50.00, 14, 48, 0), (1, 'ELEKTROFACHMARKT AM ALTEN GUETERBAHNHOF MUSTERSTADT', 24.90, 3, 24, 0), (2, 'FAHRRADLADEN BEISPIEL', 41.60, 10, 12, 0), (3, 'TECHNIK BEISPIEL', 35.00, 5, 36, 9.9), (4, 'REISEBUERO BEISPIEL', 31.00, 2, 3, 0)) r(sort, merchant, rate, paid, months, interest);
insert into card_statement_rows (user_id, statement_id, sort, kind, merchant, amount, paid, months, day, interest)
select u.id, '00000000-0000-7000-8000-00000000ca11', r.sort, r.kind, 'MOEBELHAUS BEISPIEL M', r.amount, r.paid, 3, r.day, 0
from (select id from users order by created_at limit 1) u, (values (5, 'rate', 80.00, 1, null::date), (6, 'start', 240.00, null, current_date - 8)) r(sort, kind, amount, paid, day);

-- what the import makes from them (CardPlans): the rate, how many are paid, and the purchase where it is known
insert into card_plans (id, user_id, account_id, merchant, currency, rate, paid, months, interest, total, first_seen, last_statement, is_open, booking_id, sort)
select ('00000000-0000-7000-8000-00000000ca2' || r.sort)::uuid, u.id, '00000000-0000-7000-8000-000000000203', r.merchant, 'EUR', r.rate, r.paid, r.months, r.interest, r.total, current_date - r.seen, current_date - 6, r.paid < r.months, r.booking, r.sort
from (select id from users order by created_at limit 1) u,
  (values (0, 'MOEBELHAUS BEISPIEL M', 80.00, 1, 3, 0, 240.00, 6, '00000000-0000-7000-8000-00000000ca01'::uuid), (1, 'KUECHENSTUDIO BEISPIEL', 50.00, 15, 48, 0, null, 37, null),
          (2, 'ELEKTROFACHMARKT AM ALTEN GUETERBAHNHOF MUSTERSTADT', 24.90, 4, 24, 0, null, 37, null), (3, 'FAHRRADLADEN BEISPIEL', 41.60, 11, 12, 0, null, 37, null),
          (4, 'TECHNIK BEISPIEL', 35.00, 6, 36, 9.9, null, 37, null), (5, 'REISEBUERO BEISPIEL', 31.00, 3, 3, 0, null, 37, null)) r(sort, merchant, rate, paid, months, interest, total, seen, booking);

-- shops the bank writes in several ways (Aufräumen, "Gleicher Händler", flows/tidy-merchants.flow): two that the words tell, one with a long name, and two texts only somebody who knows the shop can tell (invented)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000d' || lpad(x.n::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'er:walk-name' || x.n, 'booked', current_date - 20 - x.n * 6, x.amount, 'EUR', x.name,
       trim(regexp_replace(upper(x.name), '[^[:alnum:]]+', ' ', 'g')), 'Einkauf', now(), now()
from (values (1, 'Drogerie Sonnenschein', -11.40), (2, 'DROGERIE SONNENSCHEIN 0412', -7.85), (3, 'DROGERIE SONNENSCHEIN GMBH//MUSTERSTADT', -23.10), (4, 'Drogerie Sonnenschein', -4.95),
             (5, 'Gartencenter am Alten Güterbahnhof Musterstadt', -64.20), (6, 'GARTENCENTER AM ALTEN GÜTERBAHNHOF MUSTERSTADT 77', -18.75), (7, 'GARTENCENTER AM ALTEN GÜTERBAHNHOF MUSTERSTADT GMBH', -31.00),
             (8, 'BLMKST*ONLINE', -29.90), (9, 'Blumenkiste Versand', -34.50)) x(n, name, amount), (select id from users order by created_at limit 1) u;

-- two more payments that stand twice: from a file and from the bank, one with a long purpose (Aufräumen, "Doppelte")
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000d5' || x.n)::uuid, u.id, '00000000-0000-7000-8000-000000000202', x.key, 'booked', current_date - x.ago, x.amount, 'EUR', x.name, upper(x.name), x.purpose, now() - x.ago * interval '1 minute', now()
from (values (1, 'manual:walk-twin2', 41, -86.40, 'Autowerkstatt Beispiel', 'Reifen'), (2, 'er:walk-twin2', 39, -86.40, 'Autowerkstatt Beispiel', 'Rechnung zur Jahresinspektion mit Reifenwechsel und Einlagerung der Sommerreifen bis zum Frühjahr'),
             (3, 'manual:walk-twin3', 62, -240.00, 'Reisebüro Beispiel', 'Anzahlung'), (4, 'er:walk-twin3', 61, -240.00, 'Reisebüro Beispiel', 'Anzahlung')) x(n, key, ago, amount, name, purpose), (select id from users order by created_at limit 1) u;

-- Spartipps (/tips): every kind shows. Two streaming services of one kind (no payments, not fixed costs, so no other figure moves), two small fees, and a coffee machine paid seven times a month in the last three months.
-- The keys are those of the default categories, which the tips look for; the default set made later keeps these rows.
insert into categories (id, user_id, key, name, color, icon, sort, is_default, created_at, updated_at)
select ('00000000-0000-7000-8000-0000000004e' || n)::uuid, u.id, (array['subscriptions', 'fees'])[n], (array['Abonnements', 'Gebühren'])[n], (array[9, 0])[n], (array['refresh', 'receipt'])[n], 90 + n, true, now(), now()
from generate_series(1, 2) n, (select id from users order by created_at limit 1) u on conflict (user_id, key) do nothing;
insert into categories (id, user_id, key, name, sort, is_default, parent_id, created_at, updated_at)
select '00000000-0000-7000-8000-0000000004e3', c.user_id, 'subscriptions.streaming', 'Streaming', 91, true, c.id, now(), now()
from categories c where c.key = 'subscriptions' and c.user_id = (select id from users order by created_at limit 1) on conflict (user_id, key) do nothing;
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, category_id, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-000000000a4' || x.n)::uuid, c.user_id, 'expense', x.name, upper(x.name), x.amount, 'EUR', 'monthly', 1, current_date + 9 + x.n, true, false, false, false, 'none', '', '', '', c.id, now(), now(), x.name
from (values (1, 'Filmkiste Beispiel', 9.99), (2, 'Serienturm Beispiel', 7.49)) x(n, name, amount),
     categories c where c.key = 'subscriptions.streaming' and c.user_id = (select id from users order by created_at limit 1);
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, first_seen_at, updated_at)
select gen_random_uuid(), c.user_id, '00000000-0000-7000-8000-000000000201', 'walkfee' || x.n, 'booked', current_date - x.ago, x.amount, 'EUR', x.who, upper(x.who), x.what, c.id, 'manual', now(), now()
from (values (1, 35, -14.90, 'Musterbank', 'Kontofuehrung'), (2, 95, -5.50, 'Kartenhaus Beispiel', 'Auslandsentgelt')) x(n, ago, amount, who, what),
     categories c where c.key = 'fees' and c.user_id = (select id from users order by created_at limit 1);
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select gen_random_uuid(), u.id, '00000000-0000-7000-8000-000000000201', 'walkcoffee' || m || '-' || d, 'booked', (date_trunc('month', current_date) - make_interval(months => m))::date + d * 3, -1.80, 'EUR',
       'Kaffeeautomat Beispiel', 'KAFFEEAUTOMAT BEISPIEL', 'Kaffee', now(), now()
from generate_series(1, 3) m, generate_series(1, 7) d, (select id from users order by created_at limit 1) u;
-- The flat of above with its contracts (Verträge dieser Immobilie): the management fee and the rent of thirteen months, on an account that counts in no sum, analysis or forecast (invented).
insert into accounts (id, user_id, kind, name, currency, source, in_net_worth, in_sum, in_forecast, in_spending, created_at, updated_at)
select '00000000-0000-7000-8000-00000000a550', u.id, 'current', 'Mietkonto Beispiel', 'EUR', 'manual', false, false, false, false, now(), now() from (select id from users order by created_at limit 1) u;
insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, account_id, is_active, counts_as_fixed_cost, auto_detected, auto_renews, cancel_state, customer_number, contact, note, created_at, updated_at, match_text)
select ('00000000-0000-7000-8000-00000000a55' || n)::uuid, u.id, way, who, upper(who), amount, 'EUR', 'monthly', 1, date_trunc('month', current_date)::date + 2, '00000000-0000-7000-8000-00000000a550', true, false, false, false, 'none', '', '', '', now() - interval '2 years', now(), who
from (values (1, 'expense', 'Hausgeld Beispiel', 210.00), (2, 'income', 'Mieteinnahme Beispiel', 850.00)) v(n, way, who, amount), (select id from users order by created_at limit 1) u;
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, category_id, category_source, contract_id, contract_source, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000a55' || v.n || lpad(m::text, 2, '0'))::uuid, u.id, '00000000-0000-7000-8000-00000000a550', 'walkh' || v.n || '-' || m, 'booked', (date_trunc('month', current_date) - make_interval(months => m))::date + 2, v.amount, 'EUR',
       v.who, upper(v.who), v.who, '00000000-0000-7000-8000-000000000402', 'manual', ('00000000-0000-7000-8000-00000000a55' || v.n)::uuid, 'manual', now(), now()
from generate_series(1, 13) m, (values (1, -210.00, 'Hausgeld Beispiel'), (2, 850.00, 'Mieteinnahme Beispiel')) v(n, amount, who), (select id from users order by created_at limit 1) u;
insert into asset_contracts (user_id, asset_id, contract_id)
select u.id, '00000000-0000-7000-8000-000000000f41', ('00000000-0000-7000-8000-00000000a55' || n)::uuid from generate_series(1, 2) n, (select id from users order by created_at limit 1) u;

-- planned transfers (/transfers, invented): one that is paused, shared out after the salary, and a single one half a year ahead, beyond what the other pages look at
insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, once_on, starts_on, keep_amount, is_active, created_at, updated_at)
select ('00000000-0000-7000-8000-000000000b9' || x.n)::uuid, u.id, x.name, '00000000-0000-7000-8000-000000000201', 'EUR', x.kind, x.once, coalesce(x.once, current_date), x.keep, x.active, now(), now()
from (values (1, 'Gehalt verteilen: Sparen, Urlaubsrücklage und Haushalt', 'after_income', null::date, 150.00, false), (2, 'Rücklage für die Heizung', 'once', current_date + 200, 0, true)) x(n, name, kind, once, keep, active),
  (select id from users order by created_at limit 1) u;
insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount, percent)
select u.id, ('00000000-0000-7000-8000-000000000b9' || x.n)::uuid, x.sort, ('00000000-0000-7000-8000-00000000020' || x.account)::uuid, 'EUR', x.kind, x.amount, x.percent
from (values (1, 0, 2, 'fixed', 300.00, null::numeric), (1, 1, 4, 'percent', null::numeric, 10), (1, 2, 5, 'rest', null, null), (2, 0, 2, 'fixed', 1200.00, null)) x(n, sort, account, kind, amount, percent),
  (select id from users order by created_at limit 1) u;

-- "Hat es sich gelohnt?" (/worth): a few purchases of the last weeks, some answered and two that wait (invented)
insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
select ('00000000-0000-7000-8000-000000000e9' || x.n)::uuid, u.id, '00000000-0000-7000-8000-000000000201', 'walkw' || x.n, 'booked', current_date - x.n * 3, x.amount, 'EUR', x.name, upper(x.name), 'Einkauf', now(), now()
from (values (1, -49.90, 'Elektromarkt Beispiel'), (2, -89.00, 'Modehaus Muster'), (3, -27.50, 'Spielwaren Beispiel'), (4, -134.00, 'Modehaus Muster'), (5, -39.95, 'Buchhandlung am Eck'), (6, -74.20, 'Elektromarkt Beispiel'), (7, -22.00, 'Blumen Muster')) x(n, amount, name),
     (select id from users order by created_at limit 1) u;
insert into booking_ratings (user_id, booking_id, rating, created_at, updated_at)
select b.user_id, b.id, x.rating, now(), now()
from bookings b join (values ('walkw1', 'no'), ('walkw2', 'no'), ('walkw3', 'so'), ('walkw4', 'no'), ('walkw5', 'yes')) x(key, rating) on x.key = b.key;
