-- What a bank's depot report names and no security could be made of (no ISIN and no WKN, or no quantity to read): it stands beside the snapshot, is shown as not assigned and makes the depot's value incomplete.
create table depot_snapshot_unassigned (
  id uuid primary key, user_id uuid not null references users (id) on delete cascade, snapshot_id uuid not null,
  name text not null check (length(name) <= 200),              -- '' when the bank gave no name
  quantity numeric, market_value numeric, value_currency char(3),
  foreign key (snapshot_id, user_id) references depot_snapshots (id, user_id) on delete cascade
);
create index depot_snapshot_unassigned_idx on depot_snapshot_unassigned (snapshot_id);
-- the newest report of every depot is read once more, so a holding that was left out before shows now (the job replaces the positions of that day)
update bank_raw_reports r set read_at = null, read_problem = null
where r.read_at is not null and r.read_problem is null
  and r.id = (select x.id from bank_raw_reports x where x.user_id = r.user_id and x.account_id = r.account_id order by x.captured_at desc, x.id desc limit 1);
