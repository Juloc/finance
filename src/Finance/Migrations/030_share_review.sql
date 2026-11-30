-- The review of sharing (ARCHITECTURE 17.10). A booking a guest made on a shared account is assigned nothing by the owner's rules (BookingStore.AddManualInAsync), so it is also no evidence of anything
-- the owner has: the views that count bookings to judge a contract or a merchant count the owner's own rows only, and a guest sees no merchant on a row he made (the owner may attach one
-- by "Regeln anwenden"; the guest's picker holds merchants of the owner's own rows only).
create or replace view shared_bookings as
  select x.person_id, x.owner_id, x.access, b.id, b.account_id, b.status, b.day, b.booking_day, b.value_day, b.amount, b.currency,
         b.counterparty, b.purpose, b.mcc, b.note, b.is_ignored, b.is_transfer, b.category_id, b.category_source, case when b.made_by is null then b.merchant_id end as merchant_id, b.updated_at, b.ended_at,
         (left(b.key, 7) = 'manual:') as is_manual, coalesce(b.made_by = x.person_id, false) as made_by_me,
         case when exists (select 1 from bookings o join account_access y on y.account_id = o.account_id and y.person_id = x.person_id and y.access <> 'owner'
                           where o.id = b.refund_of_id and o.user_id = b.user_id) then b.refund_of_id end as refund_of_id,
         exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id) as has_lines
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id where x.access <> 'owner';

create or replace view shared_merchants as
  select distinct x.person_id, m.id, m.name, m.color, m.icon,
         (select encode(substring(p.sha256 from 1 for 4), 'hex') from merchant_pictures p where p.user_id = m.user_id and p.merchant_id = m.id) as picture_version
  from account_access x join bookings b on b.account_id = x.account_id and b.user_id = x.owner_id and b.made_by is null
  join merchants m on m.id = b.merchant_id and m.user_id = b.user_id where x.access <> 'owner';

create or replace view shared_contracts as
  select s.person_id, s.owner_id, s.id, case when s.shared_n = s.total_n then 'full' else 'partial' end as visibility
  from (select o.user_id as owner_id, o.contract_id as id, x.person_id, count(*) as shared_n,
               (select count(*) from bookings t where t.contract_id = o.contract_id and t.user_id = o.user_id and t.made_by is null and t.day >= current_date - 365) as total_n
        from bookings o join account_access x on x.account_id = o.account_id and x.access <> 'owner'
        where o.contract_id is not null and o.made_by is null and o.day >= current_date - 365
        group by o.user_id, o.contract_id, x.person_id) s;
