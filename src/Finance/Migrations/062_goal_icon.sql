-- The sign of a savings goal, one of the symbols a category may have; null shows the piggy bank.
alter table savings_goals add column icon text check (length(icon) between 1 and 40);
