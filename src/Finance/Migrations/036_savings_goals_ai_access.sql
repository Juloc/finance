-- Sparziele (docs/plans/AI-TOOLS-GOALS.md): what a person saves for. "saved" is typed by the person (no link to an account); nothing here moves money.
create table savings_goals (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 1 and 80),
  target numeric not null check (target > 0),
  currency char(3) not null check (currency ~ '^[A-Z]{3}$'),
  saved numeric not null default 0 check (saved >= 0),
  due date,
  created_at timestamptz not null,
  updated_at timestamptz not null
);
create index savings_goals_user_idx on savings_goals (user_id);

-- "KI darf meine Finanzen lesen": the person's switch for the tool door (a stopgap of the app until the base has its own per-app tool switch). No row means off.
create table ai_access (
  user_id uuid primary key references users (id) on delete cascade,
  enabled boolean not null,
  changed_at timestamptz not null
);
