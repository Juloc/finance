-- The runner's own jobs (ARCHITECTURE 6.3). They belong to no person: this table holds a job's name and its times, never the data of anybody,
-- so it is the one table of the app without a user_id.
create table job_state (
  job text primary key,
  next_run_at timestamptz not null,
  last_started_at timestamptz, last_finished_at timestamptz,
  failures int not null default 0, error_code text
);
