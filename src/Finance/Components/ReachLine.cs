using Base.Ui;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>"Reicht bis zum Gehalt am 28. Jan., am wenigsten 210 € am 24.", quiet, or "Reicht nicht: am 24. fehlen 90 €" as a warning; both lead to the forecast of this one account.</summary>
public sealed class ReachLine(Guid account, AccountReach reach) : IComponent
{
    public void Write(ref Html h)
    {
        var line = new Piece(Link);
        if (reach.Enough) new Muted(line).Write(ref h); else Notice.Warn(line).Write(ref h);
    }

    private void Link(ref Html h)
    {
        var day = ForecastText.Day(h, reach.Day, reach.Day.Year != reach.Until.Year);
        var amount = PlanText.Money(h, reach.Amount, reach.Currency);
        var until = ForecastText.Day(h, reach.Until, false);
        h.Open(Tag.A); h.Set(Attr.Href, new ForecastAddress(Accounts: [account]).Href());
        // the salary is named where the look ends on the day before it; else the day it ends on is
        var toPay = reach.Payday is { } pay && pay.AddDays(-1) == reach.Until;
        var named = toPay ? ForecastText.Day(h, reach.Payday!.Value, false) : until;
        if (reach.Enough) h.T(toPay ? "reach.ok_pay" : "reach.ok", ("until", named), ("least", amount), ("day", day));
        else h.T("reach.short", ("day", day), ("amount", amount));
        if (!reach.SalaryKnown) { h.Text(" "); h.T("reach.no_salary", "until", until); }
        h.Close(Tag.A);
    }
}
