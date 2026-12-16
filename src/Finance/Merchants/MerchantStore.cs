using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Npgsql;

namespace Finance.Merchants;

/// <summary>A merchant for a list: its own colour and symbol (null: the page falls back to the category's), the version of its picture (null: none), how many spellings and bookings it has, and the category its rule gives.</summary>
public sealed record MerchantRow(Guid Id, string Name, int? Color, string? Icon, string? PictureVersion, long Spellings, long Bookings, Guid? CategoryId, string? CategoryName = null);

/// <summary>A bank text that may belong to a merchant: the spelling (normalised), one counterparty as written, and how many bookings carry it.</summary>
public sealed record Proposal(string Spelling, string Example, long Count);

public sealed record MerchantDetail(MerchantRow Merchant, IReadOnlyList<string> Spellings, IReadOnlyList<Proposal> Proposals);

/// <summary>What the person sets on a merchant. <see cref="Spellings"/> are extra bank texts beyond the name (a new merchant only).</summary>
public sealed record MerchantFields(string Name, int? Color, string? Icon, Guid? CategoryId, IReadOnlyList<string> Spellings);

/// <summary>
/// The merchants of a person (ARCHITECTURE 13.2): made by the person only, recognised by their spellings (whole words, the longest match wins). Whatever
/// changes a spelling decides the bookings it concerns again at once, through the one <see cref="Assigner"/>, under the locks of every account of the person
/// (taken in the order of their ids, like every writer that spans accounts). Every statement names the owner (DATA-03).
/// </summary>
public sealed class MerchantStore(NpgsqlDataSource db, Assigner assigner, AppAuditStore audit, TimeProvider time)
{
    public const int MaxSpellings = 50, MaxProposals = 10, CommonLimit = 50, MaxMerchants = 20000;

    /// <summary>
    /// Every column that points at <c>merchants</c>, each of which <see cref="MergeAsync"/> moves to the target or deliberately drops with the source (a dismissal of a spelling the target
    /// does not share). A test asks the database which columns point at the table and fails for one that is missing here, so a new table cannot be forgotten by a merge: a budget's
    /// scope that did not follow a merge would count something else than the person meant.
    /// </summary>
    public static readonly string[] MovedColumns = ["bookings.merchant_id", "budget_merchants.merchant_id", "category_rules.merchant_id", "merchant_dismissals.merchant_id", "merchant_pictures.merchant_id", "merchant_spellings.merchant_id", "tax_mappings.merchant_id"];

    /// <summary>A merchant for a list, with the category its rule gives (id and name): shared by the page's read and the one read back after a write.</summary>
    public const string RowsSql =
        """
        select m.id, m.name, m.color, m.icon, (select encode(substring(p.sha256 from 1 for 4), 'hex') from merchant_pictures p where p.user_id = m.user_id and p.merchant_id = m.id),
          (select count(*) from merchant_spellings s where s.user_id = m.user_id and s.merchant_id = m.id),
          (select count(*) from bookings b where b.user_id = m.user_id and b.merchant_id = m.id),
          rc.category_id, (select c.name from categories c where c.user_id = m.user_id and c.id = rc.category_id)
        from merchants m
        left join lateral (select r.category_id from category_rules r where r.user_id = m.user_id and r.merchant_id = m.id and r.origin = 'own' and r.match_field = 'merchant' and r.direction = 'any'
             and r.pattern = '' and r.min_amount is null and r.max_amount is null and r.mcc is null and r.category_id is not null and not r.mark_transfer order by r.created_at, r.id limit 1) rc on true
        where m.user_id = $1
        """;

    public static MerchantRow ReadRow(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2), r.TextOrNull(3), r.TextOrNull(4), r.GetInt64(5), r.GetInt64(6), r.IsDBNull(7) ? null : r.GetGuid(7), r.TextOrNull(8));

    public Task<Result<MerchantDetail>> CreateAsync(Guid userId, MerchantFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        return WriteAsync(userId, id, async (conn, tx, now) =>
        {
            var norm = MerchantIndex.Spelling(f.Name);
            if (norm.Length == 0) return Invalid("name");
            if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from merchants where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxMerchants)
                return Error.Conflict("merchant.too_many", "There are too many merchants.");
            if (await conn.ExecAsync(tx, "insert into merchants (id, user_id, name, name_norm, color, icon, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $7) on conflict (user_id, name_norm) do nothing", ct, id, userId, f.Name, norm, (short?)f.Color, f.Icon, now) == 0)
                return Error.Conflict("merchant.exists", "There is a merchant of this name already.");
            var texts = new[] { norm }.Concat(f.Spellings.Select(MerchantIndex.Spelling)).Where(s => s.Length > 0).Distinct().ToArray();
            if (texts.Length > MaxSpellings) return Invalid("spellings");
            foreach (var text in texts)
                if (await AddSpellingAsync(conn, tx, userId, id, text, now, ct) is { } taken) return taken;
            return await SetCategoryAsync(conn, tx, userId, id, f.CategoryId, now, ct);
        }, ct);
    }

    public Task<Result<MerchantDetail>> UpdateAsync(Guid userId, Guid id, MerchantFields f, CancellationToken ct = default) =>
        WriteAsync(userId, id, async (conn, tx, now) =>
        {
            var norm = MerchantIndex.Spelling(f.Name);
            if (norm.Length == 0) return Invalid("name");
            string current;
            await using (var find = conn.Cmd(tx, "select name_norm from merchants where user_id = $1 and id = $2 for update", userId, id))
                current = await find.ExecuteScalarAsync(ct) as string ?? "";
            if (current.Length == 0) return Error.NotFound();
            try { await conn.ExecAsync(tx, "update merchants set name = $3, name_norm = $4, color = $5, icon = $6, updated_at = $7 where user_id = $1 and id = $2", ct, userId, id, f.Name, norm, (short?)f.Color, f.Icon, now); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("merchant.exists", "There is a merchant of this name already."); }
            // a rename adds the new name as one more spelling; the old one stays, because the bank still writes it
            if (norm != current && await AddSpellingAsync(conn, tx, userId, id, norm, now, ct) is { } taken) return taken;
            return await SetCategoryAsync(conn, tx, userId, id, f.CategoryId, now, ct);
        }, ct);

    /// <summary>
    /// The shared frame of a change: every account's lock, the work, then the bookings of the merchant and those that now contain one of its spellings are decided
    /// again, and the merchant is read back. <paramref name="work"/> answers an error to stop, or null.
    /// </summary>
    private async Task<Result<MerchantDetail>> WriteAsync(Guid userId, Guid id, Func<NpgsqlConnection, NpgsqlTransaction, DateTimeOffset, Task<Error?>> work, CancellationToken ct)
    {
        try
        {
            return await db.InTransactionAsync<Result<MerchantDetail>>(async (conn, tx) =>
            {
                // the person's lock first (the caps count), then every account's
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                await AccountLock.TakeAllAsync(conn, tx, userId, ct);
                // a refusal after something was written must not keep what was written: leaving the transaction by an exception rolls it back
                if (await work(conn, tx, time.GetUtcNow()) is { } error) throw new Refused(error);
                await RecomputeAsync(conn, tx, userId, id, ct);
                return (await GetInAsync(conn, tx, userId, id, ct))!;
            }, ct);
        }
        catch (Refused refused) { return refused.Error; }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    private sealed class Refused(Error error) : Exception(error.Message)
    {
        public Error Error { get; } = error;
    }

    private static Error Invalid(string field) { var v = new Validator(); v.Fail(field, Validator.NotValid); return v.Error!; }

    /// <summary>Adds a spelling (normalised) to a merchant. Another merchant's spelling is refused: a text means one merchant. Null when it is added or was already this merchant's.</summary>
    private static async Task<Error?> AddSpellingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid merchantId, string spelling, DateTimeOffset now, CancellationToken ct)
    {
        if (await conn.ExecAsync(tx, "insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) values ($1, $2, $3, $4, $5) on conflict (user_id, spelling_norm) do nothing", ct, Ids.New(), userId, merchantId, spelling, now) > 0)
        {
            // a spelling the person added is an answer: a no they gave to it before is no longer true
            await conn.ExecAsync(tx, "delete from merchant_dismissals where user_id = $1 and merchant_id = $2 and spelling_norm = $3", ct, userId, merchantId, spelling);
            return null;
        }
        await using var owner = conn.Cmd(tx, "select merchant_id from merchant_spellings where user_id = $1 and spelling_norm = $2", userId, spelling);
        return await owner.ExecuteScalarAsync(ct) is Guid other && other == merchantId ? null : Error.Conflict("merchant.spelling_taken", "Another merchant has this spelling.");
    }

    /// <summary>The merchant's category is a rule the person can see on the rules page (an own rule on the merchant, any direction): set, changed or removed.</summary>
    private static async Task<Error?> SetCategoryAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid merchantId, Guid? categoryId, DateTimeOffset now, CancellationToken ct)
    {
        const string Mine = "user_id = $1 and merchant_id = $2 and origin = 'own' and match_field = 'merchant' and direction = 'any' and pattern = '' and min_amount is null and max_amount is null and mcc is null and category_id is not null and not mark_transfer";
        if (categoryId is null) { await conn.ExecAsync(tx, $"delete from category_rules where {Mine}", ct, userId, merchantId); return null; }
        if (await conn.ExecAsync(tx, $"update category_rules set category_id = $3, mark_transfer = false, updated_at = $4 where id = (select id from category_rules where {Mine} order by created_at, id limit 1)", ct, userId, merchantId, categoryId, now) > 0) return null;
        // the merchant's category is one of the person's own rules, so it counts against the same cap
        if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from category_rules where user_id = $1 and origin = 'own'", userId).ExecuteScalarAsync(ct)) >= RuleStore.MaxOwnRules)
            return Error.Conflict("rule.too_many", "There are too many rules.");
        var next = Convert.ToInt32(await conn.Cmd(tx, "select least(10000, coalesce(max(priority), 0) + 10) from category_rules where user_id = $1 and origin = 'own'", userId).ExecuteScalarAsync(ct));
        await conn.ExecAsync(tx,
            "insert into category_rules (id, user_id, origin, priority, match_field, match_mode, pattern, merchant_id, direction, category_id, stop, created_at, updated_at) values ($1, $2, 'own', $3, 'merchant', 'equals', '', $4, 'any', $5, true, $6, $6)",
            ct, Ids.New(), userId, next, merchantId, categoryId, now);
        return null;
    }

    /// <summary>Decides again the bookings that have this merchant and those whose counterparty contains one of its spellings (as whole words).</summary>
    private async Task RecomputeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid merchantId, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await using (var cmd = conn.Cmd(tx,
            """
            select b.id from bookings b where b.user_id = $1 and (b.merchant_id = $2 or exists (
              select 1 from merchant_spellings s where s.user_id = $1 and s.merchant_id = $2 and strpos(' ' || b.counterparty_norm || ' ', ' ' || s.spelling_norm || ' ') > 0))
            """, userId, merchantId))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        if (ids.Count == 0) return;
        var context = await assigner.LoadAsync(conn, tx, userId, ct);
        await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(Ids: [.. ids]), false, 0, ct);
    }

    private async Task<MerchantDetail?> GetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct)
    {
        MerchantRow? row;
        await using (var cmd = conn.Cmd(tx, RowsSql + " and m.id = $2", userId, id))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            row = await r.ReadAsync(ct) ? ReadRow(r) : null;
        if (row is null) return null;
        var spellings = new List<string>();
        await using (var cmd = conn.Cmd(tx, "select spelling_norm from merchant_spellings where user_id = $1 and merchant_id = $2 order by created_at, spelling_norm", userId, id))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) spellings.Add(r.GetString(0));
        return new(row, spellings, []);
    }

    /// <summary>What <see cref="NameBookingAsync"/> found out: the merchant the booking now has (null: none could be made), the bank's counterparty text of the booking and whether the booking is a transfer between own accounts.</summary>
    public readonly record struct Named(Guid? MerchantId, string BankText, bool OwnTransfer);

    /// <summary>
    /// "Dieselbe, wer aus der Datei" (the step Doppelte of an import): the merchant named like <paramref name="name"/> (found by its name or by a spelling that is the same text, else made) becomes the merchant of this one booking,
    /// in the transaction and under the locks the caller holds. Only the booking's merchant is written, never its bank text, day, purpose or amount. A merchant the booking has that the spellings would not give it (<paramref name="derived"/>)
    /// is not replaced. Nothing here adds a spelling of the bank's text: that is <see cref="AddSpellingAsync(Guid, Guid, string, CancellationToken)"/>, after the caller's transaction.
    /// </summary>
    internal async Task<Named> NameBookingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, string name, MerchantIndex derived, DateTimeOffset now, CancellationToken ct)
    {
        string bank = "";
        Guid? current = null;
        bool transfer = false;
        await using (var find = conn.Cmd(tx, "select counterparty, counterparty_norm, merchant_id, is_transfer from bookings where user_id = $1 and id = $2", userId, bookingId))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return new(null, "", false);
            (bank, current, transfer) = (r.GetString(0), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetBoolean(3));
            // the same text as the bank's has nothing to name (the page offers the choice only where who differs)
            if (r.GetString(1) == MerchantIndex.Spelling(name)) return new(current, bank, transfer);
            var seen = derived.Find(r.GetString(1));
            if (current is not null && current != seen) return new(current, bank, transfer);        // not the spellings' doing: somebody chose it
        }
        var norm = MerchantIndex.Spelling(name);
        if (norm.Length == 0) return new(null, bank, transfer);
        Guid? id;
        await using (var byName = conn.Cmd(tx, "select id from merchants where user_id = $1 and name_norm = $2", userId, norm))
            id = await byName.ExecuteScalarAsync(ct) as Guid?;
        if (id is null)
            await using (var bySpelling = conn.Cmd(tx, "select merchant_id from merchant_spellings where user_id = $1 and spelling_norm = $2", userId, norm))
                id = await bySpelling.ExecuteScalarAsync(ct) as Guid?;
        if (id is null)
        {
            if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from merchants where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxMerchants) return new(null, bank, transfer);
            id = Ids.New();
            await conn.ExecAsync(tx, "insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, $3, $4, $5, $5)", ct, id, userId, name.Trim(), norm, now);
            await AddSpellingAsync(conn, tx, userId, id.Value, norm, now, ct);
        }
        await conn.ExecAsync(tx, "update bookings set merchant_id = $3, merchant_source = 'import' where user_id = $1 and id = $2 and (merchant_id is distinct from $3 or merchant_source is distinct from 'import')", ct, userId, bookingId, id);
        return new(id, bank, transfer);
    }

    /// <summary>
    /// True when the name a page shows for this booking is only a code (or empty) and nobody chose its merchant: the merchant is the spellings' or none (<c>merchant_source</c> null or 'rule'), and the merchant's name,
    /// or without one the cleaned bank text, is a reference (<see cref="CounterpartyName.IsCode"/>). The import names such a booking after the file's real name (ARCHITECTURE 5.1).
    /// </summary>
    internal async Task<bool> ShowsCodeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, CancellationToken ct)
    {
        await using var find = conn.Cmd(tx, "select b.counterparty, m.name, b.merchant_source from bookings b left join merchants m on m.user_id = b.user_id and m.id = b.merchant_id where b.user_id = $1 and b.id = $2", userId, bookingId);
        await using var r = await find.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return false;
        if (!r.IsDBNull(2) && r.GetString(2) != "rule") return false;
        return CounterpartyName.IsCode(CounterpartyName.Shown(r.IsDBNull(1) ? null : r.GetString(1), r.GetString(0)));
    }

    /// <summary>Adds a bank text to the merchant (also what "Dazunehmen" does).</summary>
    public Task<Result<MerchantDetail>> AddSpellingAsync(Guid userId, Guid id, string text, CancellationToken ct = default) =>
        WriteAsync(userId, id, async (conn, tx, now) =>
        {
            var spelling = MerchantIndex.Spelling(text);
            if (spelling.Length == 0) return Invalid("spelling");
            await using (var count = conn.Cmd(tx, "select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2", userId, id))
                if (Convert.ToInt64(await count.ExecuteScalarAsync(ct)) >= MaxSpellings) return Invalid("spelling");
            await using (var find = conn.Cmd(tx, "select 1 from merchants where user_id = $1 and id = $2 for update", userId, id))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            return await AddSpellingAsync(conn, tx, userId, id, spelling, now, ct);
        }, ct);

    /// <summary>Removes a spelling; the last one stays (a merchant that nothing can match is no merchant). The bookings of the merchant are decided again.</summary>
    public Task<Result<MerchantDetail>> RemoveSpellingAsync(Guid userId, Guid id, string text, CancellationToken ct = default) =>
        WriteAsync(userId, id, async (conn, tx, _) =>
        {
            await using (var find = conn.Cmd(tx, "select 1 from merchants where user_id = $1 and id = $2 for update", userId, id))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            await using (var count = conn.Cmd(tx, "select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2", userId, id))
                if (Convert.ToInt64(await count.ExecuteScalarAsync(ct)) <= 1) return Error.Conflict("merchant.last_spelling", "A merchant needs at least one spelling.");
            if (await conn.ExecAsync(tx, "delete from merchant_spellings where user_id = $1 and merchant_id = $2 and spelling_norm = $3", ct, userId, id, MerchantIndex.Spelling(text)) == 0) return Error.NotFound();
            return null;
        }, ct);

    /// <summary>The person's answer to a proposal: accept adds the spelling, otherwise it is remembered as "no" and not proposed again.</summary>
    public Task<Result<MerchantDetail>> AnswerProposalAsync(Guid userId, Guid id, string spelling, bool accept, CancellationToken ct = default) =>
        accept ? AddSpellingAsync(userId, id, spelling, ct) : WriteAsync(userId, id, async (conn, tx, _) =>
        {
            var norm = MerchantIndex.Spelling(spelling);
            if (norm.Length == 0) return Invalid("spelling");
            await conn.ExecAsync(tx, "insert into merchant_dismissals (user_id, merchant_id, spelling_norm) values ($1, $2, $3) on conflict do nothing", ct, userId, id, norm);
            return null;
        }, ct);

    /// <summary>
    /// Deletes a merchant: its spellings and its rules go, its bookings lose the merchant and are decided again without it (they keep their categories only where the app would still choose them).
    /// A merchant that a budget's scope names is refused with <c>merchant.in_use</c>: taking it out of the scope would make the budget count more than the person meant.
    /// </summary>
    public Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await AccountLock.TakeAllAsync(conn, tx, userId, ct);
            await using (var find = conn.Cmd(tx, "select 1 from merchants where user_id = $1 and id = $2 for update", userId, id))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            var budgets = Convert.ToInt64(await conn.Cmd(tx, "select count(*) from budget_merchants where user_id = $1 and merchant_id = $2", userId, id).ExecuteScalarAsync(ct));
            if (budgets > 0) return new Error(ErrorKind.Conflict, "merchant.in_use", "The merchant is in the scope of a budget.", new Dictionary<string, string> { ["budgets"] = budgets.ToString() });
            await conn.ExecAsync(tx, "delete from merchant_spellings where user_id = $1 and merchant_id = $2", ct, userId, id);
            await conn.ExecAsync(tx, "delete from category_rules where user_id = $1 and merchant_id = $2", ct, userId, id);
            var context = await assigner.LoadAsync(conn, tx, userId, ct);
            await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(MerchantId: id), false, 0, ct);
            await conn.ExecAsync(tx, "delete from merchants where user_id = $1 and id = $2", ct, userId, id);
            return Result.Success;
        }, ct);

    /// <summary>
    /// Everything of <paramref name="source"/> goes to <paramref name="target"/>: its spellings, its rules (a learned rule the target has already for the same
    /// direction is the target's), its picture if the target has none; its bookings are decided again; then the source is deleted.
    /// </summary>
    public Task<Result> MergeAsync(Guid userId, Guid source, Guid target, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (source == target) return Error.Invalid("merchant.merge_self", "A merchant cannot be merged into itself.");
            // the person's lock: a picture upload for the target must not meet the move of the source's picture
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            await AccountLock.TakeAllAsync(conn, tx, userId, ct);
            await using (var find = conn.Cmd(tx, "select count(*) from merchants where user_id = $1 and id = any($2)", userId, new[] { source, target }))
                if (Convert.ToInt64(await find.ExecuteScalarAsync(ct)) != 2) return Error.NotFound();
            var counts = new Dictionary<string, string>
            {
                ["spellings"] = (await conn.ExecAsync(tx, "update merchant_spellings set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target)).ToString(),
            };
            await conn.ExecAsync(tx,
                "delete from category_rules s where s.user_id = $1 and s.merchant_id = $2 and s.origin = 'learned' and exists (select 1 from category_rules t where t.user_id = $1 and t.merchant_id = $3 and t.origin = 'learned' and t.direction = s.direction)",
                ct, userId, source, target);
            counts["rules"] = (await conn.ExecAsync(tx, "update category_rules set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target)).ToString();
            // a budget that counted the source counts the target now (a budget that names both keeps the one row)
            counts["budgets"] = (await conn.ExecAsync(tx, "insert into budget_merchants (user_id, budget_id, merchant_id) select user_id, budget_id, $3 from budget_merchants where user_id = $1 and merchant_id = $2 on conflict do nothing", ct, userId, source, target)).ToString();
            await conn.ExecAsync(tx, "delete from budget_merchants where user_id = $1 and merchant_id = $2", ct, userId, source);
            // what the tax sorter learned about the source goes to the target; where the target has learned something of its own, that stays (ARCHITECTURE 20.2)
            await conn.ExecAsync(tx, "delete from tax_mappings where user_id = $1 and merchant_id = $2 and exists (select 1 from tax_mappings t where t.user_id = $1 and t.merchant_id = $3)", ct, userId, source, target);
            await conn.ExecAsync(tx, "update tax_mappings set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target);
            await conn.ExecAsync(tx, "update merchant_pictures set merchant_id = $3 where user_id = $1 and merchant_id = $2 and not exists (select 1 from merchant_pictures where user_id = $1 and merchant_id = $3)", ct, userId, source, target);
            var context = await assigner.LoadAsync(conn, tx, userId, ct);
            await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(MerchantId: source), false, 0, ct);
            // the target has the source's rules now: its own bookings are decided again too (ORDNEN-9)
            await assigner.ReassignAsync(conn, tx, userId, context, new AssignScope(MerchantId: target), false, 0, ct);
            await conn.ExecAsync(tx, "delete from merchants where user_id = $1 and id = $2", ct, userId, source);
            await audit.AddAsync(conn, tx, userId, "merchant.merged", source, counts, ct);
            return Result.Success;
        }, ct);
}
