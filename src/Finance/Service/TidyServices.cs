using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Base.Web;
using Finance.Accounts;
using Finance.Categories;
using Finance.Logic;
using System.Text.Json;

namespace Finance.Services;

/// <summary>Which version of "Aufräumen" the person sees (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class TidyVersion
{
    public const string Key = "tidy.version";
}

public sealed record TidyVersionChoice(int Version);

[NoTool("how a page looks, chosen by an administrator")]
public sealed class ChooseTidyVersion : Service<TidyVersionChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TidyVersionChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, TidyVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
    }
}

/// <summary>What the page asks for: which bookings, and the payee that is open (null: the first one).</summary>
public sealed record TidyQuery(TidyWhat What = TidyWhat.Open, string? Payee = null);

/// <summary>The bookings of one payee that wait for a category. <see cref="Sum"/> is null when they are in several currencies (never added up).</summary>
public sealed record TidyGroup(string Key, string Name, bool In, int Count, decimal? Sum, string Currency, DateOnly? Last, Guid? Suggested);

public sealed record TidyBooking(Guid Id, DateOnly? Day, decimal Amount, string Currency, string Purpose, string Counterparty, string Account);

/// <summary>The payee that is open, with its newest bookings (at most <see cref="ReadTidyPage.MostBookings"/>).</summary>
public sealed record TidyOpen(TidyGroup Group, IReadOnlyList<TidyBooking> Bookings);

/// <summary>A step that can be taken back.</summary>
public sealed record TidyStep(Guid Id, string Name, Guid? CategoryId, int Count, bool Learned);

public sealed record TidyPageView(TidyWhat What, IReadOnlyList<TidyGroup> Groups, long GroupsInAll, long BookingsInAll, TidyOpen? Open, IReadOnlyList<ChoiceCategory> Categories, IReadOnlyList<(Guid Id, bool In)> Often, long Others, int Version)
{
    public IReadOnlyList<TidyStep> Steps { get; init; } = [];
}

/// <summary>
/// "Aufräumen": who was paid, with the bookings that have no category (or one the app guessed), those with the most bookings first, the category to offer for each, and the bookings of the one that is open. Two trips: the groups with
/// the categories, then what depends on them.
/// </summary>
[NoTool("feeds the page; the tools read the bookings without a category and set it")]
public sealed class ReadTidyPage(SettingRules rules) : Service<TidyQuery, TidyPageView>
{
    public const int MostGroups = 60, MostBookings = 100;

    /// <summary>What can have a category of its own: booked, counted, no transfer, no refund, not split.</summary>
    private const string Candidate = "b.user_id = $1 and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.refund_of_id is null and not exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id)";

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    internal static string Waits(TidyWhat what) => Candidate + (what == TidyWhat.Open ? " and b.category_id is null" : " and b.category_source = 'catalog'");

    protected override async ValueTask<Result<TidyPageView>> Run(Call<TidyQuery> c)
    {
        var what = c.In.What;
        var batch = c.Sql.Batch();
        var groups = batch.Add(
            $"""
             select g.k, coalesce(m.name, ''), g.name, g.n, g.total, g.low, g.high, g.last, g.norm, g.merchant_id is null, count(*) over (), (sum(g.n) over ())::bigint, g.current
             from (select {PayeeKey.Sql} as k, b.merchant_id, count(*) as n, sum(b.amount) as total, min(b.currency) as low, max(b.currency) as high, max(b.day) as last,
                     (array_agg(coalesce(nullif(b.counterparty, ''), b.purpose) order by b.day desc nulls last, b.id desc))[1] as name, max(b.counterparty_norm) as norm,
                     mode() within group (order by b.category_id) as current
                   from bookings b where {Waits(what)} group by 1, 2) g
             left join merchants m on m.user_id = $1 and m.id = g.merchant_id
             order by (g.k = coalesce($3::text, '')) desc, g.n desc, g.last desc nulls last, g.k limit $2
             """,
            r => (Key: r.GetString(0), Name: r.GetString(1) is { Length: > 0 } m ? m : r.GetString(2), Count: (int)r.GetInt64(3), Sum: r.GetString(5) == r.GetString(6) ? r.GetDecimal(4) : (decimal?)null, Currency: r.GetString(5),
                Last: r.IsDBNull(7) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(7), Norm: r.GetString(8), All: r.GetInt64(10), Bookings: r.GetInt64(11), Current: r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12)),
            c.UserId, MostGroups, c.In.Payee);
        var categories = batch.Add("select id, parent_id, name, color, icon, archived_at is not null from categories where user_id = $1 order by sort, name, id",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId);
        var others = batch.Add($"select count(*) from bookings b where {Waits(what == TidyWhat.Open ? TidyWhat.Guessed : TidyWhat.Open)}", r => r.GetInt64(0), c.UserId);
        var steps = batch.Add(
            """
            select s.id, s.name, s.category_id, (select count(*) from tidy_step_bookings x where x.user_id = $1 and x.step_id = s.id), s.rule_id is not null
            from tidy_steps s where s.user_id = $1 and s.undone_at is null order by s.created_at desc, s.id desc limit 5
            """, r => new TidyStep(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), (int)r.GetInt64(3), r.GetBoolean(4)), c.UserId);
        await batch.RunAsync(c.Ct);

        // the open one was read first so that it is there however many come before it; it stands in the list where it belongs
        var rows = groups.Items.OrderByDescending(g => g.Count).ThenByDescending(g => g.Last ?? DateOnly.MinValue).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var open = rows.Count == 0 ? null : (rows.FirstOrDefault(g => g.Key == c.In.Payee) is { Key: { } } asked ? asked : rows[0]).Key;
        var active = categories.Items.Where(x => !x.Archived).Select(x => x.Id).ToHashSet();
        var next = c.Sql.Batch();
        var words = rows.Select(g => TidySuggest.Word(g.Norm)).Where(w => w.Length > 0).Distinct().ToArray();
        var seen = next.Add(
            $"""
             select {PayeeKey.Sql}, split_part(b.counterparty_norm, ' ', 1), b.amount > 0, b.category_id, count(*)
             from bookings b where b.user_id = $1 and b.category_id is not null and b.category_source <> 'catalog' and ({PayeeKey.Sql} = any($2) or split_part(b.counterparty_norm, ' ', 1) = any($3)) group by 1, 2, 3, 4
             """, r => new SeenCategory(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetGuid(3), r.GetInt64(4)), c.UserId, rows.Select(g => g.Key).ToArray(), words);
        var often = next.Add(
            """
            select category_id, income from (
              select category_id, amount > 0 as income, count(*) as n, row_number() over (partition by amount > 0 order by count(*) desc, category_id) as place
              from bookings where user_id = $1 and category_id is not null and day > current_date - 400 and not is_transfer group by 1, 2) x
            where place <= 10 order by place, income
            """, r => (Id: r.GetGuid(0), In: r.GetBoolean(1)), c.UserId);
        var bookings = next.Add(
            $"""
             select b.id, b.day, b.amount, b.currency, b.purpose, b.counterparty, a.name from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id
             where {Waits(what)} and {PayeeKey.Sql} = $2 order by b.day desc nulls last, b.id desc limit $3
             """, r => new TidyBooking(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)), c.UserId, open ?? "", MostBookings);
        await next.RunAsync(c.Ct);

        var known = seen.Items.Where(s => active.Contains(s.Category)).ToList();
        List<TidyGroup> list = [.. rows.Select(g => new TidyGroup(g.Key, g.Name, g.Key[0] == 'i', g.Count, g.Sum, g.Currency, g.Last,
            TidySuggest.For(g.Key, TidySuggest.Word(g.Norm), g.Key[0] == 'i', known) ?? (g.Current is { } now && active.Contains(now) ? now : null)))];
        var one = open is null ? null : new TidyOpen(list.First(g => g.Key == open), bookings.Items);
        List<(Guid Id, bool In)> use = [.. often.Items.Where(o => active.Contains(o.Id))];
        var version = (await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(TidyVersion.Key) == "2" ? 2 : 1;
        return new TidyPageView(what, list, rows.Count == 0 ? 0 : rows[0].All, rows.Count == 0 ? 0 : rows[0].Bookings, one, categories.Items, use, others.Items[0], version) { Steps = steps.Items };
    }
}

/// <summary>One step: the chosen bookings of a payee get a category (<see cref="Ids"/> null: all that wait under <see cref="What"/>). <see cref="Always"/>: a rule is learned from it, which also orders this payee's other bookings that nobody decided.</summary>
public sealed record TidyOrder(string? Payee, Guid[]? Ids, Guid? CategoryId, bool Always, TidyWhat What = TidyWhat.Open);

public sealed record TidyDone(Guid Step, int Count, bool Learned);

/// <summary>
/// Orders the chosen bookings of a payee and keeps what they had before, so that the step can be taken back. The bookings are the person's own and belong to the payee named (others are left alone); the category becomes the person's
/// (<c>manual</c>), which nothing automatic changes. All in one transaction under the lock of the accounts.
/// </summary>
[NoTool("the step of a page; a tool sets the category of bookings with BulkOrder, and one booking with its rule with SetBookingCategory")]
public sealed class OrderPayee(Assigner assigner, RuleStore rules, TimeProvider time) : Service<TidyOrder, TidyDone>
{
    /// <summary>How long a step can be taken back.</summary>
    public const int KeepDays = 90;

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyOrder input)
    {
        var v = new Validator();
        if (PayeeKey.Parse(input.Payee) is null) v.Fail("payee", Validator.Required);
        if (input.Ids is { Length: 0 or > BookingCategories.MaxBulk }) v.Fail("ids", input.Ids.Length == 0 ? Validator.Required : Validator.OutOfRange);
        if (input.CategoryId is null) v.Fail("category", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<TidyDone>> Run(Call<TidyOrder> c)
    {
        var db = new TxDb(c.Tx);
        var payee = PayeeKey.Parse(c.In.Payee)!.Value;
        var category = c.In.CategoryId!.Value;
        if (!await CategoryStore.AllActiveAsync(db, c.UserId, [category], c.Ct)) return Error.NotFound();
        await AccountLock.TakeAllAsync(db, c.UserId, c.Ct);
        // the whole payee, not only what was chosen: a rule that is learned changes the others too, and the way back needs them all
        var before = await StateAsync(db, c.UserId, payee, c.Ct);
        // only what still waits: a second press, or a page left open, does nothing over what was decided since
        var waiting = await db.QueryAsync($"select b.id from bookings b where {ReadTidyPage.Waits(c.In.What)} and {PayeeKey.Sql} = $2 and ($3::uuid[] is null or b.id = any($3)) order by b.day desc nulls last, b.id desc limit $4", r => r.GetGuid(0), c.Ct,
            c.UserId, payee.ToString(), c.In.Ids, BookingCategories.MaxBulk);
        var ids = waiting.Where(before.ContainsKey).ToArray();
        if (ids.Length == 0) return Error.NotFound();
        var now = time.GetUtcNow();
        await BookingOrder.BulkAsync(c.Tx, time, c.UserId, ids, "category", category, c.Ct);
        Guid? rule = null, ruleBefore = null;
        if (c.In.Always && payee.Booking is null)
        {
            ruleBefore = (await db.QueryAsync(RuleSql, r => r.GetGuid(0), c.Ct, c.UserId, payee.Merchant, payee.Norm, payee.In ? "in" : "out")).Select(x => (Guid?)x).FirstOrDefault();
            rule = await rules.LearnAsync(db, c.UserId, payee.Merchant, payee.Norm ?? "", payee.In ? 1 : -1, category, c.Ct);
            var context = await assigner.LoadAsync(db, c.UserId, c.Ct);
            await assigner.ReassignAsync(db, c.UserId, context, new AssignScope(MerchantId: payee.Merchant, CounterpartyNorm: payee.Norm, Income: payee.In), false, 0, c.Ct);
        }
        var after = await StateAsync(db, c.UserId, payee, c.Ct);
        var changed = before.Where(b => after.TryGetValue(b.Key, out var a) && a != b.Value).Select(b => (Id: b.Key, Before: b.Value, After: after[b.Key])).ToArray();
        var step = Ids.New();
        await c.Tx.ExecAsync("delete from tidy_steps where user_id = $1 and created_at < $2", c.Ct, c.UserId, now.AddDays(-KeepDays));
        await c.Tx.ExecAsync(
            $"""
             insert into tidy_steps (id, user_id, created_at, name, category_id, rule_id, rule_before)
             select $1, $2, $3, coalesce((select m.name from merchants m where m.user_id = $2 and m.id = $4), (select coalesce(nullif(b.counterparty, ''), b.purpose) from bookings b where b.user_id = $2 and b.id = $5), ''), $6, $7, $8
             """, c.Ct, step, c.UserId, now, payee.Merchant, ids[0], category, rule, ruleBefore);
        await c.Tx.ExecAsync(
            """
            insert into tidy_step_bookings (step_id, user_id, booking_id, before_id, before_source, after_id, after_source)
            select $1, $2, t.id, t.b, t.bs, t.a, t.s from unnest($3::uuid[], $4::uuid[], $5::text[], $6::uuid[], $7::text[]) as t(id, b, bs, a, s)
            """, c.Ct, step, c.UserId, changed.Select(x => x.Id).ToArray(), changed.Select(x => x.Before.Category).ToArray(), changed.Select(x => x.Before.Source).ToArray(),
            changed.Select(x => x.After.Category).ToArray(), changed.Select(x => x.After.Source).ToArray());
        return new TidyDone(step, changed.Length, rule is not null);
    }

    private const string RuleSql =
        """
        select category_id from category_rules where user_id = $1 and origin = 'learned' and direction = $4 and category_id is not null
          and (($2::uuid is not null and match_field = 'merchant' and merchant_id = $2) or ($2::uuid is null and match_field = 'counterparty_norm' and pattern = $3))
        """;

    private static async Task<Dictionary<Guid, (Guid? Category, string? Source)>> StateAsync(TxDb db, Guid userId, PayeeKey payee, CancellationToken ct) =>
        (await db.QueryAsync(
            """
            select b.id, b.category_id, b.category_source from bookings b
            where b.user_id = $1 and (b.amount > 0) = $5 and (($2::uuid is not null and b.merchant_id = $2) or ($3::text is not null and b.merchant_id is null and b.counterparty_norm = $3) or ($4::uuid is not null and b.id = $4))
            """,
            r => (Id: r.GetGuid(0), Category: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Source: r.IsDBNull(2) ? null : r.GetString(2)), ct, userId, payee.Merchant, payee.Norm, payee.Booking, payee.In))
        .ToDictionary(x => x.Id, x => (x.Category, x.Source));
}

public sealed record TidyUndo(Guid? Id);

public sealed record TidyUndone(int Count);

/// <summary>Takes a step back: the bookings that are still as it left them get what they had before, and the rule it taught goes (or says again what it said before). What was changed since stays.</summary>
[NoTool("the person takes back their own step on the page")]
public sealed class UndoTidyStep(TimeProvider time) : Service<TidyUndo, TidyUndone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyUndo input) => input.Id is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<TidyUndone>> Run(Call<TidyUndo> c)
    {
        var db = new TxDb(c.Tx);
        var id = c.In.Id!.Value;
        await AccountLock.TakeAllAsync(db, c.UserId, c.Ct);
        var step = await db.QueryAsync("update tidy_steps set undone_at = $3 where user_id = $1 and id = $2 and undone_at is null returning category_id, rule_id, rule_before",
            r => (Category: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Rule: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Before: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), c.Ct, c.UserId, id, time.GetUtcNow());
        if (step.Count == 0) return Error.NotFound();
        // a category that is gone since cannot come back: that booking is left without one
        var changed = await c.Tx.ExecAsync(
            """
            update bookings b set category_id = k.id, category_source = case when k.id is null then null else t.before_source end, updated_at = $3
            from tidy_step_bookings t left join categories k on k.user_id = $1 and k.id = t.before_id
            where t.user_id = $1 and t.step_id = $2 and b.user_id = $1 and b.id = t.booking_id and b.category_id is not distinct from t.after_id and b.category_source is not distinct from t.after_source
            """, c.Ct, c.UserId, id, time.GetUtcNow());
        if (step[0].Rule is { } rule)
        {
            var again = step[0].Before is { } before && await CategoryStore.AllActiveAsync(db, c.UserId, [before], c.Ct) ? step[0].Before : null;
            if (again is null) await c.Tx.ExecAsync("delete from category_rules where user_id = $1 and id = $2 and origin = 'learned' and category_id = $3", c.Ct, c.UserId, rule, step[0].Category);
            else await c.Tx.ExecAsync("update category_rules set category_id = $4, updated_at = $5 where user_id = $1 and id = $2 and origin = 'learned' and category_id = $3", c.Ct, c.UserId, rule, step[0].Category, again, time.GetUtcNow());
        }
        return new TidyUndone(changed);
    }
}
