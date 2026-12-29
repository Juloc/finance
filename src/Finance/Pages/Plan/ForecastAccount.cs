using Finance.Transfers;
using System.Globalization;
using Base.Ui;
using Finance.Expected;
using Finance.Forecast;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>On top of the forecast of one account: the bank's plate, the name, the digits and what is on it, and under it what is missing by when.</summary>
internal sealed class ForecastAccountHead(AccountAhead one, DateOnly today, string? picture) : IComponent
{
    public void Write(ref Html h)
    {
        var digits = one.Digits is { Length: > 0 } last ? "…" + last : "";
        var row = new ListRow(one.Bank.Length > 0 ? new BankPlate(one.Bank, true, picture) : new Lead("bank"), new Text(one.Name),
            new Text(string.Join(" · ", new[] { one.Bank, digits }.Where(x => x.Length > 0))),
            new RowAmount(new Piece((ref Html w) => { if (one.Balance is { } balance) w.Text(PlanText.Money(w, balance, one.Currency)); else w.T("accounts.no_balance"); }),
                new Piece((ref Html w) =>
                {
                    if (one.Balance is null) return;
                    if (one.AsOf is { } day && day < today.AddDays(-ShortAccounts.BalanceDays)) w.T("forecast.account.as_of", "day", ForecastText.Day(w, day, day.Year != today.Year));
                    else w.T("fmt.today");
                })));
        List<IComponent> body = [new RowList([row])];
        if (one.Short is { } s)
            body.Add(Notice.Warn(new Piece((ref Html w) => w.T("forecast.account.short", ("day", ForecastText.Day(w, s.Day, s.Day.Year != today.Year)), ("amount", PlanText.Money(w, s.Missing, s.Currency))))));
        new Card(null, [.. body]).Write(ref h);
    }
}

/// <summary>Under the picture of one account: what goes off it and comes in until the money must reach, each with what is left after it; the line that takes it below zero is marked.</summary>
internal sealed class ForecastAccountLines(AccountAhead one, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        var until = ForecastText.Day(h, one.End, one.End.Year != today.Year);
        h.Open(Tag.Div); h.Class("fc-title"u8); h.Open(Tag.H2); h.T("forecast.account.until", "day", until); h.Close(Tag.H2); h.Close(Tag.Div);
        if (one.Lines.Count == 0) { new Muted(new Piece((ref Html w) => w.T("forecast.account.none", "day", until))).Write(ref h); return; }
        var below = one.Lines.FirstOrDefault(l => l.Left < 0);
        new RowList(one.Lines.Select(l => Row(l, ReferenceEquals(l, below)))).Write(ref h);
    }

    private IComponent Row(AheadLine line, bool marked)
    {
        var m = line.Move;
        var card = m.Source == ExpectedGenerator.CardSource;
        var budget = m.Source == ExpectedGenerator.BudgetSource;
        var href = budget ? "/budgets/" + m.RefId : m.Source == ExpectedGenerator.PendingSource ? "/bookings/" + m.RefId : m.Source == ExpectedGenerator.PlannedSource ? "/planned/" + m.RefId : m.Source == TransferOutlook.Source ? "/transfers" : card ? CardWords.Href(m.RefId) : "/contracts/" + m.RefId;
        var sub = new Piece((ref Html h) =>
        {
            h.Text(ForecastText.Weekday(h, m.Day)); h.Text(" "); h.Text(ForecastText.Day(h, m.Day, m.Day.Year != today.Year));
            h.Text(" · ");
            h.T(budget ? "booking.budget_mark" : m.Source == ExpectedGenerator.PendingSource ? "booking.pending" : m.Source == ExpectedGenerator.PlannedSource ? "booking.planned_mark" : m.Source == TransferOutlook.Source ? "booking.transfer_label" : card ? "booking.card_mark" : "booking.contract_mark");
            if (m.Share is { } share && decimal.Round(share * 100, 0, MidpointRounding.AwayFromZero) is < 100 and var percent) { h.Text(" · "); h.T("forecast.share", "pct", percent.ToString(CultureInfo.InvariantCulture)); }
            if (marked) { h.Text(" · "); h.T("forecast.account.below"); }
        });
        var end = new RowAmount(new Piece((ref Html h) => MoneyText.Write(ref h, line.Amount ?? m.Amount, line.Amount is null ? m.Currency : one.Currency)),
            new Piece((ref Html h) => { if (line.Left is { } left) h.T("forecast.account.left", "amount", PlanText.Money(h, left, one.Currency)); }));
        return new ListRow(new Lead(m.Amount > 0 ? "arrow-down" : "arrow-up", marked ? "d" : m.Amount > 0 ? "c" : null), new Text(m.Label), sub, end) { Href = href, Danger = marked };
    }
}
