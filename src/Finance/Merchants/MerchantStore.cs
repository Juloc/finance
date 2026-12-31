using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Finance.Logic;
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

    public Task<Result<MerchantDetail>> CreateAsync(IWriteDb w, Guid userId, MerchantFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        return WriteAsync(w, userId, id, async now =>
        {
            var norm = MerchantIndex.Spelling(f.Name);
            if (norm.Length == 0) return Invalid("name");
            if (await CountAsync(w, "select count(*) from merchants where user_id = $1", ct, userId) >= MaxMerchants)
                return Error.Conflict("merchant.too_many", "There are too many merchants.");
            if (await w.ExecAsync("insert into merchants (id, user_id, name, name_norm, color, icon, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $7) on conflict (user_id, name_norm) do nothing", ct, id, userId, f.Name, norm, (short?)f.Color, f.Icon, now) == 0)
                return Error.Conflict("merchant.exists", "There is a merchant of this name already.");
            var texts = new[] { norm }.Concat(f.Spellings.Select(MerchantIndex.Spelling)).Where(s => s.Length > 0).Distinct().ToArray();
            if (texts.Length > MaxSpellings) return Invalid("spellings");
            foreach (var text in texts)
                if (await AddSpellingAsync(w, userId, id, text, now, ct) is { } taken) return taken;
            return await SetCategoryAsync(w, userId, id, f.CategoryId, now, ct);
        }, ct);
    }

    public Task<Result<MerchantDetail>> UpdateAsync(IWriteDb w, Guid userId, Guid id, MerchantFields f, CancellationToken ct = default) =>
        WriteAsync(w, userId, id, async now =>
        {
            var norm = MerchantIndex.Spelling(f.Name);
            if (norm.Length == 0) return Invalid("name");
            var current = (await w.QueryAsync("select name_norm from merchants where user_id = $1 and id = $2 for update", r => r.GetString(0), ct, userId, id)).FirstOrDefault() ?? "";
            if (current.Length == 0) return Error.NotFound();
            try { await w.ExecAsync("update merchants set name = $3, name_norm = $4, color = $5, icon = $6, updated_at = $7 where user_id = $1 and id = $2", ct, userId, id, f.Name, norm, (short?)f.Color, f.Icon, now); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("merchant.exists", "There is a merchant of this name already."); }
            // a rename adds the new name as one more spelling; the old one stays, because the bank still writes it
            if (norm != current && await AddSpellingAsync(w, userId, id, norm, now, ct) is { } taken) return taken;
            return await SetCategoryAsync(w, userId, id, f.CategoryId, now, ct);
        }, ct);

    /// <summary>
    /// The shared frame of a change, inside the caller's transaction: every account's lock, the work, then the bookings of the merchant and those that now contain one of its spellings are decided
    /// again, and the merchant is read back. <paramref name="work"/> answers an error to stop, or null. An error answered after something was written must not keep it: the caller rolls its transaction back.
    /// </summary>
    private async Task<Result<MerchantDetail>> WriteAsync(IWriteDb w, Guid userId, Guid id, Func<DateTimeOffset, Task<Error?>> work, CancellationToken ct)
    {
        try
        {
            // the person's lock first (the caps count), then every account's
            await PersonLock.TakeAsync(w, userId, ct);
            await AccountLock.TakeAllAsync(w, userId, ct);
            if (await work(time.GetUtcNow()) is { } error) return error;
            await RecomputeAsync(w, userId, id, ct);
            return (await GetInAsync(w, userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    private static async Task<long> CountAsync(IWriteDb w, string sql, CancellationToken ct, params object?[] args) => (await w.QueryAsync(sql, r => r.GetInt64(0), ct, args))[0];

    private static Error Invalid(string field) { var v = new Validator(); v.Fail(field, Validator.NotValid); return v.Error!; }

    /// <summary>Adds a spelling (normalised) to a merchant. Another merchant's spelling is refused: a text means one merchant. Null when it is added or was already this merchant's.</summary>
    private static async Task<Error?> AddSpellingAsync(IWriteDb w, Guid userId, Guid merchantId, string spelling, DateTimeOffset now, CancellationToken ct)
    {
        if (await w.ExecAsync("insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) values ($1, $2, $3, $4, $5) on conflict (user_id, spelling_norm) do nothing", ct, Ids.New(), userId, merchantId, spelling, now) > 0)
        {
            // a spelling the person added is an answer: a no they gave to it before is no longer true
            await w.ExecAsync("delete from merchant_dismissals where user_id = $1 and merchant_id = $2 and spelling_norm = $3", ct, userId, merchantId, spelling);
            return null;
        }
        var owner = await w.QueryAsync("select merchant_id from merchant_spellings where user_id = $1 and spelling_norm = $2", r => r.GetGuid(0), ct, userId, spelling);
        return owner.Count == 1 && owner[0] == merchantId ? null : Error.Conflict("merchant.spelling_taken", "Another merchant has this spelling.");
    }

    /// <summary>The merchant's category is a rule the person can see on the rules page (an own rule on the merchant, any direction): set, changed or removed.</summary>
    private static async Task<Error?> SetCategoryAsync(IWriteDb w, Guid userId, Guid merchantId, Guid? categoryId, DateTimeOffset now, CancellationToken ct)
    {
        const string Mine = "user_id = $1 and merchant_id = $2 and origin = 'own' and match_field = 'merchant' and direction = 'any' and pattern = '' and min_amount is null and max_amount is null and mcc is null and category_id is not null and not mark_transfer";
        if (categoryId is null) { await w.ExecAsync($"delete from category_rules where {Mine}", ct, userId, merchantId); return null; }
        if (await w.ExecAsync($"update category_rules set category_id = $3, mark_transfer = false, updated_at = $4 where id = (select id from category_rules where {Mine} order by created_at, id limit 1)", ct, userId, merchantId, categoryId, now) > 0) return null;
        // the merchant's category is one of the person's own rules, so it counts against the same cap
        if (await CountAsync(w, "select count(*) from category_rules where user_id = $1 and origin = 'own'", ct, userId) >= RuleStore.MaxOwnRules)
            return Error.Conflict("rule.too_many", "There are too many rules.");
        var next = (await w.QueryAsync("select least(10000, coalesce(max(priority), 0) + 10) from category_rules where user_id = $1 and origin = 'own'", r => r.GetInt32(0), ct, userId))[0];
        await w.ExecAsync(
            "insert into category_rules (id, user_id, origin, priority, match_field, match_mode, pattern, merchant_id, direction, category_id, stop, created_at, updated_at) values ($1, $2, 'own', $3, 'merchant', 'equals', '', $4, 'any', $5, true, $6, $6)",
            ct, Ids.New(), userId, next, merchantId, categoryId, now);
        return null;
    }

    /// <summary>Decides again the bookings that have this merchant and those whose counterparty contains one of its spellings (as whole words).</summary>
    private Task RecomputeAsync(IWriteDb w, Guid userId, Guid merchantId, CancellationToken ct) => RecomputeAsync(w, userId, [merchantId], ct);

    private async Task RecomputeAsync(IWriteDb w, Guid userId, Guid[] merchants, CancellationToken ct)
    {
        var ids = await w.QueryAsync(
            """
            select b.id from bookings b where b.user_id = $1 and (b.merchant_id = any($2) or exists (
              select 1 from merchant_spellings s where s.user_id = $1 and s.merchant_id = any($2) and strpos(' ' || b.counterparty_norm || ' ', ' ' || s.spelling_norm || ' ') > 0))
            """, r => r.GetGuid(0), ct, userId, merchants);
        if (ids.Count == 0) return;
        var context = await assigner.LoadAsync(w, userId, ct);
        await assigner.ReassignAsync(w, userId, context, new AssignScope(Ids: [.. ids]), false, 0, ct);
    }

    private static async Task<MerchantDetail?> GetInAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct)
    {
        var row = (await w.QueryAsync(RowsSql + " and m.id = $2", ReadRow, ct, userId, id)).FirstOrDefault();
        if (row is null) return null;
        var spellings = await w.QueryAsync("select spelling_norm from merchant_spellings where user_id = $1 and merchant_id = $2 order by created_at, spelling_norm", r => r.GetString(0), ct, userId, id);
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
            await AddSpellingAsync(new ConnDb(conn, tx), userId, id.Value, norm, now, ct);
        }
        await conn.ExecAsync(tx, "update bookings set merchant_id = $3, merchant_source = 'import' where user_id = $1 and id = $2 and (merchant_id is distinct from $3 or merchant_source is distinct from 'import')", ct, userId, bookingId, id);
        return new(id, bank, transfer);
    }

    /// <summary>
    /// Those of the bookings whose name on a page is only a code (or empty) and whose merchant nobody chose: the merchant is the spellings' or none (<c>merchant_source</c> null or 'rule'), and the merchant's name,
    /// or without one the cleaned bank text, is a reference (<see cref="CounterpartyName.IsCode"/>). The import names such a booking after the file's real name (ARCHITECTURE 5.1). One statement for all of them.
    /// </summary>
    internal async Task<HashSet<Guid>> ShowingCodeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid[] bookingIds, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        if (bookingIds.Length == 0) return found;
        await using var find = conn.Cmd(tx, "select b.id, b.counterparty, m.name from bookings b left join merchants m on m.user_id = b.user_id and m.id = b.merchant_id where b.user_id = $1 and b.id = any($2) and coalesce(b.merchant_source, 'rule') = 'rule'", userId, bookingIds);
        await using var r = await find.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (CounterpartyName.IsCode(CounterpartyName.Shown(r.IsDBNull(2) ? null : r.GetString(2), r.GetString(1)))) found.Add(r.GetGuid(0));
        return found;
    }

    /// <summary>Adds a bank text to the merchant (also what "Dazunehmen" does).</summary>
    public Task<Result<MerchantDetail>> AddSpellingAsync(IWriteDb w, Guid userId, Guid id, string text, CancellationToken ct = default) =>
        WriteAsync(w, userId, id, async now =>
        {
            var spelling = MerchantIndex.Spelling(text);
            if (spelling.Length == 0) return Invalid("spelling");
            if (await CountAsync(w, "select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2", ct, userId, id) >= MaxSpellings) return Invalid("spelling");
            if ((await w.QueryAsync("select 1 from merchants where user_id = $1 and id = $2 for update", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
            return await AddSpellingAsync(w, userId, id, spelling, now, ct);
        }, ct);

    /// <summary>The same in a transaction of its own, for the import after its own transaction (see <see cref="NameBookingAsync"/>): a refusal rolls it back.</summary>
    public async Task<Result<MerchantDetail>> AddSpellingAsync(Guid userId, Guid id, string text, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<Result<MerchantDetail>>(async (conn, tx) =>
            {
                var done = await AddSpellingAsync(new ConnDb(conn, tx), userId, id, text, ct);
                return done.Ok ? done : throw new Refused(done.Error!);
            }, ct);
        }
        catch (Refused refused) { return refused.Error; }
    }

    private sealed class Refused(Error error) : Exception(error.Message)
    {
        public Error Error { get; } = error;
    }

    /// <summary>Removes a spelling; the last one stays (a merchant that nothing can match is no merchant). The bookings of the merchant are decided again.</summary>
    public Task<Result<MerchantDetail>> RemoveSpellingAsync(IWriteDb w, Guid userId, Guid id, string text, CancellationToken ct = default) =>
        WriteAsync(w, userId, id, async _ =>
        {
            if ((await w.QueryAsync("select 1 from merchants where user_id = $1 and id = $2 for update", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
            if (await CountAsync(w, "select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2", ct, userId, id) <= 1) return Error.Conflict("merchant.last_spelling", "A merchant needs at least one spelling.");
            if (await w.ExecAsync("delete from merchant_spellings where user_id = $1 and merchant_id = $2 and spelling_norm = $3", ct, userId, id, MerchantIndex.Spelling(text)) == 0) return Error.NotFound();
            return null;
        }, ct);

    /// <summary>The person's answer to a proposal: accept adds the spelling, otherwise it is remembered as "no" and not proposed again.</summary>
    public Task<Result<MerchantDetail>> AnswerProposalAsync(IWriteDb w, Guid userId, Guid id, string spelling, bool accept, CancellationToken ct = default) =>
        accept ? AddSpellingAsync(w, userId, id, spelling, ct) : WriteAsync(w, userId, id, async _ =>
        {
            var norm = MerchantIndex.Spelling(spelling);
            if (norm.Length == 0) return Invalid("spelling");
            await w.ExecAsync("insert into merchant_dismissals (user_id, merchant_id, spelling_norm) values ($1, $2, $3) on conflict do nothing", ct, userId, id, norm);
            return null;
        }, ct);

    /// <summary>One group to put together: the merchant there is, or the name of the one to make, and the spellings it gets for <see cref="Texts"/> texts of the bank.</summary>
    public sealed record Gather(Guid? Merchant, string Name, IReadOnlyList<string> Spellings, int Texts);

    /// <summary>
    /// Puts groups of bank texts together (ARCHITECTURE 13.14): each gets its merchant (the one named, the one of that name, else a new one) and the merchant gets the texts as spellings; then all bookings concerned are decided again once.
    /// What each step made is kept under <paramref name="batch"/>, for the way back. An error leaves half of it written: the caller rolls its transaction back.
    /// </summary>
    public async Task<Error?> GatherAsync(IWriteDb w, Guid userId, IReadOnlyList<Gather> groups, Guid batch, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        await AccountLock.TakeAllAsync(w, userId, ct);
        var now = time.GetUtcNow();
        await w.ExecAsync("delete from tidy_name_steps where user_id = $1 and created_at < $2", ct, userId, now.AddDays(-Finance.Services.TidyWork.KeepDays));
        var concerned = new List<Guid>();
        foreach (var group in groups)
        {
            var norm = MerchantIndex.Spelling(group.Name);
            if (norm.Length == 0) return Invalid("name");
            var at = await w.QueryAsync("select id, name from merchants where user_id = $1 and (id = $2 or $2 is null and name_norm = $3) for update", r => (Id: r.GetGuid(0), Name: r.GetString(1)), ct, userId, group.Merchant, norm);
            if (at.Count == 0 && group.Merchant is not null) return Error.NotFound();
            var made = at.Count == 0;
            var (id, name) = made ? (Ids.New(), group.Name.Trim()) : at[0];
            if (made)
            {
                if (await CountAsync(w, "select count(*) from merchants where user_id = $1", ct, userId) >= MaxMerchants) return Error.Conflict("merchant.too_many", "There are too many merchants.");
                await w.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, $3, $4, $5, $5)", ct, id, userId, name, norm, now);
            }
            var has = (await w.QueryAsync("select spelling_norm from merchant_spellings where user_id = $1 and merchant_id = $2", r => r.GetString(0), ct, userId, id)).ToHashSet(StringComparer.Ordinal);
            var added = group.Spellings.Select(MerchantIndex.Spelling).Where(s => s.Length > 0 && !has.Contains(s)).Distinct().ToArray();
            if (has.Count + added.Length > MaxSpellings) return Invalid("spellings");
            foreach (var text in added)
                if (await AddSpellingAsync(w, userId, id, text, now, ct) is { } taken) return taken;
            await w.ExecAsync("insert into tidy_name_steps (id, user_id, batch_id, created_at, name, merchant_id, made, spellings, texts) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)", ct, Ids.New(), userId, batch, now, name, id, made, added, group.Texts);
            concerned.Add(id);
        }
        await RecomputeAsync(w, userId, [.. concerned], ct);
        return null;
    }

    /// <summary>
    /// Takes the groups of one press apart again: a merchant the step made goes, one that was there loses the spellings the step gave it. A made merchant the person has used since (a rule, a budget, a picture, another spelling, a change)
    /// stays as it is, and so does one that was merged or deleted since; when that is so for all of them the answer is <c>merchant.used_since</c>.
    /// </summary>
    public async Task<Result<int>> UngatherAsync(IWriteDb w, Guid userId, Guid batch, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        await AccountLock.TakeAllAsync(w, userId, ct);
        var steps = await w.QueryAsync("select id, merchant_id, made, spellings from tidy_name_steps where user_id = $1 and batch_id = $2 and undone_at is null for update",
            r => (Id: r.GetGuid(0), Merchant: r.GetGuid(1), Made: r.GetBoolean(2), Spellings: r.GetFieldValue<string[]>(3)), ct, userId, batch);
        if (steps.Count == 0) return Error.NotFound();
        var used = (await w.QueryAsync(
            """
            select t.merchant_id from tidy_name_steps t where t.user_id = $1 and t.batch_id = $2 and not exists (select 1 from merchants m where m.user_id = $1 and m.id = t.merchant_id)
            union
            select m.id from merchants m join tidy_name_steps t on t.user_id = $1 and t.merchant_id = m.id and t.batch_id = $2 and t.made
            where m.user_id = $1 and (m.updated_at <> m.created_at
              or exists (select 1 from merchant_spellings s where s.user_id = $1 and s.merchant_id = m.id
                and not exists (select 1 from tidy_name_steps o where o.user_id = $1 and o.batch_id = $2 and o.merchant_id = m.id and s.spelling_norm = any(o.spellings)))
              or exists (select 1 from category_rules r where r.user_id = $1 and r.merchant_id = m.id) or exists (select 1 from budget_merchants g where g.user_id = $1 and g.merchant_id = m.id)
              or exists (select 1 from tax_mappings x where x.user_id = $1 and x.merchant_id = m.id) or exists (select 1 from merchant_pictures p where p.user_id = $1 and p.merchant_id = m.id)
              or exists (select 1 from bookings b where b.user_id = $1 and b.merchant_id = m.id and b.merchant_source in ('import', 'manual')))
            """, r => r.GetGuid(0), ct, userId, batch)).ToHashSet();
        var back = steps.Where(s => !used.Contains(s.Merchant)).ToList();
        if (back.Count == 0) return Error.Conflict("merchant.used_since", "The merchant has been used since.");
        var concerned = back.Select(s => s.Merchant).Distinct().ToArray();
        // the bookings are read before the spellings go, decided again after it, and only then the merchants that were made go
        var bookings = await w.QueryAsync("select id from bookings where user_id = $1 and merchant_id = any($2)", r => r.GetGuid(0), ct, userId, concerned);
        foreach (var step in back)
            await w.ExecAsync("delete from merchant_spellings where user_id = $1 and merchant_id = $2 and spelling_norm = any($3)", ct, userId, step.Merchant, step.Spellings);
        if (bookings.Count > 0) await assigner.ReassignAsync(w, userId, await assigner.LoadAsync(w, userId, ct), new AssignScope(Ids: [.. bookings]), false, 0, ct);
        await w.ExecAsync("delete from merchants where user_id = $1 and id = any($2)", ct, userId, back.Where(s => s.Made).Select(s => s.Merchant).ToArray());
        await w.ExecAsync("update tidy_name_steps set undone_at = $3 where user_id = $1 and id = any($2)", ct, userId, back.Select(s => s.Id).ToArray(), time.GetUtcNow());
        return back.Count;
    }

    /// <summary>
    /// Deletes a merchant: its spellings and its rules go, its bookings lose the merchant and are decided again without it (they keep their categories only where the app would still choose them).
    /// A merchant that a budget's scope names is refused with <c>merchant.in_use</c>: taking it out of the scope would make the budget count more than the person meant.
    /// </summary>
    public async Task<Result> DeleteAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct = default)
    {
        await AccountLock.TakeAllAsync(w, userId, ct);
        if ((await w.QueryAsync("select 1 from merchants where user_id = $1 and id = $2 for update", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
        var budgets = await CountAsync(w, "select count(*) from budget_merchants where user_id = $1 and merchant_id = $2", ct, userId, id);
        if (budgets > 0) return new Error(ErrorKind.Conflict, "merchant.in_use", "The merchant is in the scope of a budget.", new Dictionary<string, string> { ["budgets"] = budgets.ToString() });
        await w.ExecAsync("delete from merchant_spellings where user_id = $1 and merchant_id = $2", ct, userId, id);
        await w.ExecAsync("delete from category_rules where user_id = $1 and merchant_id = $2", ct, userId, id);
        var context = await assigner.LoadAsync(w, userId, ct);
        await assigner.ReassignAsync(w, userId, context, new AssignScope(MerchantId: id), false, 0, ct);
        await w.ExecAsync("delete from merchants where user_id = $1 and id = $2", ct, userId, id);
        return Result.Success;
    }

    /// <summary>
    /// Everything of <paramref name="source"/> goes to <paramref name="target"/>: its spellings, its rules (a learned rule the target has already for the same
    /// direction is the target's), its picture if the target has none; its bookings are decided again; then the source is deleted.
    /// </summary>
    public async Task<Result> MergeAsync(IWriteDb w, Guid userId, Guid source, Guid target, CancellationToken ct = default)
    {
        if (source == target) return Error.Invalid("merchant.merge_self", "A merchant cannot be merged into itself.");
        // the person's lock: a picture upload for the target must not meet the move of the source's picture
        await PersonLock.TakeAsync(w, userId, ct);
        await AccountLock.TakeAllAsync(w, userId, ct);
        if (await CountAsync(w, "select count(*) from merchants where user_id = $1 and id = any($2)", ct, userId, new[] { source, target }) != 2) return Error.NotFound();
        var counts = new Dictionary<string, string>
        {
            ["spellings"] = (await w.ExecAsync("update merchant_spellings set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target)).ToString(),
        };
        await w.ExecAsync(
            "delete from category_rules s where s.user_id = $1 and s.merchant_id = $2 and s.origin = 'learned' and exists (select 1 from category_rules t where t.user_id = $1 and t.merchant_id = $3 and t.origin = 'learned' and t.direction = s.direction)",
            ct, userId, source, target);
        counts["rules"] = (await w.ExecAsync("update category_rules set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target)).ToString();
        // a budget that counted the source counts the target now (a budget that names both keeps the one row)
        counts["budgets"] = (await w.ExecAsync("insert into budget_merchants (user_id, budget_id, merchant_id) select user_id, budget_id, $3 from budget_merchants where user_id = $1 and merchant_id = $2 on conflict do nothing", ct, userId, source, target)).ToString();
        await w.ExecAsync("delete from budget_merchants where user_id = $1 and merchant_id = $2", ct, userId, source);
        // what the tax sorter learned about the source goes to the target; where the target has learned something of its own, that stays (ARCHITECTURE 20.2)
        await w.ExecAsync("delete from tax_mappings where user_id = $1 and merchant_id = $2 and exists (select 1 from tax_mappings t where t.user_id = $1 and t.merchant_id = $3)", ct, userId, source, target);
        await w.ExecAsync("update tax_mappings set merchant_id = $3 where user_id = $1 and merchant_id = $2", ct, userId, source, target);
        await w.ExecAsync("update merchant_pictures set merchant_id = $3 where user_id = $1 and merchant_id = $2 and not exists (select 1 from merchant_pictures where user_id = $1 and merchant_id = $3)", ct, userId, source, target);
        var context = await assigner.LoadAsync(w, userId, ct);
        await assigner.ReassignAsync(w, userId, context, new AssignScope(MerchantId: source), false, 0, ct);
        // the target has the source's rules now: its own bookings are decided again too (ORDNEN-9)
        await assigner.ReassignAsync(w, userId, context, new AssignScope(MerchantId: target), false, 0, ct);
        await w.ExecAsync("delete from merchants where user_id = $1 and id = $2", ct, userId, source);
        await audit.AddAsync(w, userId, "merchant.merged", source, counts, ct);
        return Result.Success;
    }
}
