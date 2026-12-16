-- "Nein" to a budget proposal on Budgets: a category the person does not want a budget offered for. One row per person and category; it goes with the category.
create table budget_proposal_dismissals (
  user_id uuid not null references users (id) on delete cascade,
  category_id uuid not null, dismissed_at timestamptz not null,
  primary key (user_id, category_id),
  foreign key (category_id, user_id) references categories (id, user_id) on delete cascade
);
