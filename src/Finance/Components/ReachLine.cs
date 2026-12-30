using Base.Ui;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>"Reicht bis zum Gehalt am 28. Jan., am wenigsten 210 € am 24.", quiet, or "Reicht nicht: am 24. fehlen 90 €" as a warning (also "Danach fehlen …" after the salary); both lead to the forecast of this one account.</summary>
public sealed class ReachLine(Guid account, AccountReach reach) : IComponent
{
    public void Write(ref Html h)
    {
        var line = new Piece(Link);
        if (reach.Enough && reach.AfterDay is null) new Muted(line).Write(ref h); else Notice.Warn(line).Write(ref h);
    }

    private void Link(ref Html h)
    {
        var until = ForecastText.Day(h, reach.Until, false);
        h.Open(Tag.A); h.Set(Attr.Href, new ForecastAddress(Accounts: [account]).Href());
        var text = reach.Enough
            ? Sentence(h, reach.Payday is null ? "reach.ok" : "reach.ok_pay", ("until", until), ("payday", reach.Payday is { } pay ? ForecastText.Day(h, pay, false) : ""),
                ("least", PlanText.Money(h, reach.Amount, reach.Currency)), ("day", ForecastText.Day(h, reach.Day, reach.Day.Year != reach.Until.Year)))
            : Sentence(h, "reach.short", ("day", ForecastText.Day(h, reach.Day, reach.Day.Year != reach.Until.Year)), ("amount", PlanText.Money(h, reach.Amount, reach.Currency)));
        if (reach.AfterDay is { } after)
            text += " " + Sentence(h, "reach.after", ("day", ForecastText.Day(h, after, after.Year != reach.Until.Year)), ("amount", PlanText.Money(h, reach.AfterAmount, reach.Currency)));
        if (reach.SalaryLate) text += " " + Sentence(h, "reach.late");
        if (!reach.SalaryKnown) text += " " + Sentence(h, "reach.no_salary", ("until", until));
        h.Text(text);
        h.Close(Tag.A);
    }

    // a date that ends in a dot ("13. Jan.") at the end of a sentence takes the sentence's own
    private static string Sentence(in Html h, string key, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var text = h.Plain(key);
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text.EndsWith("..", StringComparison.Ordinal) ? text[..^1] : text;
    }
}
