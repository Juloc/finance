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
using Finance.Rates;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>What the person is told about, with the currency its amount is in and the other currencies of their accounts.</summary>
public sealed record NoticeSettings(NoticeChoice Choice, string Currency, IReadOnlyList<string> Others);

/// <summary>What is to come with the notices for it, and the rates of today (an amount that was never said for a currency is offered from the one of the report currency).</summary>
public sealed record NoticeOutlook(DateOnly Today, IReadOnlyList<Coming> Coming, RateBook Book);

/// <summary>Einstellungen › Warnungen: the person's choice (<see cref="NoticeChoice"/>). It is saved with the base's SaveSettings.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadNoticeSettings : Service<None, NoticeSettings>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<NoticeSettings>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var stored = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.UserId, NoticeChoice.Key);
        var held = batch.Add("select currency from accounts where user_id = $1 and is_active group by currency order by count(*) desc, currency limit 8", r => r.GetString(0), c.UserId);
        var reportIn = ForecastService.AddReportCurrency(batch, c.UserId);
        await batch.RunAsync(c.Ct);
        var currency = reportIn();
        return new NoticeSettings(NoticeChoice.Read(stored.Items.FirstOrDefault()), currency, [.. held.Items.Where(x => x != currency)]);
    }
}

/// <summary>What is to come and on which days it is told, as far as it is known today, for the settings page.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadNoticePlan(ForecastService forecast, ContractStore contracts, PersonDay days) : Service<NoticeChoice, NoticeOutlook>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<NoticeOutlook>> Run(Call<NoticeChoice> c)
    {
        var today = days.Today;
        var batch = c.Sql.Batch();
        var cards = CardStore.AddOutlook(batch, c.UserId, today);
        var later = OpenPurchases.Add(batch, c.UserId, today);
        var listed = contracts.AddList(batch, c.UserId, null);
        await batch.RunAsync(c.Ct);
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), c.Ct);
        var owed = OwedMoney.Of(cards.Cards(), cards.Rows(today, plan.To), later.Items(today), [], plan.Book, plan.Currency, today);
        return new NoticeOutlook(today, NoticePlan.Of(listed(), plan.Moves, owed, FreeMoney.SalaryContract(plan), today, c.In, plan.Book, plan.Currency), plan.Book);
    }
}
