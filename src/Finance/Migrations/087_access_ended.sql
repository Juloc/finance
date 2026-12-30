-- A person whose access ended (the hub's "access ended", a block): no runner job starts anything for them until they sign in anew (AUTH-14). The first new session takes the mark away;
-- a deleted person takes it along.
create table access_ended (
  user_id  uuid primary key references users (id) on delete cascade,
  ended_at timestamptz not null default now()
);

create function access_ended_over() returns trigger language plpgsql as $$
begin
  delete from access_ended where user_id = new.user_id;
  return new;
end $$;
create trigger access_ended_over after insert on sessions for each row execute function access_ended_over();

-- the ONE question of the runner's jobs: a blocked person and one the hub ended count too, also without a mark
create function access_halted(p uuid) returns boolean language sql stable as $$
  select exists (select 1 from access_ended where user_id = p) or exists (select 1 from users where id = p and (state = 'blocked' or hub_ended_at is not null))
$$;
