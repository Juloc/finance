using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Cards;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>Which version of "Raten und später bezahlen" the person sees on Start (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class OwedVersion
{
    public const string Key = "owed.version";

    public static int Of(string? json) => json == "2" ? 2 : 1;
}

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

public sealed record OwedVersionChoice(int Version);

[NoTool("how a page looks, chosen by an administrator")]
public sealed class ChooseOwedVersion : Service<OwedVersionChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<OwedVersionChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, OwedVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
    }
}
