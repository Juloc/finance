-- A project (one span from a first to a last day, never repeated), an upper limit of what a budget collects, an overspend that is taken off without collecting the rest, and a rest that goes to a savings goal (ARCHITECTURE 14.2).
alter table budgets drop constraint budgets_period_check, drop constraint budgets_carry_check, drop constraint budgets_check;
alter table budgets add constraint budgets_period_check check (period in ('weekly','biweekly','monthly','quarterly','yearly','pay_cycle','custom','project')),
  add constraint budgets_carry_check check (carry in ('off','positive','negative','full')),
  add constraint budgets_length_check check ((period in ('custom', 'project')) = (length_days is not null)),
  add constraint budgets_project_check check (period <> 'project' or (anchor_on = starts_on and ends_on = starts_on + length_days - 1 and starts_on is not null and ends_on is not null and carry = 'off')),
  add column carry_cap numeric check (carry_cap >= 0),
  -- where what is left of a closed period goes, and the first day it holds for: nothing older is ever moved
  add column rest_goal_id uuid, add column rest_since date,
  add constraint budgets_rest_goal_fkey foreign key (user_id, rest_goal_id) references savings_goals (user_id, id) on delete set null (rest_goal_id);
create index budgets_rest_goal_idx on budgets (user_id, rest_goal_id) where rest_goal_id is not null;
-- one row per closed period that was looked at, also when nothing was left: a period goes to its goal once, whatever is corrected later
create table budget_rests (
  user_id uuid not null references users (id) on delete cascade,
  budget_id uuid not null,
  period_start date not null,
  goal_id uuid,
  amount numeric not null check (amount >= 0),
  at timestamptz not null,
  primary key (budget_id, period_start),
  foreign key (budget_id, user_id) references budgets (id, user_id) on delete cascade,
  foreign key (user_id, goal_id) references savings_goals (user_id, id) on delete set null (goal_id)
);
create index budget_rests_user_idx on budget_rests (user_id, budget_id, period_start desc);
create index budget_rests_goal_idx on budget_rests (user_id, goal_id) where goal_id is not null;
