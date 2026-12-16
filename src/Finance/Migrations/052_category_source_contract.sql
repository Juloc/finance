-- A booking that pays a contract with a category gets that category, and its source says so (ARCHITECTURE 13.2): 'contract' is an automatic decision like 'rule', 'learned' and 'catalog',
-- so a person's own work ('manual', 'import') still beats it and "Prüfen" still offers it for confirming. Additive: no row changes.
alter table bookings drop constraint bookings_category_source_check;
alter table bookings add constraint bookings_category_source_check check (category_source in ('manual','import','rule','learned','catalog','contract'));
