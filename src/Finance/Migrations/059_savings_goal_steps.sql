-- Sparziele: the course of a goal. A step says what "saved" was from then on; one is written when a goal is made and whenever the figure really changes.
alter table savings_goals add constraint savings_goals_user_id_key unique (user_id, id);
create table savings_goal_steps (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  goal_id uuid not null,
  at timestamptz not null,
  saved numeric not null check (saved >= 0),
  foreign key (user_id, goal_id) references savings_goals (user_id, id) on delete cascade
);
create index savings_goal_steps_idx on savings_goal_steps (user_id, goal_id, at);
-- all that is truly known of a goal that is there: what it says now, and since when it says so
insert into savings_goal_steps (id, user_id, goal_id, at, saved) select gen_random_uuid(), user_id, id, updated_at, saved from savings_goals;
