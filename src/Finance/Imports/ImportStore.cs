using System.Globalization;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Bookings;
using Npgsql;

namespace Finance.Imports;

/// <summary>A run as the person's list shows it. The plan and its digest never leave the server this way.</summary>
public sealed record ImportRun(Guid Id, Guid? AccountId, string Format, string FileName, string State, ImportCounts Counts, DateTimeOffset CreatedAt, DateTimeOffset? AppliedAt);

/// <summary>A dry run: the run that keeps it, the plan, the candidates it was made from, and the digest an apply has to name (hex).</summary>
public sealed record PlannedRun(Guid Id, Plan Plan, IReadOnlyList<Candidate> Candidates, string Digest);

/// <summary>How an apply ended: written, or refused because the plan is no longer the one the person saw (with the new one to look at).</summary>
public abstract record ApplyOutcome;
public sealed record Applied(ImportCounts Counts) : ApplyOutcome;
public sealed record Changed(PlannedRun Run) : ApplyOutcome;

/// <summary>What a rollback did: bookings deleted, bookings put back as they were, and the bookings a person changed since, kept and named.</summary>
public sealed record RolledBack(int Deleted, int Restored, IReadOnlyList<Guid> Kept);

/// <summary>
/// The import runs of a person (ARCHITECTURE 3.1): a dry run is kept encrypted in its row, an apply writes it in one transaction under the lock of
/// the account, a rollback takes it back. Every statement names the owner (DATA-03); an account of somebody else is refused by the composite keys.
/// </summary>
public sealed class ImportStore(NpgsqlDataSource db, SecretBox box, AppAuditStore audit, TimeProvider time)
{
    /// <summary>The key of the one-writer-per-account lock. An import and, from milestone 2, a sync of the same account take the same one.</summary>
    public const string AccountLockKey = "hashtextextended('account:' || $1::text, 0)";

    private const string AccountLock = $"select pg_advisory_xact_lock({AccountLockKey})";
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions CountsJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>What <c>import_runs.plan</c> holds: the candidates, which an apply plans again from, and the plan the person was shown.</summary>
    private sealed record StoredPlan(IReadOnlyList<Candidate> Candidates, Plan Plan);

    /// <summary>
    /// Clears the plans of the person that are older than 24 hours (ARCHITECTURE 3.1): the candidates hold the whole file, which is kept only as long
    /// as a dry run needs it. Called before every plan and every apply, so an old plan can never be applied; the background runner will call it too.
    /// </summary>
    public Task<int> ExpireAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("update import_runs set state = 'expired', plan = null, plan_digest = null where user_id = $1 and state = 'previewed' and created_at < $2",
            ct, userId, time.GetUtcNow() - PlanLifetime);

    /// <summary>The runs of the person, newest first, page by page (LIST-01).</summary>
    public async Task<Page<ImportRun>> ListAsync(Guid userId, PageRequest page, CancellationToken ct = default)
    {
        Guid? after = Cursor.TryDecode(page.Cursor, out var id) ? id : null;
        var rows = await db.QueryAsync(
            "select id, account_id, format, file_name, state, counts, created_at, applied_at from import_runs where user_id = $1 and ($2::uuid is null or id < $2) order by id desc limit $3",
            r => new ImportRun(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4),
                JsonSerializer.Deserialize<ImportCounts>(r.GetString(5), CountsJson)!, r.Time(6), r.IsDBNull(7) ? null : r.Time(7)),
            ct, userId, after, page.Limit + 1);
        return Page<ImportRun>.From(rows, page.Limit, r => Cursor.Encode(r.Id));
    }

    /// <summary>The dry run: plans the candidates against the account as it is now and keeps the plan for 24 hours. Writes nothing else.</summary>
    public async Task<Result<PlannedRun>> PlanAsync(Guid userId, Guid accountId, string format, string fileName, byte[] fileSha256, IReadOnlyList<Candidate> candidates, CancellationToken ct = default)
    {
        await ExpireAsync(userId, ct);
        await using var conn = await db.OpenConnectionAsync(ct);
        var plan = Ingest.Plan(accountId, format, candidates, await SnapshotAsync(conn, null, userId, accountId, format, candidates, ct));
        var run = new PlannedRun(Ids.New(), plan, candidates, Convert.ToHexStringLower(Ingest.Digest(plan)));
        try
        {
            await conn.ExecAsync(null,
                """
                insert into import_runs (id, user_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, 'previewed', $9::jsonb, $10)
                """, ct, run.Id, userId, accountId, format, fileName, fileSha256, Seal(run), Convert.FromHexString(run.Digest),
                JsonSerializer.Serialize(plan.Counts(), CountsJson), time.GetUtcNow());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        return run;
    }

    /// <summary>
    /// Applies a dry run in one transaction under the lock of its account. Inside the lock the candidates are planned again: if that plan's digest
    /// is not <paramref name="digest"/>, the account changed since the person looked (or two applies raced), nothing is written, and the new plan is
    /// kept and answered. Otherwise new rows and the chosen probably-same rows (<paramref name="keep"/>) become bookings, enriching rows add their
    /// split lines, a recomputing balance becomes an anchor, and every effect is recorded for the rollback.
    /// </summary>
    public async Task<Result<ApplyOutcome>> ApplyAsync(Guid userId, Guid runId, byte[] digest, IReadOnlySet<int> keep, CancellationToken ct = default)
    {
        await ExpireAsync(userId, ct);
        return await db.InTransactionAsync<Result<ApplyOutcome>>(async (conn, tx) =>
        {
            await using var find = conn.Cmd(tx, "select account_id, state, plan from import_runs where user_id = $1 and id = $2 for update", userId, runId);
            Guid? accountId;
            string state;
            byte[]? sealedPlan;
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (accountId, state, sealedPlan) = (r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<byte[]>(2));
            }
            if (state == "expired") return Error.Conflict("import.expired", "The dry run is older than 24 hours; read the file again.");
            // an account deleted since, or a plan that does not open in this row (copied from another, or the key changed), cannot be applied either
            if (state != "previewed" || accountId is not { } account || sealedPlan is null
                || box.Open("import_runs", "plan", runId, sealedPlan) is not { } json || JsonSerializer.Deserialize<StoredPlan>(json, Ingest.Json) is not { } stored)
                return Error.Conflict("import.not_open", "This import cannot be applied any more.");

            await conn.ExecAsync(tx, AccountLock, ct, account);
            var plan = Ingest.Plan(account, stored.Plan.Format, stored.Candidates, await SnapshotAsync(conn, tx, userId, account, stored.Plan.Format, stored.Candidates, ct));
            var current = Ingest.Digest(plan);
            if (!current.AsSpan().SequenceEqual(digest))
            {
                var run = new PlannedRun(runId, plan, stored.Candidates, Convert.ToHexStringLower(current));
                await conn.ExecAsync(tx, "update import_runs set plan = $3, plan_digest = $4, counts = $5::jsonb where user_id = $1 and id = $2", ct,
                    userId, runId, Seal(run), current, JsonSerializer.Serialize(plan.Counts(), CountsJson));
                return new Changed(run);
            }
            if (keep.Any(i => i < 0 || i >= plan.Rows.Count || plan.Rows[i].Outcome != Ingest.ProbablySame))
            {
                var v = new Validator();
                v.Fail("keep", "import.keep_invalid");
                return v.Error!;
            }

            // one moment for everything this run writes: a booking whose updated_at is still this moment has not been changed by a person since
            var now = time.GetUtcNow();
            foreach (var row in plan.Rows)
            {
                var c = stored.Candidates[row.Row];
                if (row.Outcome == Ingest.New || row.Outcome == Ingest.ProbablySame && keep.Contains(row.Row))
                {
                    var id = Ids.New();
                    await conn.ExecAsync(tx,
                        """
                        insert into bookings (id, user_id, account_id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, raw, first_seen_at, updated_at)
                        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $14)
                        """, ct, id, userId, account, row.Key, c.Status, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, c.Counterparty,
                        Counterparty.Normalise(c.Counterparty), c.Purpose, box.Seal("bookings", "raw", id, Convert.ToBase64String(c.Raw)), now);
                    await AddLinesAsync(conn, tx, userId, id, c, ct);
                    await conn.ExecAsync(tx, "insert into import_effects (run_id, user_id, booking_id, effect) values ($1, $2, $3, 'created')", ct, runId, userId, id);
                }
                else if (row.Outcome == Ingest.Enriches)
                {
                    // the plan enriches only a booking without lines, so the state before is its moment of change and no lines
                    var id = row.Matches[0];
                    await conn.ExecAsync(tx,
                        """
                        insert into import_effects (run_id, user_id, booking_id, effect, before)
                        select $1, $2, id, 'enriched', jsonb_build_object('updated_at', updated_at, 'lines', '[]'::jsonb) from bookings where user_id = $2 and id = $3
                        """, ct, runId, userId, id);
                    await AddLinesAsync(conn, tx, userId, id, c, ct);
                    await conn.ExecAsync(tx, "update bookings set updated_at = $3 where user_id = $1 and id = $2", ct, userId, id, now);
                }
            }
            if (plan.Balance is { Outcome: Ingest.New } anchor && stored.Candidates[anchor.Row].Balance is { } balance)
                await conn.ExecAsync(tx,
                    """
                    insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at, import_run_id)
                    values ($1, $2, $3, $4, $5, $6, 'file', $7, $8, $9)
                    """, ct, Ids.New(), userId, account, balance.Money.Amount, balance.Money.Currency, Ingest.FileBalanceType, balance.AsOf, now, runId);

            var counts = plan.Counts(keep.Count);
            await conn.ExecAsync(tx, "update import_runs set state = 'applied', applied_at = $3, plan = null, plan_digest = null, counts = $4::jsonb where user_id = $1 and id = $2",
                ct, userId, runId, now, JsonSerializer.Serialize(counts, CountsJson));
            await audit.AddAsync(conn, tx, userId, "import.applied", runId, new Dictionary<string, string>
            {
                ["account"] = account.ToString(), ["created"] = Text(counts.New + counts.Kept), ["enriched"] = Text(counts.Enriched), ["same"] = Text(counts.Same),
                ["probably_same"] = Text(counts.ProbablySame), ["refused"] = Text(counts.Refused.Values.Sum()), ["balances"] = Text(counts.Balances),
            }, ct);
            return new Applied(counts);
        }, ct);
    }

    /// <summary>
    /// Takes an applied run back (ARCHITECTURE 3.1), reading only what it recorded: what it created is deleted, what it enriched is put back, the
    /// balance it anchored is deleted. A booking a person changed since (a note, ignored, a refund) is kept and named: that change would go with it.
    /// </summary>
    public Task<Result<RolledBack>> RollbackAsync(Guid userId, Guid runId, CancellationToken ct = default) =>
        db.InTransactionAsync<Result<RolledBack>>(async (conn, tx) =>
        {
            await using var find = conn.Cmd(tx, "select account_id, state from import_runs where user_id = $1 and id = $2 for update", userId, runId);
            Guid? accountId;
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                if (r.GetString(1) != "applied") return Error.Conflict("import.not_applied", "Only an applied import can be rolled back.");
                accountId = r.IsDBNull(0) ? null : r.GetGuid(0);
            }
            // without its account the run's bookings went with the account; there is nothing left to lock or to take back but the run's state
            if (accountId is { } account) await conn.ExecAsync(tx, AccountLock, ct, account);

            const string Effects =
                """
                from import_effects e join import_runs r on r.user_id = e.user_id and r.id = e.run_id
                where e.user_id = $1 and e.run_id = $2 and b.user_id = $1 and b.id = e.booking_id
                """;
            var kept = await QueryAsync(conn, tx, $"select b.id from bookings b where exists (select 1 {Effects} and b.updated_at <> r.applied_at) order by b.id", r => r.GetGuid(0), ct, userId, runId);
            var deleted = await conn.ExecAsync(tx, $"delete from bookings b where exists (select 1 {Effects} and e.effect = 'created' and b.updated_at = r.applied_at)", ct, userId, runId);
            await conn.ExecAsync(tx,
                $"delete from booking_lines l where l.user_id = $1 and exists (select 1 from bookings b where b.id = l.booking_id and exists (select 1 {Effects} and e.effect = 'enriched' and b.updated_at = r.applied_at))",
                ct, userId, runId);
            var restored = await conn.ExecAsync(tx,
                $"update bookings b set updated_at = (e.before ->> 'updated_at')::timestamptz {Effects} and e.effect = 'enriched' and b.updated_at = r.applied_at",
                ct, userId, runId);
            await conn.ExecAsync(tx, "delete from balances where user_id = $1 and import_run_id = $2", ct, userId, runId);
            await conn.ExecAsync(tx, "update import_runs set state = 'rolled_back' where user_id = $1 and id = $2", ct, userId, runId);
            await audit.AddAsync(conn, tx, userId, "import.rolled_back", runId, new Dictionary<string, string>
            {
                ["deleted"] = Text(deleted), ["restored"] = Text(restored), ["kept"] = Text(kept.Count),
            }, ct);
            return new RolledBack(deleted, restored, kept);
        }, ct);

    /// <summary>
    /// What the plan needs to know of the account: the bookings that carry one of the candidates' keys or lie on one of their days (only those can be
    /// the same or of the same meaning), and the balances from files on the day of a reported balance.
    /// </summary>
    private static async Task<IngestSnapshot> SnapshotAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid accountId, string format, IReadOnlyList<Candidate> candidates, CancellationToken ct)
    {
        var keys = Ingest.Keys(accountId, format, candidates).OfType<string>().ToArray();
        var days = candidates.Select(c => c.Day).OfType<DateOnly>().Distinct().ToArray();
        var bookings = await QueryAsync(conn, tx,
            """
            select b.id, b.key, b.day, b.amount, b.currency, b.counterparty_norm, exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id)
            from bookings b where b.user_id = $1 and b.account_id = $2 and (b.key = any($3) or b.day = any($4) or ($5 and b.day is null))
            """,
            r => new StoredBooking(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetBoolean(6)),
            ct, userId, accountId, keys, days, candidates.Any(c => c.Day is null));
        var balances = await QueryAsync(conn, tx,
            "select amount, currency, as_of from balances where user_id = $1 and account_id = $2 and source = 'file' and as_of = any($3)",
            r => new StoredBalance(r.GetDecimal(0), r.GetString(1), r.GetFieldValue<DateOnly>(2)),
            ct, userId, accountId, candidates.Select(c => c.Balance?.AsOf).OfType<DateOnly>().Distinct().ToArray());
        return new(bookings, balances);
    }

    private static async Task AddLinesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, Candidate c, CancellationToken ct)
    {
        foreach (var (line, sort) in (c.Lines ?? []).Select((l, i) => (l, i)))
            await conn.ExecAsync(tx, "insert into booking_lines (id, user_id, booking_id, amount, note, sort) values ($1, $2, $3, $4, $5, $6)", ct,
                Ids.New(), userId, bookingId, line.Amount, line.Note, sort);
    }

    private byte[] Seal(PlannedRun run) => box.Seal("import_runs", "plan", run.Id, JsonSerializer.Serialize(new StoredPlan(run.Candidates, run.Plan), Ingest.Json));

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }
}
