using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Cards;
using Finance.Contracts;
using Finance.Forecast;
using Finance.Free;
using Finance.Hints;
using Finance.Notices;
using Finance.Owed;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>What the person is told about, with the currency its amount is in.</summary>
public sealed record NoticeSettings(NoticeChoice Choice, string Currency);

/// <summary>Einstellungen › Warnungen: the person's choice (<see cref="NoticeChoice"/>). It is saved with the base's SaveSettings.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadNoticeSettings : Service<None, NoticeSettings>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<NoticeSettings>> Run(Call<None> c)
    {
        var stored = await c.Sql.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.Ct, c.UserId, NoticeChoice.Key);
        return new NoticeSettings(NoticeChoice.Read(stored.Count == 0 ? null : stored[0]), await ForecastService.ReportCurrencyAsync(c.Sql, c.UserId, c.Ct));
    }
}

/// <summary>What will be told on which day, as far as it is known today, for the settings page.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadNoticePlan(ForecastService forecast, ContractStore contracts, TimeProvider time) : Service<NoticeChoice, List<NoticeComing>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<List<NoticeComing>>> Run(Call<NoticeChoice> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var cards = CardStore.AddOutlook(batch, c.UserId, today);
        var later = OpenPurchases.Add(batch, c.UserId, today);
        await batch.RunAsync(c.Ct);
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), c.Ct);
        var owed = OwedMoney.Of(cards.Cards(), cards.Rows(today, plan.To), later.Items(today), [], plan.Book, plan.Currency, today);
        return NoticePlan.Of(await contracts.ListAsync(c.Sql, c.UserId, null, c.Ct), owed, FreeMoney.NextSalary(plan), today, c.In);
    }
}
