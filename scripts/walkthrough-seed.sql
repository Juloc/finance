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
