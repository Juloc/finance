using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Finance.Jobs;
using Finance.Transfers;
using Npgsql;

namespace Finance.Imports;

/// <summary>A run as the person's list shows it, with the upload it came from. The plan and its digest never leave the server this way.</summary>
public sealed record ImportRun(Guid Id, Guid? UploadId, Guid? AccountId, string Format, string FileName, string State, ImportCounts Counts, DateTimeOffset CreatedAt, DateTimeOffset? AppliedAt, bool Superseded = false);

/// <summary>The file the runs of an upload come from: the id they share, its format, name and hash, and for a CSV the column roles the person chose.</summary>
public sealed record ImportUpload(Guid Id, string Format, string FileName, byte[] Sha256, IReadOnlyList<string>? Roles, Guid? SourceId = null);

/// <summary>
/// A dry run of one account of a file: the run that keeps it, the account it goes to (null: the account the file names is made when the run is
/// applied), the plan, what the reader read, and the digest an apply has to name (hex).
/// </summary>
public sealed record PlannedRun(Guid Id, Guid? AccountId, Plan Plan, SourceRows Source, string Digest);

/// <summary>
/// What a dry run shows of one of its accounts, apart from its rows: the run, the account it goes to, the digest an apply names, what the reader read of the
/// account (without its rows), the counts, and the figure of the file that the balance check judged (null: the file has none).
/// </summary>
public sealed record RunSummary(Guid Id, Guid? AccountId, string Digest, SourceRows Source, ImportCounts Counts, PlanBalance? Balance, ReportedBalance? Figure, DateOnly? From = null, DateOnly? To = null)
{
    public static RunSummary Of(PlannedRun run)
    {
        var days = run.Source.Candidates.Select(c => c.Day).OfType<DateOnly>().ToArray();
        return new(run.Id, run.AccountId, run.Digest, run.Source, run.Plan.Counts(), run.Plan.Balance, run.Plan.Balance is { } b ? run.Source.Candidates[b.Row].Balance : null,
            days.Length == 0 ? null : days.Min(), days.Length == 0 ? null : days.Max());
    }
}

/// <summary>The dry run of an upload as a page shows it: its format, its accounts and the lists of its rows.</summary>
public sealed record UploadView(string Format, IReadOnlyList<RunSummary> Runs, DryRunView View);

/// <summary>What the person chose for an account of a file before: the account here, and for a CSV layout its column roles.</summary>
public sealed record RememberedSource(Guid AccountId, IReadOnlyList<string>? Roles);

/// <summary>How an apply ended: written, or refused because the plan is no longer the one the person saw (the new plan of its upload is then read as a dry run).</summary>
public abstract record ApplyOutcome;
public sealed record Applied(ImportCounts Counts) : ApplyOutcome;
public sealed record Changed(Guid UploadId) : ApplyOutcome;

/// <summary>
/// What a rollback did: bookings deleted, bookings put back as they were, the bookings a person changed since, kept and named, and whether the account
/// the run made was deleted with them (it is when nothing is left on it).
/// </summary>
public sealed record RolledBack(int Deleted, int Restored, IReadOnlyList<Guid> Kept, bool AccountDeleted);

/// <summary>
/// The import runs of a person (ARCHITECTURE 3.1): a dry run is kept encrypted in its row, an apply writes it in one transaction under the lock of
/// the account, a rollback takes it back. Every statement names the owner (DATA-03); an account of somebody else is refused by the composite keys.
/// </summary>
public sealed class ImportStore(NpgsqlDataSource db, SecretBox box, AppAuditStore audit, AccountStore accounts, AccountGroupStore groups, Banks.BankStore banks, BookingWriter writer, Assigner assigner, CategoryStore categories, TransferService transfers, Finance.Merchants.MerchantStore merchants, TimeProvider time, Zones zones)
{
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(24);
    private const int BatchRows = 2000, PlanChunkRows = 5000;
    /// <summary>The day when the caller names none (a bank's sync, a test): the installation's zone, never the server's own. A person's import names their own day (IMP-11).</summary>
    private DateOnly Today => PersonDay.Of(time, zones.Default);
    internal static readonly JsonSerializerOptions CountsJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>
    /// What <c>import_runs.plan</c> holds: what the reader read, which an apply plans again from, the plan the person was shown, the CSV roles to
    /// remember, and whether the account is to be made (the plan was then made for <see cref="Plan.AccountId"/>, which nobody has yet).
    /// <see cref="Count"/> is the number of candidates, written by <see cref="Seal"/> and checked by <see cref="Open"/>.
    /// </summary>
    /// <param name="RawPieces">The sealed pieces of the raw rows (<c>plan.w0</c>, ...) as <see cref="Open"/> found them, never stored in the head: the apply reads one at a time, and a plan sealed again keeps them.</param>
    private sealed record StoredPlan(SourceRows Source, Plan Plan, IReadOnlyList<string>? Roles, bool NewAccount, int Count = 0, [property: JsonIgnore] IReadOnlyList<byte[]>? RawPieces = null);

    /// <summary>
    /// Clears the plans of the person that are older than 24 hours (ARCHITECTURE 3.1): the candidates hold the whole file, which is kept only as long
    /// as a dry run needs it. Called before every plan and every apply, so an old plan can never be applied; the background runner will call it too.
    /// </summary>
    public Task<int> ExpireAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("update import_runs set state = 'expired', plan = null, plan_digest = null where user_id = $1 and state = 'previewed' and created_at < $2",
            ct, userId, time.GetUtcNow() - PlanLifetime);

    /// <summary>
    /// The people who have a plan older than 24 hours still kept. The one statement of the store that names no owner, because its caller, the
    /// background runner, has no person: it only learns whose plans to clear, and then calls <see cref="ExpireAsync"/> for each of them.
    /// </summary>
    public Task<List<Guid>> PeopleWithExpiredPlansAsync(CancellationToken ct = default) =>
        db.QueryAsync("select distinct user_id from import_runs where state = 'previewed' and created_at < $1", r => r.GetGuid(0), ct, time.GetUtcNow() - PlanLifetime);

    /// <summary>A run as the services read it (<c>id, upload_id, account_id, format, file_name, state, counts, created_at, applied_at</c>, and as a tenth column whether a newer upload replaced it): the one mapping of the services that list and show runs.</summary>
    internal static ImportRun RunRow(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5),
            JsonSerializer.Deserialize<ImportCounts>(r.GetString(6), CountsJson)!, r.Time(7), r.IsDBNull(8) ? null : r.Time(8), r.FieldCount > 9 && r.GetBoolean(9));

    /// <summary>The stored bookings with their account's name, by id (the bookings a row of the file is probably the same as); another person's id is not found.</summary>
    public async Task<Dictionary<Guid, ExistingBooking>> ExistingAsync(Guid userId, Guid[] ids, CancellationToken ct = default)
    {
        if (ids.Length == 0) return [];
        var rows = await db.QueryAsync(
            "select b.id, b.day, b.amount, b.currency, b.counterparty, b.purpose, a.name, b.account_id from bookings b join accounts a on a.id = b.account_id and a.user_id = b.user_id where b.user_id = $1 and b.id = any($2)",
            r => new ExistingBooking(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), MoneyJson.Text(r.GetDecimal(2)), r.GetString(3).Trim(), r.GetString(4), r.GetString(5), r.GetString(6), r.GetGuid(7)), ct, userId, ids);
        return rows.ToDictionary(r => r.Id);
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
    public async Task<Result<PlannedRun>> PlanAsync(Guid userId, ImportUpload upload, SourceRows source, Guid? accountId, CancellationToken ct = default, DateOnly? today = null)
    {
        await ExpireAsync(userId, ct);
        var target = accountId ?? Ids.New();
        await using var conn = await db.OpenConnectionAsync(ct);
        var plan = Ingest.Plan(target, upload.Format, source, await SnapshotAsync(conn, null, userId, target, upload.Format, source, ct), today ?? Today);
        var run = new PlannedRun(Ids.New(), accountId, plan, source, Convert.ToHexStringLower(Ingest.Digest(plan)));
        try
        {
            await conn.ExecAsync(null,
                """
                insert into import_runs (id, user_id, upload_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at, source_id)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, 'previewed', $10::jsonb, $11, $12)
                """, ct, run.Id, userId, upload.Id, accountId, upload.Format, upload.FileName, upload.Sha256,
                Seal(run.Id, new StoredPlan(source, plan, upload.Roles, accountId is null)), Convert.FromHexString(run.Digest),
                JsonSerializer.Serialize(plan.Counts(), CountsJson), time.GetUtcNow(), upload.SourceId);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        return run;
    }

    /// <summary>
    /// The open runs of an upload as the digests of their plans, which are stored beside the plan: what a page of a list needs to know whether the
    /// plan it was cut from is still the current one, without opening the plans. Not found when the person has no run of the upload.
    /// </summary>
    public async Task<Result<IReadOnlyList<(Guid Id, string Digest)>>> OpenDigestsAsync(Guid userId, Guid uploadId, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync("select id, state, plan_digest, created_at from import_runs where user_id = $1 and upload_id = $2 order by id",
            r => (Id: r.GetGuid(0), State: r.GetString(1), Digest: r.IsDBNull(2) ? null : r.GetFieldValue<byte[]>(2), Created: r.Time(3)), ct, userId, uploadId);
        if (rows.Count == 0) return Error.NotFound();
        return rows.Where(r => IsOpen(r.State, r.Digest, r.Created)).Select(r => (r.Id, Convert.ToHexStringLower(r.Digest!))).ToArray();
    }

    /// <summary>A run is open while it is previewed, has its plan and the plan is not older than its lifetime.</summary>
    private bool IsOpen(string state, byte[]? plan, DateTimeOffset createdAt) => state == "previewed" && plan is not null && createdAt >= time.GetUtcNow() - PlanLifetime;

    /// <summary>
    /// Another account for some of the file's accounts (by their source key; null: make the one the file names), and every open run of the upload
    /// planned again, since the accounts may have changed too. An account of somebody else is not found, through the composite key.
    /// </summary>
    public async Task<Result<IReadOnlyList<PlannedRun>>> MapAsync(Guid userId, Guid uploadId, IReadOnlyDictionary<string, Guid?> targets, CancellationToken ct = default, DateOnly? today = null, IReadOnlySet<string>? skips = null)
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
                // a target can also be a bank account that is not turned on yet: the account is then made by turning it on when the run is applied
                var offers = await banks.OffersAsync(userId, ct);
                var resolved = open.Select(r =>
                {
                    var wanted = targets.TryGetValue(r.Stored.Source.Key, out var chosen) ? chosen : r.AccountId;
                    var offer = wanted is { } w && r.AccountId != w ? offers.FirstOrDefault(o => o.BankAccountId == w && o.AccountId is null) : null;
                    return (r.Id, r.AccountId, r.Stored, Target: offer is null ? wanted : null, Offer: offer);
                }).ToList();
                var institutions = (await QueryAsync(conn, tx, "select id, institution from accounts where user_id = $1 and id = any($2)",
                    r => (Id: r.GetGuid(0), Institution: r.GetString(1)), ct, userId, resolved.Where(r => r.Target is not null).Select(r => r.Target!.Value).ToArray())).ToDictionary(x => x.Id, x => x.Institution);
                var siblings = resolved.Select(r => (r.Stored.Source.BankCode, Institution: r.Offer?.Institution ?? (r.Target is { } t ? institutions.GetValueOrDefault(t) : null))).ToList();
                foreach (var (id, accountId, opened, target, offer) in resolved)
                {
                    var stored = targets.ContainsKey(opened.Source.Key) && opened.Source.MatchedBy is not null ? opened with { Source = opened.Source with { MatchedBy = null } } : opened;
                    // "Nicht übernehmen" is the person's choice of this mapping; an account the mapping does not name keeps what it had
                    if (skips is not null && targets.ContainsKey(stored.Source.Key)) stored = stored with { Source = stored.Source with { Skipped = skips.Contains(stored.Source.Key) } };
                    // what an account made from the source is at (the bank of the file's other accounts with the same bank code), or the bank of the bank account turned on
                    stored = stored with { Source = stored.Source with { TurnOn = offer?.BankAccountId, MadeInstitution = offer?.Institution ?? (stored.Source.Card is null ? AccountMatching.InstitutionOf(stored.Source, siblings) : stored.Source.MadeInstitution) } };
                    // an account still to be made keeps the id its plan was made for; one chosen to be made just now gets its id here
                    var planAccount = target ?? (accountId is null && stored.NewAccount ? stored.Plan.AccountId : Ids.New());
                    // an account the person chose (even the same one) is no longer "found" or "suggested"
                    var plan = Ingest.Plan(planAccount, stored.Plan.Format, Seen(stored.Source), await SnapshotAsync(conn, tx, userId, planAccount, stored.Plan.Format, Seen(stored.Source), ct), today ?? Today);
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

    /// <summary>What the plan sees of an account's source: nothing of an account the person chose "Nicht übernehmen" for, else all of it.</summary>
    private static SourceRows Seen(SourceRows source) => source.Skipped ? source with { Candidates = [], Refused = [], Opening = null } : source;

    /// <summary>The upload a run belongs to (null: it belongs to none, or is not the person's).</summary>
    public Task<Guid?> UploadOfAsync(Guid userId, Guid runId, CancellationToken ct = default) =>
        db.ScalarAsync<Guid?>("select upload_id from import_runs where user_id = $1 and id = $2", ct, userId, runId);

    /// <summary>
    /// Applies a dry run in one transaction under the lock of its account. Inside the lock the candidates are planned again: if that plan's digest
    /// is not <paramref name="digest"/>, the account changed since the person looked (or two applies raced), nothing is written, and the new plan is
    /// kept and answered. Otherwise new rows and the chosen probably-same rows (<paramref name="keep"/>) become bookings, enriching rows add their
    /// split lines, a recomputing balance becomes an anchor, and every effect is recorded for the rollback. An account the file named and nobody had
    /// is made first, unless nothing would be written on it; the account a source ended on is remembered for the next file of that source.
    /// </summary>
    public async Task<Result<ApplyOutcome>> ApplyAsync(Guid userId, Guid runId, byte[] digest, IReadOnlySet<int> keep, CancellationToken ct = default, JobProgress? progress = null, DateOnly? today = null, IReadOnlyList<SamePick>? same = null, ApplyProgress? applying = null, bool keepIban = false)
    {
        await ExpireAsync(userId, ct);
        Guid? written = null;
        var spellings = new List<(Guid Merchant, string Text)>();
        var result = await db.InTransactionAsync<Result<ApplyOutcome>>(async (conn, tx) =>
        {
            await using var find = conn.Cmd(tx, "select account_id, state, plan, upload_id from import_runs where user_id = $1 and id = $2 for update", userId, runId);
            Guid? accountId, uploadId;
            string state;
            byte[]? sealedPlan;
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (accountId, state, sealedPlan, uploadId) = (r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<byte[]>(2), r.IsDBNull(3) ? null : r.GetGuid(3));
            }
            if (state == "expired") return Error.Conflict("import.expired", "The dry run is older than 24 hours; read the file again.");
            // a plan that does not open in this row (copied from another, or the key changed), or an account deleted since, cannot be applied either
            if (state != "previewed" || sealedPlan is null || uploadId is null || Open(runId, sealedPlan) is not { } stored || accountId is null && !stored.NewAccount)
                return Error.Conflict("import.not_open", "This import cannot be applied any more.");
            sealedPlan = null;   // an async method keeps its locals until it ends, and this is 20 MB for a file of 100 000 rows
            var account = accountId ?? stored.Plan.AccountId;

            // the person's lock first (a file may add categories, which the cap counts), then the account's: the order every writer keeps
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            var plan = Ingest.Plan(account, stored.Plan.Format, Seen(stored.Source), await SnapshotAsync(conn, tx, userId, account, stored.Plan.Format, Seen(stored.Source), ct), today ?? Today);
            var current = Ingest.Digest(plan);
            if (!current.AsSpan().SequenceEqual(digest))
            {
                await conn.ExecAsync(tx, "update import_runs set plan = $3, plan_digest = $4, counts = $5::jsonb where user_id = $1 and id = $2", ct,
                    userId, runId, Seal(runId, stored with { Plan = plan }), current, JsonSerializer.Serialize(plan.Counts(), CountsJson));
                return new Changed(uploadId.Value);
            }
            if (keep.Any(i => i < 0 || i >= plan.Rows.Count || plan.Rows[i].Outcome != Ingest.ProbablySame))
            {
                var v = new Validator();
                v.Fail("keep", "import.keep_invalid");
                return v.Error!;
            }
            if (same?.Any(p => p.Row < 0 || p.Row >= plan.Rows.Count || plan.Rows[p.Row].Outcome != Ingest.ProbablySame || plan.Rows[p.Row].Matches.Count == 0 || keep.Contains(p.Row)) == true)
            {
                var v = new Validator();
                v.Fail("same", "import.same_invalid");
                return v.Error!;
            }

            // one moment for everything this run writes: a booking whose updated_at is still this moment has not been changed by a person since
            var now = time.GetUtcNow();
            var stamp = new Finance.Sources.OriginStamp("file", runId, null, await conn.Cmd(tx, "select source_id from import_runs where user_id = $1 and id = $2", userId, runId).ExecuteScalarAsync(ct) as Guid?);
            var inDb = new Finance.Logic.ConnDb(conn, tx);
            // an account for a file whose every row was refused would be an empty account nobody asked for
            // (a card's statement without a booking still says what is owed, so its account is one worth having)
            var card = stored.Source is { Skipped: false, Card: { } said } ? said : null;
            var makeAccount = accountId is null && (plan.Rows.Any(r => r.Outcome == Ingest.New) || plan.Balance is { Outcome: Ingest.New } || card is not null);
            if (makeAccount)
            {
                var source = stored.Source;
                var group = (await groups.DefaultAsync(userId, ct)).Id;
                var currency = source.Currency ?? source.Card?.Currency ?? source.Candidates[0].Money.Currency;
                var kind = source.MadeKind ?? "current";
                // a bank account the person chose that was not turned on: it is turned on as this account, the first thing written, so a refusal leaves nothing
                if (source.TurnOn is { } bankAccount)
                {
                    if (await banks.TurnOnAsync(conn, tx, userId, bankAccount, account, kind, currency, group, ct) is { } refused) return refused;
                }
                else await accounts.AddFromFileAsync(conn, tx, userId, account, group, source.Name, currency, source.IbanLast4, Reference(source), ct, kind, source.MadeInstitution ?? "");
            }
            var context = await assigner.LoadAsync(conn, tx, userId, ct);
            // the categories a file names (Finanzguru's main and sub category) are the person's own categories by name, or new ones of theirs (ARCHITECTURE 13.3)
            var named = await categories.ResolveFileCategoriesAsync(conn, tx, userId, FileCategories(plan, stored.Source.Candidates, keep), ct);
            Guid? Category(string? main, string? sub) => named.TryGetValue((Clamp(main), Clamp(sub)), out var id) ? id : null;
            // a file that names its account's reference gives the account the token it is found by as the other leg of a transfer
            if (!makeAccount && !stored.Source.Skipped && Reference(stored.Source) is { } reference && stored.Source.IbanLast4 is { } last4) await accounts.SetReferenceIfMissingAsync(conn, tx, userId, account, reference, last4, ct);
            // the whole number, when the person wants it kept: only on the account the file's IBAN is of
            if (stored.Source is { Skipped: false, Iban: { } whole } && Reference(stored.Source) is { } token) await AccountNumbers.FromFileAsync(inDb, box, userId, account, whole, token, keepIban, now, ct);
            // the raw rows are opened one chunk at a time (the last one stays until a row of another is written), never all
            (int Chunk, byte[][] Raws) openRaws = (-1, []);
            byte[] RawOf(int row, Candidate c)
            {
                if (stored.RawPieces is not { Count: > 0 } pieces) return c.Raw;
                if (openRaws.Chunk != row / PlanChunkRows)
                    openRaws = (row / PlanChunkRows, Unpack<byte[][]>(box.Open("import_runs", $"plan.w{row / PlanChunkRows}", runId, pieces[row / PlanChunkRows]) ?? throw new InvalidDataException("A piece of the plan does not open.")));
                return openRaws.Raws[row % PlanChunkRows];
            }
            var fresh = new List<(Guid Id, int Row, string Key)>();
            var confirmed = new List<Guid>();
            var sameNamed = new List<(Guid Id, int Row)>();
            foreach (var row in plan.Rows)
            {
                var c = stored.Source.Candidates[row.Row];
                if (row.Outcome == Ingest.New || row.Outcome == Ingest.ProbablySame && keep.Contains(row.Row)) fresh.Add((Ids.New(), row.Row, row.Key!));
                else if (row.Outcome == Ingest.Enriches)
                {
                    // the plan enriches only a booking without lines: its split lines, and the file's category and transfer mark unless the person set one
                    var id = row.Matches[0];
                    await conn.ExecAsync(tx,
                        """
                        insert into import_effects (run_id, user_id, booking_id, effect, before)
                        select $1, $2, id, 'enriched', jsonb_build_object('updated_at', updated_at, 'lines', '[]'::jsonb, 'category_id', category_id, 'category_source', category_source,
                          'is_transfer', is_transfer, 'transfer_source', transfer_source) from bookings where user_id = $2 and id = $3
                        """, ct, runId, userId, id);
                    await AddLinesAsync(conn, tx, userId, [(id, c)], Category, ct);
                    await conn.ExecAsync(tx,
                        """
                        update bookings set updated_at = $3,
                          category_id = case when $4::uuid is not null and coalesce(category_source, '') not in ('manual', 'import') then $4 else category_id end,
                          category_source = case when $4::uuid is not null and coalesce(category_source, '') not in ('manual', 'import') then 'import' else category_source end,
                          is_transfer = is_transfer or ($5 and transfer_id is null and coalesce(transfer_source, '') not in ('manual', 'import', 'none')),
                          transfer_source = case when $5 and transfer_id is null and coalesce(transfer_source, '') not in ('manual', 'import', 'none') then 'import' else transfer_source end
                        where user_id = $1 and id = $2
                        """, ct, userId, id, now, Category(c.MainCategory, c.SubCategory), c.IsTransfer);
                    await Finance.Sources.BookingOrigins.AddAsync(inDb, userId, [id], stamp, Finance.Sources.BookingOrigins.Enriched, now, ct);
                }
                else if (row.Outcome == Ingest.Same && row.Matches.Count == 1) { confirmed.Add(row.Matches[0]); sameNamed.Add((row.Matches[0], row.Row)); }
                else if (row.Outcome == Ingest.Books) await BookAsync(conn, tx, userId, runId, row.Matches[0], row.Key!, c, box.Seal("bookings", "raw", row.Matches[0], Convert.ToBase64String(RawOf(row.Row, c))), stamp, now, ct);
            }
            await DropAsync(conn, tx, userId, runId, account, plan.Drops, now, ct);
            // "Dieselbe" with the file's name as who: that booking's merchant is the file's name, nothing of the bank's data is written (the bank's text becomes a spelling after the commit, for a payee that is not a payment provider)
            foreach (var pick in same ?? [])
            {
                var candidate = stored.Source.Candidates[pick.Row];
                var target = plan.Rows[pick.Row].Matches[0];
                // what the booking was, so the rollback can put it back
                await conn.ExecAsync(tx,
                    """
                    insert into import_effects (run_id, user_id, booking_id, effect, before)
                    select $1, $2, id, 'named', jsonb_build_object('merchant_id', merchant_id, 'merchant_source', merchant_source, 'shown_day', shown_day, 'shown_purpose', shown_purpose) from bookings where user_id = $2 and id = $3
                    on conflict do nothing
                    """, ct, runId, userId, target);
                await ShowAsync(conn, tx, userId, target, candidate, pick, ct);
                if (!pick.Wer) continue;
                var made = await merchants.NameBookingAsync(conn, tx, userId, target, candidate.Counterparty, context.Merchants, now, ct);
                if (pick.Alias && made.MerchantId is { } merchant && !made.OwnTransfer && !candidate.IsTransfer && made.BankText.Length > 0 && !Finance.Transfers.PaymentProviders.IsProviderText(made.BankText)) spellings.Add((merchant, made.BankText));
            }
            // a row that is the same as a stored booking whose shown name is only a code (or empty) while the file has a real name: the booking's merchant becomes the file's name; its bank text stays, a merchant the person set stays
            foreach (var (target, row) in sameNamed)
            {
                var name = stored.Source.Candidates[row].Counterparty?.Trim() ?? "";
                if (name.Length == 0 || CounterpartyName.IsCode(CounterpartyName.Display(name)) || !await merchants.ShowsCodeAsync(conn, tx, userId, target, ct)) continue;
                await conn.ExecAsync(tx,
                    """
                    insert into import_effects (run_id, user_id, booking_id, effect, before)
                    select $1, $2, id, 'named', jsonb_build_object('merchant_id', merchant_id, 'merchant_source', merchant_source, 'shown_day', shown_day, 'shown_purpose', shown_purpose) from bookings where user_id = $2 and id = $3
                    on conflict do nothing
                    """, ct, runId, userId, target);
                await merchants.NameBookingAsync(conn, tx, userId, target, name, context.Merchants, now, ct);
            }
            foreach (var chunk in confirmed.Chunk(BatchRows)) await Finance.Sources.BookingOrigins.AddAsync(inDb, userId, chunk, stamp, Finance.Sources.BookingOrigins.Confirmed, now, ct);
            // new bookings in batches: one statement per row made a file of 100 000 rows take longer than a minute (dev/measure.sh)
            var writtenRows = 0;
            foreach (var batch in fresh.Chunk(BatchRows))
            {
                if (applying is not null) applying.Rows(writtenRows, fresh.Count); else progress?.Step("writing", writtenRows, fresh.Count);
                writtenRows += batch.Length;
                await writer.InsertAsync(conn, tx, userId, account, now,
                    [.. batch.Select(f =>
                    {
                        var c = stored.Source.Candidates[f.Row];
                        return new NewBooking(f.Id, f.Key, c.Status, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, c.Counterparty, c.Purpose, null, c.CounterToken is { } other ? Convert.FromHexString(other) : null, c.CounterLast4,
                            box.Seal("bookings", "raw", f.Id, Convert.ToBase64String(RawOf(f.Row, c))), Category(c.MainCategory, c.SubCategory), c.IsTransfer);
                    })], context, ct, stamp);
                await conn.ExecAsync(tx, "insert into import_effects (run_id, user_id, booking_id, effect) select $1, $2, id, 'created' from unnest($3::uuid[]) as id", ct,
                    runId, userId, batch.Select(f => f.Id).ToArray());
                await AddLinesAsync(conn, tx, userId, batch.Select(f => (f.Id, stored.Source.Candidates[f.Row])), Category, ct);
            }
            if (plan.Balance is { Outcome: Ingest.New } anchor && stored.Source.Candidates[anchor.Row].Balance is { } balance)
                await conn.ExecAsync(tx,
                    """
                    insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at, import_run_id)
                    values ($1, $2, $3, $4, $5, $6, 'file', $7, $8, $9)
                    """, ct, Ids.New(), userId, account, balance.Money.Amount, balance.Money.Currency, Ingest.FileBalanceType, balance.AsOf, now, runId);
            // a statement in which nothing was booked: no row carries the figure of its last day, the statement itself does
            else if (card is not null && plan.Rows.Count == 0 && card.To <= (today ?? Today))
                await conn.ExecAsync(tx,
                    """
                    insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at, import_run_id)
                    select $1, $2, $3, $4, $5, $6, 'file', $7, $8, $9
                    where not exists (select 1 from balances where user_id = $2 and account_id = $3 and currency = $5 and source = 'file' and as_of = $7 and amount = $4)
                    """, ct, Ids.New(), userId, account, card.After, card.Currency, Ingest.FileBalanceType, card.To, now, runId);

            // what the statement says beside its bookings, and the instalment purchases made from it (14.15)
            if (card is not null)
            {
                await Finance.Cards.CardStore.SaveAsync(inDb, userId, account, card, runId, now, ct);
                await Finance.Cards.CardStore.RebuildAsync(inDb, userId, account, ct);
            }

            var counts = plan.Counts(keep.Count);
            var ended = makeAccount ? account : accountId;
            await conn.ExecAsync(tx,
                "update import_runs set state = 'applied', applied_at = $3, plan = null, plan_digest = null, counts = $4::jsonb, account_id = $5, made_account = $6 where user_id = $1 and id = $2",
                ct, userId, runId, now, JsonSerializer.Serialize(counts, CountsJson), ended, makeAccount);
            // a skipped account is not remembered: "Nicht übernehmen" is a choice for this file, not where the account goes
            if (ended is { } remembered && !stored.Source.Skipped)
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
            written = account;
            return new Applied(counts);
        }, ct);
        // after the commit and outside the account's lock: pairs with the unpaired bookings of the other accounts are linked in a transaction of their own
        if (written is { } touched) await transfers.DetectAfterAsync(userId, [touched]);
        // the bank's text of a "Dieselbe" as another spelling of the merchant: a merchant's change decides its bookings again under every account's lock, so it is its own step; a text another merchant has already stays that one's
        if (result.Ok && result.Value is Applied) foreach (var (merchant, text) in spellings) await merchants.AddSpellingAsync(userId, merchant, text, ct);
        return result;
    }

    /// <summary>A pending booking of a file that a later file has booked: the file's day, amount and raw row; everything of the person's stays. What it was is recorded for the rollback.</summary>
    private static async Task BookAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid runId, Guid booking, string key, Candidate c, byte[] raw, Finance.Sources.OriginStamp stamp, DateTimeOffset now, CancellationToken ct)
    {
        await conn.ExecAsync(tx,
            """
            insert into import_effects (run_id, user_id, booking_id, effect, before)
            select $1, $2, id, 'booked', jsonb_build_object('status', status, 'booking_day', booking_day, 'value_day', value_day, 'amount', amount::text, 'currency', trim(currency), 'key', key,
              'raw', encode(raw, 'base64'), 'updated_at', updated_at) from bookings where user_id = $2 and id = $3
            """, ct, runId, userId, booking);
        await conn.ExecAsync(tx, "update bookings set status = 'booked', booking_day = $3, value_day = $4, amount = $5, currency = $6, key = $7, raw = $8, updated_at = $9 where user_id = $1 and id = $2", ct,
            userId, booking, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, key, raw, now);
        await Finance.Sources.BookingOrigins.AddAsync(new Finance.Logic.ConnDb(conn, tx), userId, [booking], stamp, Finance.Sources.BookingOrigins.Enriched, now, ct);
    }

    /// <summary>
    /// The pending bookings this file no longer lists go. The row, the effects that made it and its origins are kept beside the run, so the rollback puts them back; its id is remembered as gone (ARCHITECTURE 3.2).
    /// </summary>
    private static async Task DropAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid runId, Guid account, IReadOnlyList<Guid> ids, DateTimeOffset now, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        await conn.ExecAsync(tx,
            """
            insert into import_dropped (run_id, user_id, account_id, booking_id, row, effects, origins)
            select $1, $2, b.account_id, b.id, to_jsonb(b) - 'day',
              coalesce((select jsonb_agg(to_jsonb(e)) from import_effects e where e.user_id = $2 and e.booking_id = b.id), '[]'::jsonb),
              coalesce((select jsonb_agg(to_jsonb(o)) from booking_origins o where o.user_id = $2 and o.booking_id = b.id), '[]'::jsonb)
            from bookings b where b.user_id = $2 and b.account_id = $3 and b.id = any($4)
            """, ct, runId, userId, account, ids.ToArray());
        await conn.ExecAsync(tx, "delete from bookings where user_id = $1 and account_id = $2 and id = any($3)", ct, userId, account, ids.ToArray());
        await conn.ExecAsync(tx, "insert into booking_successors (user_id, old_id, account_id, at) select $1, id, $2, $3 from unnest($4::uuid[]) as id", ct, userId, account, now, ids.ToArray());
    }

    /// <summary>What a run dropped comes back as it was, unless the import that made it was taken back since or its key is on the account again. How many came back.</summary>
    private static async Task<int> UndropAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid runId, CancellationToken ct)
    {
        var columns = (string)(await conn.Cmd(tx, "select string_agg(quote_ident(column_name), ', ' order by ordinal_position) from information_schema.columns where table_schema = current_schema() and table_name = 'bookings' and is_generated = 'NEVER'")
            .ExecuteScalarAsync(ct))!;
        var back = await QueryAsync(conn, tx, "select booking_id from import_dropped where user_id = $1 and run_id = $2", r => r.GetGuid(0), ct, userId, runId);
        var restored = 0;
        foreach (var id in back)
        {
            // a category, merchant or contract deleted since then is left out
            var made = await conn.ExecAsync(tx,
                $"""
                 insert into bookings ({columns})
                 select {"p." + columns.Replace(", ", ", p.")} from import_dropped d cross join lateral jsonb_populate_record(null::bookings, d.row || jsonb_build_object(
                   'category_id', (select c.id from categories c where c.user_id = $1 and c.id = (d.row ->> 'category_id')::uuid),
                   'category_source', case when exists (select 1 from categories c where c.user_id = $1 and c.id = (d.row ->> 'category_id')::uuid) then d.row ->> 'category_source' end,
                   'merchant_id', (select m.id from merchants m where m.user_id = $1 and m.id = (d.row ->> 'merchant_id')::uuid),
                   'contract_id', (select k.id from contracts k where k.user_id = $1 and k.id = (d.row ->> 'contract_id')::uuid))) p
                 where d.user_id = $1 and d.run_id = $2 and d.booking_id = $3
                   and not exists (select 1 from jsonb_array_elements(d.effects) e join import_runs r on r.user_id = $1 and r.id = (e ->> 'run_id')::uuid where e ->> 'effect' = 'created' and r.state = 'rolled_back')
                 on conflict do nothing
                 """, ct, userId, runId, id);
            if (made == 0) continue;
            restored++;
            await conn.ExecAsync(tx, "insert into import_effects select p.* from import_dropped d cross join lateral jsonb_populate_recordset(null::import_effects, d.effects) p join import_runs r on r.user_id = p.user_id and r.id = p.run_id where d.user_id = $1 and d.run_id = $2 and d.booking_id = $3 on conflict do nothing", ct, userId, runId, id);
            await conn.ExecAsync(tx, "insert into booking_origins select p.* from import_dropped d cross join lateral jsonb_populate_recordset(null::booking_origins, d.origins) p where d.user_id = $1 and d.run_id = $2 and d.booking_id = $3 on conflict do nothing", ct, userId, runId, id);
            await conn.ExecAsync(tx, "delete from booking_successors where user_id = $1 and old_id = $2", ct, userId, id);
        }
        await conn.ExecAsync(tx, "delete from import_dropped where user_id = $1 and run_id = $2", ct, userId, runId);
        return restored;
    }

    /// <summary>The file's day and purpose as what is shown of an existing booking, where the person chose them in Doppelte (the bank's day and purpose stay): only a value that differs from the booking's own is stored.</summary>
    private static async Task ShowAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid booking, Candidate c, SamePick pick, CancellationToken ct)
    {
        string bankPurpose = "";
        DateOnly? bankDay = null;
        await using (var find = conn.Cmd(tx, "select day, purpose from bookings where user_id = $1 and id = $2", userId, booking))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return;
            (bankDay, bankPurpose) = (r.IsDBNull(0) ? null : r.GetFieldValue<DateOnly>(0), r.GetString(1));
        }
        var day = pick.Datum && c.Day is { } d && d != bankDay ? d : (DateOnly?)null;
        var wantsPurpose = pick.Zweck == PurposePick.File || pick.Zweck == PurposePick.Auto && bankPurpose.Trim().Length == 0;
        var purpose = wantsPurpose && c.Purpose.Trim() is { Length: > 0 } text && Ingest.PurposeNorm(text) != Ingest.PurposeNorm(bankPurpose) ? (text.Length > 2000 ? text[..2000] : text) : null;
        if (day is null && purpose is null) return;
        await conn.ExecAsync(tx, "update bookings set shown_day = coalesce($3, shown_day), shown_purpose = coalesce($4, shown_purpose) where user_id = $1 and id = $2", ct, userId, booking, day, purpose);
    }

    /// <summary>
    /// Takes an applied run back (ARCHITECTURE 3.1), reading only what it recorded: what it created is deleted, what it enriched is put back, the
    /// balance it anchored is deleted. A booking a person changed since (a note, ignored, a refund) is kept and named: that change would go with it.
    /// </summary>
    public async Task<Result<RolledBack>> RollbackAsync(Guid userId, Guid runId, CancellationToken ct = default)
    {
        var done = await db.InTransactionAsync<Result<RolledBack>>(async (conn, tx) =>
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
            // every account of the person, in the order of their ids: unlinking a transfer writes the partner's account, and locking it after the run's own could meet
            // another writer's order the wrong way round (without its account the run's bookings went with it, and there is nothing left to take back but the run's state)
            await AccountLock.TakeAllAsync(conn, tx, userId, ct);

            const string Effects =
                """
                from import_effects e join import_runs r on r.user_id = e.user_id and r.id = e.run_id
                where e.user_id = $1 and e.run_id = $2 and b.user_id = $1 and b.id = e.booking_id
                """;
            // a booking whose tax case the person decided is theirs as much as one they changed: it goes with its case, so it stays (named in the audit)
            var decided = BookingStore.DecidedCase("b");
            var own = $"b.updated_at = r.applied_at and not {decided}";
            var kept = await QueryAsync(conn, tx, $"select b.id from bookings b where exists (select 1 {Effects} and e.effect <> 'named' and (b.updated_at <> r.applied_at or {decided})) order by b.id", r => r.GetGuid(0), ct, userId, runId);
            var taxKept = Convert.ToInt64(await conn.Cmd(tx, $"select count(*) from bookings b where {decided} and exists (select 1 {Effects} and e.effect <> 'named')", userId, runId).ExecuteScalarAsync(ct));
            // What the run touches and still owns (nobody changed it since) loses its links first. A transfer the app linked by itself after the apply left the booking's
            // updated_at alone, so the partner on the other account would keep a transfer_id with no leg left (and fall out of counted_rows), and an enriched leg could not go
            // back to is_transfer = false while it is linked. The partner becomes an ordinary booking again, or keeps the mark a file or a rule gave it (never one the app
            // made). A refund of a booking that is deleted loses its link, which the foreign key would drop without a word.
            var touched = $"select b.id from bookings b where exists (select 1 {Effects} and {own})";
            var unlinked = await conn.ExecAsync(tx,
                $"""
                 update bookings x set transfer_id = null, is_transfer = coalesce(x.transfer_source, 'auto') <> 'auto', transfer_source = case when x.transfer_source = 'auto' then null else x.transfer_source end
                 where x.user_id = $1 and x.transfer_id in (select t.transfer_id from bookings t where t.user_id = $1 and t.transfer_id is not null and t.id in ({touched}))
                 """, ct, userId, runId);
            await conn.ExecAsync(tx,
                $"update bookings set refund_of_id = null where user_id = $1 and refund_of_id in (select b.id from bookings b where exists (select 1 {Effects} and e.effect = 'created' and {own}))",
                ct, userId, runId);
            // an id that existed is remembered as gone (ARCHITECTURE 3.2): another app may keep it as a link
            var deleted = await conn.ExecAsync(tx,
                $"""
                 with gone as (delete from bookings b where exists (select 1 {Effects} and e.effect = 'created' and {own}) returning b.id, b.account_id)
                 insert into booking_successors (user_id, old_id, account_id, at) select $1, id, account_id, $3 from gone
                 """, ct, userId, runId, time.GetUtcNow());
            await conn.ExecAsync(tx,
                $"delete from booking_lines l where l.user_id = $1 and exists (select 1 from bookings b where b.id = l.booking_id and exists (select 1 {Effects} and e.effect = 'enriched' and {own}))",
                ct, userId, runId);
            var restored = await conn.ExecAsync(tx,
                $"""
                 update bookings b set updated_at = (e.before ->> 'updated_at')::timestamptz, category_id = (select c.id from categories c where c.user_id = $1 and c.id = (e.before ->> 'category_id')::uuid),
                   category_source = case when exists (select 1 from categories c where c.user_id = $1 and c.id = (e.before ->> 'category_id')::uuid) then e.before ->> 'category_source' end,
                   is_transfer = (e.before ->> 'is_transfer')::boolean, transfer_source = e.before ->> 'transfer_source'
                 {Effects} and e.effect = 'enriched' and {own}
                 """,
                ct, userId, runId);
            // a pending booking the run booked is pending again, unless somebody changed it since (the bank took it over, the person wrote a note)
            restored += await conn.ExecAsync(tx,
                $"""
                 update bookings b set status = e.before ->> 'status', booking_day = (e.before ->> 'booking_day')::date, value_day = (e.before ->> 'value_day')::date, amount = (e.before ->> 'amount')::numeric,
                   currency = e.before ->> 'currency', key = e.before ->> 'key', raw = decode(e.before ->> 'raw', 'base64'), updated_at = (e.before ->> 'updated_at')::timestamptz
                 {Effects} and e.effect = 'booked' and {own}
                   and not exists (select 1 from bookings o where o.user_id = $1 and o.account_id = b.account_id and o.id <> b.id and o.key = e.before ->> 'key')
                 """, ct, userId, runId);
            restored += await UndropAsync(conn, tx, userId, runId, ct);
            // what Doppelte named or labelled on bookings that were there before (a merchant of the file's name, a shown day or purpose) goes back to what it was, unless the person chose the merchant since
            await conn.ExecAsync(tx,
                """
                update bookings b set shown_day = (e.before ->> 'shown_day')::date, shown_purpose = e.before ->> 'shown_purpose',
                  merchant_id = case when b.merchant_source = 'import' then (select m.id from merchants m where m.user_id = $1 and m.id = (e.before ->> 'merchant_id')::uuid) else b.merchant_id end,
                  merchant_source = case when b.merchant_source = 'import' then case when exists (select 1 from merchants m where m.user_id = $1 and m.id = (e.before ->> 'merchant_id')::uuid) then e.before ->> 'merchant_source' end else b.merchant_source end
                from import_effects e where e.user_id = $1 and e.run_id = $2 and e.effect = 'named' and b.user_id = $1 and b.id = e.booking_id
                """, ct, userId, runId);
            await conn.ExecAsync(tx, "delete from balances where user_id = $1 and import_run_id = $2", ct, userId, runId);
            await Finance.Cards.CardStore.ForgetAsync(new Finance.Logic.ConnDb(conn, tx), userId, runId, ct);
            // the account this run made goes with it, unless something else is on it now (a later import, a figure the person entered)
            var accountDeleted = madeAccount && accountId is { } made && await accounts.DeleteIfEmptyAsync(conn, tx, userId, made, ct);
            var keptForBudget = madeAccount && !accountDeleted && accountId is { } scoped && await accounts.InBudgetScopeAsync(conn, tx, userId, scoped, ct);
            await conn.ExecAsync(tx, "update import_runs set state = 'rolled_back' where user_id = $1 and id = $2", ct, userId, runId);
            var detail = new Dictionary<string, string> { ["deleted"] = Text(deleted), ["restored"] = Text(restored), ["kept"] = Text(kept.Count), ["unlinked"] = Text(unlinked) };
            // the empty account is the person's own now: a budget's scope names it, so it stays rather than leaving the scope and widening the budget
            if (keptForBudget) detail["account_kept"] = "budget";
            if (taxKept > 0) detail["tax_kept"] = taxKept.ToString(CultureInfo.InvariantCulture);
            await audit.AddAsync(conn, tx, userId, "import.rolled_back", runId, detail, ct);
            return new RolledBack(deleted, restored, kept, accountDeleted);
        }, ct);
        // a purchase that went with the run lets the debit that paid it count again (after the commit, under the locks of all accounts)
        if (done.Ok) await transfers.DetectAfterAsync(userId, []);
        return done;
    }

    /// <summary>
    /// What the plan needs to know of the account: the bookings that carry one of the candidates' keys or lie on one of their days (only those can be
    /// the same or of the same meaning), and the balances from files on the day of a reported balance.
    /// </summary>
    private static async Task<IngestSnapshot> SnapshotAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid accountId, string format, SourceRows source, CancellationToken ct)
    {
        var candidates = source.Candidates;
        var keys = Ingest.Keys(accountId, format, candidates, source.Card?.To).OfType<string>().ToArray();
        var days = candidates.SelectMany(c => new[] { c.BookingDay, c.ValueDay }).OfType<DateOnly>().Distinct().ToArray();
        // every file meets the account's bookings of the days around its own (Ingest.WindowBefore/After): one pairing rule for every format
        var (from, to) = days.Length > 0 ? (days.Min().AddDays(-Ingest.WindowBefore), days.Max().AddDays(Ingest.WindowAfter)) : (DateOnly.MaxValue, DateOnly.MinValue);
        // a pending booking may have been booked up to ten days later (PendingSupersession)
        var pendingFrom = days.Length > 0 ? days.Min().AddDays(-Ingest.WindowAfter) : DateOnly.MaxValue;
        var bookings = await QueryAsync(conn, tx,
            $"""
             select b.id, b.key, b.day, b.amount, b.currency, b.counterparty_norm, exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id), b.purpose, b.value_day, b.status,
               b.status = 'pending' and {BookingStore.Untouched("b")},
               case when b.status = 'pending' then (select r.format from import_effects e join import_runs r on r.user_id = e.user_id and r.id = e.run_id where e.user_id = $1 and e.booking_id = b.id and e.effect = 'created' limit 1) end
             from bookings b where b.user_id = $1 and b.account_id = $2 and (b.key = any($3) or b.day = any($4) or b.value_day = any($4) or ($5 and b.day is null) or b.day between $6 and $7 or (b.status = 'pending' and b.day between $8 and $7))
             """,
            r => new StoredBooking(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetBoolean(6), Ingest.PurposeNorm(r.GetString(7)), r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), r.GetString(9), r.GetBoolean(10), r.TextOrNull(11)),
            ct, userId, accountId, keys, days, candidates.Any(c => c.Day is null), from, to, pendingFrom);
        var balances = await QueryAsync(conn, tx,
            "select amount, currency, as_of from balances where user_id = $1 and account_id = $2 and source = 'file' and as_of = any($3)",
            r => new StoredBalance(r.GetDecimal(0), r.GetString(1), r.GetFieldValue<DateOnly>(2)),
            ct, userId, accountId, candidates.Select(c => c.Balance?.AsOf).OfType<DateOnly>().Distinct().ToArray());
        // a Finanzguru row naming one of the person's accounts is a transfer between own accounts
        var names = format == Ingest.Finanzguru ? await QueryAsync(conn, tx, "select name from accounts where user_id = $1", r => r.GetString(0), ct, userId) : [];
        return new(bookings, balances, names);
    }

    /// <summary>The token of the reference a source names (its key is the token when the source is an account reference, not a layout), or null.</summary>
    private static byte[]? Reference(SourceRows source) =>
        source.ReferenceToken is { Length: 32 } iban && iban.All(char.IsAsciiHexDigit) ? Convert.FromHexString(iban) :
        source.IbanLast4 is not null && source.Key.Length == 32 && source.Key.All(char.IsAsciiHexDigit) ? Convert.FromHexString(source.Key) : null;

    /// <summary>The split lines of the given bookings' candidates in one statement (one per batch, not one per line); a line keeps its place (<c>sort</c>) within its booking.</summary>
    private static async Task AddLinesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, IEnumerable<(Guid BookingId, Candidate Candidate)> bookings, Func<string?, string?, Guid?> category, CancellationToken ct)
    {
        var (ids, bookingIds, amounts, notes, sorts, categories) = (new List<Guid>(), new List<Guid>(), new List<decimal>(), new List<string>(), new List<int>(), new List<Guid?>());
        foreach (var (bookingId, c) in bookings)
            foreach (var (line, sort) in (c.Lines ?? []).Select((l, i) => (l, i)))
            {
                ids.Add(Ids.New()); bookingIds.Add(bookingId); amounts.Add(line.Amount); notes.Add(line.Note); sorts.Add(sort); categories.Add(category(line.MainCategory, line.SubCategory));
            }
        if (ids.Count == 0) return;
        await conn.ExecAsync(tx,
            "insert into booking_lines (id, user_id, booking_id, amount, note, sort, category_id) select l.id, $1, l.booking_id, l.amount, l.note, l.sort, l.category_id from unnest($2::uuid[], $3::uuid[], $4::numeric[], $5::text[], $6::int[], $7::uuid[]) as l(id, booking_id, amount, note, sort, category_id)",
            ct, userId, ids.ToArray(), bookingIds.ToArray(), amounts.ToArray(), notes.ToArray(), sorts.ToArray(), categories.ToArray());
    }

    /// <summary>A category name of a file as long as a category's name may be; nothing for a blank one.</summary>
    private static string? Clamp(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim().Length > 100 ? name.Trim()[..100] : name.Trim();

    /// <summary>Every (main, sub) pair the rows this apply writes (and the lines they carry) bring, to be matched in one pass. A set filled row by row: a list of every row's pair would hold a hundred thousand tuples at the peak of an import.</summary>
    private static HashSet<(string?, string?)> FileCategories(Plan plan, IReadOnlyList<Candidate> candidates, IReadOnlySet<int> keep)
    {
        var pairs = new HashSet<(string?, string?)>();
        foreach (var r in plan.Rows)
        {
            if (!(r.Outcome is Ingest.New or Ingest.Enriches || r.Outcome == Ingest.ProbablySame && keep.Contains(r.Row))) continue;
            var c = candidates[r.Row];
            if (Clamp(c.MainCategory) is not null || Clamp(c.SubCategory) is not null) pairs.Add((Clamp(c.MainCategory), Clamp(c.SubCategory)));
            foreach (var l in c.Lines ?? []) if (Clamp(l.MainCategory) is not null || Clamp(l.SubCategory) is not null) pairs.Add((Clamp(l.MainCategory), Clamp(l.SubCategory)));
        }
        return pairs;
    }

    /// <summary>
    /// The plan of a run as it is stored: its head (everything but the candidates and the plan's rows), then candidates and rows in pieces of
    /// <see cref="PlanChunkRows"/>, a piece of candidates, the piece of the rows and the piece of the raw rows that belong to them (<c>w</c>: the candidates in a stored plan carry none, only an insert needs them), each sealed on its own and written as its
    /// length (4 bytes), its kind and its ciphertext. Sealed as one text, a file of 100 000 rows needed about a gigabyte of heap for a plan of 150 MB
    /// (the text twice over, its bytes, the ciphertext). A piece is bound to its kind and its place (<c>plan.h</c>, <c>plan.c0</c>, <c>plan.r0</c>, <c>plan.w0</c>, ...),
    /// so pieces cannot be swapped without the open failing, and the head says how many candidates there are, so none can be dropped. The rows stand
    /// apart because an apply plans again from the candidates and must not hold the old plan beside the new one, and a page of a list reads them piece
    /// by piece, never all at once.
    /// </summary>
    private SegmentedStream Seal(Guid runId, StoredPlan stored)
    {
        // a plan sealed again from one that was opened has candidates without their raw rows: it keeps the raw pieces it was opened with, byte for byte
        // (their kind and place are the same). A plan from before the raw rows stood apart has none, and its candidates still carry theirs: they move to pieces now.
        var kept = stored.RawPieces ?? [];
        var candidates = stored.Source.Candidates;
        // each piece is written as it is made: the pieces are never all alive beside a copy of themselves
        var all = new SegmentedStream();
        var frame = new byte[5];
        void Add(char kind, byte[] sealedPiece)
        {
            BinaryPrimitives.WriteInt32LittleEndian(frame, sealedPiece.Length);
            frame[4] = (byte)kind;
            all.Write(frame);
            all.Write(sealedPiece);
        }
        Add('h', box.Seal("import_runs", "plan.h", runId, Pack(stored with { Source = stored.Source with { Candidates = [] }, Plan = stored.Plan with { Rows = [] }, Count = candidates.Count })));
        foreach (var (chunk, i) in candidates.Chunk(PlanChunkRows).Select((c, i) => (c, i)))
        {
            Add('c', box.Seal("import_runs", $"plan.c{i}", runId, Pack(chunk.Select(c => c with { Raw = [] }))));
            Add('r', box.Seal("import_runs", $"plan.r{i}", runId, Pack(stored.Plan.Rows.Skip(i * PlanChunkRows).Take(PlanChunkRows))));
            Add('w', kept.Count > i ? kept[i] : box.Seal("import_runs", $"plan.w{i}", runId, Pack(chunk.Select(c => c.Raw))));
        }
        all.Position = 0;
        return all;
    }

    /// <summary>A piece of a plan as the text that is sealed: its JSON, compressed (the rows repeat their keys and much of their content: about a fifth of the size), as base64.</summary>
    private static string Pack<T>(T value)
    {
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true)) JsonSerializer.Serialize(brotli, value, Ingest.Json);
        return Convert.ToBase64String(packed.GetBuffer(), 0, (int)packed.Length);
    }

    private static T Unpack<T>(string json)
    {
        using var brotli = new BrotliStream(new MemoryStream(Convert.FromBase64String(json)), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(brotli, Ingest.Json) ?? throw new InvalidDataException("A piece of a plan is empty.");
    }

    /// <summary>The pieces of a sealed plan as they are written: their kind and their ciphertext. Throws <see cref="InvalidDataException"/> for a plan that is cut off.</summary>
    private static IEnumerable<(char Kind, byte[] Piece)> Frames(byte[] sealedPlan)
    {
        for (var at = 0; at < sealedPlan.Length;)
        {
            if (sealedPlan.Length - at < 5 || BinaryPrimitives.ReadInt32LittleEndian(sealedPlan.AsSpan(at)) is not (>= 0 and var length) || length > sealedPlan.Length - at - 5)
                throw new InvalidDataException("The plan is cut off.");
            yield return ((char)sealedPlan[at + 4], sealedPlan[(at + 5)..(at + 5 + length)]);
            at += 5 + length;
        }
    }

    /// <summary>
    /// The pieces of a sealed plan of the <paramref name="kinds"/> asked for, opened one at a time: <c>h</c> the head (always first), <c>c</c> candidates,
    /// <c>r</c> the plan's rows, <c>w</c> the raw rows. Throws <see cref="InvalidDataException"/> for a piece that is not where it belongs, or does not
    /// open in this row. The pieces of the other kinds are skipped, not opened.
    /// </summary>
    private IEnumerable<(char Kind, int Index, string Json)> Pieces(Guid runId, byte[] sealedPlan, string kinds)
    {
        var seen = new Dictionary<char, int>();
        var first = true;
        foreach (var (kind, piece) in Frames(sealedPlan))
        {
            if (kind is not ('h' or 'c' or 'r' or 'w') || (kind == 'h') != first) throw new InvalidDataException("A piece of the plan is out of place.");
            first = false;
            var index = seen[kind] = seen.GetValueOrDefault(kind) + 1;
            if (!kinds.Contains(kind)) continue;
            index--;
            yield return (kind, index, box.Open("import_runs", $"plan.{kind}{(kind == 'h' ? "" : index)}", runId, piece) ?? throw new InvalidDataException("A piece of the plan does not open."));
        }
    }

    /// <summary>The stored plan of a run without the rows of its plan (an apply and a new mapping plan again); null when it does not open in this row, in any of its pieces.</summary>
    private StoredPlan? Open(Guid runId, byte[] sealedPlan)
    {
        StoredPlan? stored = null;
        var candidates = new List<Candidate>();
        try
        {
            foreach (var (kind, _, json) in Pieces(runId, sealedPlan, "hc"))
                if (kind == 'h') stored = Unpack<StoredPlan>(json);
                else candidates.AddRange(Unpack<List<Candidate>>(json));
            if (stored is null || candidates.Count != stored.Count) return null;
            // the raw rows are all there or none are (a plan from before they stood apart, whose candidates carry them): a dropped piece must not make a booking without its raw
            var raws = Frames(sealedPlan).Where(f => f.Kind == 'w').Select(f => f.Piece).ToList();
            if (raws.Count == 0 ? candidates.Any(c => c.Raw.Length == 0) : raws.Count != (candidates.Count + PlanChunkRows - 1) / PlanChunkRows) return null;
            return stored with { Source = stored.Source with { Candidates = candidates }, RawPieces = raws };
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// The dry run of an upload as a page needs it, read from the stored plans without ever holding more than a piece of one of them: the lists of the
    /// runs that are open, and for each its figures. Not found when the person has no run of the upload. Writes nothing.
    /// </summary>
    public async Task<Result<UploadView>> ViewAsync(Guid userId, Guid uploadId, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync(// the plan is the big column: only an open run's is read (see IsOpen), a done or expired run's is not
            "select id, account_id, state, case when state = 'previewed' and created_at >= $3 then plan end, plan_digest, counts, created_at from import_runs where user_id = $1 and upload_id = $2 order by id",
            r => (Id: r.GetGuid(0), AccountId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), State: r.GetString(2), Plan: r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3),
                Digest: r.IsDBNull(4) ? null : Convert.ToHexStringLower(r.GetFieldValue<byte[]>(4)), Counts: JsonSerializer.Deserialize<ImportCounts>(r.GetString(5), CountsJson)!, Created: r.Time(6)),
            ct, userId, uploadId, time.GetUtcNow() - PlanLifetime);
        if (rows.Count == 0) return Error.NotFound();
        var open = rows.Where(r => IsOpen(r.State, r.Plan, r.Created)).ToArray();
        var builder = new DryRunView.Builder([.. open.Select(r => (r.Id, r.Digest!))]);
        var summaries = new List<RunSummary>();
        var format = "";
        foreach (var run in open)
        {
            StoredPlan? head = null;
            ReportedBalance? figure = null;
            DateOnly? from = null, to = null;
            var candidates = new List<Candidate>();
            try
            {
                foreach (var (kind, index, json) in Pieces(run.Id, run.Plan!, "hcr"))
                    switch (kind)
                    {
                        case 'h':
                            head = Unpack<StoredPlan>(json);
                            builder.AddRefused(run.Id, head.Source.Refused);
                            break;
                        case 'c':
                            candidates = Unpack<List<Candidate>>(json);
                            foreach (var day in candidates.Select(c => c.Day).OfType<DateOnly>())
                            {
                                if (from is null || day < from) from = day;
                                if (to is null || day > to) to = day;
                            }
                            if (head!.Plan.Balance is { } b && b.Row / PlanChunkRows == index) figure = candidates[b.Row % PlanChunkRows].Balance;
                            break;
                        default:   // 'r'
                            builder.Add(run.Id, index * PlanChunkRows, candidates, Unpack<List<PlanRow>>(json));
                            break;
                    }
            }
            catch (InvalidDataException) { head = null; }
            // a plan that does not open is no open run (an apply says so: not open)
            if (head is null) continue;
            format = head.Plan.Format;
            summaries.Add(new(run.Id, run.AccountId, run.Digest!, head.Source, run.Counts, head.Plan.Balance, figure, from, to));
        }
        return new UploadView(format, summaries, builder.Build());
    }

    /// <summary>Whether the person has any run of the upload, and its open ones (see <see cref="IsOpen"/>, with a plan that opens), locked when <paramref name="tx"/> is given.</summary>
    private async Task<(bool Any, List<(Guid Id, Guid? AccountId, StoredPlan Stored)> Open)> OpenRunsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid uploadId, CancellationToken ct)
    {
        var rows = await QueryAsync(conn, tx,
            "select id, account_id, state, plan, created_at from import_runs where user_id = $1 and upload_id = $2 order by id" + (tx is null ? "" : " for update"),
            r => (Id: r.GetGuid(0), AccountId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), State: r.GetString(2), Plan: r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3), Created: r.Time(4)),
            ct, userId, uploadId);
        var open = rows.Where(r => IsOpen(r.State, r.Plan, r.Created)).Select(r => (r.Id, r.AccountId, Stored: Open(r.Id, r.Plan!)))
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
