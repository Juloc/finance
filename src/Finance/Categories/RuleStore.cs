using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Jobs;
using Npgsql;

namespace Finance.Categories;

/// <summary>A rule as the page shows it. An IBAN rule shows only the last four characters: the typed IBAN became a token at once and is stored nowhere else.</summary>
public sealed record RuleRecord(
    Guid Id, string Origin, int Priority, bool IsEnabled, string MatchField, string MatchMode, string Pattern, Guid? MerchantId, string? IbanLast4, string Direction,
    decimal? MinAmount, decimal? MaxAmount, string? Mcc, Guid? CategoryId, bool MarkTransfer, bool Stop, DateTimeOffset CreatedAt);

/// <summary>What the person writes in a rule. <paramref name="Iban"/> is typed in clear exactly once; <see cref="RuleStore"/> turns it into a token.</summary>
public sealed record RuleFields(
    bool IsEnabled, string MatchField, string MatchMode, string Pattern, Guid? MerchantId, string? Iban, string Direction, decimal? MinAmount, decimal? MaxAmount, string? Mcc,
    Guid? CategoryId, bool MarkTransfer, bool Stop);

public sealed record PreviewExample(DateOnly? Day, string Counterparty, string Amount, string Currency);
public sealed record RulePreview(long Matches, long Total, IReadOnlyList<PreviewExample> Examples);
public sealed record ReapplyOutcome(long Changes, long Protected, IReadOnlyList<AssignExample> Examples, bool Applied);

/// <summary>
/// The rules of a person and what the app learned from their corrections (ARCHITECTURE 13.2): one table, one engine (<see cref="Categorizer"/>). The
/// preview and the recategorising run the same functions as the writer, so a number the page shows is what the apply will do.
/// </summary>
public sealed class RuleStore(NpgsqlDataSource db, Assigner assigner, IbanToken tokens, AppAuditStore audit, TimeProvider time)
{
    public const int MaxOwnRules = 500;

    /// <summary>The engine's view of a rule, read in the order of <c>select id, origin, priority, match_field, match_mode, pattern, merchant_id, iban_token, direction, min_amount, max_amount, mcc, category_id, mark_transfer, stop</c>.</summary>
    public static CategoryRule ReadRule(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6),
        r.IsDBNull(7) ? null : r.GetFieldValue<byte[]>(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetDecimal(9), r.IsDBNull(10) ? null : r.GetDecimal(10), r.TextOrNull(11),
        r.IsDBNull(12) ? null : r.GetGuid(12), r.GetBoolean(13), r.GetBoolean(14));

    private static RuleRecord Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetGuid(7), r.TextOrNull(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetDecimal(10), r.IsDBNull(11) ? null : r.GetDecimal(11), r.TextOrNull(12),
        r.IsDBNull(13) ? null : r.GetGuid(13), r.GetBoolean(14), r.GetBoolean(15), r.Time(16));

    private CategoryRule Build(RuleFields f) => new(Guid.Empty, CategoryRule.Own, 0, f.MatchField, f.MatchMode, f.Pattern, f.MerchantId,
        f.MatchField == "iban" && f.Iban is { Length: > 0 } iban ? Convert.FromHexString(tokens.Of(iban)) : null, f.Direction, f.MinAmount, f.MaxAmount, f.Mcc, f.CategoryId, f.MarkTransfer, f.Stop);

    /// <summary>
    /// "Passt auf n von m": the same <see cref="CategoryRule.Matches"/> the engine uses, over the person's bookings, with three examples. Streamed row by row; the
    /// rule is not stored.
    /// </summary>
    public async Task<Result<RulePreview>> PreviewAsync(Guid userId, RuleFields f, CancellationToken ct = default)
    {
        var rule = Build(f);
        await using var hold = await PersonLock.TryHoldScanAsync(db, userId, ct);
        if (hold is null) return Busy;
        long total = 0, matches = 0;
        var examples = new List<PreviewExample>();
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await PersonLock.LimitStatementsAsync(conn, tx, ct);
            await using var cmd = conn.Cmd(tx, "select counterparty, counterparty_norm, purpose, mcc, counter_iban_token, amount, merchant_id, day, currency from bookings where user_id = $1 order by id", userId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                total++;
                var facts = new Facts(r.GetDecimal(5), r.GetString(0), r.GetString(1), r.GetString(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4), r.IsDBNull(6) ? null : r.GetGuid(6));
                if (!rule.Matches(facts)) continue;
                matches++;
                if (examples.Count < 3) examples.Add(new(r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7), facts.Counterparty, MoneyJson.Text(facts.Amount), r.GetString(8)));
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.QueryCanceled) { return TooSlow; }
        return new RulePreview(matches, total, examples);
    }

    /// <summary>One scan of a person at a time (a rule preview or a recategorising), so a few requests cannot hold every connection and every CPU of a small machine.</summary>
    private static readonly Error Busy = new(ErrorKind.TooMany, "rules.busy", "Another check of the rules is running; try again in a moment.", RetryAfter: 5);
    private static readonly Error TooSlow = Error.Conflict("rules.too_slow", "The check took too long and was stopped.");

    /// <summary>
    /// Writes what a correction taught ("Immer so zuordnen"): a rule on the booking's merchant if it has one, else on its normalised counterparty, for its
    /// direction; the younger decision replaces the older. Null when the booking has neither a merchant nor a counterparty to learn from.
    /// </summary>
    public async Task<Guid?> LearnAsync(Finance.Logic.IWriteDb db, Guid userId, Guid? merchantId, string counterpartyNorm, decimal amount, Guid categoryId, CancellationToken ct)
    {
        if (amount == 0 || merchantId is null && counterpartyNorm.Length == 0) return null;
        var (field, pattern) = merchantId is null ? ("counterparty_norm", counterpartyNorm) : ("merchant", "");
        var now = time.GetUtcNow();
        var sql = merchantId is null
            ? "on conflict (user_id, pattern, direction) where origin = 'learned' and match_field = 'counterparty_norm'"
            : "on conflict (user_id, merchant_id, direction) where origin = 'learned' and match_field = 'merchant'";
        var learned = await db.QueryAsync(
            $"""
             insert into category_rules (id, user_id, origin, priority, match_field, match_mode, pattern, merchant_id, direction, category_id, stop, created_at, updated_at)
             values ($1, $2, 'learned', 100, $3, 'equals', $4, $5, $6, $7, true, $8, $8)
             {sql} do update set category_id = excluded.category_id, updated_at = excluded.updated_at
             returning id
             """, r => r.GetGuid(0), ct, Ids.New(), userId, field, pattern, merchantId, amount > 0 ? "in" : "out", categoryId, now);
        return learned.Count == 0 ? null : learned[0];
    }

    public Task<Guid?> LearnAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid? merchantId, string counterpartyNorm, decimal amount, Guid categoryId, CancellationToken ct) =>
        LearnAsync(new Finance.Logic.ConnDb(conn, tx), userId, merchantId, counterpartyNorm, amount, categoryId, ct);

    /// <summary>
    /// "Erneut anwenden" (ARCHITECTURE 13.3): every booking that is not protected is decided again by <see cref="Categorizer"/>. A dry run only counts; the
    /// apply is one transaction per account under that account's lock. It is in the request, not in the runner: a miss of the measured target would move it.
    /// </summary>
    public async Task<Result<ReapplyOutcome>> ReapplyAsync(Guid userId, bool dryRun, CancellationToken ct = default, JobProgress? progress = null)
    {
        await using var hold = await PersonLock.TryHoldScanAsync(db, userId, ct);
        if (hold is null) return Busy;
        try { return await ReapplyHeldAsync(userId, dryRun, ct, progress); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.QueryCanceled) { return TooSlow; }
    }

    private async Task<ReapplyOutcome> ReapplyHeldAsync(Guid userId, bool dryRun, CancellationToken ct, JobProgress? progress)
    {
        var context = await db.InTransactionAsync((conn, tx) => assigner.LoadAsync(conn, tx, userId, ct), ct);
        var accounts = await db.QueryAsync("select id from accounts where user_id = $1 order by id", r => r.GetGuid(0), ct, userId);
        long changes = 0, blocked = 0;
        var examples = new List<AssignExample>();
        foreach (var account in accounts)
        {
            progress?.Step("accounts", accounts.IndexOf(account) + 1, accounts.Count);
            var result = await db.InTransactionAsync(async (conn, tx) =>
            {
                await PersonLock.LimitStatementsAsync(conn, tx, ct);
                if (!dryRun) await conn.ExecAsync(tx, Accounts.AccountLock.Sql, ct, account);
                return await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(AccountId: account), dryRun, 20 - examples.Count, ct);
            }, ct);
            changes += result.Changes;
            blocked += result.Protected;
            examples.AddRange(result.Examples);
        }
        if (!dryRun)
            await db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, userId, "rules.reapplied", null,
                new Dictionary<string, string> { ["changes"] = changes.ToString(), ["protected"] = blocked.ToString() }, ct), ct);
        return new(changes, blocked, examples, !dryRun);
    }
}
