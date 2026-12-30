using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using Finance.Accounts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Logic;
using Finance.Transfers;

namespace Finance.Services;

// Geplante Umbuchungen (ARCHITECTURE 14.17): how money moves between a person's own accounts. The app never moves money. Every statement names the person (DATA-03).

/// <summary>What the page of the planned transfers shows: the plans with their runs, and the names of the accounts and salary contracts they point at.</summary>
public sealed record TransferPlansView(IReadOnlyList<TransferPlan> Plans, IReadOnlyList<TransferRun> Runs, IReadOnlyDictionary<Guid, TransferAccount> Accounts, IReadOnlyDictionary<Guid, string> Contracts, IReadOnlyDictionary<Guid, TransferRun?> Next);

/// <summary>An account as a plan names it: by itself (<c>AccountStore.Alone</c>), with the bank and kind of its sign.</summary>
public sealed record TransferAccount(string Name, AccountFace Face)
{
    internal static Dictionary<Guid, TransferAccount> Of(IReadOnlyList<Account> all)
    {
        var alone = AccountStore.Alone(all);
        var faces = AccountFaces.Of(all.Select(a => (a.Id, new AccountFace(a.Name, a.Institution, a.Kind, a.IbanLast4))));
        return all.ToDictionary(a => a.Id, a => new TransferAccount(alone(a), faces[a.Id]));
    }
}

[NoTool("feeds the page; the warnings about a missing transfer are in read_hints")]
public sealed class ReadTransferPlans(ForecastService forecast, TimeProvider time) : Service<None, TransferPlansView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TransferPlansView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        // a year and a few days ahead, so a single transfer planned for next year has its next run
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(370), null, null, null, "day", null), c.Ct);
        return new TransferPlansView(plan.Transfers.Data.Plans, plan.Transfers.Runs, TransferAccount.Of(plan.All), plan.Contracts.ToDictionary(x => x.Id, x => x.Name), plan.Transfers.Data.Plans.ToDictionary(p => p.Id, p => plan.Transfers.Next(p.Id, today)));
    }
}

public sealed record TransferFormQuery(Guid? Id = null);

/// <summary>What the window of a plan offers to choose from, and the stored plan it changes.</summary>
public sealed record TransferFormView(IReadOnlyList<ChoiceName> Accounts, IReadOnlyList<ChoiceName> Incomes, TransferPlan? Stored, IReadOnlyDictionary<Guid, TransferAccount> Named);

[NoTool("only feeds the form of a page")]
public sealed class ReadTransferForm(ExpectedStore expected, AccountStore all, TimeProvider time) : Service<TransferFormQuery, TransferFormView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TransferFormView>> Run(Call<TransferFormQuery> c)
    {
        var batch = c.Sql.Batch();
        var accounts = batch.Add(
            $"select id, name || case when iban_last4 is not null and count(*) over (partition by lower(name)) > 1 then ' …' || iban_last4 else '' end, is_active, currency, institution, kind from accounts where user_id = $1 and kind not in ('depot', 'loan') order by id limit 300",
            r => new ChoiceName(r.GetGuid(0), r.GetString(1), (r.GetBoolean(2) ? "" : ":hidden"), r.GetString(3)) { Bank = r.IsDBNull(4) ? null : r.GetString(4), Kind = r.GetString(5) }, c.UserId);
        var incomes = batch.Add("select id, name from contracts where user_id = $1 and direction = 'income' and is_active order by lower(name), id limit 300", r => new ChoiceName(r.GetGuid(0), r.GetString(1)), c.UserId);
        var plans = c.In.Id is null ? null : expected.AddTransfers(batch, c.UserId, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        await batch.RunAsync(c.Ct);
        TransferPlan? stored = null;
        if (c.In.Id is { } id)
        {
            stored = plans!().Plans.FirstOrDefault(p => p.Id == id);
            if (stored is null) return Error.NotFound();
        }
        return new TransferFormView(accounts.Items, incomes.Items, stored, TransferAccount.Of(await all.AllAsync(c.UserId, c.Ct)));
    }
}

/// <summary>
/// Where the money of a plan goes in its next run, as the card of the plan has it: of the salary that is expected (<see cref="Salary"/>, on <see cref="Day"/>), else of the balance expected on the day of the run. With no next run: of the last booked
/// salary, or of the balance of today. <see cref="Stays"/> is what is left on the account.
/// <see cref="Contracts"/> are the payments until the next salary, whether the plan keeps them (<see cref="Kept"/>) or not; <see cref="Keep"/> is what stays on top.
/// </summary>
public sealed record TransferPreview(string Currency, bool Salary, DateOnly? Day, bool Expected, decimal? Whole, IReadOnlyList<(Guid To, decimal? Amount)> Parts, decimal? Stays, IReadOnlyList<KeptPayment> Contracts, bool Kept, decimal Keep, NotKept Beside, DateOnly Today)
{
    public decimal ContractSum => Contracts.Sum(x => x.Amount);
    /// <summary>What is missing when the contracts, what stays on top and the targets are more than there is.</summary>
    public decimal Short => Whole is { } w ? TransferPlanMath.Short(w, Keep, Kept ? ContractSum : null, Parts.Select(x => x.Amount)) : 0;
}

[NoTool("only feeds the form of a page")]
public sealed class PreviewTransferPlan(ForecastService forecast, ExpectedStore expected, TimeProvider time) : Service<TransferPlanRequest, TransferPreview>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(TransferPlanRequest input)
    {
        TransferPlanInput.Read(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), null, out var error, needsTarget: false);
        return error;
    }

    protected override async ValueTask<Result<TransferPreview>> Run(Call<TransferPlanRequest> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        // the plan of a single day that has passed can still be looked at
        var draft = TransferPlanInput.Read(c.In, today, null, out _, needsTarget: false)! with { Id = c.In.PlanId ?? Guid.Empty };
        var batch = c.Sql.Batch();
        var data = expected.AddTransfers(batch, c.UserId, today, draft.From);
        await batch.RunAsync(c.Ct);
        // the same forecast the page of the plans is made from
        var until = today.AddDays(370);
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(until, null, null, null, "day", null, Payments: true), c.Ct);
        var accounts = plan.All.ToDictionary(a => a.Id);
        if (!accounts.TryGetValue(draft.From, out var from) || draft.Parts.Any(p => !accounts.ContainsKey(p.To))) return Error.NotFound();
        var other = draft.Parts.Where(p => accounts[p.To].Currency != from.Currency).ToDictionary(p => "to" + p.Sort, _ => "transfer.currency");
        if (other.Count > 0) return Error.Invalid("invalid", "Some fields are not valid.") with { Fields = other };
        var salary = draft.Kind == TransferPlan.AfterIncome;
        var stored = data();
        var kept = stored.Plans.FirstOrDefault(p => p.Id == draft.Id);
        var own = draft with { Id = kept?.Id ?? Ids.New(), Currency = from.Currency, CreatedOn = kept?.CreatedOn ?? today };
        // the plans as they would be with this one saved: the card of the plan reads its next run from the same
        var with = stored with { Plans = [.. stored.Plans.Where(p => p.Id != own.Id), own] };
        var expectedRows = plan.Transfers.Expected;
        var run = TransferOutlook.Of(with, expectedRows, plan.Transfers.Balance, today, until).Next(own.Id, today);
        var salaries = TransferOutlook.Salaries(own, with, expectedRows, today);
        var booked = salaries.Where(x => x.Day <= today).OrderByDescending(x => x.Day).FirstOrDefault();

        // the day the period is counted from: the run's salary, the run itself, else the last salary or today
        DateOnly? day = run is not null ? salary ? run.Day.AddDays(-own.DelayDays) : run.Day : salary ? booked?.Day : today;
        var whole = run is not null ? run.Whole : salary ? booked?.Amount : plan.Transfers.Balance(own.From, today);
        var coming = salary && run is not null && !with.Booked.Any(b => b.Account == own.From && b.Day == day);
        List<KeptPayment> contracts = day is { } of ? TransferOutlook.Kept(own, with, expectedRows, salaries, of, today) : [];
        var beside = day is { } also ? TransferOutlook.Beside(own, expectedRows, salaries, also, today) : NotKept.Nothing;
        var amounts = run?.Parts.Select(p => p.Amount).ToArray() ?? TransferPlanMath.Amounts(own.Parts, own.Keep, whole, salary, own.KeepContracts ? contracts.Sum(x => x.Amount) : null);
        return new TransferPreview(from.Currency, salary, day, coming, whole, [.. own.Parts.Select((p, i) => (p.To, amounts[i]))], whole is { } w && amounts.All(a => a is not null) ? w - amounts.Sum(a => a!.Value) : null,
            contracts, own.KeepContracts, own.Keep, beside, today);
    }
}

public sealed record TransferPlanSave(Guid? Id, TransferPlanRequest Plan);
public sealed record TransferPlanSwitch(Guid Id, bool On);

[NoTool("a plan is made in its window")]
public sealed class SaveTransferPlan(PersonTexts texts, TimeProvider time) : Service<TransferPlanSave, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Run(Call<TransferPlanSave> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        TransferPlan? stored = null;
        var db = new TxDb(c.Tx);
        if (c.In.Id is { } id)
        {
            var found = await db.QueryAsync("select once_on, starts_on from transfer_plans where user_id = $1 and id = $2 and deleted_at is null",
                r => (Once: r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), Starts: r.GetFieldValue<DateOnly>(1)), c.Ct, c.UserId, id);
            if (found.Count == 0) return Error.NotFound();
            stored = new(id, "", default, "", TransferPlan.Once, null, 0, null, null, found[0].Once, found[0].Starts, null, 0, true, today, []);
        }
        var plan = c.In.Plan;
        // a name that was left empty is made by the app, in the person's language
        if (string.IsNullOrWhiteSpace(plan.Name)) plan = plan with { Name = TransferNames.Made(await texts.ForAsync(c.UserId, c.Ct), plan) };
        if (TransferPlanInput.Read(plan, today, stored, out var error) is not { } fields) return error!;
        return await TransferPlanStore.SaveAsync(db, time, c.UserId, c.In.Id, fields, c.Ct);
    }
}

/// <summary>The name of a plan the person gave none: "Gehalt verteilen", "Jeden 1. im Monat".</summary>
public static class TransferNames
{
    public static string Made(TextSet texts, TransferPlanRequest plan)
    {
        var kind = TransferPlan.Kinds.Contains(plan.Kind) ? plan.Kind! : TransferPlan.AfterIncome;
        var day = kind switch
        {
            TransferPlan.Monthly => (plan.DayOfMonth ?? 1).ToString(CultureInfo.InvariantCulture),
            TransferPlan.Weekly => PersonTexts.Plain(texts, "transfer.weekday." + (plan.Weekday is >= 1 and <= 7 ? plan.Weekday.Value : 1).ToString(CultureInfo.InvariantCulture)),
            TransferPlan.Once => plan.OnceOn?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "",
            _ => "",
        };
        return PersonTexts.Plain(texts, "transfer.made." + kind, ("day", day));
    }
}

/// <summary>Pauses a plan (<c>On</c> false) or lets it run again.</summary>
[NoTool("a switch of the page")]
public sealed class PauseTransferPlan(TimeProvider time) : Service<TransferPlanSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TransferPlanSwitch> c)
    {
        var done = await TransferPlanStore.SetActiveAsync(new TxDb(c.Tx), time, c.UserId, c.In.Id, c.In.On, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Deletes a plan (<c>On</c> false) or takes that back.</summary>
[NoTool("a key of the page")]
public sealed class DeleteTransferPlan(TimeProvider time) : Service<TransferPlanSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TransferPlanSwitch> c)
    {
        var done = await TransferPlanStore.SetDeletedAsync(new TxDb(c.Tx), time, c.UserId, c.In.Id, !c.In.On, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}
