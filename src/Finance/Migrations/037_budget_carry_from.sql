-- "From this period" stores the day of the save in carry_from (PW-2), as "from a date" stores its date: so carry_from may be set for this_period too.
-- A "from a date" budget still needs its date; the other way round is no longer an error.
alter table budgets drop constraint budgets_check1;
alter table budgets add constraint budgets_carry_from_check check (carry_start <> 'from_date' or carry_from is not null);
