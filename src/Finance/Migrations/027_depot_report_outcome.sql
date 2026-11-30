-- Review of milestone 5 (ARCHITECTURE 15.11): a report that gave no holding is no empty snapshot (that valued the depot at 0 and called it complete); it is marked read with its problem, and the net worth
-- names the depot until a later snapshot exists. Also the snapshot's link to its report is composite, like every other key that names a person's row (DATA-03).
alter table bank_raw_reports add column read_problem text check (read_problem in ('empty', 'unreadable'));
alter table bank_raw_reports add constraint bank_raw_reports_id_user unique (id, user_id);
alter table depot_snapshots drop constraint depot_snapshots_report_id_fkey;
alter table depot_snapshots add foreign key (report_id, user_id) references bank_raw_reports (id, user_id) on delete set null (report_id);
