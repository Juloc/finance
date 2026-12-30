using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Secrets;

namespace Finance.Merges;

/// <summary>
/// Puts doubled bookings and doubled accounts together and takes it back (ARCHITECTURE 16.16), inside the transaction of the caller, after <see cref="LockAsync"/>. Every statement names the person; an id that is not theirs
/// finds nothing. Nothing is deleted by a foreign key on its own: what hangs on a row that goes is moved or deleted here first, and a test walks the keys so a new one turns it red.
/// </summary>
public sealed class MergeStore(SecretBox box, TimeProvider time)
{
    public const int KeptDays = 30;

    /// <summary>Every pointer at a booking or an account that the merge moves, ends or (where noted) takes along (ARCHITECTURE 16.16). A test compares it with the database.</summary>
    public static readonly string[] Handled =
    [
        "account_ids.account_id", "account_shares.account_id", "accounts.counts_as_id", "balances.account_id", "bank_accounts.account_id", "bank_raw_reports.account_id", "booking_collections.booking_id", "booking_lines.booking_id",
        "booking_origins.booking_id", "booking_ratings.booking_id", "booking_successors.account_id", "booking_successors.new_id", "bookings.account_id", "bookings.ended_by_id", "bookings.refund_of_id", "budget_accounts.account_id",
        "card_plans.account_id", "card_plans.booking_id", "card_statements.account_id", "category_fill_effects.booking_id", "contract_changes_ahead.account_id", "contract_price_changes.evidence_id", "contracts.account_id",
        "depot_booking_dismissals.booking_id", "depot_snapshots.account_id", "depot_trades.account_id", "depot_trades.booking_id", "import_dropped.account_id", "import_effects.booking_id", "import_runs.account_id",
        "import_sources.account_id", "loans.account_id", "net_worth_parts.account_id", "planned_payments.account_id", "planned_payments.booking_id", "refund_dismissals.original_id", "refund_dismissals.refund_id",
        "source_dumps.account_id", "tax_candidates.booking_id", "tidy_step_bookings.booking_id", "transfer_dismissals.a_booking_id", "transfer_dismissals.b_booking_id", "transfer_plan_parts.to_account_id",
        "transfer_plans.from_account_id", "transfer_rules.account_id", "transfer_rules.target_account_id",
    ];

    /// <summary>The same locks as a sync and an import take: the person's, then every account's.</summary>
    public static async Task LockAsync(SqlTx tx, Guid userId, CancellationToken ct)
    {
        var db = new Finance.Logic.TxDb(tx);
        await PersonLock.TakeAsync(db, userId, ct);
        await AccountLock.TakeAllAsync(db, userId, ct);
    }

    /// <summary>Begins a merge: from here to <see cref="EndAsync"/> every change is kept for the way back.</summary>
    public async Task<Guid> BeginAsync(SqlTx tx, Guid userId, string kind, Guid accountId, Guid? goneId, string name, int pairs, CancellationToken ct)
    {
        var id = Ids.New();
        await tx.ExecAsync("insert into merges (id, user_id, kind, account_id, gone_account_id, name, pairs, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct, id, userId, kind, accountId, goneId, name, pairs, time.GetUtcNow());
        await tx.ExecAsync("select set_config('finance.merge', $1::text, true)", ct, id.ToString());
        return id;
    }

    public static async Task EndAsync(SqlTx tx, CancellationToken ct) => await tx.ExecAsync("select set_config('finance.merge', '', true)", ct);

    private const string Pairs = "merge_pairs";

    /// <summary>Makes one booking of each pair: the row that stays takes the bank's key, days, words and raw answer and everything the other had of the person's; the other is gone.</summary>
    public async Task PutTogetherAsync(SqlTx tx, Guid userId, IReadOnlyList<DoublePair> pairs, CancellationToken ct)
    {
        if (pairs.Count == 0) return;
        await tx.ExecAsync($"create temp table {Pairs} (keep uuid primary key, gone uuid unique not null, bank_is_gone boolean not null) on commit drop", ct);
        await tx.ExecAsync($"insert into {Pairs} select * from unnest($1::uuid[], $2::uuid[], $3::bool[])", ct,
            pairs.Select(p => p.Keep.Id).ToArray(), pairs.Select(p => p.Gone.Id).ToArray(), pairs.Select(p => ReferenceEquals(p.Gone, p.Bank)).ToArray());
        await tx.ExecAsync($"analyze {Pairs}", ct);
        async Task Run(string sql, params object?[] args) => await tx.ExecAsync(sql, ct, [userId, .. args]);
        var now = time.GetUtcNow();

        // a transfer the app linked by itself on the row that goes, where the one that stays has its own say: the partner is an ordinary booking again
        await Run($"""
            update bookings x set transfer_id = null, is_transfer = coalesce(x.transfer_source, 'auto') <> 'auto', transfer_source = case when x.transfer_source = 'auto' then null else x.transfer_source end
            where x.user_id = $1 and x.id not in (select keep from {Pairs}) and x.transfer_id in (select g.transfer_id from {Pairs} m join bookings g on g.user_id = $1 and g.id = m.gone join bookings k on k.user_id = $1 and k.id = m.keep
              where g.transfer_id is not null and k.transfer_id is distinct from g.transfer_id and (k.transfer_id is not null or k.transfer_source = 'none'))
            """);
        await Run($"update booking_lines l set booking_id = m.keep from {Pairs} m where l.user_id = $1 and l.booking_id = m.gone");
        // a tax case: the decided one is kept (two decided ones contradict and are no pair), else the one that stays keeps its own
        await Run($"delete from tax_candidates t using {Pairs} m where t.user_id = $1 and t.booking_id = m.keep and {Decided("m.gone")}");
        await Run($"update tax_candidates t set booking_id = m.keep from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone and not exists (select 1 from tax_candidates o where o.user_id = $1 and o.booking_id = m.keep)");
        foreach (var (table, same) in new[] { ("booking_collections", "o.collection_id = t.collection_id"), ("booking_ratings", "true"), ("import_effects", "o.run_id = t.run_id"), ("category_fill_effects", "o.run_id = t.run_id"),
            ("tidy_step_bookings", "o.step_id = t.step_id"), ("depot_trades", "true"), ("planned_payments", "true") })
            await Run($"update {table} t set booking_id = m.keep from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone and not exists (select 1 from {table} o where o.user_id = $1 and o.booking_id = m.keep and {same})");
        await Run($"update card_plans t set booking_id = m.keep from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone");
        await Run($"update contract_price_changes t set evidence_id = m.keep from {Pairs} m where t.user_id = $1 and t.evidence_id = m.gone");
        await Run($"update booking_origins t set booking_id = m.keep from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone");
        await Run($"update booking_successors t set new_id = m.keep from {Pairs} m where t.user_id = $1 and t.new_id = m.gone");
        await Run($"update bookings b set refund_of_id = null where b.user_id = $1 and b.id in (select gone from {Pairs}) and b.refund_of_id in (select gone from {Pairs})");
        await Run($"update bookings b set ended_by_id = null where b.user_id = $1 and b.id in (select gone from {Pairs}) and b.ended_by_id in (select gone from {Pairs})");
        await Run($"update bookings b set refund_of_id = m.keep from {Pairs} m where b.user_id = $1 and b.refund_of_id = m.gone and b.id <> m.keep and b.id <> m.gone");
        await Run($"update bookings b set ended_by_id = m.keep from {Pairs} m where b.user_id = $1 and b.ended_by_id = m.gone and b.id <> m.keep and b.id <> m.gone");
        await Run($"""
            update contract_changes c set booking_ids = (select coalesce(jsonb_agg(coalesce(m.keep::text, e.id)), '[]'::jsonb) from jsonb_array_elements_text(c.booking_ids) e (id) left join {Pairs} m on m.gone::text = e.id)
            where c.user_id = $1 and c.booking_ids ?| (select array_agg(gone::text) from {Pairs})
            """);
        await Run($"insert into depot_booking_dismissals (user_id, booking_id, at) select $1, m.keep, d.at from depot_booking_dismissals d join {Pairs} m on m.gone = d.booking_id where d.user_id = $1 on conflict do nothing");
        await Run($"insert into refund_dismissals (user_id, refund_id, original_id) select $1, coalesce(a.keep, d.refund_id), coalesce(b.keep, d.original_id) from refund_dismissals d left join {Pairs} a on a.gone = d.refund_id left join {Pairs} b on b.gone = d.original_id where d.user_id = $1 and (a.gone is not null or b.gone is not null) on conflict do nothing");
        await Run($"""
            insert into transfer_dismissals (user_id, a_booking_id, b_booking_id, dismissed_at)
            select $1, least(x, y), greatest(x, y), dismissed_at from (select coalesce(a.keep, d.a_booking_id) as x, coalesce(b.keep, d.b_booking_id) as y, d.dismissed_at
              from transfer_dismissals d left join {Pairs} a on a.gone = d.a_booking_id left join {Pairs} b on b.gone = d.b_booking_id where d.user_id = $1 and (a.gone is not null or b.gone is not null)) p
            where x <> y on conflict do nothing
            """);
        await Run($"delete from hint_answers h using {Pairs} m where h.user_id = $1 and h.key like 'double%' and strpos(h.key, replace(m.gone::text, '-', '')) > 0");
        // what is left on a row that goes would be taken by its key on its own: it is deleted here, where it is kept for the way back
        foreach (var (table, column) in new[] { ("booking_collections", "booking_id"), ("booking_ratings", "booking_id"), ("import_effects", "booking_id"), ("category_fill_effects", "booking_id"), ("tidy_step_bookings", "booking_id"),
            ("tax_candidates", "booking_id"), ("depot_booking_dismissals", "booking_id"), ("refund_dismissals", "refund_id"), ("refund_dismissals", "original_id"), ("transfer_dismissals", "a_booking_id"), ("transfer_dismissals", "b_booking_id") })
            await Run($"delete from {table} t using {Pairs} m where t.user_id = $1 and t.{column} = m.gone");
        await Run($"update depot_trades t set booking_id = null from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone");
        await Run($"update planned_payments t set booking_id = null, state = 'open', met_source = null, met_at = null from {Pairs} m where t.user_id = $1 and t.booking_id = m.gone");

        await Run($"create temp table merge_gone on commit drop as select b.*, m.keep, m.bank_is_gone from {Pairs} m join bookings b on b.user_id = $1 and b.id = m.gone");
        await Run($"delete from bookings b using {Pairs} m where b.user_id = $1 and b.id = m.gone");

        string Bank(string column) => $"{column} = case when g.bank_is_gone then g.{column} else k.{column} end";
        static string Rank(string a, string source) => $"(case when {a}.{source} in ('manual', 'none', 'provider') then 4 when {a}.{source} = 'import' then 3 when {a}.{source} = 'auto' then 1 when {a}.{source} is not null then 2 else 0 end)";
        string Stronger(string source, params string[] columns) => string.Join(", ", columns.Select(c => $"{c} = case when {Rank("g", source)} > {Rank("k", source)} then g.{c} else k.{c} end"));
        await Run($"""
            update bookings k set {Bank("status")}, {Bank("booking_day")}, {Bank("value_day")}, {Bank("amount")}, {Bank("currency")}, {Bank("key")}, {Bank("counterparty")}, {Bank("counterparty_norm")}, {Bank("purpose")},
              {Bank("mcc")}, {Bank("counter_iban_token")}, {Bank("counter_iban_last4")},
              note = case when k.note = '' then g.note else k.note end,
              {Stronger("category_source", "category_id", "category_source")}, {Stronger("contract_source", "contract_id", "contract_source")}, {Stronger("merchant_source", "merchant_id", "merchant_source")},
              {Stronger("transfer_source", "transfer_id", "is_transfer", "transfer_source")},
              refund_of_id = coalesce(k.refund_of_id, g.refund_of_id), shown_day = coalesce(k.shown_day, g.shown_day), shown_purpose = coalesce(k.shown_purpose, g.shown_purpose), made_by = coalesce(k.made_by, g.made_by),
              is_ignored = k.is_ignored and g.is_ignored, first_seen_at = least(k.first_seen_at, g.first_seen_at), updated_at = $2
            from merge_gone g where k.user_id = $1 and k.id = g.keep
            """, now);

        // the raw answer is sealed to its row
        var raws = await tx.QueryAsync("select g.keep, g.id, g.raw from merge_gone g where g.user_id = $1 and g.bank_is_gone and g.raw is not null", r => (Keep: r.GetGuid(0), Gone: r.GetGuid(1), Raw: r.GetFieldValue<byte[]>(2)), ct, userId);
        var sealedAgain = raws.Select(r => (r.Keep, Raw: box.Open("bookings", "raw", r.Gone, r.Raw) is { } plain ? box.Seal("bookings", "raw", r.Keep, plain) : null)).Where(r => r.Raw is not null).ToArray();
        if (sealedAgain.Length > 0)
            await Run("update bookings b set raw = x.raw from unnest($2::uuid[], $3::bytea[]) as x (id, raw) where b.user_id = $1 and b.id = x.id", sealedAgain.Select(r => r.Keep).ToArray(), sealedAgain.Select(r => r.Raw!).ToArray());

        await Run($"insert into booking_successors (user_id, old_id, new_id, account_id, at) select $1, g.id, g.keep, b.account_id, $2 from merge_gone g join bookings b on b.user_id = $1 and b.id = g.keep where g.user_id = $1 on conflict do nothing", now);
        await tx.ExecAsync("drop table merge_gone", ct);
        await tx.ExecAsync($"drop table {Pairs}", ct);
    }

    private static string Decided(string booking) => $"exists (select 1 from tax_candidates d where d.user_id = $1 and d.booking_id = {booking} and (d.status <> 'suggested' or d.reviewed_at is not null))";

    /// <summary>
    /// The account of files goes into the bank's: its pairs become one booking each, everything that named it names the other, and it is gone. The bank's connection, balances and settings of the bank stay; the name, the group and
    /// what counts where come from the account of files, which is what the person set up.
    /// </summary>
    public async Task<Error?> JoinAsync(SqlTx tx, Guid userId, DoubleAccounts two, CancellationToken ct)
    {
        var (from, to) = (two.File.Id, two.Bank.Id);
        async Task Run(string sql, params object?[] args) => await tx.ExecAsync(sql, ct, [userId, from, to, .. args]);
        // one loan per account: two cannot become one
        if ((await tx.QueryAsync("select count(distinct account_id)::int from loans where user_id = $1 and account_id in ($2, $3)", r => r.GetInt32(0), ct, userId, from, to))[0] > 1)
            return Error.Conflict("merge.two_loans", "Both accounts have a loan of their own.");
        await PutTogetherAsync(tx, userId, [.. two.Pairs.Where(p => !p.Contradicts)], ct);
        if ((await tx.QueryAsync("select 1 from bookings a join bookings b on b.user_id = $1 and b.account_id = $3 and b.key = a.key where a.user_id = $1 and a.account_id = $2 limit 1", r => r.GetInt32(0), ct, userId, from, to)).Count > 0)
            return Error.Conflict("merge.same_key", "Both accounts hold a row of one and the same id that does not pair up.");

        // a transfer the app linked between the two halves of one account was none
        await Run("""
            update bookings x set transfer_id = null, is_transfer = coalesce(x.transfer_source, 'auto') <> 'auto', transfer_source = case when x.transfer_source = 'auto' then null else x.transfer_source end
            where x.user_id = $1 and x.transfer_id in (select a.transfer_id from bookings a join bookings b on b.user_id = $1 and b.transfer_id = a.transfer_id and b.account_id = $3 where a.user_id = $1 and a.account_id = $2)
            """);
        await Run("update bookings set account_id = $3 where user_id = $1 and account_id = $2");
        // the history before the bank's first figure is the file's; what the file says of later days is the bank's to say
        await Run("delete from balances where user_id = $1 and account_id = $2 and as_of >= coalesce((select min(as_of) from balances where user_id = $1 and account_id = $3), 'infinity'::date)");
        await Run("update balances set account_id = $3 where user_id = $1 and account_id = $2");
        foreach (var table in new[] { "import_runs", "import_sources", "source_dumps", "booking_successors", "import_dropped", "contracts", "planned_payments", "contract_changes_ahead", "depot_trades", "card_plans", "loans" })
            await Run($"update {table} set account_id = $3 where user_id = $1 and account_id = $2");
        await Run("update contract_changes set old_account_id = case when old_account_id = $2 then $3 else old_account_id end, new_account_id = case when new_account_id = $2 then $3 else new_account_id end where user_id = $1 and $2 in (old_account_id, new_account_id)");

        await Run("delete from bank_raw_reports r where r.user_id = $1 and r.account_id = $2 and exists (select 1 from bank_raw_reports o where o.user_id = $1 and o.account_id = $3 and o.body_mac = r.body_mac) and not exists (select 1 from depot_snapshots s where s.user_id = $1 and s.report_id = r.id)");
        await Run("update bank_raw_reports set account_id = $3 where user_id = $1 and account_id = $2");
        const string Taken = "select s.id from depot_snapshots s where s.user_id = $1 and s.account_id = $2 and exists (select 1 from depot_snapshots o where o.user_id = $1 and o.account_id = $3 and o.as_of = s.as_of)";
        await Run($"delete from depot_snapshot_positions where user_id = $1 and snapshot_id in ({Taken})");
        await Run($"delete from depot_snapshot_unassigned where user_id = $1 and snapshot_id in ({Taken})");
        await Run($"delete from depot_snapshots where user_id = $1 and id in ({Taken})");
        await Run("update depot_snapshots set account_id = $3 where user_id = $1 and account_id = $2");
        const string Statements = "select s.id from card_statements s where s.user_id = $1 and s.account_id = $2 and exists (select 1 from card_statements o where o.user_id = $1 and o.account_id = $3 and o.ends_on = s.ends_on)";
        await Run($"delete from card_statement_rows where user_id = $1 and statement_id in ({Statements})");
        await Run($"delete from card_statements where user_id = $1 and id in ({Statements})");
        await Run("update card_statements set account_id = $3 where user_id = $1 and account_id = $2");

        await Run("insert into budget_accounts (user_id, budget_id, account_id) select $1, budget_id, $3 from budget_accounts where user_id = $1 and account_id = $2 on conflict do nothing");
        await Run("delete from budget_accounts where user_id = $1 and account_id = $2");
        await Run("delete from net_worth_parts p where p.user_id = $1 and p.account_id = $2 and exists (select 1 from net_worth_parts o where o.user_id = $1 and o.account_id = $3 and o.day = p.day and o.currency = p.currency)");
        await Run("update net_worth_parts set account_id = $3 where user_id = $1 and account_id = $2");
        await Run("insert into account_ids (user_id, account_id, kind, token, last4, created_at) select $1, $3, kind, token, last4, created_at from account_ids where user_id = $1 and account_id = $2 on conflict do nothing");
        await Run("delete from account_ids where user_id = $1 and account_id = $2");
        // shares follow; the accounts are the person's own (checked above), which is what names their shares
        await Run("insert into account_shares (account_id, person_id, mode, state, invited_at, accepted_at) select $3, person_id, mode, state, invited_at, accepted_at from account_shares where account_id = $2 and exists (select 1 from accounts where user_id = $1 and id = $2) on conflict do nothing");
        await Run("delete from account_shares where account_id = $2 and exists (select 1 from accounts where user_id = $1 and id = $2)");

        await Run("delete from transfer_rules r where r.user_id = $1 and r.account_id = $2 and exists (select 1 from transfer_rules o where o.user_id = $1 and o.account_id = $3 and o.counterparty_norm = r.counterparty_norm and o.direction = r.direction)");
        await Run("update transfer_rules set account_id = $3 where user_id = $1 and account_id = $2");
        await Run("update transfer_rules set target_account_id = $3 where user_id = $1 and target_account_id = $2");
        await Run("delete from transfer_rules where user_id = $1 and account_id = $3 and target_account_id = $3 and $2::uuid is not null");
        // a planned transfer between the two halves moves nothing any more
        await Run("update transfer_plans set from_account_id = $3 where user_id = $1 and from_account_id = $2");
        await Run("update transfer_plan_parts set to_account_id = $3 where user_id = $1 and to_account_id = $2");
        await Run("delete from transfer_plan_parts x using transfer_plans p where x.user_id = $1 and p.user_id = $1 and p.id = x.plan_id and x.to_account_id = $3 and p.from_account_id = $3 and $2::uuid is not null");
        await Run("update transfer_plans p set deleted_at = $4 where p.user_id = $1 and p.deleted_at is null and p.from_account_id = $3 and $2::uuid is not null and not exists (select 1 from transfer_plan_parts x where x.user_id = $1 and x.plan_id = p.id)", time.GetUtcNow());

        await Run("delete from hint_answers where user_id = $1 and (strpos(key, replace($2::text, '-', '')) > 0 or strpos(key, $2::text) > 0) and $3::uuid is not null");
        await Run("delete from hint_dismissals where user_id = $1 and (strpos(key, replace($2::text, '-', '')) > 0 or strpos(key, $2::text) > 0) and $3::uuid is not null");
        await RenameInSettingsAsync(tx, userId, from, to, ct);

        await Run("update accounts set counts_as_id = null where user_id = $1 and id = $3 and counts_as_id in ($2, $3)");
        await Run("update accounts set counts_as_id = case when id = $3 then null else $3 end where user_id = $1 and counts_as_id = $2");
        await Run("""
            update accounts b set name = a.name, group_id = a.group_id, in_net_worth = a.in_net_worth, in_sum = a.in_sum, in_free = a.in_free, in_forecast = a.in_forecast, in_spending = a.in_spending,
              ai_hidden = a.ai_hidden or b.ai_hidden, kind = case when a.kind_set then a.kind else b.kind end, kind_set = a.kind_set or b.kind_set, is_active = a.is_active or b.is_active,
              counts_as_id = coalesce(b.counts_as_id, case when a.counts_as_id = b.id then null else a.counts_as_id end), iban_token = coalesce(b.iban_token, a.iban_token), iban_last4 = coalesce(b.iban_last4, a.iban_last4),
              bic = coalesce(b.bic, a.bic), institution = coalesce(nullif(b.institution, ''), a.institution), updated_at = $4
            from accounts a where a.user_id = $1 and a.id = $2 and b.user_id = $1 and b.id = $3
            """, time.GetUtcNow());

        // nothing may still name the account: a key the list above does not know would take its rows with the account, unseen
        var keys = await tx.QueryAsync(
            """
            select c.conrelid::regclass::text, a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = c.conkey[1]
            where c.contype = 'f' and c.confrelid = 'accounts'::regclass
            """, r => (Table: r.GetString(0), Column: r.GetString(1)), ct);
        foreach (var (table, column) in keys)
            if ((await tx.QueryAsync($"select 1 from {table} where {column} = $2 and exists (select 1 from accounts where user_id = $1 and id = $2) limit 1", r => r.GetInt32(0), ct, userId, from)).Count > 0)
                throw new InvalidOperationException($"{table}.{column} still names the account that goes");
        await Run("delete from accounts where user_id = $1 and id = $2 and $3::uuid is not null");
        return null;
    }

    /// <summary>Every stored setting that names the account that goes (start cards, own charts, the choices of "Frei" and the reserve, the accounts a budget had before) names the one that stays, each once.</summary>
    private static async Task RenameInSettingsAsync(SqlTx tx, Guid userId, Guid from, Guid to, CancellationToken ct)
    {
        var (a, b) = (from.ToString("D"), from.ToString("N"));
        var rows = await tx.QueryAsync("select key, value::text from user_settings where user_id = $1 and (strpos(value::text, $2) > 0 or strpos(value::text, $3) > 0)", r => (Key: r.GetString(0), Value: r.GetString(1)), ct, userId, a, b);
        foreach (var (key, value) in rows)
            await tx.ExecAsync("update user_settings set value = $3::text::jsonb, updated_at = now() where user_id = $1 and key = $2", ct, userId, key, Renamed(JsonNode.Parse(value), from, to)!.ToJsonString());
    }

    /// <summary>A value with every text that names <paramref name="from"/> naming <paramref name="to"/>; a list, or a list with commas, holds it once.</summary>
    public static JsonNode? Renamed(JsonNode? node, Guid from, Guid to)
    {
        switch (node)
        {
            case JsonObject o: return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Renamed(p.Value, from, to))));
            case JsonArray list:
                var (items, seen) = (new JsonArray(), new HashSet<string>(StringComparer.Ordinal));
                foreach (var item in list.Select(i => Renamed(i, from, to)))
                    if (item is not JsonValue v || !v.TryGetValue<string>(out var s) || seen.Add(s)) items.Add(item);
                return items;
            case JsonValue v when v.TryGetValue<string>(out var text):
                var named = text.Replace(from.ToString("D"), to.ToString("D"), StringComparison.Ordinal).Replace(from.ToString("N"), to.ToString("N"), StringComparison.Ordinal);
                return JsonValue.Create(named != text && named.Contains(',') ? string.Join(',', named.Split(',').Distinct(StringComparer.Ordinal)) : named);
            default: return node?.DeepClone();
        }
    }

    // ---- the way back

    /// <summary>A booking of the bank that stands beside the file's again, made from the row as it was (<c>to_jsonb(b) - 'day'</c>), without anything of the person's: that went back with the file's.</summary>
    private async Task<Guid> CopyAsync(SqlTx tx, Guid userId, Guid accountId, string row, CancellationToken ct)
    {
        var id = Ids.New();
        var copy = (JsonObject)JsonNode.Parse(row)!;
        var now = time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var own in new[] { "transfer_id", "refund_of_id", "category_id", "category_source", "merchant_id", "merchant_source", "transfer_source", "contract_id", "contract_source", "shown_day", "shown_purpose", "made_by", "ended_at", "ended_by_id" })
            copy[own] = null;
        (copy["id"], copy["account_id"], copy["note"], copy["is_ignored"], copy["is_transfer"], copy["first_seen_at"], copy["updated_at"]) = (id, accountId, "", false, false, now, now);
        if (!await Finance.Bookings.BookingWriter.PutBackAsync(new Finance.Logic.TxDb(tx), userId, copy.ToJsonString(), ct)) throw new InvalidOperationException("the bank's booking could not be made again");
        return id;
    }

    private sealed record BankVersion(Guid Id, string Key, bool ChangedByMerge, string Row);

    /// <summary>
    /// Takes a merge back: both bookings or both accounts as they were. What was changed since stays; what the bank brought since stays on the bank's account, and a payment the bank has said something new of keeps saying it.
    /// Only the newest merge of an account can be taken back.
    /// </summary>
    public async Task<Error?> UndoAsync(SqlTx tx, AppAuditStore audit, Guid userId, Guid mergeId, CancellationToken ct)
    {
        var found = await tx.QueryAsync("select account_id, gone_account_id, created_at, undone_at is not null from merges where user_id = $1 and id = $2 for update",
            r => (Account: r.GetGuid(0), Gone: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), At: r.Time(2), Undone: r.GetBoolean(3)), ct, userId, mergeId);
        if (found.Count == 0) return Error.NotFound();
        var m = found[0];
        if (m.Undone) return Error.Conflict("merge.undone", "This is already taken back.");
        if (m.At < time.GetUtcNow().AddDays(-KeptDays)) return Error.Conflict("merge.too_old", "This can be taken back for 30 days.");
        var later = await tx.QueryAsync("select 1 from merges where user_id = $1 and id <> $2 and undone_at is null and created_at >= $3 and (account_id in ($4, $5) or gone_account_id in ($4, $5)) limit 1",
            r => r.GetInt32(0), ct, userId, mergeId, m.At, m.Account, m.Gone ?? m.Account);
        if (later.Count > 0) return Error.Conflict("merge.not_latest", "Only the newest one can be taken back.");
        if ((await tx.QueryAsync("select 1 from accounts where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, m.Account)).Count == 0) return Error.Conflict("merge.account_gone", "The account is not there any more.");

        // the rows whose key is the bank's now and that the merge gave that key or moved: what the bank says of them today stays
        const string Changes = "with j as materialized (select (old ->> 'id')::uuid as id, old ->> 'key' as was, new ->> 'key' as became, old ->> 'account_id' as at_was, new ->> 'account_id' as at_became from merge_journal where merge_id = $2 and user_id = $1 and tbl = 'bookings' and old is not null and new is not null)";
        var bank = await tx.QueryAsync(
            $"""
             {Changes}
             select b.id, b.key, bool_or(j.was is distinct from j.became and b.key = j.became), (to_jsonb(b) - 'day')::text from j join bookings b on b.user_id = $1 and b.id = j.id
             where b.key ~ {DoubleStore.BankKeys} and (j.was is distinct from j.became or j.at_was is distinct from j.at_became) group by b.id
             """, r => new BankVersion(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetString(3)), ct, userId, mergeId);
        // taken over by the bank since the merge (a row of files has the bank's key now): it goes back as the file's, and the bank's stays beside it on the account
        var taken = await tx.QueryAsync($"{Changes} select distinct b.id from j join bookings b on b.user_id = $1 and b.id = j.id where b.key <> j.became and j.at_was is distinct from j.at_became", r => r.GetGuid(0), ct, userId, mergeId);
        var before = taken.Count == 0 ? [] : await tx.QueryAsync(
            "select distinct on (old ->> 'id') old::text from merge_journal where merge_id = $2 and user_id = $1 and tbl = 'bookings' and old is not null and (old ->> 'id')::uuid = any($3) order by old ->> 'id', seq",
            r => r.GetString(0), ct, userId, mergeId, taken.ToArray());

        await tx.QueryAsync("select merge_undo($2, $1)", r => 0, ct, userId, mergeId);

        const string BankColumns = "status, booking_day, value_day, amount, currency, key, counterparty, counterparty_norm, purpose, mcc, counter_iban_token, counter_iban_last4, raw";
        foreach (var old in before)
            await tx.ExecAsync($"update bookings b set ({BankColumns}) = (select {BankColumns} from jsonb_populate_record(null::bookings, $2::text::jsonb)) where b.user_id = $1 and b.id = ($2::text::jsonb ->> 'id')::uuid", ct, userId, old);
        var there = bank.Count == 0 ? [] : (await tx.QueryAsync("select key, id from bookings where user_id = $1 and account_id = $2 and key = any($3)", r => (Key: r.GetString(0), Id: r.GetGuid(1)), ct, userId, m.Account, bank.Select(v => v.Key).ToArray()))
            .ToDictionary(t => t.Key, t => t.Id, StringComparer.Ordinal);
        var (ids, rows, sealedAgain) = (new List<Guid>(), new List<string>(), new List<(Guid Id, byte[] Raw)>());
        foreach (var v in bank)
        {
            Guid target;
            if (there.TryGetValue(v.Key, out var found2)) target = found2;
            else if (!v.ChangedByMerge) target = await CopyAsync(tx, userId, m.Account, v.Row, ct);
            else continue;
            ids.Add(target);
            rows.Add(v.Row);
            // the raw answer is sealed to its row
            if (JsonNode.Parse(v.Row)!["raw"]?.GetValue<string>() is { } hex && box.Open("bookings", "raw", v.Id, Convert.FromHexString(hex[2..])) is { } plain) sealedAgain.Add((target, box.Seal("bookings", "raw", target, plain)));
        }
        if (ids.Count > 0)
            await tx.ExecAsync(
                """
                update bookings b set status = p.status, booking_day = p.booking_day, value_day = p.value_day, amount = p.amount, currency = p.currency, key = p.key, counterparty = p.counterparty, counterparty_norm = p.counterparty_norm,
                  purpose = p.purpose, mcc = p.mcc, counter_iban_token = p.counter_iban_token, counter_iban_last4 = p.counter_iban_last4
                from unnest($2::uuid[], $3::text[]) as x (id, row), lateral jsonb_populate_record(null::bookings, x.row::jsonb) p where b.user_id = $1 and b.id = x.id
                """, ct, userId, ids.ToArray(), rows.ToArray());
        if (sealedAgain.Count > 0)
            await tx.ExecAsync("update bookings b set raw = x.raw from unnest($2::uuid[], $3::bytea[]) as x (id, raw) where b.user_id = $1 and b.id = x.id", ct, userId, sealedAgain.Select(r => r.Id).ToArray(), sealedAgain.Select(r => r.Raw).ToArray());
        await tx.ExecAsync("update merges set undone_at = $3 where user_id = $1 and id = $2", ct, userId, mergeId, time.GetUtcNow());
        await tx.ExecAsync("delete from merge_journal where user_id = $1 and merge_id = $2", ct, userId, mergeId);
        await audit.AddAsync(tx, userId, "merge.undone", mergeId, null, ct);
        return null;
    }
}
