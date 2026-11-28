-- A balance that an import anchored (ARCHITECTURE 4) names its run, so the rollback takes it back together with the bookings; import_effects
-- holds bookings only (slice 1c). The pointer carries the owner like every other one (ARCHITECTURE 1).
alter table import_runs add unique (id, user_id);
alter table balances add column import_run_id uuid;
alter table balances add foreign key (import_run_id, user_id) references import_runs (id, user_id) on delete set null (import_run_id);
