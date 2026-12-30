-- Doubled bookings and accounts put together, and the way back (ARCHITECTURE 16.16). Every row a merge changes is kept as it was and as it left it, written by a trigger that only speaks inside a merge
-- (the transaction sets finance.merge), so what a foreign key does by itself (cascade, set null) is kept too. Undo data, not in the export; it goes after 30 days.
create table merges (
  id uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('bookings', 'accounts')),
  account_id uuid not null,          -- the account that stays
  gone_account_id uuid,              -- the account that went (kind 'accounts'); no foreign keys: a record of the past
  name text not null,                -- what the history says it was about
  pairs int not null,
  created_at timestamptz not null, undone_at timestamptz,
  unique (id, user_id)
);
create index merges_user_idx on merges (user_id, created_at desc);

create table merge_journal (
  merge_id uuid not null,
  user_id uuid not null,
  seq bigint generated always as identity,
  tbl text not null,
  old jsonb, new jsonb,
  primary key (merge_id, seq),
  foreign key (merge_id, user_id) references merges (id, user_id) on delete cascade
);

create function merge_journal_row() returns trigger language plpgsql as $$
declare before jsonb; after jsonb;
begin
  if tg_op <> 'INSERT' then before := to_jsonb(old); end if;
  if tg_op <> 'DELETE' then after := to_jsonb(new); end if;
  if before is distinct from after then
    insert into merge_journal (merge_id, user_id, tbl, old, new)
      select m.id, m.user_id, tg_table_name, before, after from merges m where m.id = nullif(current_setting('finance.merge', true), '')::uuid;
  end if;
  return null;
end $$;

-- every table that names an account or a booking, and what goes with those rows
do $$
declare t text;
begin
  foreach t in array array['accounts', 'balances', 'bookings', 'booking_lines', 'import_runs', 'import_effects', 'import_sources', 'import_dropped', 'bank_accounts', 'bank_raw_reports', 'source_dumps', 'booking_successors',
    'booking_collections', 'booking_ratings', 'booking_origins', 'transfer_rules', 'refund_dismissals', 'transfer_dismissals', 'contracts', 'contract_price_changes', 'contract_changes', 'contract_changes_ahead',
    'budget_accounts', 'loans', 'net_worth_parts', 'account_shares', 'account_ids', 'depot_trades', 'depot_snapshots', 'depot_snapshot_positions', 'depot_snapshot_unassigned', 'depot_booking_dismissals',
    'loan_balances', 'asset_debts', 'asset_contracts', 'contract_aliases', 'contract_merges', 'category_fill_effects', 'planned_payments', 'card_statements', 'card_statement_rows', 'card_plans', 'tax_candidates', 'tidy_step_bookings', 'transfer_plans', 'transfer_plan_parts', 'user_settings', 'hint_answers', 'hint_dismissals']
  loop
    execute format('create trigger merge_journal after insert or update or delete on %I for each row when (nullif(current_setting(''finance.merge'', true), '''') is not null) execute function merge_journal_row()', t);
  end loop;
end $$;

-- a row as it was, put back; a pointer to something that was deleted since is left empty, and a row that cannot be without it stays away
create function merge_put(p_table text, p_row jsonb) returns void language plpgsql as $$
declare cols text; data jsonb := p_row; broken text; k text; tries int := 0;
begin
  select string_agg(quote_ident(attname), ', ' order by attnum) into cols from pg_attribute where attrelid = p_table::regclass and attnum > 0 and not attisdropped and attgenerated = '' and attidentity = '';
  loop
    begin
      execute format('insert into %I (%s) select %s from jsonb_populate_record(null::%I, $1)%s', p_table, cols, cols, p_table, case when p_table in ('accounts', 'bookings') then '' else ' on conflict do nothing' end) using data;
      return;
    exception
      when foreign_key_violation then
        get stacked diagnostics broken = constraint_name;
        tries := tries + 1;
        if tries > 8 then return; end if;
        for k in select a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = any (c.conkey) where c.conname = broken and c.conrelid = p_table::regclass and a.attname <> 'user_id'
        loop
          data := jsonb_set(data, array[k], 'null');
          if p_table = 'bookings' and k in ('category_id', 'merchant_id', 'contract_id') then data := jsonb_set(data, array[replace(k, '_id', '_source')], 'null'); end if;
        end loop;
      when not_null_violation or check_violation then
        if p_table in ('accounts', 'bookings') then raise; end if;
        return;
    end;
  end loop;
end $$;

-- takes a merge back, the last change first. A column goes back only while it still is what the merge made it, so what was changed since stays; what a bank says of a booking goes back always (the next read says it again).
create function merge_undo(p_merge uuid, p_user uuid) returns void language plpgsql as $$
declare j record; pk text[]; found_by text; sets text; k text;
  bank constant text[] := array['status', 'booking_day', 'value_day', 'amount', 'currency', 'key', 'counterparty', 'counterparty_norm', 'purpose', 'mcc', 'counter_iban_token', 'counter_iban_last4', 'raw'];
begin
  for j in select tbl, old, new from merge_journal where merge_id = p_merge and user_id = p_user order by seq desc loop
    if j.new is null then perform merge_put(j.tbl, j.old); continue; end if;
    select array_agg(a.attname::text) into pk from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any (i.indkey) where i.indrelid = j.tbl::regclass and i.indisprimary;
    if pk is null then found_by := 'to_jsonb(t) = $1';
    else select string_agg(format('t.%I = r.%I', c, c), ' and ') into found_by from unnest(pk) c;
    end if;
    if j.old is null then
      if pk is null then execute format('delete from %I t where to_jsonb(t) = $1', j.tbl) using j.new;
      else execute format('delete from %I t using jsonb_populate_record(null::%I, $1) r where %s', j.tbl, j.tbl, found_by) using j.new;
      end if;
      continue;
    end if;
    sets := null;
    for k in select e.key from jsonb_each(j.old) e join pg_attribute a on a.attrelid = j.tbl::regclass and a.attname = e.key and a.attgenerated = '' and a.attidentity = '' where e.value is distinct from j.new -> e.key loop
      sets := concat_ws(', ', sets, case when j.tbl = 'bookings' and k = any (bank) then format('%I = o.%I', k, k)
        else format('%I = case when to_jsonb(t.%I) is not distinct from ($1 -> %L) then o.%I else t.%I end', k, k, k, k, k) end);
    end loop;
    if sets is null then continue; end if;
    begin
      if pk is null then execute format('update %I t set %s from jsonb_populate_record(null::%I, $2) o where to_jsonb(t) = $1', j.tbl, sets, j.tbl) using j.new, j.old;
      else execute format('update %I t set %s from jsonb_populate_record(null::%I, $1) r, jsonb_populate_record(null::%I, $2) o where %s', j.tbl, sets, j.tbl, j.tbl, found_by) using j.new, j.old;
      end if;
    exception when foreign_key_violation then null;      -- it points at what was deleted since: left as it is
    end;
  end loop;
end $$;
