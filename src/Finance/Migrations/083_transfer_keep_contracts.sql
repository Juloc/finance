-- A planned transfer (14.17) can leave on its account what the contracts of that account take until the next salary. Existing plans stay as they are.
alter table transfer_plans add column keep_contracts boolean not null default false;
