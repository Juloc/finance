-- An effect of a run carries its owner like every other pointer (ARCHITECTURE 1): the run and the booking must both be the person's own, so a row
-- of one person can never name the run or the booking of another. Both go with their run or their booking, as before.
alter table import_effects drop constraint import_effects_run_id_fkey;
alter table import_effects add foreign key (run_id, user_id) references import_runs (id, user_id) on delete cascade;
alter table import_effects add foreign key (booking_id, user_id) references bookings (id, user_id) on delete cascade;
