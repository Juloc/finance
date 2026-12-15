-- Loan kinds 'overdraft' (Dispo / Rahmenkredit: the interest on the balance, no plan) and 'zero' (0 % financing: the payment is all principal).
-- An overdraft has a rate and no payment, so the rate no longer has to come with the plan: payment, cycle and first day still come all together or not at all,
-- and a payment needs a rate. The two checks of 021_loans.sql carry generated names; they are found by what they say.
do $$
declare c record;
begin
  for c in select conname from pg_constraint where conrelid = 'loans'::regclass and contype = 'c'
           and (pg_get_constraintdef(oid) like '%''installment''%' or pg_get_constraintdef(oid) like '%interest_rate IS NULL%')
  loop execute format('alter table loans drop constraint %I', c.conname); end loop;
end $$;
alter table loans add constraint loans_kind_check check (kind in ('installment','mortgage','private','other','overdraft','zero'));
alter table loans add constraint loans_plan_check check ((payment is null) = (cycle is null) and (cycle is null) = (first_payment_on is null) and (payment is null or interest_rate is not null));
