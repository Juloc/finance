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
  rolled_back uuid[] not null default '{}',   -- the import runs that were taken back before it; one taken back since stays taken back when the merge is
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

-- A row as it was, put back: the columns it was stored with (a column added since takes its default, one dropped since is gone). A pointer to something that was deleted since is left empty, and a row that
-- cannot be without it stays away, as what it belonged to does. Every other reason a row cannot be put back is an error, which fails the whole way back.
create function merge_put(p_table text, p_row jsonb) returns void language plpgsql as $$
declare cols text; data jsonb := p_row; broken text; k text; tries int := 0; emptied boolean := false;
begin
  select string_agg(quote_ident(attname), ', ' order by attnum) into cols from pg_attribute where attrelid = p_table::regclass and attnum > 0 and not attisdropped and attgenerated = '' and attidentity = '' and p_row ? attname::text;
  loop
    begin
      execute format('insert into %I (%s) select %s from jsonb_populate_record(null::%I, $1)%s', p_table, cols, cols, p_table, case when p_table in ('accounts', 'bookings') then '' else ' on conflict do nothing' end) using data;
      return;
    exception
      when foreign_key_violation then
        get stacked diagnostics broken = constraint_name;
        tries := tries + 1;
        if tries > 8 then raise; end if;
        for k in select a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = any (c.conkey) where c.conname = broken and c.conrelid = p_table::regclass and a.attname <> 'user_id'
        loop
          data := jsonb_set(data, array[k], 'null');
          emptied := true;
          if p_table = 'bookings' and k in ('category_id', 'merchant_id', 'contract_id') then data := jsonb_set(data, array[replace(k, '_id', '_source')], 'null'); end if;
        end loop;
      when not_null_violation or check_violation then
        if not emptied or p_table in ('accounts', 'bookings') then raise; end if;
        return;
    end;
  end loop;
end $$;

-- the columns that only make sense together: they go back together or not at all
create function merge_group(p_column text) returns text[] language sql immutable as $$
  select coalesce((select g from (values (array['transfer_id', 'is_transfer', 'transfer_source']), (array['category_id', 'category_source', 'category_by_guest']), (array['state', 'accepted_at']), (array['contract_id', 'contract_source']),
    (array['merchant_id', 'merchant_source']), (array['keep_iban', 'iban_sealed']), (array['iban_token', 'iban_last4'])) v (g) where p_column = any (g)), array[p_column])
$$;

-- takes a merge back, the last change first, one stretch of the journal at a call (from the newest down, so that no statement runs long). A column goes back only while it still is what the merge made it, so what was changed since stays; what a bank says of a booking goes back always (the next read says it again).
create function merge_undo(p_merge uuid, p_user uuid, p_after bigint, p_upto bigint) returns void language plpgsql as $$
declare j record; pk text[]; pk_of text; found_by text; sets text; k text; changed text[]; left_out text[]; more text[]; broken text; now_mode text; made_mode text; kept uuid; was jsonb; partial jsonb;
  bank constant text[] := array['status', 'booking_day', 'value_day', 'amount', 'currency', 'key', 'counterparty', 'counterparty_norm', 'purpose', 'mcc', 'counter_iban_token', 'counter_iban_last4', 'raw'];
begin
  select account_id into kept from merges where id = p_merge and user_id = p_user;
  for j in select tbl, old, new from merge_journal where merge_id = p_merge and user_id = p_user and seq > p_after and seq <= p_upto order by seq desc loop
    was := j.old;
    if j.new is null then
      -- a share comes back on the account that comes back only while it stands on the merged one, and with no more than it has there now
      if j.tbl = 'account_shares' then
        select s.mode into now_mode from account_shares s where s.account_id = kept and s.person_id = (was ->> 'person_id')::uuid;
        if now_mode is null then continue; end if;
        select e.new ->> 'mode' into made_mode from merge_journal e where e.merge_id = p_merge and e.user_id = p_user and e.tbl = 'account_shares' and e.old is null and e.new ->> 'person_id' = was ->> 'person_id';
        if made_mode is distinct from null and made_mode is distinct from now_mode then was := jsonb_set(was, '{mode}', to_jsonb(now_mode)); end if;
      end if;
      perform merge_put(j.tbl, was);
      continue;
    end if;
    -- the rows of one table come in a row, so its key is read once for all of them
    if pk_of is distinct from j.tbl then
      pk_of := j.tbl;
      select array_agg(a.attname::text) into pk from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any (i.indkey) where i.indrelid = j.tbl::regclass and i.indisprimary;
      select string_agg(format('t.%I = r.%I', c, c), ' and ') into found_by from unnest(pk) c;
    end if;
    if pk is null then
      -- without a key the row is found by what it was, in the columns it still has
      select jsonb_object_agg(e.key, e.value) into partial from jsonb_each(j.new) e join pg_attribute a on a.attrelid = j.tbl::regclass and a.attname = e.key and not a.attisdropped;
      found_by := 'to_jsonb(t) @> $1';
    else
      partial := j.new;
    end if;
    if j.old is null then
      if pk is null then execute format('delete from %I t where %s', j.tbl, found_by) using partial;
      else execute format('delete from %I t using jsonb_populate_record(null::%I, $1) r where %s', j.tbl, j.tbl, found_by) using j.new;
      end if;
      continue;
    end if;
    select array_agg(e.key) into changed from jsonb_each(j.old) e join pg_attribute a on a.attrelid = j.tbl::regclass and a.attname = e.key and a.attgenerated = '' and a.attidentity = '' where e.value is distinct from j.new -> e.key;
    left_out := '{}';
    loop
      sets := null;
      foreach k in array coalesce(changed, '{}') loop
        if k = any (left_out) then continue; end if;
        sets := concat_ws(', ', sets, case when j.tbl = 'bookings' and k = any (bank) then format('%I = o.%I', k, k)
          else format('%I = case when %s then o.%I else t.%I end', k,
            (select string_agg(format('coalesce(to_jsonb(t.%I), ''null''::jsonb) = ($1 -> %L)', c, c), ' and ') from unnest(merge_group(k)) c where c = any (changed)), k, k) end);
      end loop;
      exit when sets is null;
      begin
        if pk is null then execute format('update %I t set %s from jsonb_populate_record(null::%I, $2) o where to_jsonb(t) @> $3', j.tbl, sets, j.tbl) using j.new, j.old, partial;
        else execute format('update %I t set %s from jsonb_populate_record(null::%I, $1) r, jsonb_populate_record(null::%I, $2) o where %s', j.tbl, sets, j.tbl, j.tbl, found_by) using j.new, j.old;
        end if;
        exit;
      exception when foreign_key_violation then
        -- it points at what was deleted since: that pointer and what goes with it are left as they are, the rest goes back
        get stacked diagnostics broken = constraint_name;
        select array_agg(g) into more from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = any (c.conkey), unnest(merge_group(a.attname::text)) g
          where c.conname = broken and c.conrelid = j.tbl::regclass and a.attname = any (changed) and not g = any (left_out);
        if more is null then raise; end if;
        left_out := left_out || more;
      end;
    end loop;
  end loop;
  if p_after > 0 then return; end if;
  -- a link whose other side was deleted since is none; only the links the merge touched are looked at, each once
  with links as materialized (select distinct (e.old ->> 'transfer_id')::uuid as id from merge_journal e where e.merge_id = p_merge and e.user_id = p_user and e.tbl = 'bookings' and e.old ->> 'transfer_id' is not null),
    lone as materialized (select (array_agg(b.id))[1] as id from bookings b join links l on l.id = b.transfer_id where b.user_id = p_user group by b.transfer_id having count(*) = 1)
  update bookings x set transfer_id = null, is_transfer = coalesce(x.transfer_source, 'auto') <> 'auto', transfer_source = case when x.transfer_source = 'auto' then null else x.transfer_source end
  from lone where x.user_id = p_user and x.id = lone.id;
end $$;
