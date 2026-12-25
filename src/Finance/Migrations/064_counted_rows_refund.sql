-- The view every sum reads: the booking a refund belongs to is found by its id alone. Its key (refund_of_id, user_id) already binds it to the same person. With the person in the condition as well, a database whose statistics
-- did not know a person's many new bookings yet (just imported) read all of them anew for every row, and a page or a file waited longer than its time limit. Columns and rows are the same.
create or replace view counted_rows as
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
