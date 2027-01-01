using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Secrets;
using Npgsql;

namespace Finance.Merges;

/// <summary>
/// Puts doubled bookings and doubled accounts together and takes it back (ARCHITECTURE 16.16), inside the transaction of the caller, after <see cref="LockAsync"/>. Every statement names the person; an id that is not theirs
/// finds nothing. Nothing is deleted by a foreign key on its own: what hangs on a row that goes is moved or deleted here first, and a test walks the keys so a new one turns it red.
/// </summary>
public sealed class MergeStore(SecretBox box, TimeProvider time)
{
    public const int KeptDays = 30;

    /// <summary>
    /// Pairs of a merge, and changes of its way back, done at once. The driver gives up on a statement after 30 s and a transaction of the base cannot set its own limit, so a large merge is many short statements;
    /// the server's limit for each is set to <see cref="Limit"/>.
    /// </summary>
    public const int Step = 1000;
    private const string Limit = "set local statement_timeout = '3min'";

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
        await tx.ExecAsync(Limit, ct);
        await tx.ExecAsync("insert into merges (id, user_id, kind, account_id, gone_account_id, name, pairs, created_at, rolled_back) values ($1, $2, $3, $4, $5, $6, $7, $8, array(select id from import_runs where user_id = $2 and state = 'rolled_back'))", ct, id, userId, kind, accountId, goneId, name, pairs, time.GetUtcNow());
        await tx.ExecAsync("select set_config('finance.merge', $1::text, true)", ct, id.ToString());
        return id;
    }

    public static async Task EndAsync(SqlTx tx, CancellationToken ct) => await tx.ExecAsync("select set_config('finance.merge', '', true)", ct);

    private const string Pairs = "merge_pairs";

    /// <summary>Makes one booking of each pair: the row that stays takes the bank's key, days, words and raw answer and everything the other had of the person's; the other is gone.</summary>
    public async Task PutTogetherAsync(SqlTx tx, Guid userId, IReadOnlyList<DoublePair> pairs, CancellationToken ct)
    {
        if (pairs.Count == 0) return;
        // the transfers of all of them together, then the rows a stretch at a time, so that no statement runs long
        await SettleTransfersAsync(tx, userId, pairs, ct);
        foreach (var some in pairs.Chunk(Step)) await PutRowsTogetherAsync(tx, userId, some, ct);
    }

    private async Task PutRowsTogetherAsync(SqlTx tx, Guid userId, IReadOnlyList<DoublePair> pairs, CancellationToken ct)
    {
        await tx.ExecAsync($"create temp table {Pairs} (keep uuid primary key, gone uuid unique not null, bank_is_gone boolean not null) on commit drop", ct);
        await tx.ExecAsync($"insert into {Pairs} select * from unnest($1::uuid[], $2::uuid[], $3::bool[])", ct,
            pairs.Select(p => p.Keep.Id).ToArray(), pairs.Select(p => p.Gone.Id).ToArray(), pairs.Select(p => ReferenceEquals(p.Gone, p.Bank)).ToArray());
        await tx.ExecAsync($"analyze {Pairs}", ct);
        async Task Run(string sql, params object?[] args) => await tx.ExecAsync(sql, ct, [userId, .. args]);
        var now = time.GetUtcNow();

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
        // what points at the row that goes points at the one that stays, also from a row that goes itself (a payment and its refund, both here twice)
        await Run($"update bookings b set refund_of_id = m.keep from {Pairs} m where b.user_id = $1 and b.refund_of_id = m.gone and b.id <> m.keep");
        await Run($"update bookings b set ended_by_id = m.keep from {Pairs} m where b.user_id = $1 and b.ended_by_id = m.gone and b.id <> m.keep");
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
        await MoveAnswersAsync(tx, userId, pairs.ToDictionary(p => p.Gone.Id, p => p.Keep.Id), ct);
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
              {Stronger("category_source", "category_id", "category_source", "category_by_guest", "category_decided_on")}, {Stronger("contract_source", "contract_id", "contract_source")}, {Stronger("merchant_source", "merchant_id", "merchant_source")},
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

    /// <summary>
    /// What the person answered about a booking or an account that goes is answered about the one that stays: the keys name it instead. Where that has an answer already, the newer of the two stays, and the dismissal that lasts longer.
    /// A question about one thing and itself is none.
    /// </summary>
    private static async Task MoveAnswersAsync(SqlTx tx, Guid userId, IReadOnlyDictionary<Guid, Guid> map, CancellationToken ct)
    {
        var texts = map.Keys.SelectMany(g => new[] { g.ToString("N"), g.ToString("D") }).ToArray();
        const string Naming = "user_id = $1 and exists (select 1 from unnest($2::text[]) as g (id) where strpos(key, g.id) > 0)";
        var answers = await tx.QueryAsync($"delete from hint_answers where {Naming} returning key, answer, answered_at", r => (Key: r.GetString(0), Answer: r.GetString(1), At: r.Time(2)), ct, userId, texts);
        var put = await tx.QueryAsync($"delete from hint_dismissals where {Naming} returning key, until", r => (Key: r.GetString(0), Until: r.GetFieldValue<DateOnly>(1)), ct, userId, texts);
        if (answers.Count + put.Count == 0) return;
        string? Renamed(string key)
        {
            var parts = key.Split(':');
            for (var i = 0; i < parts.Length; i++)
                foreach (var format in (string[])["N", "D"])
                    if (Guid.TryParseExact(parts[i], format, out var id) && map.TryGetValue(id, out var to)) parts[i] = to.ToString(format);
            return parts.Length == 3 && parts[1] == parts[2] ? null : string.Join(':', parts);
        }
        var said = answers.Select(a => (Key: Renamed(a.Key), a.Answer, a.At)).Where(a => a.Key is not null).ToList();
        // the question about two bookings names the one the app has had longer first
        var pairs = said.Select(a => Hints.SamePayment.TryKey(a.Key, out var x, out var y) ? (a.Key!, x, y) : default).Where(p => p.Item1 is not null).ToList();
        if (pairs.Count > 0)
        {
            var seen = (await tx.QueryAsync("select id, first_seen_at from bookings where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), At: r.Time(1)), ct, userId, pairs.SelectMany(p => new[] { p.x, p.y }).Distinct().ToArray()))
                .ToDictionary(b => b.Id, b => b.At);
            var turned = pairs.Where(p => seen.TryGetValue(p.x, out var a) && seen.TryGetValue(p.y, out var b) && (b < a || b == a && p.y.CompareTo(p.x) < 0)).ToDictionary(p => p.Item1, p => Hints.SamePayment.Key(p.y, p.x));
            said = [.. said.Select(a => turned.TryGetValue(a.Key!, out var other) ? (other, a.Answer, a.At) : a)];
        }
        foreach (var a in said)
            await tx.ExecAsync("insert into hint_answers as h (user_id, key, answer, answered_at) values ($1, $2, $3, $4) on conflict (user_id, key) do update set answer = excluded.answer, answered_at = excluded.answered_at where h.answered_at < excluded.answered_at",
                ct, userId, a.Key, a.Answer, a.At);
        foreach (var d in put)
            if (Renamed(d.Key) is { } key)
                await tx.ExecAsync("insert into hint_dismissals as h (user_id, key, until) values ($1, $2, $3) on conflict (user_id, key) do update set until = excluded.until where h.until < excluded.until", ct, userId, key, d.Until);
    }

    /// <summary>The transfers of the pairs and their other sides as <see cref="Settle.Transfers"/> says, written before a row goes.</summary>
    private static async Task SettleTransfersAsync(SqlTx tx, Guid userId, IReadOnlyList<DoublePair> pairs, CancellationToken ct)
    {
        var stays = pairs.ToDictionary(p => p.Gone.Id, p => p.Keep.Id);
        var rows = await tx.QueryAsync(SharingTransfers, r => new TransferRow(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3)), ct, userId, stays.Keys.Concat(stays.Values).ToArray());
        var said = Settle.Transfers(rows, stays);
        var now = rows.ToDictionary(r => r.Id);
        var changed = said.Where(s => now[s.Key] is var r && (r.TransferId, r.Source, r.IsTransfer) != (s.Value.TransferId, s.Value.Source, s.Value.IsTransfer)).ToArray();
        if (changed.Length == 0) return;
        await tx.ExecAsync(
            "update bookings b set transfer_id = x.transfer_id, transfer_source = x.source, is_transfer = x.is_transfer from unnest($2::uuid[], $3::uuid[], $4::text[], $5::bool[]) as x (id, transfer_id, source, is_transfer) where b.user_id = $1 and b.id = x.id",
            ct, userId, changed.Select(c => c.Key).ToArray(), changed.Select(c => c.Value.TransferId).ToArray(), changed.Select(c => c.Value.Source).ToArray(), changed.Select(c => c.Value.IsTransfer).ToArray());
    }

    /// <summary>The bookings named and every booking that shares a transfer with one of them.</summary>
    public const string SharingTransfers =
        """
        with want as (
          select unnest($2::uuid[]) as id
          union select o.id from bookings t join bookings o on o.user_id = $1 and o.transfer_id = t.transfer_id where t.user_id = $1 and t.id = any($2) and t.transfer_id is not null
        )
        select b.id, b.transfer_id, b.transfer_source, b.is_transfer from want w join bookings b on b.user_id = $1 and b.id = w.id
        """;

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
        await PutTogetherAsync(tx, userId, [.. two.Pairs.Where(p => p.Clear)], ct);
        if ((await tx.QueryAsync("select 1 from bookings a join bookings b on b.user_id = $1 and b.account_id = $3 and b.key = a.key where a.user_id = $1 and a.account_id = $2 limit 1", r => r.GetInt32(0), ct, userId, from, to)).Count > 0)
            return Error.Conflict("merge.same_key", "Both accounts hold a row of one and the same id that does not pair up.");

        // a transfer the app linked between the two halves of one account was none
        await Run("""
            update bookings x set transfer_id = null, is_transfer = coalesce(x.transfer_source, 'auto') <> 'auto', transfer_source = case when x.transfer_source = 'auto' then null else x.transfer_source end
            where x.user_id = $1 and x.transfer_id in (select a.transfer_id from bookings a join bookings b on b.user_id = $1 and b.transfer_id = a.transfer_id and b.account_id = $3 where a.user_id = $1 and a.account_id = $2)
            """);
        await OneContractAsync(tx, userId, from, to, ct);
        var plans = await PlansOfAsync(tx, userId, from, to, ct);
        await Run("update bookings set account_id = $3 where user_id = $1 and account_id = $2");
        // the history before the bank's first figure is the file's; what the file says of later days is the bank's to say. A figure a person typed stays whatever its day
        await Run("delete from balances where user_id = $1 and account_id = $2 and source <> 'manual' and as_of >= coalesce((select min(as_of) from balances where user_id = $1 and account_id = $3), 'infinity'::date)");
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
        await Finance.Wealth.WealthStore.JoinAccountAsync(tx, userId, from, to, ct);
        await Run("insert into account_ids (user_id, account_id, kind, token, last4, created_at) select $1, $3, kind, token, last4, created_at from account_ids where user_id = $1 and account_id = $2 on conflict do nothing");
        await Run("delete from account_ids where user_id = $1 and account_id = $2");
        // shares follow; the accounts are the person's own (checked above), which is what names their shares
        // a person both are shared with keeps the lesser right of the two, and is in if either share was accepted
        await Run("insert into account_shares as s (account_id, person_id, mode, state, invited_at, accepted_at) select $3, person_id, mode, state, invited_at, accepted_at from account_shares where account_id = $2 and exists (select 1 from accounts where user_id = $1 and id = $2) on conflict (account_id, person_id) do update set mode = case when s.mode = 'viewer' or excluded.mode = 'viewer' then 'viewer' else s.mode end, state = case when excluded.state = 'active' then 'active' else s.state end, accepted_at = coalesce(s.accepted_at, excluded.accepted_at)");
        await Run("delete from account_shares where account_id = $2 and exists (select 1 from accounts where user_id = $1 and id = $2)");

        // one payee and direction has one rule: the one taught last stays, as when it is taught again
        await Run("delete from transfer_rules r using transfer_rules o where r.user_id = $1 and o.user_id = $1 and r.account_id in ($2, $3) and o.account_id in ($2, $3) and r.account_id <> o.account_id and r.counterparty_norm = o.counterparty_norm and r.direction = o.direction and (r.updated_at, r.account_id = $2) < (o.updated_at, o.account_id = $2)");
        await Run("update transfer_rules set account_id = $3 where user_id = $1 and account_id = $2");
        await Run("update transfer_rules set target_account_id = $3 where user_id = $1 and target_account_id = $2");
        await Run("delete from transfer_rules where user_id = $1 and account_id = $3 and target_account_id = $3 and $2::uuid is not null");
        // a planned transfer between the two halves moves nothing any more
        await Run("update transfer_plans set from_account_id = $3 where user_id = $1 and from_account_id = $2");
        await Run("update transfer_plan_parts set to_account_id = $3 where user_id = $1 and to_account_id = $2");
        await Run("delete from transfer_plan_parts x using transfer_plans p where x.user_id = $1 and p.user_id = $1 and p.id = x.plan_id and x.to_account_id = $3 and p.from_account_id = $3 and $2::uuid is not null");
        await Run("delete from transfer_plans p where p.user_id = $1 and p.deleted_at is null and p.from_account_id = $3 and $2::uuid is not null and not exists (select 1 from transfer_plan_parts x where x.user_id = $1 and x.plan_id = p.id)");

        await OnePlanAsync(tx, userId, plans, ct);

        await MoveAnswersAsync(tx, userId, new Dictionary<Guid, Guid> { [from] = to }, ct);
        await RenameInSettingsAsync(tx, userId, from, to, ct);

        await Run("update accounts set counts_as_id = null where user_id = $1 and id = $3 and counts_as_id in ($2, $3)");
        await Run("update accounts set counts_as_id = case when id = $3 then null else $3 end where user_id = $1 and counts_as_id = $2");
        await KeepNumberAsync(tx, userId, from, to, ct);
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

    /// <summary>The whole number the person asked to keep for the account of files is kept for the one that stays, sealed for that row, where it has none of its own.</summary>
    private async Task KeepNumberAsync(SqlTx tx, Guid userId, Guid from, Guid to, CancellationToken ct)
    {
        var kept = await tx.QueryAsync("select a.iban_sealed from accounts a join accounts b on b.user_id = $1 and b.id = $3 where a.user_id = $1 and a.id = $2 and a.iban_sealed is not null and b.iban_sealed is null",
            r => r.GetFieldValue<byte[]>(0), ct, userId, from, to);
        var number = kept.Count == 0 ? null : box.Open("accounts", "iban", from, kept[0]);
        await tx.ExecAsync("update accounts b set keep_iban = true, iban_sealed = coalesce($4, b.iban_sealed) from accounts a where a.user_id = $1 and a.id = $2 and a.keep_iban and b.user_id = $1 and b.id = $3",
            ct, userId, from, to, number is null ? null : box.Seal("accounts", "iban", to, number));
    }

    /// <summary>A contract both accounts have is one after where one of the two holds nothing of the person's (<see cref="ContractContent"/>): its bookings go to the other, and it is gone.</summary>
    private static async Task OneContractAsync(SqlTx tx, Guid userId, Guid from, Guid to, CancellationToken ct)
    {
        var all = await tx.QueryAsync(ContractContent.Sql, r => new MergeContract(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetBoolean(7)), ct, userId, from, to);
        foreach (var (goes, stays) in ContractContent.Joined(all, from, to))
        {
            await tx.ExecAsync("update bookings set contract_id = $3 where user_id = $1 and contract_id = $2", ct, userId, goes, stays);
            await tx.ExecAsync("delete from contracts where user_id = $1 and id = $2", ct, userId, goes);
            await MoveAnswersAsync(tx, userId, new Dictionary<Guid, Guid> { [goes] = stays }, ct);     // a reminder put away
        }
    }

    /// <summary>The planned transfers that name one of the two accounts, and which of them named the account of files.</summary>
    private static async Task<(Guid[] Files, Guid[] Banks)> PlansOfAsync(SqlTx tx, Guid userId, Guid from, Guid to, CancellationToken ct)
    {
        var found = await tx.QueryAsync(
            """
            select p.id, p.from_account_id = $2 or exists (select 1 from transfer_plan_parts x where x.user_id = $1 and x.plan_id = p.id and x.to_account_id = $2)
            from transfer_plans p where p.user_id = $1 and p.deleted_at is null
              and (p.from_account_id in ($2, $3) or exists (select 1 from transfer_plan_parts x where x.user_id = $1 and x.plan_id = p.id and x.to_account_id in ($2, $3)))
            order by p.created_at, p.id
            """, r => (Id: r.GetGuid(0), Files: r.GetBoolean(1)), ct, userId, from, to);
        return ([.. found.Where(f => f.Files).Select(f => f.Id)], [.. found.Where(f => !f.Files).Select(f => f.Id)]);
    }

    /// <summary>
    /// A planned transfer of which everything a person sees equals one of the bank's once both name it (name, start, end, rhythm, amounts, parts in their order, keep, active) is there once: the bank's. The other is deleted for good,
    /// kept in the journal: a plan only marked as deleted is purged a day later, and the way back lasts 30.
    /// </summary>
    private static async Task OnePlanAsync(SqlTx tx, Guid userId, (Guid[] Files, Guid[] Banks) plans, CancellationToken ct)
    {
        if (plans.Files.Length == 0 || plans.Banks.Length == 0) return;
        var said = (await tx.QueryAsync(
            """
            select p.id, concat_ws('|', length(p.name), p.name, p.from_account_id, p.starts_on, p.currency, p.kind, p.income_contract_id, p.delay_days, p.day_of_month, p.weekday, p.once_on, p.ends_on, p.keep_amount, p.keep_contracts, p.is_active,
              (select string_agg(concat_ws(':', x.to_account_id, x.currency, x.kind, x.amount, x.percent), ',' order by x.sort) from transfer_plan_parts x where x.user_id = $1 and x.plan_id = p.id))
            from transfer_plans p where p.user_id = $1 and p.deleted_at is null and p.id = any($2)
            """, r => (Id: r.GetGuid(0), Says: r.GetString(1)), ct, userId, plans.Files.Concat(plans.Banks).ToArray())).ToDictionary(p => p.Id, p => p.Says);
        var free = plans.Banks.Where(said.ContainsKey).ToList();
        var gone = new Dictionary<Guid, Guid>();
        foreach (var file in plans.Files.Where(said.ContainsKey))
            if (free.FindIndex(b => said[b] == said[file]) is var at and >= 0) { gone[file] = free[at]; free.RemoveAt(at); }
        if (gone.Count == 0) return;
        // what was answered about a run of the plan that goes is answered about the one that stays
        await MoveAnswersAsync(tx, userId, gone, ct);
        var goes = gone.Keys.ToArray();
        await tx.ExecAsync("delete from transfer_plan_parts where user_id = $1 and plan_id = any($2)", ct, userId, goes);
        await tx.ExecAsync("delete from transfer_plans where user_id = $1 and id = any($2)", ct, userId, goes);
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
        foreach (var own in new[] { "transfer_id", "refund_of_id", "category_id", "category_source", "category_decided_on", "merchant_id", "merchant_source", "transfer_source", "contract_id", "contract_source", "shown_day", "shown_purpose", "made_by", "ended_at", "ended_by_id" })
            copy[own] = null;
        (copy["id"], copy["account_id"], copy["note"], copy["is_ignored"], copy["is_transfer"], copy["first_seen_at"], copy["updated_at"]) = (id, accountId, "", false, false, now, now);
        if (!await Finance.Bookings.BookingWriter.PutBackAsync(new Finance.Logic.TxDb(tx), userId, copy.ToJsonString(), ct)) throw new InvalidOperationException("the bank's booking could not be made again");
        return id;
    }

    /// <summary>
    /// An import that was taken back while its bookings were put together stays taken back: the rollback kept them then (they had changed), and they are as the run left them again now, so it takes them.
    /// </summary>
    private async Task TakeBackAgainAsync(SqlTx tx, Guid userId, Guid mergeId, CancellationToken ct)
    {
        var runs = await tx.QueryAsync(
            """
            select r.id from import_runs r join merges m on m.user_id = $1 and m.id = $2 where r.user_id = $1 and r.state = 'rolled_back' and not r.id = any(m.rolled_back)
              and exists (select 1 from import_effects e where e.user_id = $1 and e.run_id = r.id) order by r.id
            """, r => r.GetGuid(0), ct, userId, mergeId);
        var db = new Finance.Logic.TxDb(tx);
        foreach (var run in runs)
        {
            await Finance.Imports.ImportStore.TakeBackRowsAsync(db, userId, run, time.GetUtcNow(), ct);
            await tx.ExecAsync("delete from balances where user_id = $1 and import_run_id = $2", ct, userId, run);
            await Finance.Cards.CardStore.ForgetAsync(db, userId, run, ct);
        }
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
        await tx.ExecAsync(Limit, ct);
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

        // where each stretch of the journal ends, the newest first: every <see cref="Step"/>th change
        var ends = await tx.QueryAsync("select seq from (select seq, row_number() over (order by seq desc) - 1 as n from merge_journal where merge_id = $2 and user_id = $1) j where n % $3 = 0 order by seq desc",
            r => r.GetInt64(0), ct, userId, mergeId, Step);
        try
        {
            for (var i = 0; i < ends.Count; i++)
                await tx.QueryAsync("select merge_undo($2, $1, $3, $4)", r => 0, ct, userId, mergeId, i + 1 < ends.Count ? ends[i + 1] : 0L, ends[i]);
        }
        // a row that cannot be put back: nothing is taken back, and the person is told (the transaction goes with the error)
        catch (PostgresException e) when (e.SqlState.StartsWith("23", StringComparison.Ordinal)) { return Error.Conflict("merge.cannot_undo", "This cannot be taken back any more. Nothing was changed."); }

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
        await TakeBackAgainAsync(tx, userId, mergeId, ct);
        await tx.ExecAsync("update merges set undone_at = $3 where user_id = $1 and id = $2", ct, userId, mergeId, time.GetUtcNow());
        await tx.ExecAsync("delete from merge_journal where user_id = $1 and merge_id = $2", ct, userId, mergeId);
        await audit.AddAsync(tx, userId, "merge.undone", mergeId, null, ct);
        return null;
    }
}
