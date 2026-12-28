using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Base.Web;
using Finance.Accounts;
using Finance.Categories;
using Finance.Jobs;
using Finance.Logic;
using Finance.Transfers;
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
public sealed record TidyGroup(string Key, string Name, bool In, int Count, decimal? Sum, string Currency, DateOnly? Last, Guid? Suggested)
{
    /// <summary>What is proposed is no category: money between the person's own accounts.</summary>
    public bool Moves => Suggested == TidyTarget.Transfer;

    /// <summary>Whether the proposal is the AI's.</summary>
    public bool ByAi { get; init; }
}

public sealed record TidyBooking(Guid Id, DateOnly? Day, decimal Amount, string Currency, string Purpose, string Counterparty, string Account);

/// <summary>The payee that is open, with its newest bookings (at most <see cref="ReadTidyPage.MostBookings"/>).</summary>
public sealed record TidyOpen(TidyGroup Group, IReadOnlyList<TidyBooking> Bookings);

/// <summary>What one press did and what can be taken back: a step, or all steps of <see cref="Payees"/> payees that were taken together (then without a category when there were several).</summary>
public sealed record TidyStep(Guid Id, string Name, Guid? CategoryId, int Count, bool Learned, int Payees)
{
    /// <summary>The step said "these are transfers"; it gave no category.</summary>
    public bool Transfer { get; init; }
}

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
    public const int MostGroups = 60, MostBookings = 100, MostOffers = 100, OffersOf = 400;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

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
                   from bookings b where {TidyWaits.Sql(what)} group by 1, 2) g
             left join merchants m on m.user_id = $1 and m.id = g.merchant_id
             order by (g.k = coalesce($3::text, '')) desc, g.n desc, g.last desc nulls last, g.k limit $2
             """,
            r => (Key: r.GetString(0), Name: r.GetString(1) is { Length: > 0 } m ? m : r.GetString(2), Count: (int)r.GetInt64(3), Sum: r.GetString(5) == r.GetString(6) ? r.GetDecimal(4) : (decimal?)null, Currency: r.GetString(5),
                Last: r.IsDBNull(7) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(7), Norm: r.GetString(8), All: r.GetInt64(10), Bookings: r.GetInt64(11), Current: r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12)),
            c.UserId, what == TidyWhat.Offers ? OffersOf : MostGroups, c.In.Payee);
        var categories = batch.Add("select id, parent_id, name, color, icon, archived_at is not null from categories where user_id = $1 order by sort, name, id",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId);
        var others = batch.Add($"select count(*) from bookings b where {TidyWaits.Sql(what == TidyWhat.Guessed ? TidyWhat.Open : TidyWhat.Guessed)}", r => r.GetInt64(0), c.UserId);
        var steps = batch.Add(
            """
            select x.id, x.name, x.category, (select count(*) from tidy_step_bookings t join tidy_steps s on s.user_id = $1 and s.id = t.step_id where t.user_id = $1 and coalesce(s.batch_id, s.id) = x.id), x.learned, x.payees, x.transfer
            from (select coalesce(s.batch_id, s.id) as id, min(s.name) as name, case when count(distinct s.category_id) = 1 and bool_and(s.transfer is null) then (array_agg(s.category_id))[1] end as category, bool_or(s.rule_id is not null or s.transfer = 'always') as learned, bool_and(s.transfer is not null) as transfer, count(*) as payees, max(s.created_at) as at
                  from tidy_steps s where s.user_id = $1 and s.undone_at is null group by 1 order by at desc, id desc limit 5) x order by x.at desc, x.id desc
            """, r => new TidyStep(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), (int)r.GetInt64(3), r.GetBoolean(4), (int)r.GetInt64(5)) { Transfer = r.GetBoolean(6) }, c.UserId);
        await batch.RunAsync(c.Ct);

        // the open one was read first so that it is there however many come before it; it stands in the list where it belongs
        var rows = groups.Items.OrderByDescending(g => g.Count).ThenByDescending(g => g.Last ?? DateOnly.MinValue).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var open = rows.Count == 0 || what == TidyWhat.Offers ? null : (rows.FirstOrDefault(g => g.Key == c.In.Payee) is { Key: { } } asked ? asked : rows[0]).Key;
        var active = categories.Items.Where(x => !x.Archived).Select(x => x.Id).ToHashSet();
        var next = c.Sql.Batch();
        var words = rows.Select(g => TidySuggest.Word(g.Norm)).Where(w => w.Length > 0).Distinct().ToArray();
        var seen = next.Add(TidyWaits.SeenSql, TidyWaits.Seen, c.UserId, rows.Select(g => g.Key).ToArray(), words);
        var offers = next.Add("select payee, coalesce(category_id, $3) from tidy_offers where user_id = $1 and payee = any($2) and (category_id is not null or transfer)", r => (Payee: r.GetString(0), Category: r.GetGuid(1)), c.UserId, rows.Select(g => g.Key).ToArray(), TidyTarget.Transfer);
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
             where {TidyWaits.Sql(what)} and {PayeeKey.Sql} = $2 order by b.day desc nulls last, b.id desc limit $3
             """, r => new TidyBooking(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)), c.UserId, open ?? "", MostBookings);
        await next.RunAsync(c.Ct);

        var known = seen.Items.Where(s => active.Contains(s.Category)).ToList();
        var byAi = offers.Items.Where(o => o.Category == TidyTarget.Transfer || active.Contains(o.Category)).ToDictionary(o => o.Payee, o => o.Category, StringComparer.Ordinal);
        // the person's own bookings know best, then the AI, then what the app guessed
        List<TidyGroup> list = [.. rows.Select(g =>
        {
            var own = TidySuggest.For(g.Key, TidySuggest.Word(g.Norm), g.Key[0] == 'i', known);
            var ai = own is null && byAi.TryGetValue(g.Key, out var said) ? said : (Guid?)null;
            return new TidyGroup(g.Key, g.Name, g.Key[0] == 'i', g.Count, g.Sum, g.Currency, g.Last, own ?? ai ?? (g.Current is { } now && active.Contains(now) ? now : null)) { ByAi = ai is not null };
        })];
        var (groupsInAll, bookingsInAll) = rows.Count == 0 ? (0L, 0L) : (rows[0].All, rows[0].Bookings);
        if (what == TidyWhat.Offers)
        {
            list.RemoveAll(g => g.Suggested is null);
            (groupsInAll, bookingsInAll) = (list.Count, list.Sum(g => (long)g.Count));
            list = [.. list.Take(MostOffers)];
        }
        var one = open is null ? null : new TidyOpen(list.First(g => g.Key == open), bookings.Items);
        List<(Guid Id, bool In)> use = [.. often.Items.Where(o => active.Contains(o.Id))];
        var version = (await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(TidyVersion.Key) == "2" ? 2 : 1;
        return new TidyPageView(what, list, groupsInAll, bookingsInAll, one, categories.Items, use, others.Items[0], version) { Steps = steps.Items };
    }
}

/// <summary>One step: the chosen bookings of a payee get a category (<see cref="Ids"/> null: all that wait under <see cref="What"/>). <see cref="Always"/>: a rule is learned from it, which also orders this payee's other bookings that nobody decided.</summary>
public sealed record TidyOrder(string? Payee, Guid[]? Ids, Guid? CategoryId, bool Always, TidyWhat What = TidyWhat.Open)
{
    /// <summary>"Ist eine Umbuchung": the bookings are transfers between the person's own accounts and need no category.</summary>
    public bool Transfer { get; init; }
}

public sealed record TidyDone(Guid Step, int Count, bool Learned);

/// <summary>
/// Orders the chosen bookings of a payee and keeps what they had before, so that the step can be taken back. The bookings are the person's own and belong to the payee named (others are left alone); the category becomes the person's
/// (<c>manual</c>), which nothing automatic changes. The caller holds the lock of the accounts.
/// </summary>
public sealed class TidyWork(Assigner assigner, RuleStore rules, TimeProvider time)
{
    /// <summary>How long a step can be taken back.</summary>
    public const int KeepDays = 90;

    /// <param name="only">The bookings that were chosen; null: all that wait.</param>
    /// <param name="batch">What the steps of one press have in common; null for a single one.</param>
    public async Task<Result<TidyDone>> OrderAsync(SqlTx tx, Guid userId, PayeeKey payee, Guid[]? only, Guid category, bool always, TidyWhat what, Guid? batch, CancellationToken ct)
    {
        var db = new TxDb(tx);
        if (!await CategoryStore.AllActiveAsync(db, userId, [category], ct)) return Error.NotFound();
        // the whole payee, not only what was chosen: a rule that is learned changes the others too, and the way back needs them all
        var before = await StateAsync(db, userId, payee, ct);
        var ids = (await WaitingAsync(db, userId, payee, only, what, ct)).Where(before.ContainsKey).ToArray();
        if (ids.Length == 0) return Error.NotFound();
        var now = time.GetUtcNow();
        await BookingOrder.BulkAsync(tx, time, userId, ids, "category", category, ct);
        Guid? rule = null, ruleBefore = null;
        if (always && payee.Booking is null)
        {
            ruleBefore = (await db.QueryAsync(RuleSql, r => r.GetGuid(0), ct, userId, payee.Merchant, payee.Norm, payee.In ? "in" : "out")).Select(x => (Guid?)x).FirstOrDefault();
            rule = await rules.LearnAsync(db, userId, payee.Merchant, payee.Norm ?? "", payee.In ? 1 : -1, category, ct);
            var context = await assigner.LoadAsync(db, userId, ct);
            await assigner.ReassignAsync(db, userId, context, new AssignScope(MerchantId: payee.Merchant, CounterpartyNorm: payee.Norm, Income: payee.In), false, 0, ct);
        }
        var after = await StateAsync(db, userId, payee, ct);
        var changed = before.Where(b => after.TryGetValue(b.Key, out var a) && a != b.Value).Select(b => (Id: b.Key, Before: b.Value, After: after[b.Key])).ToArray();
        var step = Ids.New();
        await tx.ExecAsync("delete from tidy_steps where user_id = $1 and created_at < $2", ct, userId, now.AddDays(-KeepDays));
        await tx.ExecAsync(
            $"""
             insert into tidy_steps (id, user_id, created_at, name, category_id, rule_id, rule_before, batch_id)
             select $1, $2, $3, coalesce((select m.name from merchants m where m.user_id = $2 and m.id = $4), (select coalesce(nullif(b.counterparty, ''), b.purpose) from bookings b where b.user_id = $2 and b.id = $5), ''), $6, $7, $8, $9
             """, ct, step, userId, now, payee.Merchant, ids[0], category, rule, ruleBefore, batch);
        await tx.ExecAsync(
            """
            insert into tidy_step_bookings (step_id, user_id, booking_id, before_id, before_source, after_id, after_source)
            select $1, $2, t.id, t.b, t.bs, t.a, t.s from unnest($3::uuid[], $4::uuid[], $5::text[], $6::uuid[], $7::text[]) as t(id, b, bs, a, s)
            """, ct, step, userId, changed.Select(x => x.Id).ToArray(), changed.Select(x => x.Before.Category).ToArray(), changed.Select(x => x.Before.Source).ToArray(),
            changed.Select(x => x.After.Category).ToArray(), changed.Select(x => x.After.Source).ToArray());
        return new TidyDone(step, changed.Length, rule is not null);
    }

    /// <summary>Only what still waits: a second press, or a page left open, does nothing over what was decided since.</summary>
    private static async Task<List<Guid>> WaitingAsync(TxDb db, Guid userId, PayeeKey payee, Guid[]? only, TidyWhat what, CancellationToken ct) => await db.QueryAsync(
        $"select b.id from bookings b where {TidyWaits.Sql(what)} and {PayeeKey.Sql} = $2 and ($3::uuid[] is null or b.id = any($3)) order by b.day desc nulls last, b.id desc limit $4", r => r.GetGuid(0), ct,
        userId, payee.ToString(), only, BookingCategories.MaxBulk);

    /// <summary>
    /// Says that the chosen bookings are transfers, as "Ist eine Umbuchung" on one booking does (<see cref="TransfersLogic.MarkAsync"/>); <paramref name="always"/>: it is remembered for this payee. Takes the locks itself (the one of
    /// the payments made later comes first), since a mark changes which purchase is paid.
    /// </summary>
    public async Task<Result<TidyDone>> TransferAsync(SqlTx tx, Guid userId, PayeeKey payee, Guid[]? only, bool always, TidyWhat what, Guid? batch, CancellationToken ct)
    {
        var db = new TxDb(tx);
        await PayLaterStore.LockAsync(db, userId, ct);
        await AccountLock.TakeAllAsync(db, userId, ct);
        var ids = (await WaitingAsync(db, userId, payee, only, what, ct)).ToArray();
        if (ids.Length == 0) return Error.NotFound();
        var (now, step) = (time.GetUtcNow(), Ids.New());
        await tx.ExecAsync("delete from tidy_steps where user_id = $1 and created_at < $2", ct, userId, now.AddDays(-KeepDays));
        await tx.ExecAsync(
            """
            insert into tidy_steps (id, user_id, created_at, name, transfer, batch_id)
            select $1, $2, $3, coalesce((select m.name from merchants m where m.user_id = $2 and m.id = $4), (select coalesce(nullif(b.counterparty, ''), b.purpose) from bookings b where b.user_id = $2 and b.id = $5), ''), $6, $7
            """, ct, step, userId, now, payee.Merchant, ids[0], always ? "always" : "once", batch);
        await tx.ExecAsync(
            """
            insert into tidy_step_bookings (step_id, user_id, booking_id, before_id, before_source, after_id, after_source)
            select $1, $2, b.id, b.category_id, b.category_source, b.category_id, b.category_source from bookings b where b.user_id = $2 and b.id = any($3)
            """, ct, step, userId, ids);
        await tx.ExecAsync("update bookings set is_transfer = true, transfer_source = 'manual', updated_at = $3 where user_id = $1 and id = any($2)", ct, userId, ids, now);
        if (always)
            await tx.ExecAsync(
                """
                insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at)
                select gen_random_uuid(), $1, x.account_id, x.counterparty_norm, $3, null, $4 from (select distinct account_id, counterparty_norm from bookings where user_id = $1 and id = any($2) and counterparty_norm <> '') x
                on conflict (user_id, account_id, counterparty_norm, direction) do nothing
                """, ct, userId, ids, payee.In ? "in" : "out", now);
        await PayLaterStore.ApplyAsync(tx, time, userId, ct);
        return new TidyDone(step, ids.Length, always);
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

[NoTool("the step of a page; a tool sets the category of bookings with BulkOrder, and one booking with its rule with SetBookingCategory")]
public sealed class OrderPayee(TidyWork work) : Service<TidyOrder, TidyDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyOrder input)
    {
        var v = new Validator();
        if (PayeeKey.Parse(input.Payee) is null) v.Fail("payee", Validator.Required);
        if (input.Ids is { Length: 0 or > BookingCategories.MaxBulk }) v.Fail("ids", input.Ids.Length == 0 ? Validator.Required : Validator.OutOfRange);
        if (input.CategoryId is null && !input.Transfer) v.Fail("category", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<TidyDone>> Run(Call<TidyOrder> c)
    {
        if (c.In.Transfer) return await work.TransferAsync(c.Tx, c.UserId, PayeeKey.Parse(c.In.Payee)!.Value, c.In.Ids, c.In.Always, c.In.What, null, c.Ct);
        await AccountLock.TakeAllAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        return await work.OrderAsync(c.Tx, c.UserId, PayeeKey.Parse(c.In.Payee)!.Value, c.In.Ids, c.In.CategoryId!.Value, c.In.Always, c.In.What, null, c.Ct);
    }
}

/// <summary>The proposals the person takes: each payee with the category that stood beside it on the page (<see cref="TidyTarget.Transfer"/>: a transfer).</summary>
public sealed record TidyTake(IReadOnlyList<(string Payee, Guid Category)> Items);

public sealed record TidyTaken(int Payees, int Bookings);

/// <summary>Takes proposals: every payee as one step with its rule ("Künftig immer so"), all of them one batch that goes back with one press. A payee that is ordered already, or a category that is gone, is passed over.</summary>
[NoTool("the person takes on the page what was proposed there")]
public sealed class TakeTidyOffers(TidyWork work) : Service<TidyTake, TidyTaken>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyTake input) =>
        input.Items.Count is 0 or > ReadTidyPage.MostOffers || input.Items.Any(i => PayeeKey.Parse(i.Payee) is null) ? Error.Invalid("invalid", "Choose 1 to 100 payees.") : null;

    protected override async ValueTask<Result<TidyTaken>> Run(Call<TidyTake> c)
    {
        if (c.In.Items.Any(i => i.Category == TidyTarget.Transfer)) await PayLaterStore.LockAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        await AccountLock.TakeAllAsync(new TxDb(c.Tx), c.UserId, c.Ct);
        var (batch, payees, bookings) = (Ids.New(), 0, 0);
        foreach (var (payee, category) in c.In.Items.DistinctBy(i => i.Payee))
        {
            var who = PayeeKey.Parse(payee)!.Value;
            var done = category == TidyTarget.Transfer ? await work.TransferAsync(c.Tx, c.UserId, who, null, true, TidyWhat.Open, batch, c.Ct) : await work.OrderAsync(c.Tx, c.UserId, who, null, category, true, TidyWhat.Open, batch, c.Ct);
            if (!done.Ok) { if (done.Error!.Kind == ErrorKind.NotFound) continue; return done.Error; }
            payees++;
            bookings += done.Value.Count;
        }
        return payees == 0 ? Error.NotFound() : new TidyTaken(payees, bookings);
    }
}

/// <summary>Whether the AI may be asked, and the job that asks it. The answer is the job's id, whose progress the page shows.</summary>
// Op.Execute: it starts work beside the request; nothing is written by the request itself
[NoTool("an AI does not ask itself")]
public sealed class StartTidyAi(HubAi hub, TidyAi ai, JobRegistry jobs) : Service<None, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<Guid>> Run(Call<None> c)
    {
        if (!await hub.AvailableAsync(c.UserId, c.Ct)) return AiCodes.OffError();
        var (id, person) = (Ids.New(), c.UserId);
        return jobs.Start(person, id, (progress, ct) => ai.RunAsync(person, progress, ct)) ? id : StartImportUpload.JobBusy;
    }
}

/// <summary>The step to take back, or what the steps of one press have in common.</summary>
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
        await PayLaterStore.LockAsync(db, c.UserId, c.Ct);
        await AccountLock.TakeAllAsync(db, c.UserId, c.Ct);
        var steps = await db.QueryAsync("update tidy_steps set undone_at = $3 where user_id = $1 and coalesce(batch_id, id) = $2 and undone_at is null returning category_id, rule_id, rule_before, id, transfer",
            r => (Category: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Rule: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Before: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Id: r.GetGuid(3), Transfer: r.IsDBNull(4) ? null : r.GetString(4)), c.Ct, c.UserId, id, time.GetUtcNow());
        if (steps.Count == 0) return Error.NotFound();
        // a category that is gone since cannot come back: that booking is left without one
        var changed = await c.Tx.ExecAsync(
            """
            update bookings b set category_id = k.id, category_source = case when k.id is null then null else t.before_source end, updated_at = $3
            from tidy_step_bookings t left join categories k on k.user_id = $1 and k.id = t.before_id
            where t.user_id = $1 and t.step_id = any($2) and b.user_id = $1 and b.id = t.booking_id and b.category_id is not distinct from t.after_id and b.category_source is not distinct from t.after_source
            """, c.Ct, c.UserId, steps.Where(x => x.Transfer is null).Select(x => x.Id).ToArray(), time.GetUtcNow());
        foreach (var step in steps.Where(x => x.Rule is not null))
        {
            var rule = step.Rule!.Value;
            var again = step.Before is { } before && await CategoryStore.AllActiveAsync(db, c.UserId, [before], c.Ct) ? step.Before : null;
            if (again is null) await c.Tx.ExecAsync("delete from category_rules where user_id = $1 and id = $2 and origin = 'learned' and category_id = $3", c.Ct, c.UserId, rule, step.Category);
            else await c.Tx.ExecAsync("update category_rules set category_id = $4, updated_at = $5 where user_id = $1 and id = $2 and origin = 'learned' and category_id = $3", c.Ct, c.UserId, rule, step.Category, again, time.GetUtcNow());
        }
        // a transfer that found its other side since stays one; the rest is what it was, and what was remembered for the payee goes
        foreach (var step in steps.Where(x => x.Transfer is not null))
        {
            if (step.Transfer == "always")
                await c.Tx.ExecAsync(
                    """
                    delete from transfer_rules r using tidy_step_bookings t, bookings b, tidy_steps s
                    where s.user_id = $1 and s.id = $2 and t.user_id = $1 and t.step_id = $2 and b.user_id = $1 and b.id = t.booking_id and r.user_id = $1 and r.target_account_id is null and r.updated_at = s.created_at
                      and r.account_id = b.account_id and r.counterparty_norm = b.counterparty_norm and r.direction = case when b.amount > 0 then 'in' else 'out' end
                    """, c.Ct, c.UserId, step.Id);
            changed += await c.Tx.ExecAsync(
                "update bookings b set is_transfer = false, transfer_source = null, updated_at = $3 from tidy_step_bookings t where t.user_id = $1 and t.step_id = $2 and b.user_id = $1 and b.id = t.booking_id and b.is_transfer and b.transfer_id is null and b.transfer_source = 'manual'",
                c.Ct, c.UserId, step.Id, time.GetUtcNow());
        }
        if (steps.Any(x => x.Transfer is not null)) await PayLaterStore.ApplyAsync(c.Tx, time, c.UserId, c.Ct);
        return new TidyUndone(changed);
    }
}

/// <summary>An account of the person and whether the AI may see its bookings.</summary>
public sealed record TidyAccount(Guid Id, string Name, bool Seen);

/// <summary>Where the AI comes from: nowhere, the hub, an address of its own, or what the server was started with.</summary>
public enum AiSource { None, Hub, Own, Server }

/// <summary>The AI this installation uses, for the person: its source, its address (never the key), the model that was chosen for this app (null: the source decides), and whether the person switched it on.</summary>
public sealed record TidyAiAccess(AiSource Source, string? Host, string? Model, bool On);

public sealed record TidyAiSettings(IReadOnlyList<TidyAccount> Accounts, bool Weekly, TidyAiAccess Access);

/// <summary>Which AI answers, what it may see and whether it looks once a week by itself.</summary>
[NoTool("a page needs it, a model has no use for it")]
public sealed class ReadTidyAiSettings(HubKeyStore keys) : Service<None, TidyAiSettings>
{
    private static readonly string[] Installed = [.. HubKeyStore.ConnectionKeys, HubAi.ModelKey];

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TidyAiSettings>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var accounts = batch.Add("select id, name || case when coalesce(institution, '') in ('', name) then '' else ' · ' || institution end, not ai_hidden from accounts where user_id = $1 order by is_active desc, lower(name), id", r => new TidyAccount(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), c.UserId);
        var installed = batch.Add("select key, value::text from instance_settings where key = any($1)", r => (Key: r.GetString(0), Json: r.GetString(1)), (object)Installed);
        var mine = batch.Add("select key, value::text from user_settings where user_id = $1 and key = any($2)", r => (Key: r.GetString(0), Json: r.GetString(1)), c.UserId, new[] { HubAi.EnabledKey, TidyAiWeekly.Key });
        await batch.RunAsync(c.Ct);
        bool Is(string key) => mine.Items.Any(r => r.Key == key && r.Json == "true");
        return new TidyAiSettings(accounts.Items, Is(TidyAiWeekly.Key), Access(installed.Items.ToDictionary(r => r.Key, r => r.Json, StringComparer.Ordinal), Is(HubAi.EnabledKey)));
    }

    private TidyAiAccess Access(IReadOnlyDictionary<string, string> rows, bool on)
    {
        var ai = keys.AiFrom(rows);
        if (!ai.Complete) return new TidyAiAccess(AiSource.None, null, null, on);
        if (ai.Platform) return new TidyAiAccess(AiSource.Server, ai.Host, ai.Model, on);
        var chosen = rows.TryGetValue(HubAi.ModelKey, out var json) ? JsonSerializer.Deserialize<string>(json) : null;
        return new TidyAiAccess(ai.Own ? AiSource.Own : AiSource.Hub, ai.Host, chosen is null or "default" ? null : chosen, on);
    }
}

/// <summary>The accounts the AI may see (every other account of the person is hidden from it) and the weekly look.</summary>
public sealed record TidyAiChange(Guid[] Seen, bool Weekly);

[NoTool("what an AI may see is the person's to say")]
public sealed class SaveTidyAiSettings(TimeProvider time) : Service<TidyAiChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TidyAiChange> c)
    {
        await c.Tx.ExecAsync("update accounts set ai_hidden = not (id = any($2)), updated_at = $3 where user_id = $1 and ai_hidden = (id = any($2))", c.Ct, c.UserId, c.In.Seen, time.GetUtcNow());
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, to_jsonb($3::boolean)) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, TidyAiWeekly.Key, c.In.Weekly);
        return new None();
    }
}

/// <summary>Whether the AI proposes categories once a week by itself (off until the person turns it on). It only proposes; nothing is ordered without the person.</summary>
public static class TidyAiWeekly
{
    public const string Key = "tidy.ai_weekly";
}
