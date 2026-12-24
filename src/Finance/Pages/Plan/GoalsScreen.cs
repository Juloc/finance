using System.Globalization;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Sparziele as the accepted draft draws it: a band of figures per currency, a card per goal (a phone shows each as a short row), and the savings accounts: what they gained per month and
/// the latest money that came in. The app keeps no history of a goal's saved figure and does not know which money belongs to which goal, so neither is made up.
/// </summary>
internal sealed class GoalsScreen(GoalsView view) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/BudgetPages.css");
        h.Use("p/GoalPages.css");
        h.Open(Tag.Div); h.Class("gz"u8);
        foreach (var currency in view.Goals.GroupBy(g => g.Currency)) Band(ref h, currency.Key, [.. currency]);
        h.Open(Tag.Div); h.Class("gz-cards"u8);
        foreach (var g in view.Goals) Goal(ref h, g);
        h.Close(Tag.Div);
        if (view.Savings.Count > 0)
        {
            h.Open(Tag.Div); h.Class("gz-accounts"u8);
            foreach (var s in view.Savings) { Months(ref h, s); Latest(ref h, s); }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }

    private void Band(ref Html h, string currency, List<GoalRow> goals)
    {
        var saved = goals.Sum(g => PlanText.Num(g.Saved));
        var target = goals.Sum(g => PlanText.Num(g.Target));
        var needed = goals.Sum(g => g.PerMonth is { } m ? PlanText.Num(m) : 0);
        var open = goals.Count(g => g.PerMonth is not null);
        var put = view.Savings.FirstOrDefault(s => s.Currency == currency)?.PerMonth;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("gz-band"u8);
        Figure(ref h, h.Plain("goal.saved_sum"), BudgetPieces.Short(h, saved, currency), h.Plain("goal.target_sum").Replace("{target}", BudgetPieces.Short(h, target, currency), StringComparison.Ordinal));
        Figure(ref h, h.Plain("goal.month_needed"), BudgetPieces.Short(h, needed, currency),
            h.Plain(open == 1 ? "goal.open_one" : "goal.open_other").Replace("{n}", open.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        if (put is { } average)
        {
            var missing = needed - average;
            Figure(ref h, h.Plain("goal.you_put"), BudgetPieces.Short(h, average, currency),
                missing > 0 ? h.Plain("goal.too_little").Replace("{amount}", BudgetPieces.Short(h, missing, currency), StringComparison.Ordinal) : h.Plain("goal.put_from"));
        }
        h.Close(Tag.Section);
    }

    private static void Figure(ref Html h, string word, string value, string under)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Span); h.Text(word); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(under); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    private static void Goal(ref Html h, GoalRow g)
    {
        var (saved, target, currency) = (PlanText.Num(g.Saved), PlanText.Num(g.Target), g.Currency);
        var cat = (g.Id.GetHashCode() & 0x7fffffff) % 10;
        var reached = g.Percent >= 100;
        var due = g.Due is { } d ? h.Plain("goal.due").Replace("{day}", BudgetPieces.ShortMonth(h, d) + " " + d.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) : h.Plain(reached ? "goal.done" : "goal.no_day");
        var month = g.PerMonth is { } m ? PlanText.Num(m) : 0;
        h.Open(Tag.A); h.Class("card"u8); h.Class("pad"u8); h.Class("gz-goal"u8); h.SetUrl(Attr.Href, "/goals/", g.Id);
        h.Open(Tag.Div); h.Class("gz-top"u8);
        new Avatar(g.Name) { IconName = "piggy", Cat = cat }.Write(ref h);
        h.Open(Tag.Div); h.Class("gz-who"u8);
        h.Open(Tag.H2); h.Text(g.Name); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("muted"u8); h.Text(due);
        if (g.PerMonth is not null)
        {
            h.Open(Tag.Span); h.Class("gz-small"u8); h.Text(" · "); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("gz-small"u8); h.Class("gz-whole"u8); h.T("goal.per_month", "amount", BudgetPieces.Short(h, month, currency)); h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        if (reached) BudgetPieces.Tag(ref h, "ok", h.Plain("goal.reached"));
        else if (g.Behind is > 0 and var behind) BudgetPieces.Tag(ref h, "warn", h.Plain("goal.behind").Replace("{amount}", BudgetPieces.Short(h, behind, currency), StringComparison.Ordinal));
        else if (g.Behind is not null) BudgetPieces.Tag(ref h, "ok", h.Plain("goal.on_way"));
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bg-big"u8); h.Class("gz-wide"u8);
        h.Open(Tag.B); h.Text(BudgetPieces.Short(h, saved, currency)); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("goal.of_target", "target", BudgetPieces.Short(h, target, currency)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        new Meter((double)Math.Min(saved, target), (double)target)
        {
            Cat = cat, Tone = reached ? "ok" : "", LabelKey = "goal.saved_sum", Text = Math.Floor(g.Percent).ToString(CultureInfo.InvariantCulture) + " %",
        }.Write(ref h);
        h.Open(Tag.Div); h.Class("gz-small"u8); h.Class("gz-of"u8); h.T("goal.of", ("saved", BudgetPieces.Short(h, saved, currency)), ("target", BudgetPieces.Short(h, target, currency))); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bo-two"u8); h.Class("gz-wide"u8);
        Two(ref h, BudgetPieces.Short(h, month, currency), "goal.need_month");
        if (reached) Two(ref h, BudgetPieces.Short(h, saved, currency), "goal.reached");
        else Two(ref h, BudgetPieces.Short(h, target - saved, currency), "goal.still_missing");
        h.Close(Tag.Div);
        h.Close(Tag.A);
    }

    private static void Two(ref Html h, string value, string key)
    {
        h.Open(Tag.Div); h.Open(Tag.B); h.Text(value); h.Close(Tag.B); h.Open(Tag.Span); h.Class("muted"u8); h.T(key); h.Close(Tag.Span); h.Close(Tag.Div);
    }

    private static void Months(ref Html h, SavingsFigures s)
    {
        var bars = new List<LimitBar>();
        foreach (var m in s.ByMonth) bars.Add(new(BudgetPieces.ShortMonth(h, m.Month), 0, m.Net));
        h.Open(Tag.Div); h.Class("bg-block"u8);
        h.Open(Tag.H2); h.Class("bg-title"u8); h.Open(Tag.Span);
        h.T("goal.on_accounts", ("from", BudgetPieces.Month(h, s.ByMonth[0].Month)), ("to", BudgetPieces.Month(h, s.ByMonth[^1].Month)));
        h.Close(Tag.Span); h.Close(Tag.H2);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        new LimitColumns(bars, s.Currency) { Plain = true }.Write(ref h);
        h.Open(Tag.P); h.Class("bg-note"u8); h.Class("gz-note"u8); h.T("goal.unshared"); h.Close(Tag.P);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private static void Latest(ref Html h, SavingsFigures s)
    {
        if (s.Latest.Count == 0) return;
        h.Open(Tag.Div); h.Class("bg-block"u8);
        h.Open(Tag.H2); h.Class("bg-title"u8); h.Open(Tag.Span); h.T("goal.latest"); h.Close(Tag.Span); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("bg-tray"u8); h.Class("gz-latest"u8);
        new RowList([.. s.Latest.Select(b => new ListRow(
            new Avatar(b.Counterparty) { IconName = Ic.Plus, Cat = 1 },
            new Piece((ref Html w) => w.Text(BudgetPieces.Day(w, b.Day))),
            new Piece((ref Html w) => w.Text(b.Counterparty.Length > 0 ? Finance.Bookings.CounterpartyName.Display(b.Counterparty) + " · " + b.Account : b.Account)),
            [new Piece((ref Html w) => MoneyText.Write(ref w, b.Amount, b.Currency, plusSign: true))]) { Href = "/bookings/" + b.Id })]).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
