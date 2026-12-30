using Base.Ui;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>"Reicht bis zum Gehalt am 28. Jan., am wenigsten 210 € am 24.", or "Reicht nicht: am 24. fehlen 90 €" (also "Danach fehlen …" after the salary): one row that leads to the forecast of this one account.</summary>
public sealed class ReachLine(Guid account, AccountReach reach) : IComponent
{
    public void Write(ref Html h)
    {
        var until = ForecastText.Day(h, reach.Until, false);
        var first = reach.Enough
            ? Sentence(h, reach.Payday is null ? "reach.ok" : "reach.ok_pay", ("until", until), ("payday", reach.Payday is { } pay ? ForecastText.Day(h, pay, false) : ""),
                ("least", PlanText.Money(h, reach.Amount, reach.Currency)), ("day", ForecastText.Day(h, reach.Day, reach.Day.Year != reach.Until.Year)))
            : Sentence(h, "reach.short", ("day", ForecastText.Day(h, reach.Day, reach.Day.Year != reach.Until.Year)), ("amount", PlanText.Money(h, reach.Amount, reach.Currency)));
        List<string> more = [];
        if (reach.AfterDay is { } after)
            more.Add(Sentence(h, "reach.after", ("day", ForecastText.Day(h, after, after.Year != reach.Until.Year)), ("amount", PlanText.Money(h, reach.AfterAmount, reach.Currency))));
        if (reach.SalaryLate) more.Add(Sentence(h, "reach.late"));
        if (!reach.SalaryKnown) more.Add(Sentence(h, "reach.no_salary", ("until", until)));
        var enough = reach.Enough && reach.AfterDay is null;
        new RowList(new ListRow(new Lead(enough ? Ic.Check : Ic.Alert, enough ? "c" : "d"), new Text(first), more.Count == 0 ? null : new Text(string.Join(' ', more)))
        {
            Href = new ForecastAddress(Accounts: [account]).Href(),
        }) { Variant = ListVariant.Tray }.Write(ref h);
    }

    // a date that ends in a dot ("13. Jan.") at the end of a sentence takes the sentence's own
    private static string Sentence(in Html h, string key, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var text = h.Plain(key);
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text.EndsWith("..", StringComparison.Ordinal) ? text[..^1] : text;
    }
}
