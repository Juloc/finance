using System.Globalization;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Npgsql;

namespace Finance.Imports;

/// <summary>A run as the person's list shows it, with the upload it came from. The plan and its digest never leave the server this way.</summary>
public sealed record ImportRun(Guid Id, Guid? UploadId, Guid? AccountId, string Format, string FileName, string State, ImportCounts Counts, DateTimeOffset CreatedAt, DateTimeOffset? AppliedAt);

/// <summary>The file the runs of an upload come from: the id they share, its format, name and hash, and for a CSV the column roles the person chose.</summary>
public sealed record ImportUpload(Guid Id, string Format, string FileName, byte[] Sha256, IReadOnlyList<string>? Roles);

/// <summary>
/// A dry run of one account of a file: the run that keeps it, the account it goes to (null: the account the file names is made when the run is
/// applied), the plan, what the reader read, and the digest an apply has to name (hex).
/// </summary>
public sealed record PlannedRun(Guid Id, Guid? AccountId, Plan Plan, SourceRows Source, string Digest);

/// <summary>What the person chose for an account of a file before: the account here, and for a CSV layout its column roles.</summary>
public sealed record RememberedSource(Guid AccountId, IReadOnlyList<string>? Roles);

/// <summary>How an apply ended: written, or refused because the plan is no longer the one the person saw (with the new one to look at).</summary>
public abstract record ApplyOutcome;
public sealed record Applied(ImportCounts Counts) : ApplyOutcome;
public sealed record Changed(PlannedRun Run) : ApplyOutcome;

/// <summary>
/// What a rollback did: bookings deleted, bookings put back as they were, the bookings a person changed since, kept and named, and whether the account
/// the run made was deleted with them (it is when nothing is left on it).
/// </summary>
public sealed record RolledBack(int Deleted, int Restored, IReadOnlyList<Guid> Kept, bool AccountDeleted);

/// <summary>
/// The import runs of a person (ARCHITECTURE 3.1): a dry run is kept encrypted in its row, an apply writes it in one transaction under the lock of
/// the account, a rollback takes it back. Every statement names the owner (DATA-03); an account of somebody else is refused by the composite keys.
/// </summary>
public sealed class ImportStore(NpgsqlDataSource db, SecretBox box, AppAuditStore audit, AccountStore accounts, AccountGroupStore groups, TimeProvider time)
{
    /// <summary>The key of the one-writer-per-account lock. An import and, from milestone 2, a sync of the same account take the same one.</summary>
    public const string AccountLockKey = "hashtextextended('account:' || $1::text, 0)";

    private const string AccountLock = $"select pg_advisory_xact_lock({AccountLockKey})";
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions CountsJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>
    /// What <c>import_runs.plan</c> holds: what the reader read, which an apply plans again from, the plan the person was shown, the CSV roles to
    /// remember, and whether the account is to be made (the plan was then made for <see cref="Plan.AccountId"/>, which nobody has yet).
    /// </summary>
    private sealed record StoredPlan(SourceRows Source, Plan Plan, IReadOnlyList<string>? Roles, bool NewAccount);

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
            "select id, upload_id, account_id, format, file_name, state, counts, created_at, applied_at from import_runs where user_id = $1 and ($2::uuid is null or id < $2) order by id desc limit $3",
            r => new ImportRun(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5),
                JsonSerializer.Deserialize<ImportCounts>(r.GetString(6), CountsJson)!, r.Time(7), r.IsDBNull(8) ? null : r.Time(8)),
            ct, userId, after, page.Limit + 1);
        return Page<ImportRun>.From(rows, page.Limit, r => Cursor.Encode(r.Id));
    }

    /// <summary>The accounts the person chose before for these sources of a format (<c>import_sources</c>).</summary>
    public async Task<Dictionary<string, RememberedSource>> RememberedAsync(Guid userId, string format, string[] keys, CancellationToken ct = default) =>
        (await db.QueryAsync("select source_key, account_id, layout::text from import_sources where user_id = $1 and format = $2 and source_key = any($3)",
            r => (Key: r.GetString(0), Source: new RememberedSource(r.GetGuid(1), r.IsDBNull(2) ? null : JsonSerializer.Deserialize<string[]>(r.GetString(2)))),
            ct, userId, format, keys)).ToDictionary(x => x.Key, x => x.Source, StringComparer.Ordinal);

    /// <summary>
    /// The dry run of one account of a file: plans what the reader read against the account as it is now and keeps the plan for 24 hours. Writes
    /// nothing else. Without <paramref name="accountId"/> the account the file names is made when the run is applied: its id is chosen now, so the
    /// plan, its file keys and its digest are the ones the apply will compute.
    /// </summary>
    public async Task<Result<PlannedRun>> PlanAsync(Guid userId, ImportUpload upload, SourceRows source, Guid? accountId, CancellationToken ct = default)
    {
        await ExpireAsync(userId, ct);
        var target = accountId ?? Ids.New();
        await using var conn = await db.OpenConnectionAsync(ct);
        var plan = Ingest.Plan(target, upload.Format, source, await SnapshotAsync(conn, null, userId, target, upload.Format, source.Candidates, ct));
        var run = new PlannedRun(Ids.New(), accountId, plan, source, Convert.ToHexStringLower(Ingest.Digest(plan)));
        try
        {
            await conn.ExecAsync(null,
                """
                insert into import_runs (id, user_id, upload_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, 'previewed', $10::jsonb, $11)
                """, ct, run.Id, userId, upload.Id, accountId, upload.Format, upload.FileName, upload.Sha256,
                Seal(run.Id, new StoredPlan(source, plan, upload.Roles, accountId is null)), Convert.FromHexString(run.Digest),
                JsonSerializer.Serialize(plan.Counts(), CountsJson), time.GetUtcNow());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        return run;
    }

    /// <summary>The open dry runs of an upload (applied or expired runs have no plan any more); not found when the person has no run of it.</summary>
    public async Task<Result<IReadOnlyList<PlannedRun>>> PreviewAsync(Guid userId, Guid uploadId, CancellationToken ct = default)
    {
        await ExpireAsync(userId, ct);
        await using var conn = await db.OpenConnectionAsync(ct);
        var (any, open) = await OpenRunsAsync(conn, null, userId, uploadId, ct);
        if (!any) return Error.NotFound();
        return open.Select(r => new PlannedRun(r.Id, r.AccountId, r.Stored.Plan, r.Stored.Source, Convert.ToHexStringLower(Ingest.Digest(r.Stored.Plan)))).ToArray();
    }

    /// <summary>
    /// Another account for some of the file's accounts (by their source key; null: make the one the file names), and every open run of the upload
    /// planned again, since the accounts may have changed too. An account of somebody else is not found, through the composite key.
    /// </summary>
    public async Task<Result<IReadOnlyList<PlannedRun>>> MapAsync(Guid userId, Guid uploadId, IReadOnlyDictionary<string, Guid?> targets, CancellationToken ct = default)
    {
        await ExpireAsync(userId, ct);
        try
        {
            return await db.InTransactionAsync<Result<IReadOnlyList<PlannedRun>>>(async (conn, tx) =>
            {
                var (any, open) = await OpenRunsAsync(conn, tx, userId, uploadId, ct);
                if (!any) return Error.NotFound();
                if (open.Count == 0) return Error.Conflict("import.not_open", "This import cannot be changed any more.");
                if (targets.Keys.Any(key => open.All(r => r.Stored.Source.Key != key)))
                {
                    var v = new Validator();
                    v.Fail("accounts", Validator.NotValid);
                    return v.Error!;
                }
                var planned = new List<PlannedRun>();
                foreach (var (id, accountId, stored) in open)
                {
                    var target = targets.TryGetValue(stored.Source.Key, out var chosen) ? chosen : accountId;
                    // an account still to be made keeps the id its plan was made for; one chosen to be made just now gets its id here
                    var planAccount = target ?? (accountId is null && stored.NewAccount ? stored.Plan.AccountId : Ids.New());
                    var plan = Ingest.Plan(planAccount, stored.Plan.Format, stored.Source, await SnapshotAsync(conn, tx, userId, planAccount, stored.Plan.Format, stored.Source.Candidates, ct));
                    var digest = Ingest.Digest(plan);
                    await conn.ExecAsync(tx, "update import_runs set account_id = $3, plan = $4, plan_digest = $5, counts = $6::jsonb where user_id = $1 and id = $2", ct,
                        userId, id, target, Seal(id, stored with { Plan = plan, NewAccount = target is null }), digest, JsonSerializer.Serialize(plan.Counts(), CountsJson));
                    planned.Add(new(id, target, plan, stored.Source, Convert.ToHexStringLower(digest)));
                }
                return planned;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// Applies a dry run in one transaction under the lock of its account. Inside the lock the candidates are planned again: if that plan's digest
    /// is not <paramref name="digest"/>, the account changed since the person looked (or two applies raced), nothing is written, and the new plan is
    /// kept and answered. Otherwise new rows and the chosen probably-same rows (<paramref name="keep"/>) become bookings, enriching rows add their
    /// split lines, a recomputing balance becomes an anchor, and every effect is recorded for the rollback. An account the file named and nobody had
    /// is made first, unless nothing would be written on it; the account a source ended on is remembered for the next file of that source.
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
            // a plan that does not open in this row (copied from another, or the key changed), or an account deleted since, cannot be applied either
            if (state != "previewed" || sealedPlan is null || Open(runId, sealedPlan) is not { } stored || accountId is null && !stored.NewAccount)
                return Error.Conflict("import.not_open", "This import cannot be applied any more.");
            var account = accountId ?? stored.Plan.AccountId;

            await conn.ExecAsync(tx, AccountLock, ct, account);
            var plan = Ingest.Plan(account, stored.Plan.Format, stored.Source, await SnapshotAsync(conn, tx, userId, account, stored.Plan.Format, stored.Source.Candidates, ct));
            var current = Ingest.Digest(plan);
            if (!current.AsSpan().SequenceEqual(digest))
            {
                var run = new PlannedRun(runId, accountId, plan, stored.Source, Convert.ToHexStringLower(current));
                await conn.ExecAsync(tx, "update import_runs set plan = $3, plan_digest = $4, counts = $5::jsonb where user_id = $1 and id = $2", ct,
                    userId, runId, Seal(runId, stored with { Plan = plan }), current, JsonSerializer.Serialize(plan.Counts(), CountsJson));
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
            // an account for a file whose every row was refused would be an empty account nobody asked for
            var makeAccount = accountId is null && (plan.Rows.Any(r => r.Outcome == Ingest.New) || plan.Balance is { Outcome: Ingest.New });
            if (makeAccount)
            {
                var source = stored.Source;
                await accounts.AddFromFileAsync(conn, tx, userId, account, (await groups.DefaultAsync(userId, ct)).Id, source.Name,
                    source.Currency ?? source.Candidates[0].Money.Currency, source.IbanLast4, ct);
            }
            foreach (var row in plan.Rows)
            {
                var c = stored.Source.Candidates[row.Row];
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
            if (plan.Balance is { Outcome: Ingest.New } anchor && stored.Source.Candidates[anchor.Row].Balance is { } balance)
                await conn.ExecAsync(tx,
                    """
                    insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at, import_run_id)
                    values ($1, $2, $3, $4, $5, $6, 'file', $7, $8, $9)
                    """, ct, Ids.New(), userId, account, balance.Money.Amount, balance.Money.Currency, Ingest.FileBalanceType, balance.AsOf, now, runId);

            var counts = plan.Counts(keep.Count);
            var ended = makeAccount ? account : accountId;
            await conn.ExecAsync(tx,
                "update import_runs set state = 'applied', applied_at = $3, plan = null, plan_digest = null, counts = $4::jsonb, account_id = $5, made_account = $6 where user_id = $1 and id = $2",
                ct, userId, runId, now, JsonSerializer.Serialize(counts, CountsJson), ended, makeAccount);
            if (ended is { } remembered)
                await conn.ExecAsync(tx,
                    """
                    insert into import_sources (user_id, format, source_key, account_id, layout) values ($1, $2, $3, $4, $5::jsonb)
                    on conflict (user_id, format, source_key) do update set account_id = excluded.account_id, layout = coalesce(excluded.layout, import_sources.layout)
                    """, ct, userId, stored.Plan.Format, stored.Source.Key, remembered, stored.Roles is null ? null : JsonSerializer.Serialize(stored.Roles));
            await audit.AddAsync(conn, tx, userId, "import.applied", runId, new Dictionary<string, string>
            {
                ["account"] = (ended ?? account).ToString(), ["created"] = Text(counts.New + counts.Kept), ["enriched"] = Text(counts.Enriched), ["same"] = Text(counts.Same),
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
            await using var find = conn.Cmd(tx, "select account_id, state, made_account from import_runs where user_id = $1 and id = $2 for update", userId, runId);
            Guid? accountId;
            bool madeAccount;
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                if (r.GetString(1) != "applied") return Error.Conflict("import.not_applied", "Only an applied import can be rolled back.");
                (accountId, madeAccount) = (r.IsDBNull(0) ? null : r.GetGuid(0), r.GetBoolean(2));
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
            // the account this run made goes with it, unless something else is on it now (a later import, a figure the person entered)
            var accountDeleted = madeAccount && accountId is { } made && await accounts.DeleteIfEmptyAsync(conn, tx, userId, made, ct);
            await conn.ExecAsync(tx, "update import_runs set state = 'rolled_back' where user_id = $1 and id = $2", ct, userId, runId);
            await audit.AddAsync(conn, tx, userId, "import.rolled_back", runId, new Dictionary<string, string>
            {
                ["deleted"] = Text(deleted), ["restored"] = Text(restored), ["kept"] = Text(kept.Count),
            }, ct);
            return new RolledBack(deleted, restored, kept, accountDeleted);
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

    private byte[] Seal(Guid runId, StoredPlan stored) => box.Seal("import_runs", "plan", runId, JsonSerializer.Serialize(stored, Ingest.Json));

    /// <summary>The stored plan of a run; null when it does not open in this row.</summary>
    private StoredPlan? Open(Guid runId, byte[] sealedPlan) =>
        box.Open("import_runs", "plan", runId, sealedPlan) is { } json ? JsonSerializer.Deserialize<StoredPlan>(json, Ingest.Json) : null;

    /// <summary>Whether the person has any run of the upload, and its open ones (previewed, with a plan that opens), locked when <paramref name="tx"/> is given.</summary>
    private async Task<(bool Any, List<(Guid Id, Guid? AccountId, StoredPlan Stored)> Open)> OpenRunsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid uploadId, CancellationToken ct)
    {
        var rows = await QueryAsync(conn, tx,
            "select id, account_id, state, plan from import_runs where user_id = $1 and upload_id = $2 order by id" + (tx is null ? "" : " for update"),
            r => (Id: r.GetGuid(0), AccountId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), State: r.GetString(2), Plan: r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3)),
            ct, userId, uploadId);
        var open = rows.Where(r => r.State == "previewed" && r.Plan is not null).Select(r => (r.Id, r.AccountId, Stored: Open(r.Id, r.Plan!)))
            .Where(r => r.Stored is not null).Select(r => (r.Id, r.AccountId, r.Stored!)).ToList();
        return (rows.Count > 0, open);
    }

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
