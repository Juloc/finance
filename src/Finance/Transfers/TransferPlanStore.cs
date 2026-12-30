using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Contracts;
using Finance.Logic;
using Npgsql;

namespace Finance.Transfers;

/// <summary>The planned transfers of a person (ARCHITECTURE 14.17). Every statement names the person (DATA-03); every write takes the person's lock first. Nothing here changes a booking or an account.</summary>
public static class TransferPlanStore
{
    private const string PlansSql =
        """
        select id, name, from_account_id, currency, kind, income_contract_id, delay_days, day_of_month, weekday, once_on, starts_on, ends_on, keep_amount, is_active, created_at, keep_contracts
        from transfer_plans where user_id = $1 and deleted_at is null order by created_at, id
        """;

    private const string PartsSql = "select plan_id, sort, to_account_id, kind, amount, percent from transfer_plan_parts where user_id = $1 order by plan_id, sort";

    private const string DoneSql =
        """
        select b.id, b.account_id, o.account_id, b.day, -b.amount, b.currency
        from bookings b join bookings o on o.user_id = b.user_id and o.transfer_id = b.transfer_id and o.account_id <> b.account_id
        where b.user_id = $1 and b.transfer_id is not null and b.status = 'booked' and b.ended_at is null and b.amount < 0 and b.day >= $2
          and exists (select 1 from transfer_plans p where p.user_id = $1 and p.deleted_at is null and p.from_account_id = b.account_id)
        """;

    // what leaves an account of a plan and is still pending at the bank; a payment of a contract is never a planned transfer
    private const string PendingSql =
        """
        select b.id, b.account_id, coalesce(b.day, $2), -b.amount, b.currency from bookings b
        where b.user_id = $1 and b.status = 'pending' and b.ended_at is null and not b.is_ignored and b.amount < 0 and b.contract_id is null
          and exists (select 1 from transfer_plans p where p.user_id = $1 and p.deleted_at is null and p.from_account_id = b.account_id)
        """;

    // whether the category of a row is the salary one or a part of it; k is the row's category, u the one above
    private const string IsSalary = "coalesce(k.key = 'income.salary' or u.key = 'income.salary', false)";

    private const string BookedSql =
        $"""
        select b.account_id, b.day, b.amount, b.contract_id, {IsSalary}
        from bookings b left join categories k on k.user_id = b.user_id and k.id = b.category_id left join categories u on u.user_id = b.user_id and u.id = k.parent_id
        where b.user_id = $1 and b.status = 'booked' and b.ended_at is null and b.amount > 0 and not b.is_transfer and b.transfer_id is null and not b.is_ignored and b.day >= $2
          and (b.account_id = $3 or exists (select 1 from transfer_plans p where p.user_id = $1 and p.deleted_at is null and (p.kind = 'after_income' or p.keep_contracts) and p.from_account_id = b.account_id))
        """;

    // the payments of contracts and planned payments that left an account of a plan that keeps them (or the one of a plan that is not stored yet); a pending one is paid as far as the person is concerned. The conditions are those of the
    // expected rows (running, or ended since; a fixed cost; on this account), so a payment does not change the sum on the day it is booked. One into an own account is here too: what is left out is decided with the plan
    private static readonly string PaidSql =
        $"""
        select b.account_id, coalesce(b.day, $4), -b.amount, b.currency, coalesce(c.id, o.id), coalesce(c.name, o.name)
        from bookings b
        left join contracts c on c.user_id = b.user_id and c.id = b.contract_id and c.direction = 'expense' and c.counts_as_fixed_cost and (c.is_active or c.ends_on is not null) and c.account_id = b.account_id and {ContractStore.Paid("b")}
        left join planned_payments o on o.user_id = b.user_id and o.booking_id = b.id and o.direction = 'expense' and o.account_id = b.account_id
        where b.user_id = $1 and b.status in ('booked', 'pending') and b.ended_at is null and not b.is_ignored and b.amount < 0 and coalesce(b.day, $4) >= $2
          and (c.id is not null or o.id is not null)
          and (b.account_id = $3 or exists (select 1 from transfer_plans p where p.user_id = $1 and p.deleted_at is null and p.keep_contracts and p.from_account_id = b.account_id))
        """;

    // where the newest transfer of a contract went: the other side of it; a payment marked as a transfer with no other side says nothing
    private const string MovingSql =
        """
        select c.id, o.account_id
        from contracts c
        cross join lateral (select b.id, b.transfer_id from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.ended_at is null and b.transfer_id is not null order by b.day desc nulls last, b.id desc limit 1) n
        join bookings o on o.user_id = c.user_id and o.transfer_id = n.transfer_id and o.id <> n.id
        where c.user_id = $1 and c.direction = 'expense'
        """;

    private const string SourcesSql =
        $"""
        select c.id, c.account_id, {IsSalary}, c.amount, c.cycle, c."interval"
        from contracts c left join categories k on k.user_id = c.user_id and k.id = c.category_id left join categories u on u.user_id = c.user_id and u.id = k.parent_id
        where c.user_id = $1 and c.direction = 'income' and c.is_active
        """;

    private const string AnswersSql = "select key, answer from hint_answers where user_id = $1 and key like 'transfer%'";

    private static Guid? Ref(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);

    /// <summary>The statements of a batch of the caller's; call the answer after the batch ran. <paramref name="alsoFrom"/>: an account whose salaries are read too, for a plan that is not stored yet.</summary>
    public static Func<TransferData> Add(SqlBatch batch, Guid userId, DateOnly today, TimeZoneInfo zone, Guid? alsoFrom = null)
    {
        var plans = batch.Add(PlansSql, r => new TransferPlan(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetString(4), Ref(r, 5), r.GetInt32(6), r.IsDBNull(7) ? null : r.GetInt32(7), r.IsDBNull(8) ? null : r.GetInt32(8),
            Day(r, 9), r.GetFieldValue<DateOnly>(10), Day(r, 11), r.GetDecimal(12), r.GetBoolean(13), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.Time(14), zone).DateTime), [], r.GetBoolean(15)), userId);
        var parts = batch.Add(PartsSql, r => (Plan: r.GetGuid(0), Part: new TransferPart(r.GetInt32(1), r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetDecimal(5))), userId);
        var done = batch.Add(DoneSql, r => new TransferDone(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.GetString(5)), userId, today.AddDays(-TransferOutlook.ReadBack));
        var booked = batch.Add(BookedSql, r => new SalaryBooked(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), Ref(r, 3), r.GetBoolean(4)), userId, today.AddDays(-TransferOutlook.ReadBack), alsoFrom);
        var sources = batch.Add(SourcesSql, r => new SalarySource(r.GetGuid(0), Ref(r, 1), r.GetBoolean(2), ContractCycle.PerMonth(r.GetDecimal(3), r.GetString(4), r.GetInt32(5))), userId);
        var pending = batch.Add(PendingSql, r => new TransferPending(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4)), userId, today);
        var paid = batch.Add(PaidSql, r => new TransferPaid(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetGuid(4), r.GetString(5)), userId, today.AddDays(-TransferOutlook.ReadBack), alsoFrom, today);
        var moving = batch.Add(MovingSql, r => (Contract: r.GetGuid(0), To: r.GetGuid(1)), userId);
        var answers = batch.Add(AnswersSql, r => (Key: r.GetString(0), Answer: r.GetString(1)), userId);
        return () =>
        {
            var of = parts.Items.ToLookup(x => x.Plan, x => x.Part);
            return new([.. plans.Items.Select(p => p with { Parts = [.. of[p.Id]] })], done.Items, booked.Items, sources.Items, answers.Items.ToDictionary(x => x.Key, x => x.Answer, StringComparer.Ordinal), pending.Items, paid.Items, moving.Items.GroupBy(x => x.Contract).ToDictionary(g => g.Key, g => g.First().To));
        };
    }

    // ---- writing

    /// <summary>The accounts of a plan are the person's own, hold money and are of one currency; the salary contract is theirs and brings money. The plan with its currency, or what is wrong.</summary>
    private static async Task<Result<TransferPlan>> CheckAsync(IWriteDb db, Guid userId, TransferPlan f, CancellationToken ct)
    {
        Guid[] ids = [f.From, .. f.Parts.Select(p => p.To)];
        var found = (await db.QueryAsync("select id, currency, kind from accounts where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Currency: r.GetString(1), Kind: r.GetString(2)), ct, userId, ids)).ToDictionary(x => x.Id);
        if (ids.Any(id => !found.ContainsKey(id))) return Error.NotFound();
        var currency = found[f.From].Currency;
        Dictionary<string, string> wrong = [];
        if (found[f.From].Kind is "depot" or "loan") wrong["fromId"] = "transfer.account_kind";
        for (var i = 0; i < f.Parts.Count; i++)
        {
            var to = found[f.Parts[i].To];
            if (to.Kind is "depot" or "loan") wrong["to" + i] = "transfer.account_kind";
            else if (to.Currency != currency) wrong["to" + i] = "transfer.currency";
        }
        if (wrong.Count > 0) return Error.Invalid("invalid", "Some fields are not valid.") with { Fields = wrong };
        if (f.IncomeContractId is { } contract && (await db.QueryAsync("select 1 from contracts where user_id = $1 and id = $2 and direction = 'income'", r => r.GetInt32(0), ct, userId, contract)).Count == 0) return Error.NotFound();
        return f with { Currency = currency };
    }

    public static async Task<Result<Guid>> SaveAsync(IWriteDb db, TimeProvider time, Guid userId, Guid? id, TransferPlan fields, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        await PurgeAsync(db, time, userId, ct);
        var checkedPlan = await CheckAsync(db, userId, fields, ct);
        if (!checkedPlan.Ok) return checkedPlan.Error!;
        var f = checkedPlan.Value;
        var now = time.GetUtcNow();
        object?[] values = [f.Name, f.From, f.Currency, f.Kind, f.IncomeContractId, f.DelayDays, f.DayOfMonth, f.Weekday, f.OnceOn, f.StartsOn, f.EndsOn, f.Keep, f.KeepContracts];
        Guid plan;
        if (id is { } known)
        {
            plan = known;
            if (await db.ExecAsync(
                """
                update transfer_plans set name = $3, from_account_id = $4, currency = $5, kind = $6, income_contract_id = $7, delay_days = $8, day_of_month = $9, weekday = $10, once_on = $11, starts_on = $12, ends_on = $13,
                  keep_amount = $14, keep_contracts = $15, updated_at = $16 where user_id = $1 and id = $2 and deleted_at is null
                """, ct, [userId, plan, .. values, now]) == 0) return Error.NotFound();
            await db.ExecAsync("delete from transfer_plan_parts where user_id = $1 and plan_id = $2", ct, userId, plan);
        }
        else
        {
            if ((await db.QueryAsync("select count(*) from transfer_plans where user_id = $1 and deleted_at is null", r => r.GetInt64(0), ct, userId))[0] >= TransferPlanInput.MaxPlans)
                return Error.Conflict("transfer.too_many", "There are too many planned transfers.");
            plan = Ids.New();
            await db.ExecAsync(
                """
                insert into transfer_plans (user_id, id, name, from_account_id, currency, kind, income_contract_id, delay_days, day_of_month, weekday, once_on, starts_on, ends_on, keep_amount, keep_contracts, created_at, updated_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $16)
                """, ct, [userId, plan, .. values, now]);
        }
        foreach (var p in f.Parts)
            await db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount, percent) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct, userId, plan, p.Sort, p.To, f.Currency, p.Kind, p.Amount, p.Percent);
        return plan;
    }

    /// <summary>Pauses a plan, or lets it run again.</summary>
    public static async Task<Result> SetActiveAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, bool active, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        return await db.ExecAsync("update transfer_plans set is_active = $3, updated_at = $4 where user_id = $1 and id = $2 and deleted_at is null", ct, userId, id, active, time.GetUtcNow()) == 0 ? Error.NotFound() : Result.Success;
    }

    /// <summary>Deletes a plan, or takes that back.</summary>
    public static async Task<Result> SetDeletedAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, bool deleted, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        await PurgeAsync(db, time, userId, ct);
        var now = time.GetUtcNow();
        return await db.ExecAsync("update transfer_plans set deleted_at = $3, updated_at = $4 where user_id = $1 and id = $2 and (deleted_at is null) = $5", ct, userId, id, deleted ? now : null, now, deleted) == 0
            ? Error.NotFound() : Result.Success;
    }

    /// <summary>What was deleted a day ago is gone for good, with the answers about its runs.</summary>
    private static async Task PurgeAsync(IWriteDb db, TimeProvider time, Guid userId, CancellationToken ct)
    {
        var before = time.GetUtcNow().AddDays(-1);
        await db.ExecAsync("delete from hint_answers a where a.user_id = $1 and exists (select 1 from transfer_plans p where p.user_id = $1 and p.deleted_at < $2 and a.key like 'transfer%:' || replace(p.id::text, '-', '') || ':%')", ct, userId, before);
        await db.ExecAsync("delete from transfer_plans where user_id = $1 and deleted_at < $2", ct, userId, before);
    }
}
