using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Cards;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>What is bought and not paid yet; <see cref="Money"/> null: nothing.</summary>
public sealed record OwedView(OwedMoney? Money);

/// <summary>Everything that is still to be paid for purchases in instalments and paid later (ARCHITECTURE 14.16), with the next debit and whether its account will hold. Three trips: the cards and purchases, then the plan of the forecast.</summary>
[Tool]
public sealed class ReadOwed(ForecastService forecast, TimeProvider time) : Service<None, OwedView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<OwedView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var cards = CardStore.AddOutlook(batch, c.UserId, today);
        var later = OpenPurchases.Add(batch, c.UserId, today);
        await batch.RunAsync(c.Ct);
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), c.Ct);
        return new OwedView(OwedMoney.Of(cards.Cards(), cards.Rows(today, plan.To), later.Items(today), ShortAccounts.Of(plan), plan.Book, plan.Currency, today));
    }
}
