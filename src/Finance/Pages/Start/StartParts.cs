using System.Globalization;
using Base.Ui;
using Finance.Analysis;
using Finance.Bookings;
using Finance.Expected;
using Finance.Hints;
using Finance.Start;

namespace Finance.Pages;

/// <summary>The words and little rules the parts of Start share.</summary>
internal static class StartText
{
    /// <summary>"heute", "gestern", the short weekday within seven days, else dd.MM.</summary>
    public static void PastDay(ref Html h, DateOnly day, DateOnly today)
    {
        var back = today.DayNumber - day.DayNumber;
        if (back == 0) h.T("start.day_today");
        else if (back == 1) h.T("start.day_yesterday");
        else if (back is > 1 and <= 7) h.T("start.wd." + (int)day.DayOfWeek);
        else h.Text(day.ToString("dd.MM.", CultureInfo.InvariantCulture));
    }

    /// <summary>The lead of a day that is to come: "Heute", "Morgen" or the short weekday.</summary>
    public static void NextDay(ref Html h, DateOnly day, DateOnly today)
    {
        var ahead = day.DayNumber - today.DayNumber;
        if (ahead <= 0) h.T("day.today");
        else if (ahead == 1) h.T("day.tomorrow");
        else h.T("start.wd." + (int)day.DayOfWeek);
    }

    public static void Link(ref Html h, string href, string key, string? icon = null)
    {
        h.Open(Tag.P); h.Class("start-more"u8);
        h.Open(Tag.A); h.Set(Attr.Href, href); h.T(key); Icon.Write(ref h, icon ?? Ic.Right); h.Close(Tag.A);
        h.Close(Tag.P);
    }

    public static void Open(ref Html h, string? cls = null)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); if (cls is not null) h.Class(cls);
    }
}

/// <summary>"Verfügbar": the money that is available now as one big figure, under it what is expected by the end of the month and the net worth, and the net worth of 90 days as a line. The whole card opens the forecast (or the wealth page when there is no forecast).</summary>
internal sealed class StartHero(StartAnswer a) : IComponent
{
    public void Write(ref Html h)
    {
        var (available, wealth) = (a.Available, a.Wealth);
        if (available is null && wealth is null) return;
        h.Open(Tag.A); h.Class("start-hero"u8); h.Set(Attr.Href, available is not null ? "/forecast" : "/wealth");
        var line = new Piece((ref Html w) =>
        {
            var first = true;
            if (available is { EndOfMonth: { } end }) { first = false; w.T("start.until_month_end", "amount", PlanText.Money(w, PlanText.Num(end), available.Currency)); }
            // the whole card is the link; the word says where it leads (a link inside a link is not allowed, so it is a look, not a second anchor)
            if (available is not null) { if (!first) w.Text("\u00a0· "); first = false; w.Open(Tag.Span); w.Class("start-hero-link"u8); w.T("start.outlook"); Icon.Write(ref w, Ic.Right); w.Close(Tag.Span); }
            if (available is not null && wealth is not null)
            {
                if (!first) w.Text("\u00a0· ");
                w.T("start.wealth_short", "amount", PlanText.Whole(w, PlanText.Num(wealth.Today.Total.Amount), wealth.Today.Currency));
            }
        });
        var figure = new Piece((ref Html w) =>
        {
            if (available is not null) w.Text(PlanText.Money(w, PlanText.Num(available.Now), available.Currency));
            else WealthText.Total(ref w, wealth!.Today.Total);
        });
        var foot = new Piece((ref Html w) =>
        {
            if (available is { Incomplete: true } && available.Missing.Count > 0) { new Muted(new Piece((ref Html mw) => { mw.T("forecast.missing", "what", string.Join(", ", available.Missing)); })).Write(ref w); }
            if (wealth is { Spark.Count: > 0 }) new Spark([.. wealth.Spark.Select(s => (double)PlanText.Num(s))]) { LabelKey = "start.spark_label", Min = null }.Write(ref w);
        });
        new HeroCard(new T(available is not null ? "start.available" : "nav.wealth"), new NumberTrio(new TrioItem(figure, available is not null ? line : new T("start.wealth_only")))) { Foot = foot }.Write(ref h);
        h.Close(Tag.A);
    }
}

/// <summary>The hints as a row of chips under the hero: the sentence of the hint with its words filled in, a mark by its rank, and the link to where it is handled. A chip wraps to a second line and is never cut.</summary>
internal sealed class StartHints(Finance.Start.StartHints hints, int rows = 5) : IComponent
{
    public void Write(ref Html h)
    {
        if (hints.Items.Count > 0)
        {
            h.Open(Tag.Div); h.Class("chips"u8); h.Class("start-chips"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "start.hints");      // no swipe: a hint is read, and a strip cut its words off at the edge of a phone
            foreach (var hint in hints.Items.Take(rows))
            {
                var args = Args(h, hint);
                // a count of one has its own text where the language needs it ("1 possible transfer is waiting"): the key with "_one", else the key itself
                var key = hint.Args.GetValueOrDefault("n") == "1" && h.Texts.TryGet(hint.Code + "_one", out _) ? hint.Code + "_one" : hint.Code;
                h.Open(Tag.A); h.Class("chip"u8); if (hint.Rank == HintRules.Over) h.Class("danger"u8); h.Set(Attr.Href, hint.Link);      // an overdrawn budget is red (the base's danger chip)
                 h.AttrT(Attr.Title, key, args);
                Icon.Write(ref h, hint.Rank is HintRules.Bank or HintRules.Over ? Ic.Alert : Ic.Info);
                h.Open(Tag.Span); h.T(key, args); h.Close(Tag.Span);
                h.Close(Tag.A);
            }
            h.Close(Tag.Div);
        }
        if (hints.Incomplete) { new Muted("start.hints_incomplete").Write(ref h); }
    }

    /// <summary>The words of a hint as the sentence wants them: a day as dd.MM.yyyy, an amount with its currency sign, the name of the category (<c>ReadStart</c> puts it in).</summary>
    private static (string Name, string Value)[] Args(in Html h, Finance.Hints.Hint hint)
    {
        var currency = hint.Args.GetValueOrDefault("currency", "EUR");
        var list = new List<(string, string)>();
        foreach (var a in hint.Args)
        {
            if (a.Key == "categoryId") continue;
            var value = a.Value;
            if (a.Key == "day" && DateOnly.TryParseExact(a.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) value = PlanText.Day(d);
            else if (a.Key is "amount" or "usual" && PlanText.TryNum(a.Value, out var n)) value = PlanText.Money(h, n, currency);
            list.Add((a.Key, value));
        }
        return [.. list];
    }
}

/// <summary>"{Monat} bis heute": a bar for the share of the spending in the income (only to look at), the three figures, the change of the spending against the same days of the month before, and the budgets that are near or over.</summary>
internal sealed class StartMonth(StartAnswer a, DateOnly today, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        if (a.ThisMonth is not { } month) return;
        var f = month.Figures;
        StartText.Open(ref h, "start-month");
        new BlockTitle(new Piece((ref Html mw) => { if (title is not null) mw.Text(title); else mw.T("start.month_to_date", "month", mw.Plain("day.mon." + today.Month.ToString(CultureInfo.InvariantCulture))); })).Write(ref h);
        var (income, spending) = (PlanText.Num(f.Income.Amount), PlanText.Num(f.Spending.Amount));
        if (income > 0)
        {
            h.Open(Tag.Div); h.Class("start-bar"u8);
            new Meter((double)Math.Min(100m, spending / income * 100m), 100)
            {
                LabelKey = "start.month_bar", Tone = spending > income ? "danger" : "",
                // the bar says in words what it is: the share of the income that is spent (it was bare, and full as soon as the spending reached the income)
                // more spent than came in: a percent far above 100 says nothing (a small income in mid-month gave "3723 %"), the words do
                Text = spending > income ? h.Plain("start.month_bar_over")
                    : h.Plain("start.month_bar_text").Replace("{percent}", decimal.Round(spending / income * 100m, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture), StringComparison.Ordinal),
            }.Write(ref h);
            h.Close(Tag.Div);
        }
        var items = new List<TrioItem>
        {
            // each figure opens the overview of the bookings it sums: the counted rows of the month so far (the spending without what is set aside), as the analysis counts them
            new(new Piece((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, MonthRows(month.Period, "in", false)); w.Open(Tag.Span); w.Class("money"u8); w.Class("in"u8); w.Text(PlanText.Whole(w, income, f.Income.Currency)); w.Close(Tag.Span); w.Close(Tag.A); }), new T("start.in")),
            new(new Piece((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, MonthRows(month.Period, "out", true)); w.Text(PlanText.Whole(w, spending, f.Spending.Currency)); w.Close(Tag.A); }), new T("start.out")),
        };
        // a rate below −100 % (spent more than twice the income, as early in a month before the salary) says nothing: it is left out (DECISIONS)
        if (f.SavingsRate is { } rate && PlanText.TryNum(rate, out var r) && r >= -1m)
            items.Add(new(new Piece((ref Html w) => w.Text(decimal.Round(r * 100, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " %")), new T("start.rate")));
        new NumberTrio([.. items]).Write(ref h);
        if (month.Change?.Spending is { } change && PlanText.TryNum(change, out var diff))
        {
            h.Open(Tag.P); h.Class("rm"u8);
            h.Text(diff > 0 ? "↑ " : diff < 0 ? "↓ " : ""); h.Text(PlanText.Whole(h, Math.Abs(diff), f.Spending.Currency)); h.Text(" · "); h.T("start.same_days");
            h.Close(Tag.P);
        }
        if (a.Budgets.Count > 0) new RowList(a.Budgets.Select(Budget)).Write(ref h);
        StartText.Link(ref h, "/analysis", "start.analysis");
        h.Close(Tag.Section);
    }

    private static string MonthRows(PeriodDto period, string direction, bool notSavings) =>
        BookingsAddress.Href("/overview", new Finance.Bookings.BookingsQuery(null, null, direction, period.From, period.Through, null, null, null, null, false, false, true, true, false, null, notSavings));

    /// <summary>A budget that is near or over: its meter in the tone of its state, "{Percent} % · noch {Left}".</summary>
    private static IComponent Budget(BudgetTile b) => new ListRow(new Lead("cart", b.State == "over" ? "d" : null), new Piece((ref Html h) => h.Text(b.Name)), null)
    {
        Href = "/budgets/" + b.Id,
        Danger = b.State == "over",
        Extra = [new Piece((ref Html h) => new Meter((double)Math.Min(100m, b.Percent), 100)
        {
            Tone = b.State == "over" ? "danger" : "warn", LabelText = b.Name,
            // an over-spent budget says how much it is over, never "left"
            Text = h.Plain(b.State == "over" ? "start.budget_over" : "start.budget_percent").Replace("{percent}", decimal.Round(b.Percent, 0).ToString("0", CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{left}", PlanText.Whole(h, Math.Abs(PlanText.Num(b.Left)), b.Currency), StringComparison.Ordinal),
        }.Write(ref h))],
    };
}

/// <summary>"Als Nächstes · 7 Tage": what comes in the next seven days from the rows StartService gives (contracts, pending bookings, budgets), each with its day, its mark, its words and its amount.</summary>
internal sealed class StartNext(StartAnswer a, DateOnly today, int count = 5, int days = 7, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = a.Next.Where(n => n.Day <= today.AddDays(days)).Take(count).ToList();
        StartText.Open(ref h, "start-next");
        h.Open(Tag.H2); h.Class("ct"u8);
        if (title is not null) h.Text(title); else if (days == 7) h.T("start.next_week"); else h.T("start.next_days", "n", days.ToString(CultureInfo.InvariantCulture));
        h.Close(Tag.H2);
        if (rows.Count == 0) { new Muted(new Piece((ref Html mw) => { if (days == 7) mw.T("start.next_none"); else mw.T("start.next_none_days", "n", days.ToString(CultureInfo.InvariantCulture)); })).Write(ref h); }
        else new RowList(rows.Select(Row)).Write(ref h);
        StartText.Link(ref h, "/bookings", "start.next_all");
        h.Close(Tag.Section);
    }

    private IComponent Row(NextTile n)
    {
        var href = (n.Source == ExpectedGenerator.BudgetSource ? "/budgets/" : n.Source == ExpectedGenerator.PendingSource ? "/bookings/" : "/contracts/") + n.RefId;
        var lead = new Piece((ref Html h) =>
        {
            h.Open(Tag.Span); h.Class("start-day"u8); StartText.NextDay(ref h, n.Day, today); h.Close(Tag.Span);
            new Lead(n.Source == ExpectedGenerator.BudgetSource ? "cart" : Ic.Clock).Write(ref h);
        });
        var sub = new Piece((ref Html h) =>
        {
            h.T(n.Source == ExpectedGenerator.BudgetSource ? "booking.budget_mark" : n.Source == ExpectedGenerator.PendingSource ? "booking.pending" : "booking.contract_mark");
            if (n.CancelBy is { } by) { h.Text(" · "); h.T("start.cancel_by", "day", PlanText.Day(by)); }
            if (n.Late) { h.Text(" · "); h.T("start.missing"); }
        });
        var amount = new Piece((ref Html h) => MoneyText.Write(ref h, PlanText.Num(n.Amount), n.Currency));
        return new ListRow(lead, new Piece((ref Html h) => h.Text(n.Label)), sub, amount) { Href = href };
    }
}

/// <summary>"Letzte Buchungen": the five newest booked rows, with the mark and the title of the list of Buchungen, the category and the day under them.</summary>
internal sealed class StartLast(IReadOnlyList<BookingDto> rows, DateOnly today, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        StartText.Open(ref h);
        new BlockTitle(new Piece((ref Html mw) => { if (title is not null) mw.Text(title); else mw.T("start.last"); })).Write(ref h);
        if (rows.Count > 0) new RowList(rows.Select(Row)).Write(ref h);
        StartText.Link(ref h, "/bookings", "start.last_all");
        h.Close(Tag.Section);
    }

    private IComponent Row(BookingDto b)
    {
        var row = new BRow(b, null, b.Currency, false);
        var sub = new Piece((ref Html h) =>
        {
            if (b.Names?.Category is { } category) { h.Text(category); h.Text(" · "); }
            if (b.Day is { } day) StartText.PastDay(ref h, day, today);
            if (b.Status == "pending") { h.Text(" · "); h.Open(Tag.Span); h.Class("bk-pending"u8); h.T("booking.pending"); h.Close(Tag.Span); }
        });
        return new ListRow(new Piece((ref Html h) => BookingRows.Lead(ref h, b)), new Piece((ref Html h) => BookingRows.Title(ref h, row)), sub, new Piece((ref Html h) => MoneyText.Write(ref h, b.Value, b.Currency))) { Href = "/bookings/" + b.Id };
    }
}
