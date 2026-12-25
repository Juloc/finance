-- When a loan began and with what amount (both optional, no backfill): the net worth counts a loan from its beginning, not from its first entered figure.
alter table loans add column started_on date;
alter table loans add column original_amount numeric check (original_amount > 0);
