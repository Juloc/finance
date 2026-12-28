-- Which account counts in which figure ("Was zählt wo", ARCHITECTURE 16.13). in_net_worth and in_sum are there already.
-- in_free: "Frei bis zum Gehalt"; null follows the rule (the current accounts), so an account that is added later counts too. in_forecast: whether the forecast begins with it. in_spending: whether its bookings count as spending and income.
alter table accounts add column in_free boolean;
alter table accounts add column in_forecast boolean not null default true;
alter table accounts add column in_spending boolean not null default true;
-- the person said what kind of account a bank's account is: a sync no longer takes the bank's word for it
alter table accounts add column kind_set boolean not null default false;
create index accounts_out_of_spending_idx on accounts (id) where not in_spending;

-- the accounts of "Frei" stood in the setting of the figure; now they are on the account, one place for all figures
update accounts a set in_free = (s.value -> 'accounts') ? a.id::text
from user_settings s where s.user_id = a.user_id and s.key = 'free.choice' and jsonb_typeof(s.value -> 'accounts') = 'array' and a.kind in ('current', 'savings', 'cash', 'wallet');
update user_settings set value = value - 'accounts' where key = 'free.choice' and value ? 'accounts';

-- every row that counts, of all accounts: what the taxes look at
create view all_counted_rows as
  select b.user_id, b.id as booking_id, l.id as line_id, b.account_id, b.day, b.status, l.amount, b.currency,
         l.category_id, b.merchant_id, null::uuid as original_account_id
  from bookings b join booking_lines l on l.booking_id = b.id and l.user_id = b.user_id
  where not b.is_ignored and not b.is_transfer
  union all
  select b.user_id, b.id, null, b.account_id, b.day, b.status, b.amount, b.currency,
         case when b.refund_of_id is null then b.category_id else orig.category_id end, b.merchant_id, orig.account_id
  from bookings b
  left join lateral (select o.account_id, coalesce((select l.category_id from booking_lines l where l.booking_id = o.id and l.user_id = o.user_id
                                                    order by abs(l.amount) desc, l.sort, l.id limit 1), o.category_id) as category_id
                     from bookings o where o.id = b.refund_of_id) orig on b.refund_of_id is not null
  where not b.is_ignored and not b.is_transfer
    and not exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id);

-- the same without the accounts the person took out of spending and income: every other sum. The accounts left out are few and do not depend on the row, so they are read once.
create or replace view counted_rows as
  select user_id, booking_id, line_id, account_id, day, status, amount, currency, category_id, merchant_id, original_account_id
  from all_counted_rows where account_id not in (select id from accounts where not in_spending);
