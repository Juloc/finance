using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Finance.Contracts;

/// <summary>What a person sets on a contract (ARCHITECTURE 14.1). The amount is the magnitude of one payment.</summary>
public sealed record ContractFields(string Direction, string Name, decimal Amount, string Currency, string Cycle, int Interval, DateOnly AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool IsActive, bool CountsAsFixedCost, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool AutoRenews, string CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string CustomerNumber, string Contact, string Note, bool AutoDetected = false, string MatchText = "");

/// <summary>A contract as the browser sees it: its fields (the amount as text, like every amount of the API) and what is derived from them and from its payments (never stored).</summary>
public sealed record ContractRow(Guid Id, string Direction, string Name, string Amount, string Currency, string Cycle, int Interval, DateOnly AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool IsActive, bool CountsAsFixedCost, bool AutoDetected, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool AutoRenews, string CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string CustomerNumber, string Contact, string Note, DateOnly? NextDay, string PerMonth, string PerYear, DateOnly? CancelBy, DateOnly? MissingSince, long Payments, DateOnly? LastPaid, Guid? MerchantId, bool Ended, string MatchText);

public sealed record PriceChangeRow(Guid Id, Guid ContractId, string ContractName, string Currency, string OldAmount, string NewAmount, decimal Percent, DateOnly DetectedOn, Guid? EvidenceId);

public sealed record ContractSum(string Currency, string PerMonth, string PerYear, long Contracts);

/// <summary>What a merge would do, or did: the bookings that move, per absorbed contract.</summary>
public sealed record MergePreview(string Survivor, IReadOnlyList<MergeAbsorbed> Absorbed, long Bookings);
public sealed record MergeAbsorbed(Guid Id, string Name, long Bookings);

/// <summary>
/// The contracts of a person (ARCHITECTURE 14): by hand or from a proposal, matched to bookings by provider and currency. Reads bookings and writes only their link
/// (<c>contract_id</c>, <c>contract_source</c>); an <c>auto</c> link is computed like a merchant and is recomputed whenever a contract is made or changed, while a
/// person's <c>manual</c> and <c>none</c> are never touched. Every statement names the owner (DATA-03).
/// </summary>
public sealed class ContractStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time, ILogger<ContractStore> logger)
{
    public const int MaxContracts = 500;
    public static readonly string[] Directions = ["expense", "income"], NoticeUnits = ["days", "weeks", "months"], CancelStates = ["none", "planned", "sent", "confirmed"], States = ["active", "ended", "income"];

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private const string Columns =
        """
        c.id, c.direction, c.name, c.amount, c.currency, c.cycle, c.interval, c.anchor_on, c.ends_on, c.account_id, c.category_id, c.is_active, c.counts_as_fixed_cost,
        c.min_term_ends_on, c.notice_value, c.notice_unit, c.auto_renews, c.cancel_state, c.cancel_sent_on, c.cancel_confirmed_on, c.customer_number, c.contact, c.note, c.auto_detected,
        c.created_at,
        (select count(*) from bookings b where b.user_id = c.user_id and b.contract_id = c.id),
        (select max(b.day) from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.status = 'booked'),
        (select b.merchant_id from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.merchant_id is not null order by b.day desc nulls last, b.id desc limit 1),
        c.match_text
        """;

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);
    private static Guid? Id(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    private sealed record Raw(Guid Id, ContractFields Fields, DateTimeOffset CreatedAt, long Payments, DateOnly? LastPaid, Guid? MerchantId);

    private static Raw ReadRaw(NpgsqlDataReader r) => new(r.GetGuid(0),
        new ContractFields(r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetFieldValue<DateOnly>(7), Day(r, 8), Id(r, 9), Id(r, 10), r.GetBoolean(11), r.GetBoolean(12),
            Day(r, 13), r.IsDBNull(14) ? null : r.GetInt32(14), r.TextOrNull(15), r.GetBoolean(16), r.GetString(17), Day(r, 18), Day(r, 19), r.GetString(20), r.GetString(21), r.GetString(22), r.GetBoolean(23), MatchText: r.GetString(28)),
        r.Time(24), r.GetInt64(25), Day(r, 26), Id(r, 27));

    /// <summary>The derived parts of a contract at <paramref name="today"/>; <paramref name="payments"/> are its linked bookings of the last days.</summary>
    private static ContractRow Derive(Raw raw, DateOnly today, IReadOnlyCollection<Payment> payments)
    {
        var f = raw.Fields;
        var ended = !f.IsActive || (f.EndsOn is { } end && end < today);
        DateOnly? next = null;
        if (!ended)
        {
            var from = today > f.AnchorOn ? today : f.AnchorOn;      // before its anchor a contract has not begun: its first day is the anchor, never a day before it
            var day = ContractCycle.Occurrence(f.AnchorOn, f.Cycle, f.Interval, ContractCycle.IndexOnOrAfter(f.AnchorOn, f.Cycle, f.Interval, from));
            next = f.EndsOn is { } last && day > last ? null : day;
        }
        var digits = Money.Digits(f.Currency);
        var missing = ended || !f.CountsAsFixedCost ? null : ContractSchedule.Missing(f.AnchorOn, f.Cycle, f.Interval, f.EndsOn, DateOnly.FromDateTime(raw.CreatedAt.UtcDateTime), payments, today);
        return new(raw.Id, f.Direction, f.Name, MoneyJson.Text(f.Amount), f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost, f.AutoDetected, f.MinTermEndsOn,
            f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, next,
            MoneyJson.Text(ContractCycle.PerMonth(f.Amount, f.Cycle, f.Interval, digits)), MoneyJson.Text(ContractCycle.PerYear(f.Amount, f.Cycle, f.Interval, digits)),
            ended ? null : ContractTerm.NextCancelBy(f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.Cycle, f.Interval, today, f.CancelState), missing, raw.Payments, raw.LastPaid, raw.MerchantId, ended, f.MatchText);
    }

    /// <summary>The booked and pending payments of each contract in the last days (enough for "Zahlung fehlt"), by contract.</summary>
    private async Task<Dictionary<Guid, List<Payment>>> RecentPaymentsAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select contract_id, id, day from bookings where user_id = $1 and contract_id is not null and not is_ignored and day >= $2",
            r => (Contract: r.GetGuid(0), Payment: new Payment(r.GetGuid(1), r.GetFieldValue<DateOnly>(2))), ct, userId, today.AddDays(-140));
        return rows.GroupBy(r => r.Contract).ToDictionary(g => g.Key, g => g.Select(r => r.Payment).ToList());
    }

    /// <summary>The contracts of the person, newest rhythm first by next day (a short list the page keeps whole, so it is not paged). <paramref name="state"/>: <c>active</c> (expenses that run), <c>ended</c>, <c>income</c>; none: all.</summary>
    public async Task<List<ContractRow>> ListAsync(Guid userId, string? state, CancellationToken ct = default)
    {
        var today = Today;
        var raws = await db.QueryAsync($"select {Columns} from contracts c where c.user_id = $1", ReadRaw, ct, userId);
        var payments = await RecentPaymentsAsync(userId, today, ct);
        var rows = raws.Select(r => Derive(r, today, payments.GetValueOrDefault(r.Id) ?? [])).Where(c => state switch
        {
            "active" => !c.Ended && c.Direction == "expense",
            "ended" => c.Ended,
            "income" => !c.Ended && c.Direction == "income",
            _ => true,
        });
        return [.. rows.OrderBy(c => c.Ended).ThenBy(c => c.NextDay ?? DateOnly.MaxValue).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Id)];
    }

    public async Task<ContractRow?> GetAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        var today = Today;
        var raw = (await db.QueryAsync($"select {Columns} from contracts c where c.user_id = $1 and c.id = $2", ReadRaw, ct, userId, id)).FirstOrDefault();
        return raw is null ? null : Derive(raw, today, (await RecentPaymentsAsync(userId, today, ct)).GetValueOrDefault(id) ?? []);
    }

    public async Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select exists (select 1 from contracts where user_id = $1 and id = $2)", ct, userId, id);

    /// <summary>How many of the ids are contracts of the person.</summary>
    public async Task<long> CountOwnedAsync(Guid userId, Guid[] ids, CancellationToken ct = default) =>
        await db.ScalarAsync<long>("select count(*) from contracts where user_id = $1 and id = any($2)", ct, userId, ids);

    // ---- one contract

    /// <summary>
    /// What changes the links of bookings across accounts (a contract made, changed, deleted or merged, a price confirmed) takes the person's lock first (the cap is counted
    /// under it) and then the locks of all their accounts in the order of their ids (ARCHITECTURE 3.1, 13.11), like every writer: a sync or an import of an account never
    /// writes its bookings while a link is judged again.
    /// </summary>
    private static async Task LockAllAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        await PersonLock.TakeAsync(conn, tx, userId, ct);
        await AccountLock.TakeAllAsync(conn, tx, userId, ct);
    }

    private const string Insert =
        """
        insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, ends_on, account_id, category_id, is_active, counts_as_fixed_cost, auto_detected,
          min_term_ends_on, notice_value, notice_unit, auto_renews, cancel_state, cancel_sent_on, cancel_confirmed_on, customer_number, contact, note, created_at, updated_at, match_text)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24, $25, $26, $27, $27, $28)
        """;

    private static object?[] Arguments(Guid id, Guid userId, ContractFields f, DateTimeOffset now) =>
    [
        id, userId, f.Direction, f.Name, Counterparty.ProviderKey(MatchTextOf(f)), f.Amount, f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost, f.AutoDetected,
        f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, now, MatchTextOf(f),
    ];

    /// <summary>The text a contract is found by in the statement: what the person set, else the name it started with. Renaming a contract never changes it.</summary>
    private static string MatchTextOf(ContractFields f) => f.MatchText.Length > 0 ? f.MatchText : f.Name;

    public async Task<Result<ContractRow>> CreateAsync(Guid userId, ContractFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            var made = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                await LockAllAsync(conn, tx, userId, ct);
                if (await conn.Cmd(tx, "select count(*) from contracts where user_id = $1", userId).ExecuteScalarAsync(ct) is long n && n >= MaxContracts)
                    return Error.Conflict("contract.too_many", "There are too many contracts.");
                await conn.ExecAsync(tx, Insert, ct, Arguments(id, userId, f, time.GetUtcNow()));
                var linked = await RelinkAsync(conn, tx, userId, ct);
                await audit.AddAsync(conn, tx, userId, "contract.created", id, new Dictionary<string, string> { ["detected"] = f.AutoDetected.ToString(), ["linked"] = linked.ToString() }, ct);
                return Result.Success;
            }, ct);
            return made.Ok ? (await GetAsync(userId, id, ct))! : made.Error!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public async Task<Result<ContractRow>> UpdateAsync(Guid userId, Guid id, ContractFields f, CancellationToken ct = default)
    {
        try
        {
            var done = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                await LockAllAsync(conn, tx, userId, ct);
                var changed = await conn.ExecAsync(tx,
                    """
                    update contracts set direction = $3, name = $4, amount = $6, currency = $7, cycle = $8, interval = $9, anchor_on = $10, ends_on = $11, account_id = $12, category_id = $13,
                      is_active = $14, counts_as_fixed_cost = $15, min_term_ends_on = $16, notice_value = $17, notice_unit = $18, auto_renews = $19, cancel_state = $20, cancel_sent_on = $21,
                      cancel_confirmed_on = $22, customer_number = $23, contact = $24, note = $25, updated_at = $26,
                      match_text = case when $27 = '' then match_text else $27 end, provider_key = case when $27 = '' then provider_key else $5 end
                    where user_id = $1 and id = $2
                    """, ct, userId, id, f.Direction, f.Name, Counterparty.ProviderKey(f.MatchText), f.Amount, f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost,
                    f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, time.GetUtcNow(), f.MatchText);
                if (changed == 0) return Error.NotFound();
                // a person's manual and none are never touched; the rest is judged again against the contract as it is now
                await RelinkAsync(conn, tx, userId, ct);
                return Result.Success;
            }, ct);
            return done.Ok ? (await GetAsync(userId, id, ct))! : done.Error!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Deletes the contract: its bookings lose the link (the source with it, which the key alone cannot clear), its price changes go.</summary>
    public Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await LockAllAsync(conn, tx, userId, ct);
            await conn.ExecAsync(tx, "update bookings set contract_id = null, contract_source = null where user_id = $1 and contract_id = $2", ct, userId, id);
            if (await conn.ExecAsync(tx, "delete from contracts where user_id = $1 and id = $2", ct, userId, id) == 0) return false;
            await audit.AddAsync(conn, tx, userId, "contract.deleted", id, null, ct);
            await RelinkAsync(conn, tx, userId, ct);
            return true;
        }, ct);

    // ---- the link of a booking

    /// <summary>The active contracts as the matcher reads them.</summary>
    public static async Task<ContractIndex> LoadIndexAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        var refs = new List<ContractRef>();
        await using var cmd = conn.Cmd(tx, "select id, provider_key, direction, currency, amount, ends_on from contracts where user_id = $1 and is_active", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) refs.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), Day(r, 5)));
        return new(refs);
    }

    /// <summary>
    /// Judges the <c>auto</c> and missing links of the person again against their active contracts (ARCHITECTURE 14.2): a booking whose counterparty is a provider of a
    /// contract may be linked, a link that stopped matching goes. A person's <c>manual</c> and <c>none</c> are never touched, a link to a contract that is not active
    /// is left as the history it is, and a transfer is no payment. Only the link is written, and <c>updated_at</c> is not.
    /// </summary>
    public static async Task<int> RelinkAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        var index = await LoadIndexAsync(conn, tx, userId, ct);
        var keys = new List<string>();
        await using (var cmd = conn.Cmd(tx, "select key from (select provider_key as key from contracts where user_id = $1 and is_active) k", userId))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) keys.Add(r.GetString(0));
        // the counterparties that could be a provider of a contract are told apart first (a few thousand texts), so the bookings read are only those
        var norms = new List<string>();
        if (keys.Count > 0)
        {
            await using var cmd = conn.Cmd(tx, "select counterparty_norm from bookings where user_id = $1 and counterparty_norm <> '' and not is_transfer and contract_source is null group by counterparty_norm", userId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var key = Counterparty.ProviderKey(r.GetString(0));
                if (keys.Any(k => Counterparty.SameKey(k, key))) norms.Add(r.GetString(0));
            }
        }
        var rows = new List<(Guid Id, string Counterparty, decimal Amount, string Currency, DateOnly? Day, bool Transfer, Guid? Current)>();
        await using (var cmd = conn.Cmd(tx,
            """
            select id, counterparty, amount, currency, day, is_transfer, contract_id from bookings
            where user_id = $1 and ((contract_source is null and counterparty_norm = any($2) and not is_transfer)
              or (contract_source = 'auto' and contract_id in (select id from contracts where user_id = $1 and is_active)))
            """, userId, norms.ToArray()))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.GetString(1), r.GetDecimal(2), r.GetString(3), Day(r, 4), r.GetBoolean(5), Id(r, 6)));
        var changes = rows.Select(b => (b.Id, Target: b.Transfer ? null : index.Match(b.Counterparty, b.Amount, b.Currency, b.Day), b.Current)).Where(b => b.Target != b.Current).ToArray();
        foreach (var batch in changes.Chunk(2000))
            await conn.ExecAsync(tx,
                """
                update bookings b set contract_id = t.c, contract_source = case when t.c is null then null else 'auto' end
                from unnest($2::uuid[], $3::uuid[]) as t(id, c) where b.user_id = $1 and b.id = t.id and (b.contract_source is null or b.contract_source = 'auto')
                """, ct, userId, batch.Select(c => c.Id).ToArray(), batch.Select(c => c.Target).ToArray());
        return changes.Length;
    }

    /// <summary>
    /// The person's own say on one booking (ARCHITECTURE 14.2): a contract (<c>manual</c>), "not a payment of any contract" (<c>none</c>), or back to what the app
    /// judges (<paramref name="contractId"/> null and <paramref name="none"/> false). A contract of another currency or of the other direction is refused: it could never be one.
    /// </summary>
    public Task<Result> SetBookingContractAsync(Guid userId, Guid bookingId, Guid? contractId, bool none, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await AccountLock.TakeForBookingsAsync(conn, tx, userId, [bookingId], ct);
            decimal amount; string currency, counterparty; DateOnly? day; bool transfer;
            await using (var find = conn.Cmd(tx, "select amount, currency, counterparty, day, is_transfer from bookings where user_id = $1 and id = $2 for update", userId, bookingId))
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (amount, currency, counterparty, day, transfer) = (r.GetDecimal(0), r.GetString(1), r.GetString(2), Day(r, 3), r.GetBoolean(4));
            }
            Guid? target = null;
            string? source = none ? "none" : null;
            if (contractId is { } chosen)
            {
                await using var contract = conn.Cmd(tx, "select direction, currency from contracts where user_id = $1 and id = $2", userId, chosen);
                await using var r = await contract.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                if (r.GetString(1) != currency || (r.GetString(0) == "income") != (amount > 0)) return Error.Conflict("contract.mismatch", "A payment of another currency or direction cannot belong to this contract.");
                (target, source) = (chosen, "manual");
            }
            else if (!none && !transfer)
            {
                target = (await LoadIndexAsync(conn, tx, userId, ct)).Match(counterparty, amount, currency, day);
                source = target is null ? null : "auto";
            }
            await conn.ExecAsync(tx, "update bookings set contract_id = $3, contract_source = $4, updated_at = $5 where user_id = $1 and id = $2", ct, userId, bookingId, target, source, time.GetUtcNow());
            return Result.Success;
        }, ct);

    /// <summary>The contract a booking could be a payment of, as the app judges it now: for the booking's dialog. Null when none matches.</summary>
    public async Task<(Guid? Contract, string Name)?> LinkOfAsync(Guid userId, Guid? contractId, CancellationToken ct = default) =>
        contractId is null ? null : (await db.QueryAsync("select id, name from contracts where user_id = $1 and id = $2", r => ((Guid?)r.GetGuid(0), r.GetString(1)), ct, userId, contractId)).Cast<(Guid? Contract, string Name)?>().FirstOrDefault();

    // ---- proposals

    private async Task<List<ContractProposal>> FindAsync(Guid userId, CancellationToken ct)
    {
        var today = Today;
        var rows = await db.QueryAsync(
            """
            select id, day, amount, currency, counterparty, category_id, account_id from bookings
            where user_id = $1 and not is_ignored and not is_transfer and day >= $2 and day <= $3 and counterparty_norm <> '' and contract_source is distinct from 'none'
            """, r => new DetectionRow(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), Id(r, 5), r.GetGuid(6)), ct, userId, today.AddDays(-ContractDetection.LookbackDays), today);
        var dismissed = (await db.QueryAsync("select provider_key, currency from contract_dismissals where user_id = $1", r => (r.GetString(0), r.GetString(1)), ct, userId)).ToHashSet();
        var existing = await db.QueryAsync("select provider_key, currency, direction, amount from contracts where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3)), ct, userId);
        return ContractDetection.Find(rows, today, dismissed, existing);
    }

    /// <summary>What detection would propose now, computed on demand and never stored.</summary>
    public Task<List<ContractProposal>> ProposalsAsync(Guid userId, CancellationToken ct = default) => FindAsync(userId, ct);

    /// <summary>
    /// "Anlegen": the person's yes to one proposal, which is found again by what identifies it, its size included (the list may have changed since the page drew it, and one provider can have two
    /// plans). The contract is found in the statement by the text of the proposal, whatever its name is called later.
    /// </summary>
    public async Task<Result<ContractRow>> AcceptProposalAsync(Guid userId, string providerKey, string currency, string direction, string cycle, int interval, decimal amount, CancellationToken ct = default)
    {
        var digits = Money.Digits(currency);
        var p = (await FindAsync(userId, ct)).FirstOrDefault(x => x.ProviderKey == providerKey && x.Currency == currency && x.Direction == direction && x.Cycle == cycle && x.Interval == interval
            && Math.Round(x.Amount, digits, MidpointRounding.AwayFromZero) == Math.Round(amount, digits, MidpointRounding.AwayFromZero));
        if (p is null) return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        return await CreateAsync(userId, new ContractFields(p.Direction, p.Name, p.Amount, p.Currency, p.Cycle, p.Interval, p.LastDay, null, p.AccountId, p.CategoryId, true, true, null, null, null, false, "none", null, null, "", "", "", true, p.Name), ct);
    }

    /// <summary>
    /// "Nein" to a proposal. Only a proposal that is there is remembered (one that is not has nothing to refuse), so the table cannot be filled with keys nobody was offered; the same answer
    /// twice is the same answer.
    /// </summary>
    public async Task<Result> DismissProposalAsync(Guid userId, string providerKey, string currency, CancellationToken ct = default)
    {
        if (!(await FindAsync(userId, ct)).Any(x => x.ProviderKey == providerKey && x.Currency == currency)
            && !await db.ScalarAsync<bool>("select exists (select 1 from contract_dismissals where user_id = $1 and provider_key = $2 and currency = $3)", ct, userId, providerKey, currency))
            return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        await db.ExecAsync("insert into contract_dismissals (user_id, provider_key, currency, dismissed_at) values ($1, $2, $3, $4) on conflict do nothing", ct, userId, providerKey, currency, time.GetUtcNow());
        return Result.Success;
    }

    // ---- merging

    /// <summary>
    /// Two rows for one provider become one (ARCHITECTURE 14.2): the survivor's fields win, the absorbed contracts' links move to it, and they are deleted. Moved links
    /// become the person's (<c>manual</c>): the survivor's provider need not be the absorbed one's, and the next judging of <c>auto</c> links would take them away.
    /// The contracts must share a currency and a direction. With <paramref name="preview"/> nothing is written.
    /// </summary>
    public Task<Result<MergePreview>> MergeAsync(Guid userId, Guid survivorId, Guid[] absorbedIds, bool preview, CancellationToken ct = default) =>
        db.InTransactionAsync<Result<MergePreview>>(async (conn, tx) =>
        {
            if (!preview) await LockAllAsync(conn, tx, userId, ct);
            var ids = absorbedIds.Distinct().Where(i => i != survivorId).ToArray();
            if (ids.Length == 0) return Error.Invalid("contract.merge_self", "Choose at least one other contract.");
            var found = new List<(Guid Id, string Name, string Currency, string Direction, long Bookings)>();
            await using (var cmd = conn.Cmd(tx,
                "select c.id, c.name, c.currency, c.direction, (select count(*) from bookings b where b.user_id = c.user_id and b.contract_id = c.id) from contracts c where c.user_id = $1 and c.id = any($2) for update", userId, ids.Append(survivorId).ToArray()))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) found.Add((r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4)));
            if (found.Count != ids.Length + 1) return Error.NotFound();
            var survivor = found.Single(f => f.Id == survivorId);
            if (found.Any(f => f.Currency != survivor.Currency || f.Direction != survivor.Direction)) return Error.Conflict("contract.merge_mismatch", "Contracts of another currency or direction cannot be merged.");
            var absorbed = found.Where(f => f.Id != survivorId).Select(f => new MergeAbsorbed(f.Id, f.Name, f.Bookings)).ToList();
            var result = new MergePreview(survivor.Name, absorbed, absorbed.Sum(a => a.Bookings));
            if (preview) return result;
            await conn.ExecAsync(tx, "update bookings set contract_id = $3, contract_source = 'manual' where user_id = $1 and contract_id = any($2)", ct, userId, ids, survivorId);
            await conn.ExecAsync(tx, "delete from contracts where user_id = $1 and id = any($2)", ct, userId, ids);
            await audit.AddAsync(conn, tx, userId, "contract.merged", survivorId, new Dictionary<string, string> { ["absorbed"] = ids.Length.ToString(), ["bookings"] = result.Bookings.ToString() }, ct);
            return result;
        }, ct);

    // ---- price changes

    public Task<List<PriceChangeRow>> PriceChangesAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select p.id, p.contract_id, c.name, c.currency, p.old_amount, p.new_amount, p.percent, p.detected_on, p.evidence_id
            from contract_price_changes p join contracts c on c.user_id = p.user_id and c.id = p.contract_id
            where p.user_id = $1 and p.status = 'pending' order by p.detected_on desc, p.id
            """, r => new PriceChangeRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), MoneyJson.Text(r.GetDecimal(4)), MoneyJson.Text(r.GetDecimal(5)), r.GetDecimal(6), r.GetFieldValue<DateOnly>(7), Id(r, 8)), ct, userId);

    /// <summary>Confirming makes the new amount the contract's; ignoring remembers it, so it is not proposed again. Another person's change is "not found".</summary>
    public Task<Result> ResolvePriceChangeAsync(Guid userId, Guid id, bool confirm, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await LockAllAsync(conn, tx, userId, ct);
            Guid contract; decimal amount;
            await using (var find = conn.Cmd(tx, "select contract_id, new_amount from contract_price_changes where user_id = $1 and id = $2 and status = 'pending' for update", userId, id))
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (contract, amount) = (r.GetGuid(0), r.GetDecimal(1));
            }
            await conn.ExecAsync(tx, "update contract_price_changes set status = $3 where user_id = $1 and id = $2", ct, userId, id, confirm ? "confirmed" : "ignored");
            if (confirm)
            {
                await conn.ExecAsync(tx, "update contracts set amount = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, contract, amount, time.GetUtcNow());
                // the contract's amount decides what a booking is matched with: the links are judged again
                await RelinkAsync(conn, tx, userId, ct);
            }
            await audit.AddAsync(conn, tx, userId, confirm ? "contract.price_confirmed" : "contract.price_ignored", contract, null, ct);
            return Result.Success;
        }, ct);

    /// <summary>
    /// The job <c>contracts</c> (ARCHITECTURE 14.5): for every person with an active contract, the price changes of their contracts. A proposal is refreshed while it
    /// stays pending; it goes when the payments agree with the contract again; an ignored amount is not proposed again, a confirmed one that comes back is.
    /// </summary>
    public async Task DetectPriceChangesAsync(CancellationToken ct = default)
    {
        var today = Today;
        foreach (var userId in await db.QueryAsync("select distinct user_id from contracts where is_active", r => r.GetGuid(0), ct))
        {
            // one person that fails (a database error, a row that cannot be read) is logged and skipped: the others are still done today
            try { await DetectForAsync(userId, today, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "The price changes of one person could not be looked for."); }
        }
    }

    private async Task DetectForAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var contracts = await db.QueryAsync("select id from contracts where user_id = $1 and is_active", r => r.GetGuid(0), ct, userId);
        var linked = (await db.QueryAsync("select contract_id, id, day, amount from bookings where user_id = $1 and contract_id is not null and made_by is null and status = 'booked' and not is_ignored and day >= $2",
            r => (Contract: r.GetGuid(0), Row: (r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3))), ct, userId, today.AddDays(-PriceChanges.LookbackDays))).ToLookup(r => r.Contract, r => r.Row);
        foreach (var id in contracts)
            await db.InTransactionAsync(async (conn, tx) =>
            {
                // under the person's lock and with the amount as it is now: a price the person confirmed or a contract they changed meanwhile is not judged by the amount read before
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                await using var find = conn.Cmd(tx, "select amount from contracts where user_id = $1 and id = $2 and is_active", userId, id);
                if (await find.ExecuteScalarAsync(ct) is not decimal amount) return;
                var change = PriceChanges.Find(amount, [.. linked[id]], today);
                await conn.ExecAsync(tx, "delete from contract_price_changes where user_id = $1 and contract_id = $2 and status = 'pending' and new_amount is distinct from $3", ct, userId, id, change?.NewAmount);
                if (change is null) return;
                // a pending proposal for the same amount is refreshed (the payments since may have moved its evidence); a confirmed one that comes back is pending again; an ignored one stays ignored
                await conn.ExecAsync(tx,
                    """
                    insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, evidence_id, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
                    on conflict (contract_id, new_amount) do update set old_amount = excluded.old_amount, percent = excluded.percent, detected_on = excluded.detected_on, evidence_id = excluded.evidence_id,
                      status = 'pending' where contract_price_changes.status in ('confirmed', 'pending')
                    """, ct, Ids.New(), userId, id, amount, change.NewAmount, change.Percent, change.DetectedOn, change.EvidenceId, time.GetUtcNow());
            }, ct);
    }

    // ---- sums

    /// <summary>Per currency, the cost per month and per year of the active expense contracts that count as fixed costs: derived, shown rounded to the currency's minor unit.</summary>
    public async Task<List<ContractSum>> SummaryAsync(Guid userId, CancellationToken ct = default) =>
        [.. (await FixedCostsAsync(userId, ct)).Select(s => new ContractSum(s.Currency, MoneyJson.Text(s.PerMonth), MoneyJson.Text(s.PerYear), s.Contracts))];

    private async Task<List<(string Currency, decimal PerMonth, decimal PerYear, long Contracts)>> FixedCostsAsync(Guid userId, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select amount, currency, cycle, interval from contracts where user_id = $1 and is_active and direction = 'expense' and counts_as_fixed_cost and (ends_on is null or ends_on >= $2)",
            r => (Amount: r.GetDecimal(0), Currency: r.GetString(1), Cycle: r.GetString(2), Interval: r.GetInt32(3)), ct, userId, Today);
        return [.. rows.GroupBy(r => r.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var year = g.Sum(r => r.Amount * ContractCycle.PeriodsPerYear(r.Cycle, r.Interval));
            var digits = Money.Digits(g.Key);
            return (g.Key, Math.Round(year / 12m, digits, MidpointRounding.AwayFromZero), Math.Round(year, digits, MidpointRounding.AwayFromZero), (long)g.Count());
        })];
    }

    /// <summary>The one number a capability will hand to Gehalt (ARCHITECTURE 14.2, milestone 8): the monthly fixed costs of the person in one currency.</summary>
    public async Task<decimal> MonthlyFixedCostsAsync(Guid userId, string currency, CancellationToken ct = default) =>
        (await FixedCostsAsync(userId, ct)).Where(s => s.Currency == currency).Select(s => s.PerMonth).FirstOrDefault();
}
