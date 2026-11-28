-- The readers of slice 1d (ARCHITECTURE 5). One file can hold several accounts (a Finanzguru export, a statement file): every account of it is a
-- run of its own, under its own lock, and the runs of one upload share upload_id, so the page can change the mapping of the whole file at once.
alter table import_runs add column upload_id uuid;
create index import_runs_upload_idx on import_runs (user_id, upload_id);
-- An account the file named and nobody had yet is made by the apply; the rollback deletes it again when nothing is left on it.
alter table import_runs add column made_account boolean not null default false;
-- The column roles a person chose for a bank's CSV layout (the source key is a fingerprint of its header line), remembered with the account.
alter table import_sources add column layout jsonb;
