-- "Verlängert sich um … Monate" (ARCHITECTURE 14.2): by how many months a term after the first one renews. Null is as before: by the payment rhythm.
alter table contracts add column renew_months int check (renew_months between 1 and 120);
