-- Die geführte Einrichtung (docs/PAGES.md, Einrichtung): what a person chose and marked, nothing that can be computed. Whether a step is done is read from what exists (profile, connections, runs), never stored.
create table setup_progress (
  user_id uuid primary key references users (id) on delete cascade,
  way text check (way in ('eb','fints','both')),
  marks jsonb not null default '{}',     -- step key -> 'skipped' | 'confirmed' (the steps that have no check of their own)
  dismissed boolean not null default false,
  created_at timestamptz not null, updated_at timestamptz not null
);
