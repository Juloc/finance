-- Who decided a booking's merchant (like category_source): null or 'rule' is the spellings' (the assigner decides it again), 'import' (a file's name chosen in Doppelte), 'manual' and 'provider' are the person's and stay.
-- shown_day and shown_purpose are the person's own labels over the bank's day and purpose (which are never changed): the pages show them where set, and every sum and sort keeps the bank's day.
alter table bookings
  add column merchant_source text check (merchant_source in ('rule','import','manual','provider')),
  add column shown_day date,
  add column shown_purpose text check (length(shown_purpose) <= 2000);
-- an import records what it named on an existing booking, so its rollback can put it back
alter table import_effects drop constraint import_effects_effect_check;
alter table import_effects add constraint import_effects_effect_check check (effect in ('created','enriched','named'));
