using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Banks.EnableBanking;
using Finance.Bookings;
using Finance.Categories;
using Finance.Imports;
using Finance.Transfers;
using Npgsql;

namespace Finance.Banks;

/// <summary>A bank account the sync reads: the bank's id of it in this session and the account of the person it fills.</summary>
public sealed record SyncAccount(Guid Id, string Uid, string Identity, Guid AccountId, string AccountCurrency, DateOnly? LatestBookingDay);

/// <summary>Where a replay of a bank account writes: see <see cref="BankSyncStore.ReplayTargetAsync"/>.</summary>
public sealed record ReplayTarget(Guid ConnectionId, Guid AccountId, string Currency, string Provider);

/// <summary>A connection as a sync needs it: where it stands and which of its bank accounts are read.</summary>
public sealed record SyncTarget(Guid Id, string State, DateTimeOffset? ValidUntil, DateTimeOffset? RestUntil, int Failures, string? ErrorCode, string[] RequiredHeaders,
    IReadOnlyList<SyncAccount> Accounts);

/// <summary>What one applied page leaves for the rest of the read: every key it saw (a key and its alternative), its newest booked day, and how many keys were there before (a read with one is not complete).</summary>
public sealed record PageApplied(IReadOnlyList<string> SeenKeys, DateOnly? NewestBooked, int Duplicates);

/// <summary>A page of a read as it is applied: its keyed rows and where they came from.</summary>
public sealed record BankPage(IReadOnlyList<KeyedRow> Rows, Finance.Sources.OriginStamp? Origin);

/// <summary>
/// How a run left its connection (ARCHITECTURE 6.3, 6.8). <paramref name="Keep"/> is a read of one bank account that went well: it says nothing about the other accounts, so the state, the schedule, the failures and
/// the last success of the connection stay as they were (only the time of the attempt moves).
/// </summary>
public sealed record ConnectionUpdate(string State, DateTimeOffset? NextRunAt, DateTimeOffset? RestUntil, int Failures, string? ErrorCode, bool Ok, DateTimeOffset? ValidUntil, bool Keep = false);

/// <summary>An attempt: so "why is it old" has an answer. The last 50 per connection are kept.</summary>
public sealed record SyncRun(Guid Id, string Trigger, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Result, string? ErrorCode, string? ProviderCode, System.Text.Json.JsonElement Counts);

/// <summary>
/// What the sync writes (ARCHITECTURE 6.5.3, 6.6, 6.7). A page is read, planned and applied inside one transaction under the account's lock, so a
/// person's import or booking never interleaves with it; the plan is the pure <see cref="BankIngest.Plan"/>. <b>No statement here writes an owner
/// field</b> (<see cref="BookingStore.OwnerColumns"/>): <see cref="UpdateSql"/> names the bank's fields only, and a test reads it. Every statement names
/// the owner (DATA-03) except the runner's own questions, which have no person and learn whose row to work on (<see cref="DueAsync"/>).
/// </summary>
public sealed class BankSyncStore(NpgsqlDataSource db, SecretBox box, AppAuditStore audit, BookingWriter writer, Assigner assigner, TransferService transfers, TimeProvider time)
{
    private const int KeptRuns = 50;
    private static readonly TimeSpan PendingKeyRemembered = TimeSpan.FromDays(90);

    /// <summary>Every column of <c>bookings</c> a statement of this store writes, and those that never change; with <see cref="BookingStore.OwnerColumns"/> they are all of them.</summary>
    public static readonly string[] WrittenColumns =
        ["key", "status", "booking_day", "value_day", "amount", "currency", "counterparty", "counterparty_norm", "counter_iban_token", "counter_iban_last4", "purpose", "mcc", "raw", "updated_at", "ended_at", "ended_by_id"];
    public static readonly string[] FixedColumns = ["id", "user_id", "account_id", "first_seen_at", "day", "made_by"];

    /// <summary>The bank's fields of a booking it already knows; <c>$14</c> is its key (the new one, for a row that is re-keyed in place). Nothing of the person's is in it: what a person owns, and what the app assigns (category, merchant, transfer mark), is written by <see cref="BookingWriter"/> and <see cref="Assigner"/>.</summary>
    public const string UpdateSql =
        """
        update bookings set status = $3, booking_day = $4, value_day = $5, amount = $6, currency = $7, counterparty = $8, counterparty_norm = $9, purpose = $10, mcc = $11,
          counter_iban_token = $12, raw = $13, ended_at = case when ended_by_id is null then null else ended_at end, key = $14, updated_at = $15, counter_iban_last4 = $16
        where user_id = $1 and id = $2
        """;

    // ---- the connection

    /// <summary>The provider of the person's connection (<c>enable_banking</c> or <c>fints</c>), which says who reads it. Null when it is not theirs.</summary>
    public Task<string?> ProviderOfAsync(Guid userId, Guid connectionId, CancellationToken ct) =>
        db.ScalarAsync<string?>("select provider from bank_connections where user_id = $1 and id = $2", ct, userId, connectionId);

    /// <summary>The connection of the person and the bank accounts a read covers: those the person linked to an account and did not skip. Null when it is not theirs, or not of this <paramref name="provider"/>.</summary>
    public async Task<SyncTarget?> LoadTargetAsync(Guid userId, Guid connectionId, string provider, CancellationToken ct)
    {
        var head = await db.QueryAsync(
            """
            select c.id, c.state, c.valid_until, c.rest_until, c.failures, c.error_code, c.required_psu_headers
            from bank_connections c where c.user_id = $1 and c.id = $2 and c.provider = $3
            """, r => (Id: r.GetGuid(0), State: r.GetString(1), ValidUntil: r.IsDBNull(2) ? (DateTimeOffset?)null : r.Time(2), RestUntil: r.IsDBNull(3) ? (DateTimeOffset?)null : r.Time(3),
                Failures: r.GetInt32(4), Error: r.TextOrNull(5), Headers: r.GetFieldValue<string[]>(6)), ct, userId, connectionId, provider);
        if (head.Count == 0) return null;
        var accounts = await db.QueryAsync(
            """
            select b.id, b.provider_uid, b.identity, b.account_id, a.currency, b.latest_booking_day
            from bank_accounts b join accounts a on a.user_id = b.user_id and a.id = b.account_id
            where b.user_id = $1 and b.connection_id = $2 and b.sync order by b.display_name, b.id
            """, r => new SyncAccount(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5)), ct, userId, connectionId);
        var h = head[0];
        return new(h.Id, h.State, h.ValidUntil, h.RestUntil, h.Failures, h.Error, h.Headers, accounts);
    }

    /// <summary>
    /// The connection is read by one run at a time (ARCHITECTURE 6.3): a lock of the database session, held until the lease is disposed. Null when
    /// another run holds it. The account lock of a write is taken inside, per page, as before.
    /// </summary>
    public async Task<IAsyncDisposable?> TryLockAsync(Guid connectionId, CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        if ((bool)(await conn.Cmd(null, "select pg_try_advisory_lock(hashtextextended('bankconn:' || $1::text, 0))", connectionId).ExecuteScalarAsync(ct))!) return new Lease(conn, connectionId);
        await conn.DisposeAsync();
        return null;
    }

    private sealed class Lease(NpgsqlConnection conn, Guid id) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await conn.Cmd(null, "select pg_advisory_unlock(hashtextextended('bankconn:' || $1::text, 0))", id).ExecuteScalarAsync(CancellationToken.None); }
            finally { await conn.DisposeAsync(); }
        }
    }

    /// <summary>
    /// The runner's question: which connections are due, oldest first. Not resting, with their person's switch not off, and for Enable Banking their
    /// application there. A FinTS connection has no application, and one in <c>tan_needed</c> or after a wrong PIN has no time: it is never due.
    /// </summary>
    public Task<List<(Guid UserId, Guid Id, bool First)>> DueAsync(DateTimeOffset now, int limit, CancellationToken ct) =>
        db.QueryAsync(
            """
            select c.user_id, c.id, not exists (select 1 from bank_sync_runs r where r.user_id = c.user_id and r.connection_id = c.id)
            from bank_connections c
            where c.state in ('active', 'failing') and not access_halted(c.user_id) and c.next_run_at <= $1 and (c.rest_until is null or c.rest_until <= $1)
              and (c.provider = 'fints' or exists (select 1 from bank_profiles p where p.user_id = c.user_id))
              and coalesce((select s.value from user_settings s where s.user_id = c.user_id and s.key = 'bank.auto_sync'), 'true'::jsonb) = 'true'::jsonb
            order by c.next_run_at, c.id limit $2
            """, r => (r.GetGuid(0), r.GetGuid(1), r.GetBoolean(2)), ct, now, limit);

    /// <summary>A consent whose end has passed ends without a call to the bank; the person has to connect again.</summary>
    public Task<int> EndExpiredConsentsAsync(DateTimeOffset now, CancellationToken ct) =>
        db.ExecAsync("update bank_connections set state = 'consent_ended', next_run_at = null, error_code = 'bank.consent_ended', updated_at = $1 where provider = 'enable_banking' and state in ('active', 'failing') and valid_until <= $1", ct, now);

    /// <summary>The connection of a bank account that fills the account of the person and is read (not skipped), if there is one. A refresh of a skipped account would read nothing and still count as a success.</summary>
    public async Task<(Guid ConnectionId, Guid BankAccountId)?> FindBankAccountAsync(Guid userId, Guid accountId, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select connection_id, id from bank_accounts where user_id = $1 and account_id = $2 and sync", r => (r.GetGuid(0), r.GetGuid(1)), ct, userId, accountId);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>What a replay of a bank account needs: its connection, the account it fills, that account's currency and the provider; null when it is not the person's or fills no account.</summary>
    public async Task<ReplayTarget?> ReplayTargetAsync(Guid userId, Guid bankAccountId, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            """
            select b.connection_id, b.account_id, a.currency, c.provider from bank_accounts b
              join accounts a on a.user_id = b.user_id and a.id = b.account_id join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and b.id = $2
            """, r => new ReplayTarget(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3)), ct, userId, bankAccountId);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>The replay targets of every bank account of a connection that fills an account, with the bank account's id.</summary>
    public async Task<List<(Guid BankAccountId, ReplayTarget Target)>> ReplayTargetsOfConnectionAsync(Guid userId, Guid connectionId, CancellationToken ct) =>
        await db.QueryAsync(
            """
            select b.id, b.connection_id, b.account_id, a.currency, c.provider from bank_accounts b
              join accounts a on a.user_id = b.user_id and a.id = b.account_id join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and b.connection_id = $2 order by b.id
            """, r => (r.GetGuid(0), new ReplayTarget(r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetString(4))), ct, userId, connectionId);

    // ---- one page

    /// <summary>
    /// Applies a page of one read, planned again inside the account's lock against what is stored (ARCHITECTURE 6.5.3): new rows are inserted in one
    /// statement, a row whose bank fields differ is updated, a row with its old <c>fp:</c> key is re-keyed in place, a second copy of a payment is merged
    /// away, and a row nothing differs in is not written at all. One page is one transaction; a later failure of the same read does not undo it.
    /// </summary>
    public async Task<PageApplied> ApplyPageAsync(Guid userId, Guid accountId, IReadOnlyList<KeyedRow> rows, BankIngest.ReadState read, SyncCounts counts, CancellationToken ct, Finance.Sources.OriginStamp? origin = null) =>
        (await ApplyPagesAsync(userId, accountId, [new(rows, origin)], read, counts, ct))[0];

    /// <summary>Whether a file brought bookings to the account: then a read is applied whole, so that which booking a row takes over is decided over all of its pages.</summary>
    public Task<bool> HasFileRowsAsync(Guid userId, Guid accountId, CancellationToken ct) =>
        db.ScalarAsync<bool>($"select exists (select 1 from bookings where user_id = $1 and account_id = $2 and ({FileKeys}))", ct, userId, accountId);

    private const string FileKeys = "key like 'file:%' or key like 'card:%' or key like 'finanzguru:%'";

    /// <summary>
    /// As <see cref="ApplyPageAsync"/>, for several pages in one transaction. A new row that is the same payment as a booking a file brought (<see cref="BankIngest.TakeOver"/>) is not inserted: that booking takes
    /// the bank's key, days and answer and stays the one it was, with everything of the person's.
    /// </summary>
    public async Task<IReadOnlyList<PageApplied>> ApplyPagesAsync(Guid userId, Guid accountId, IReadOnlyList<BankPage> pages, BankIngest.ReadState read, SyncCounts counts, CancellationToken ct)
    {
        var applied = await db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            var now = time.GetUtcNow();
            var done = new List<PageApplied>(pages.Count);
            // which file bookings the read takes over is decided over all of its pages; each page is then applied as one alone, so it sees what the pages before it brought
            var take = await PlanTakeOverAsync(conn, tx, userId, accountId, [.. pages.SelectMany(p => p.Rows)], ct);
            var inDb = new Finance.Logic.ConnDb(conn, tx);
            foreach (var (rows, origin) in pages)
            {
                var fresh = new List<KeyedRow>();
                var reassess = new List<Guid>();
                var keys = rows.SelectMany(r => new[] { r.Key, r.AltKey }).OfType<string>().Distinct().ToArray();
                var stored = (await QueryAsync(conn, tx,
                    $"""
                     select b.id, b.key, b.status, b.booking_day, b.value_day, b.amount, b.currency, b.counterparty, b.purpose, b.mcc, b.counter_iban_token,
                       exists (select 1 from booking_lines l where l.user_id = b.user_id and l.booking_id = b.id), {BookingStore.Untouched("b")}, b.ended_at, b.ended_by_id
                     from bookings b where b.user_id = $1 and b.account_id = $2 and b.key = any($3)
                     """, ReadStored, userId, accountId, keys)).ToDictionary(s => s.Key, StringComparer.Ordinal);
                var remembered = (await QueryAsync(conn, tx, "select old_key from booking_successors where user_id = $1 and account_id = $2 and old_key = any($3) and at > $4",
                    r => r.GetString(0), userId, accountId, keys, now - PendingKeyRemembered)).ToHashSet(StringComparer.Ordinal);

                var plan = BankIngest.Plan(rows, stored, remembered, read);
                var (changedIds, sameIds) = (new List<Guid>(), new List<Guid>());
                foreach (var item in plan)
                {
                    if (item.Stored is { } known)
                    {
                        if (item.Outcome is BankIngest.Update or BankIngest.Upgrade) changedIds.Add(known.Id);
                        else if (item.Outcome is BankIngest.Same or BankIngest.Skip) sameIds.Add(known.Id);
                    }
                    var keyed = rows[item.Row];
                    var (c, bank) = (keyed.Row.Row, keyed.Row);
                    if (item.Outcome != BankIngest.Insert) counts.Add(item.Outcome switch
                    {
                        BankIngest.Update => "updated", BankIngest.Upgrade => "upgraded", BankIngest.Skip => "skipped", _ => item.Outcome,
                    });
                    if (item.HeldBack) counts.Add("held_back");
                    if (item.Outcome == BankIngest.Duplicate) counts.Refuse(EbRows.DuplicateKey);
                    if (item.Outcome == BankIngest.Insert) fresh.Add(keyed);
                    if (item.Outcome is not (BankIngest.Update or BankIngest.Upgrade)) continue;

                    var s = item.Stored!;
                    // a booking a person split keeps its amount: the lines are theirs and would no longer add up
                    var (amount, currency) = item.HeldBack ? (s.Amount, s.Currency) : (c.Money.Amount, c.Money.Currency);
                    await conn.ExecAsync(tx, UpdateSql, ct, userId, s.Id, c.Status, c.BookingDay, c.ValueDay, amount, currency, c.Counterparty, Counterparty.Normalise(c.Counterparty), c.Purpose,
                        bank.Mcc, bank.CounterIbanToken, box.Seal("bookings", "raw", s.Id, Convert.ToBase64String(c.Raw)), keyed.Key, now, bank.CounterIbanLast4);
                    // what a booking is assigned is judged again only when the words or the amount it was judged by changed (ARCHITECTURE 13.3)
                    if (s.Counterparty != c.Counterparty || s.Purpose != c.Purpose || s.Amount != amount || s.Mcc != bank.Mcc) reassess.Add(s.Id);
                    if (item.Copy is { } copy) await MergeCopyAsync(conn, tx, userId, accountId, copy, s.Id, now, counts, ct);
                }
                if (origin is not null)
                {
                    await Finance.Sources.BookingOrigins.AddAsync(inDb, userId, changedIds, origin, Finance.Sources.BookingOrigins.Enriched, now, ct);
                    await Finance.Sources.BookingOrigins.AddAsync(inDb, userId, sameIds, origin, Finance.Sources.BookingOrigins.Confirmed, now, ct);
                }
                done.Add(new PageApplied(keys, rows.Where(r => r.Row.Row.Status == Candidate.Booked).Select(r => r.Row.Row.BookingDay).Max(), plan.Count(i => i.Outcome == BankIngest.Duplicate)));
                var taken = 0;
                var inserts = new List<(Guid Id, KeyedRow Row)>();
                foreach (var keyed in fresh)
                {
                    if (!take.Remove(keyed.Key, out var id)) { inserts.Add((Ids.New(), keyed)); continue; }
                    var (c, bank) = (keyed.Row.Row, keyed.Row);
                    await conn.ExecAsync(tx, UpdateSql, ct, userId, id, c.Status, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, c.Counterparty, Counterparty.Normalise(c.Counterparty), c.Purpose,
                        bank.Mcc, bank.CounterIbanToken, box.Seal("bookings", "raw", id, Convert.ToBase64String(c.Raw)), keyed.Key, now, bank.CounterIbanLast4);
                    if (origin is not null) await Finance.Sources.BookingOrigins.AddAsync(inDb, userId, [id], origin, Finance.Sources.BookingOrigins.Enriched, now, ct);
                    taken++;
                }
                counts.Add("taken", taken);
                counts.Add("new", inserts.Count);
                var context = inserts.Count + reassess.Count == 0 ? null : await assigner.LoadAsync(conn, tx, userId, ct);
                if (context is not null)
                {
                    await writer.InsertAsync(conn, tx, userId, accountId, now,
                        [.. inserts.Select(f => new NewBooking(f.Id, f.Row.Key, f.Row.Row.Row.Status, f.Row.Row.Row.BookingDay, f.Row.Row.Row.ValueDay, f.Row.Row.Row.Money.Amount, f.Row.Row.Row.Money.Currency,
                            f.Row.Row.Row.Counterparty, f.Row.Row.Row.Purpose, f.Row.Row.Mcc, f.Row.Row.CounterIbanToken, f.Row.Row.CounterIbanLast4, box.Seal("bookings", "raw", f.Id, Convert.ToBase64String(f.Row.Row.Row.Raw))))],
                        context, ct, origin);
                    if (reassess.Count > 0) await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(Ids: [.. reassess]), false, 0, ct);
                }
            }
            return done;
        }, ct);
        // after the commit, outside the account's lock: the new rows are paired with the unpaired ones of the other accounts (ARCHITECTURE 13.3)
        await transfers.DetectAfterAsync(userId, [accountId]);
        return applied;
    }

    /// <summary>
    /// Which booking a file brought is taken over by the row of which key, over all the rows of a read. A row already stored (by its key or its old one) takes nothing, and a payment listed twice takes once: as booked
    /// where the read lists it so, under the key that comes first (the pending one it replaces).
    /// </summary>
    private static async Task<Dictionary<string, Guid>> PlanTakeOverAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, IReadOnlyList<KeyedRow> rows, CancellationToken ct)
    {
        var keys = rows.SelectMany(r => new[] { r.Key, r.AltKey }).OfType<string>().Distinct().ToArray();
        var stored = (await QueryAsync(conn, tx, "select key from bookings where user_id = $1 and account_id = $2 and key = any($3)", r => r.GetString(0), userId, accountId, keys)).ToHashSet(StringComparer.Ordinal);
        var once = rows.GroupBy(r => r.Key).Select(g => g.OrderBy(r => r.Row.Row.Status == Candidate.Booked ? 0 : 1).First())
            .Where(r => !stored.Contains(r.Key) && (r.AltKey is null || !stored.Contains(r.AltKey))).ToDictionary(r => r.Key, StringComparer.Ordinal);
        foreach (var booked in once.Values.Where(r => r.AltKey is not null && r.Row.Row.Status == Candidate.Booked).ToList())
            if (once.TryGetValue(booked.AltKey!, out var first) && first.Row.Row.Status == Candidate.Pending)
            {
                once.Remove(booked.Key);
                once[first.Key] = booked with { Key = first.Key };
            }
        var fresh = once.ToArray();
        var taken = await TakeOverAsync(conn, tx, userId, accountId, [.. fresh.Select(f => f.Value.Row)], ct);
        return taken.ToDictionary(t => fresh[t.Key].Key, t => t.Value, StringComparer.Ordinal);
    }

    /// <summary>The bookings the new rows take over, among those of the account with their amounts and around their days.</summary>
    private static async Task<IReadOnlyDictionary<int, Guid>> TakeOverAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, IReadOnlyList<BankRow> fresh, CancellationToken ct)
    {
        var none = new Dictionary<int, Guid>();
        var days = fresh.SelectMany(r => new[] { r.Row.BookingDay, r.Row.ValueDay }).OfType<DateOnly>().ToArray();
        if (days.Length == 0) return none;
        var amounts = fresh.Select(r => r.Row.Money.Amount).Distinct().ToArray();
        var found = await QueryAsync(conn, tx,
            $"""
             select id, key, day, amount, trim(currency), counterparty_norm, purpose, value_day, status, ({FileKeys}) from bookings
             where user_id = $1 and account_id = $2 and ended_by_id is null and amount = any($3) and day between $4 and $5 and key not like 'manual:%'
             """, r => (Booking: new StoredBooking(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), false, Ingest.PurposeNorm(r.GetString(6)),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7), r.GetString(8)), File: r.GetBoolean(9)),
            userId, accountId, amounts, days.Min().AddDays(-Ingest.WindowAfter), days.Max().AddDays(Ingest.WindowBefore));
        if (!found.Any(f => f.File)) return none;
        var own = (await QueryAsync(conn, tx, "select name from accounts where user_id = $1", r => r.GetString(0), userId)).Select(Counterparty.Normalise).Where(n => n.Length >= 3).ToHashSet(StringComparer.Ordinal);
        return BankIngest.TakeOver(fresh, [.. found.Where(f => f.File).Select(f => f.Booking)], [.. found.Where(f => !f.File).Select(f => f.Booking)], own);
    }

    private static StoredBankRow ReadStored(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3),
        r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.GetDecimal(5), r.GetString(6), r.GetString(7), r.GetString(8), r.TextOrNull(9), r.IsDBNull(10) ? null : r.GetFieldValue<byte[]>(10),
        r.GetBoolean(11), r.GetBoolean(12), r.IsDBNull(13) ? null : r.Time(13), r.IsDBNull(14) ? null : r.GetGuid(14));

    /// <summary>
    /// The same payment is stored twice, under its old <c>fp:</c> key and its <c>er:</c> key. A copy nobody touched is deleted and its id points at the
    /// <c>er:</c> row; a copy a person worked on stays and is marked as ended by it.
    /// </summary>
    private async Task MergeCopyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, StoredBankRow copy, Guid keptId, DateTimeOffset now, SyncCounts counts, CancellationToken ct)
    {
        counts.Add("merged");
        await Finance.Planned.PlannedStore.MoveAsync(new Finance.Logic.ConnDb(conn, tx), userId, copy.Id, keptId, ct);
        if (copy.Untouched)
        {
            await conn.ExecAsync(tx, "delete from bookings where user_id = $1 and id = $2", ct, userId, copy.Id);
            await conn.ExecAsync(tx, BookingSuccessors.Add, ct, userId, copy.Id, keptId, accountId, copy.Status == Candidate.Pending ? copy.Key : null, now);
        }
        else await conn.ExecAsync(tx, "update bookings set ended_at = coalesce(ended_at, $3), ended_by_id = $4 where user_id = $1 and id = $2", ct, userId, copy.Id, now, keptId);
    }

    // ---- after a read

    /// <summary>How far back a bank is asked about a row that is still pending (days). No bank holds a payment longer, and few give more.</summary>
    public const int OldestAsked = 90;

    /// <summary>How old a pending row is before a read that could not read every row may let go of it (days).</summary>
    public const int SurelyGone = 14;

    /// <summary>The day of a pending row; one the bank gave no day has the day it was first seen.</summary>
    private const string PendingDay = "coalesce(b.day, b.first_seen_at::date)";

    /// <summary>
    /// From when a read has to ask so that every open pending row is inside its window: <paramref name="from"/>, or the day of the oldest one when that is
    /// earlier, at most <see cref="OldestAsked"/> days back. Without this a row that stays pending longer than the overlap was never asked about again.
    /// </summary>
    public async Task<DateOnly?> WindowAsync(Guid userId, Guid accountId, DateOnly? from, DateOnly today, CancellationToken ct)
    {
        if (from is not { } usual) return null;
        var oldest = await db.ScalarAsync<DateOnly?>($"select min({PendingDay}) from bookings b where b.user_id = $1 and b.account_id = $2 and b.status = 'pending' and b.ended_at is null and {PendingDay} >= $3", ct, userId, accountId, today.AddDays(-OldestAsked));
        return oldest is { } day && day < usual ? day : usual;
    }

    /// <summary>
    /// After a <b>complete</b> read (ARCHITECTURE 6.6, step 2): the pending rows of the account that the read did not see and that lie inside its window
    /// (<paramref name="from"/>: no window means every pending row) are resolved, and those too old for any bank to answer for (<see cref="OldestAsked"/>).
    /// A row the bank gave no day has the day it was first seen. After a read that reached the end but had rows it could not read, only the ones before
    /// <paramref name="until"/> go. One nobody touched is deleted and remembered by its key; one a person worked on stays and is marked <c>ended_at</c>.
    /// </summary>
    public Task<(int Resolved, int Ended)> ResolvePendingAsync(Guid userId, Guid accountId, IReadOnlyCollection<string> seen, DateOnly? from, DateOnly today, DateOnly? until, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            var now = time.GetUtcNow();
            const string Dropped = "b.user_id = $1 and b.account_id = $2 and b.status = 'pending' and b.ended_by_id is null and b.key <> all($3) and ($4::date is null or " + PendingDay + " >= $4 or " + PendingDay + " < $6) and ($7::date is null or " + PendingDay + " < $7)";
            var resolved = (long)(await conn.Cmd(tx,
                $"""
                 with gone as (delete from bookings b where {Dropped} and {BookingStore.Untouched("b")} returning b.id, b.key),
                 remembered as (insert into booking_successors (user_id, old_id, account_id, old_key, at) select $1, id, $2, key, $5 from gone returning 1)
                 select count(*) from remembered
                 """, userId, accountId, seen.ToArray(), from, now, today.AddDays(-OldestAsked), until).ExecuteScalarAsync(ct))!;
            var ended = await conn.ExecAsync(tx, $"update bookings b set ended_at = $5 where {Dropped} and b.ended_at is null and not ({BookingStore.Untouched("b")})", ct, userId, accountId, seen.ToArray(), from, now, today.AddDays(-OldestAsked), until);
            return ((int)resolved, ended);
        }, ct);

    /// <summary>
    /// Step 3 of ARCHITECTURE 6.6, on the rows stored: a pending row that a booked one replaced (<see cref="PendingSupersession"/>) is deleted when nobody
    /// touched it, and remembered by its key; otherwise it stays, marked as ended by that booking. A booking some pending row is already ended by is not
    /// offered again.
    /// </summary>
    public Task<(int Superseded, int Ended)> SupersedePendingAsync(Guid userId, Guid accountId, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            var now = time.GetUtcNow();
            var pending = await QueryAsync(conn, tx,
                $"select b.id, b.amount, b.currency, {PendingDay}, b.counterparty_norm, b.first_seen_at, b.key, {BookingStore.Untouched("b")} from bookings b where b.user_id = $1 and b.account_id = $2 and b.status = 'pending' and b.ended_by_id is null",
                r => (Candidate: new PendingCandidate(r.GetGuid(0), r.GetDecimal(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetString(4), r.Time(5)), Key: r.GetString(6), Untouched: r.GetBoolean(7)), userId, accountId);
            if (pending.Count == 0) return (0, 0);
            var booked = await QueryAsync(conn, tx,
                """
                select b.id, b.amount, b.currency, b.day, b.counterparty_norm,
                  coalesce((select min(o.at) from booking_origins o where o.user_id = b.user_id and o.booking_id = b.id and o.kind = 'bank'), b.first_seen_at) from bookings b
                where b.user_id = $1 and b.account_id = $2 and b.status = 'booked' and b.day is not null
                  and not exists (select 1 from bookings x where x.user_id = b.user_id and x.ended_by_id = b.id)
                """, r => new BookedCandidate(r.GetGuid(0), r.GetDecimal(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetString(4), r.Time(5)), userId, accountId);
            var (superseded, ended) = (0, 0);
            foreach (var (pendingId, bookedId) in PendingSupersession.Pair([.. pending.Select(p => p.Candidate)], booked))
            {
                var p = pending.Single(x => x.Candidate.Id == pendingId);
                await Finance.Planned.PlannedStore.MoveAsync(new Finance.Logic.ConnDb(conn, tx), userId, pendingId, bookedId, ct);
                if (p.Untouched)
                {
                    await conn.ExecAsync(tx, "delete from bookings where user_id = $1 and id = $2", ct, userId, pendingId);
                    await conn.ExecAsync(tx, BookingSuccessors.Add, ct, userId, pendingId, bookedId, accountId, p.Key, now);
                    superseded++;
                }
                else
                {
                    await conn.ExecAsync(tx, "update bookings set ended_at = coalesce(ended_at, $3), ended_by_id = $4 where user_id = $1 and id = $2", ct, userId, pendingId, now, bookedId);
                    // the person's work on the pending row stays with the booking that replaced it (ARCHITECTURE 13.3, 14.3): a category they set, unless the booking has one of theirs, and their say on a contract
                    await conn.ExecAsync(tx,
                        "update bookings b set category_id = p.category_id, category_source = 'manual', updated_at = $4 from bookings p where p.user_id = $1 and p.id = $2 and b.user_id = $1 and b.id = $3 and p.category_source = 'manual' and coalesce(b.category_source, '') not in ('manual', 'import')",
                        ct, userId, pendingId, bookedId, now);
                    await conn.ExecAsync(tx,
                        "update bookings b set contract_id = p.contract_id, contract_source = p.contract_source from bookings p where p.user_id = $1 and p.id = $2 and b.user_id = $1 and b.id = $3 and p.contract_source in ('manual', 'none') and coalesce(b.contract_source, '') not in ('manual', 'none')",
                        ct, userId, pendingId, bookedId);
                    await conn.ExecAsync(tx, "insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, collection_id, $3, $4 from booking_collections where user_id = $1 and booking_id = $2 on conflict do nothing", ct, userId, pendingId, bookedId, now);
                    await conn.ExecAsync(tx, "insert into booking_ratings (user_id, booking_id, rating, created_at, updated_at) select $1, $3, rating, created_at, updated_at from booking_ratings where user_id = $1 and booking_id = $2 on conflict do nothing", ct, userId, pendingId, bookedId);
                    ended++;
                }
            }
            return (superseded, ended);
        }, ct);

    /// <summary>
    /// Appends the bank's figures as it sent them (ARCHITECTURE 6.7), after the rows of the read: a figure is written only when the latest one of the
    /// same account, currency and type differs in amount or day, so a sync every six hours does not write four rows a day for an account that did not move.
    /// </summary>
    public Task<int> AddBalancesAsync(Guid userId, Guid accountId, string source, IReadOnlyList<BankBalance> balances, DateOnly today, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            var (now, written) = (time.GetUtcNow(), 0);
            foreach (var b in balances)
            {
                var latest = await QueryAsync(conn, tx, "select amount, as_of from balances where user_id = $1 and account_id = $2 and currency = $3 and type = $4 order by as_of desc, captured_at desc limit 1",
                    r => (r.GetDecimal(0), r.GetFieldValue<DateOnly>(1)), userId, accountId, b.Money.Currency, b.Type);
                var asOf = b.AsOf ?? today;
                if (latest.Count == 1 && latest[0] == (b.Money.Amount, asOf)) continue;
                await conn.ExecAsync(tx, "insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values ($1, $2, $3, $4, $5, $6, $9, $7, $8)", ct,
                    Ids.New(), userId, accountId, b.Money.Amount, b.Money.Currency, b.Type, asOf, now, source);
                written++;
            }
            return written;
        }, ct);

    /// <summary>
    /// The kind the bank reports for a bank account (FinTS: the HIUPD Kontoart), taken over once for an account that the bank link itself made (source
    /// <c>fints</c>, whose kind the person cannot change: <c>AccountStore.UpdateAsync</c> writes the kind of a manual account only) and that still says
    /// "current account", the kind every account had before 1.0.3 read the Kontoart. An account the person made or chose a kind for is never touched.
    /// </summary>
    public Task<bool> AdoptBankKindAsync(Guid userId, Guid bankAccountId, string? cashAccountType, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var kind = EbData.KindOf(cashAccountType);
            await conn.ExecAsync(tx, "update bank_accounts set cash_account_type = $3 where user_id = $1 and id = $2 and cash_account_type is distinct from $3", ct, userId, bankAccountId, cashAccountType);
            if (kind == "current") return false;
            var changed = await conn.Cmd(tx,
                """
                update accounts a set kind = $3, updated_at = $4
                from bank_accounts b
                where b.user_id = $1 and b.id = $2 and a.user_id = b.user_id and a.id = b.account_id and a.source = 'fints' and a.kind = 'current' and not a.kind_set
                returning a.id
                """, userId, bankAccountId, kind, time.GetUtcNow()).ExecuteScalarAsync(ct);
            if (changed is not Guid accountId) return false;
            await audit.AddAsync(conn, tx, userId, "account.kind_from_bank", accountId, new Dictionary<string, string> { ["kind"] = kind }, ct);
            return true;
        }, ct);

    /// <summary>What a read left on its bank account: when it was tried, whether it was complete (then its newest booked day moves the next window forward, never back), and its error.</summary>
    public Task<int> FinishAccountAsync(Guid userId, Guid bankAccountId, bool complete, DateOnly? newestBooked, string? errorCode, CancellationToken ct) =>
        db.ExecAsync(
            """
            update bank_accounts set last_attempt_at = $3, error_code = $4,
              last_complete_at = case when $5 then $3 else last_complete_at end,
              latest_booking_day = case when $5 and $6::date is not null then greatest(coalesce(latest_booking_day, $6), $6) else latest_booking_day end
            where user_id = $1 and id = $2
            """, ct, userId, bankAccountId, time.GetUtcNow(), errorCode, complete, newestBooked);

    /// <summary>
    /// Writes the run and how it left its connection in one transaction (ARCHITECTURE 6.5, step 6), prunes the runs to the last 50, and audits a failure
    /// by its class (the first of a streak, never an amount).
    /// </summary>
    public Task RecordRunAsync(Guid userId, Guid connectionId, string trigger, DateTimeOffset started, string result, string? errorCode, string? providerCode, string? failureClass,
        SyncCounts counts, ConnectionUpdate update, CancellationToken ct, Guid? runId = null) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var now = time.GetUtcNow();
            var before = await conn.Cmd(tx, "select error_code from bank_connections where user_id = $1 and id = $2 for update", userId, connectionId).ExecuteScalarAsync(ct) as string;
            await conn.ExecAsync(tx,
                "insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result, error_code, provider_code, counts) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::jsonb)", ct,
                runId ?? Ids.New(), userId, connectionId, trigger, started, now, result, errorCode, providerCode, counts.ToJson());
            await conn.ExecAsync(tx,
                "delete from bank_sync_runs where user_id = $1 and connection_id = $2 and id not in (select id from bank_sync_runs where user_id = $1 and connection_id = $2 order by started_at desc, id desc limit $3)", ct,
                userId, connectionId, KeptRuns);
            if (update.Keep)
                await conn.ExecAsync(tx, "update bank_connections set last_attempt_at = $3, valid_until = coalesce($4, valid_until), updated_at = $3 where user_id = $1 and id = $2 and state <> 'removed'", ct, userId, connectionId, now, update.ValidUntil);
            else
                await conn.ExecAsync(tx,
                    """
                    update bank_connections set state = $3, next_run_at = $4, rest_until = $5, failures = $6, error_code = $7, last_attempt_at = $8,
                      last_ok_at = case when $9 then $8 else last_ok_at end, valid_until = coalesce($10, valid_until), updated_at = $8
                    where user_id = $1 and id = $2 and state <> 'removed'
                    """, ct, userId, connectionId, update.State, update.NextRunAt, update.RestUntil, update.Failures, update.ErrorCode, now, update.Ok, update.ValidUntil);
            if (result == "failed" && errorCode != before)
                await audit.AddAsync(conn, tx, userId, "bank.sync_failed", connectionId, new Dictionary<string, string> { ["class"] = failureClass ?? "unknown", ["code"] = errorCode ?? "" }, ct);
        }, ct);

    /// <summary>A replay of kept answers leaves a run (trigger <c>replay</c>) and nothing else: the connection's state, schedule and failures are the bank's business and no bank was asked.</summary>
    public Task RecordReplayAsync(Guid userId, Guid connectionId, Guid runId, DateTimeOffset started, string result, string? errorCode, SyncCounts counts, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx,
                "insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result, error_code, provider_code, counts) values ($1, $2, $3, 'replay', $4, $5, $6, $7, null, $8::jsonb)", ct,
                runId, userId, connectionId, started, time.GetUtcNow(), result, errorCode, counts.ToJson());
            await conn.ExecAsync(tx,
                "delete from bank_sync_runs where user_id = $1 and connection_id = $2 and id not in (select id from bank_sync_runs where user_id = $1 and connection_id = $2 order by started_at desc, id desc limit $3)", ct,
                userId, connectionId, KeptRuns);
        }, ct);

    /// <summary>
    /// A run that threw something nobody planned for, or that could not begin (the application's key does not open, FinTS is switched off): only <i>this</i> connection fails and backs off (as any failed run does), so the runner's job goes on
    /// for everybody else and does not back off as a whole (review of phase B), and the run is written down, so the page can say why the connection is old (BANKS-6). Nothing of an exception is stored: the code says it
    /// (<c>bank.sync_failed</c> unless the caller knows better).
    /// </summary>
    public async Task RecordCrashAsync(Guid userId, Guid connectionId, string trigger, DateTimeOffset started, TimeSpan interval, CancellationToken ct, string code = "bank.sync_failed")
    {
        var rows = await db.QueryAsync("select state, failures from bank_connections where user_id = $1 and id = $2 and state in ('active', 'failing')", r => (State: r.GetString(0), Failures: r.GetInt32(1)), ct, userId, connectionId);
        if (rows.Count == 0) return;
        var (state, failures) = (rows[0].State, rows[0].Failures + 1);
        var update = new ConnectionUpdate(failures >= BankRunner.FailingFrom || state == "failing" ? "failing" : "active", time.GetUtcNow() + BankRunner.Backoff(interval, failures), null, failures, code, false, null);
        await RecordRunAsync(userId, connectionId, trigger, started, "failed", code, null, "unknown", new SyncCounts(), update, ct);
    }

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, Func<NpgsqlDataReader, T> map, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }
}
