using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Transfers;
using Npgsql;

namespace Finance.Categories;

/// <summary>What the page of rules reads: the rules (their own in the order they apply, then the learned ones), what a transfer taught, and the name of every merchant a rule names.</summary>
public sealed record RulesRead(IReadOnlyList<RuleRecord> Rules, IReadOnlyList<TransferRule> Memory, IReadOnlyDictionary<Guid, string> Merchants);

/// <summary>The rules of a person and what the app learned from their corrections (ARCHITECTURE 13.2): one table, one engine (<see cref="Categorizer"/>). Reads take the request's connection, writes the call's transaction.</summary>
public static class RulesLogic
{
    public const int MaxOwnRules = RuleStore.MaxOwnRules;

    private const string Columns =
        "id, origin, priority, is_enabled, match_field, match_mode, pattern, merchant_id, iban_last4, direction, min_amount, max_amount, mcc, category_id, mark_transfer, stop, created_at";

    private static RuleRecord Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetGuid(7), r.TextOrNull(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetDecimal(10), r.IsDBNull(11) ? null : r.GetDecimal(11), r.TextOrNull(12),
        r.IsDBNull(13) ? null : r.GetGuid(13), r.GetBoolean(14), r.GetBoolean(15), r.Time(16));

    /// <summary>The rules, what transfers taught, and the merchants the rules name: a short list the page keeps whole (bounded by the caps). One trip.</summary>
    public static async Task<RulesRead> ReadAsync(SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var rules = batch.Add($"select {Columns} from category_rules where user_id = $1 order by origin, priority, created_at, id limit 2000", Read, userId);
        var memory = batch.Add("select id, account_id, trim(replace(counterparty_norm, '|', ' ')), direction, target_account_id, updated_at from transfer_rules where user_id = $1 order by updated_at desc, id limit 2000",
            r => new TransferRule(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.Time(5)), userId);
        var merchants = batch.Add("select id, name from merchants where user_id = $1 and id in (select merchant_id from category_rules where user_id = $1 and merchant_id is not null)", r => (r.GetGuid(0), r.GetString(1)), userId);
        await batch.RunAsync(ct);
        return new(rules.Items, memory.Items, merchants.Items.ToDictionary(m => m.Item1, m => m.Item2));
    }

    private static string? Last4(string? iban) => iban is { Length: > 0 } && IbanToken.Normalise(iban) is var n ? (n.Length >= 4 ? n[^4..] : n) : null;

    private static byte[]? Token(IbanToken tokens, RuleFields f) => f.MatchField == "iban" && f.Iban is { Length: > 0 } iban ? Convert.FromHexString(tokens.Of(iban)) : null;

    private static async Task<RuleRecord?> FindAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from category_rules where user_id = $1 and id = $2", Read, ct, userId, id)).FirstOrDefault();

    public static async Task<Result<RuleRecord>> CreateAsync(SqlTx tx, TimeProvider time, IbanToken tokens, Guid userId, RuleFields f, CancellationToken ct)
    {
        var id = Ids.New();
        try
        {
            // the person's lock: counting and inserting are one step, or two requests at 499 rules would both pass
            await tx.ExecAsync(PersonLock.Sql, ct, userId);
            if ((await tx.QueryAsync("select count(*) from category_rules where user_id = $1 and origin = 'own'", r => r.GetInt64(0), ct, userId))[0] >= MaxOwnRules) return Error.Conflict("rule.too_many", "There are too many rules.");
            var next = (await tx.QueryAsync("select least(10000, coalesce(max(priority), 0) + 10) from category_rules where user_id = $1 and origin = 'own'", r => r.GetInt32(0), ct, userId))[0];
            await tx.ExecAsync(
                """
                insert into category_rules (id, user_id, origin, priority, is_enabled, match_field, match_mode, pattern, merchant_id, iban_token, iban_last4, direction,
                  min_amount, max_amount, mcc, category_id, mark_transfer, stop, created_at, updated_at)
                values ($1, $2, 'own', $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $18)
                """, ct, id, userId, next, f.IsEnabled, f.MatchField, f.MatchMode, f.Pattern, f.MerchantId, Token(tokens, f), Last4(f.Iban), f.Direction, f.MinAmount, f.MaxAmount, f.Mcc, f.CategoryId,
                f.MarkTransfer, f.Stop, time.GetUtcNow());
            return (await FindAsync(tx, userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Changes one of the person's own rules; a learned rule is only deleted, never edited. An IBAN rule keeps its token unless a new IBAN is typed.</summary>
    public static async Task<Result<RuleRecord>> UpdateAsync(SqlTx tx, TimeProvider time, IbanToken tokens, Guid userId, Guid id, RuleFields f, CancellationToken ct)
    {
        try
        {
            if (await FindAsync(tx, userId, id, ct) is not { Origin: CategoryRule.Own } current) return Error.NotFound();
            if (f.MatchField == "iban" && f.Iban is not { Length: > 0 } && current.MatchField != "iban") { var v = new Validator(); v.Fail("iban", Validator.Required); return v.Error!; }
            await tx.ExecAsync(
                """
                update category_rules set is_enabled = $3, match_field = $4, match_mode = $5, pattern = $6, merchant_id = $7,
                  iban_token = case when $4 <> 'iban' then null when $8::bytea is not null then $8 else iban_token end,
                  iban_last4 = case when $4 <> 'iban' then null when $8::bytea is not null then $9 else iban_last4 end,
                  direction = $10, min_amount = $11, max_amount = $12, mcc = $13, category_id = $14, mark_transfer = $15, stop = $16, updated_at = $17
                where user_id = $1 and id = $2
                """, ct, userId, id, f.IsEnabled, f.MatchField, f.MatchMode, f.Pattern, f.MerchantId, Token(tokens, f), Last4(f.Iban), f.Direction, f.MinAmount, f.MaxAmount, f.Mcc, f.CategoryId,
                f.MarkTransfer, f.Stop, time.GetUtcNow());
            return (await FindAsync(tx, userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public static async Task<bool> SetEnabledAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, bool enabled, CancellationToken ct) =>
        await tx.ExecAsync("update category_rules set is_enabled = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, id, enabled, time.GetUtcNow()) > 0;

    public static async Task<bool> DeleteAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        await tx.ExecAsync("delete from category_rules where user_id = $1 and id = $2", ct, userId, id) > 0;

    /// <summary>Moves one of the person's own rules a place up or down in the order they apply.</summary>
    public static async Task<Result> MoveAsync(SqlTx tx, Guid userId, Guid id, bool up, CancellationToken ct)
    {
        var order = await tx.QueryAsync("select id from category_rules where user_id = $1 and origin = 'own' order by priority, created_at, id for update", r => r.GetGuid(0), ct, userId);
        var at = order.IndexOf(id);
        if (at < 0) return Error.NotFound();
        var other = at + (up ? -1 : 1);
        if (other < 0 || other >= order.Count) return Result.Success;
        (order[at], order[other]) = (order[other], order[at]);
        await tx.ExecAsync("update category_rules c set priority = t.place * 10 from unnest($2::uuid[], $3::int[]) as t(id, place) where c.user_id = $1 and c.id = t.id", ct, userId, order.ToArray(), Enumerable.Range(1, order.Count).ToArray());
        return Result.Success;
    }

    /// <summary>Forgets what a transfer taught (the rule of the memory).</summary>
    public static async Task<bool> DeleteMemoryAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        await tx.ExecAsync("delete from transfer_rules where user_id = $1 and id = $2", ct, userId, id) > 0;
}
