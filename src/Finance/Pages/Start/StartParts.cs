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
    public static void Link(ref Html h, string href, string key, string? icon = null)
    {
        new MoreLink(href, key, icon ?? Ic.Right).Write(ref h);
    }
}

/// <summary>"Verfügbar": the money that is available now as one big figure, under it what is expected by the end of the month and the net worth, and the net worth of 90 days as a line. The whole card opens the forecast (or the wealth page when there is no forecast).</summary>
internal sealed class StartHero(StartAnswer a, Amounts amounts) : IComponent
{
    public void Write(ref Html h)
    {
        var (available, wealth) = (a.Available, a.Wealth);
        if (available is null && wealth is null) return;
        h.Open(Tag.A); h.Class("start-hero"u8); h.Set(Attr.Href, available is not null ? "/forecast" : "/wealth");
        var line = new Piece((ref Html w) =>
        {
            var first = true;
            if (available is { EndOfMonth: { } end }) { first = false; w.T("start.until_month_end", "amount", amounts.Money(w, PlanText.Num(end), available.Currency)); }
            if (available is not null && wealth is not null)
            {
                if (!first) w.Text("\u00a0· ");
                first = false;
                w.T("start.wealth_short", "amount", amounts.Whole(w, PlanText.Num(wealth.Today.Total.Amount), wealth.Today.Currency));
            }
            // the whole card is the link; the word says where it leads (a link inside a link is not allowed, so it is a look, not a second anchor). It stands last: between two parts it read as two dots
            if (available is not null) { if (!first) w.Text("\u00a0· "); w.Open(Tag.Span); w.Class("start-hero-link"u8); w.T("start.outlook"); Icon.Write(ref w, Ic.Right); w.Close(Tag.Span); }
        });
        var figure = new Piece((ref Html w) =>
        {
            if (available is not null) w.Text(amounts.Money(w, PlanText.Num(available.Now), available.Currency));
            else if (amounts.Hidden) w.Text(amounts.Whole(w, 0, wealth!.Today.Currency));
            else WealthText.Total(ref w, wealth!.Today.Total);
        });
        var foot = new Piece((ref Html w) =>
        {
            if (available is { Incomplete: true } && available.Missing.Count > 0) { new Muted(new Piece((ref Html mw) => { mw.T("forecast.missing", "what", string.Join(", ", available.Missing)); })).Write(ref w); }
            if (wealth is { Spark.Count: > 0 } && !amounts.Hidden) new Spark([.. wealth.Spark.Select(s => (double)PlanText.Num(s))]) { LabelKey = "start.spark_label", Min = null }.Write(ref w);
        });
        new HeroCard(new T(available is not null ? "start.available" : "nav.wealth"), new NumberTrio(new TrioItem(figure, available is not null ? line : new T("start.wealth_only")))) { Foot = foot }.Write(ref h);
        h.Close(Tag.A);
    }
}

/// <summary>The hints as a row of chips under the hero: the sentence of the hint with its words filled in, a mark by its rank, and the link to where it is handled. A chip wraps to a second line and is never cut.</summary>
internal sealed class StartHintChips(Finance.Start.StartHints hints, Amounts amounts, int rows = 5) : IComponent
{
    /// <summary>The line about notifications on this device (<see cref="StartDeviceLine"/>); null for none.</summary>
    public bool? DeviceLine { get; init; }

    public void Write(ref Html h)
    {
        StartWindows.Use(ref h, hints);
        h.Open(Tag.Div); h.Class("sp-hints"u8);
        if (hints.Items.Count > 0)
        {
            // no swipe: a hint is read, and a strip cut its words off at the edge of a phone
            var chips = new List<Chip>();
            foreach (var hint in hints.Items.Take(rows))
            {
                var text = StartHintWords.Of(h, hint, amounts);
                // an overdrawn budget is red (the base's danger chip)
                chips.Add(new Chip(hint.Link, null, Text: text, IconName: hint.Rank is HintRules.Bank or HintRules.Short or HintRules.Over ? Ic.Alert : Ic.Info, Tone: hint.Rank == HintRules.Over ? "danger" : null));
            }
            new Chips("start.hints", [.. chips]) { Wrap = true }.Write(ref h);
        }
        if (hints.Incomplete) { new Muted("start.hints_incomplete").Write(ref h); }
        if (hints.Items.Count > 0 && DeviceLine is { } shown) new StartDeviceLine(shown).Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>"{Monat} bis heute": a bar for the share of the spending in the income (only to look at), the three figures, the change of the spending against the same days of the month before, and the budgets that are near or over.</summary>
internal sealed class StartMonth(StartAnswer a, DateOnly today, Amounts amounts, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        if (a.ThisMonth is not { } month) return;
        var f = month.Figures;
        StartFrame.Open(ref h, title ?? h.Plain("start.month_to_date").Replace("{month}", h.Plain("day.mon." + today.Month.ToString(CultureInfo.InvariantCulture)), StringComparison.Ordinal), "start.month_to_date");
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Class("start-month"u8);
        var (income, spending) = (PlanText.Num(f.Income.Amount), PlanText.Num(f.Spending.Amount));
        // three long figures do not stand side by side in a narrow card
        if (amounts.Whole(h, income, f.Income.Currency).Length > 8 || amounts.Whole(h, spending, f.Spending.Currency).Length > 8) h.Class("sp-figlong"u8);
        if (income > 0)
        {
            new Meter((double)Math.Min(100m, spending / income * 100m), 100)
            {
                LabelKey = "start.month_bar", Tone = spending > income ? "danger" : "",
                // the bar says in words what it is: the share of the income that is spent (it was bare, and full as soon as the spending reached the income)
                // more spent than came in: a percent far above 100 says nothing (a small income in mid-month gave "3723 %"), the words do
                Text = spending > income ? h.Plain("start.month_bar_over")
                    : h.Plain("start.month_bar_text").Replace("{percent}", decimal.Round(spending / income * 100m, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture), StringComparison.Ordinal),
            }.Write(ref h);
        }
        var items = new List<TrioItem>
        {
            // each figure opens the overview of the bookings it sums: the counted rows of the month so far (the spending without what is set aside), as the analysis counts them
            new(new Piece((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, MonthRows(month.Period, "in", false)); Base.Ui.Money.Write(ref w, amounts.Whole(w, income, f.Income.Currency), Base.Ui.MoneyTone.In); w.Close(Tag.A); }), new T("start.in")),
            new(new Piece((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, MonthRows(month.Period, "out", true)); w.Text(amounts.Whole(w, spending, f.Spending.Currency)); w.Close(Tag.A); }), new T("start.out")),
        };
        // a rate below −100 % (spent more than twice the income, as early in a month before the salary) says nothing: it is left out (DECISIONS)
        if (f.SavingsRate is { } rate && PlanText.TryNum(rate, out var r) && r >= -1m)
            items.Add(new(new Piece((ref Html w) => w.Text(decimal.Round(r * 100, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " %")), new T("start.rate")));
        new NumberTrio([.. items]).Write(ref h);
        if (month.Change?.Spending is { } change && PlanText.TryNum(change, out var diff))
        {
            h.Open(Tag.P); h.Class("rm"u8);
            h.Text(diff > 0 ? "↑ " : diff < 0 ? "↓ " : ""); h.Text(amounts.Whole(h, Math.Abs(diff), f.Spending.Currency)); h.Text(" · "); h.T("start.same_days");
            h.Close(Tag.P);
        }
        if (a.Budgets.Count > 0) new RowList(a.Budgets.Select(b => Budget(b, amounts))).Write(ref h);
        StartText.Link(ref h, "/analysis", "start.analysis");
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }

    private static string MonthRows(PeriodDto period, string direction, bool notSavings) =>
        BookingsAddress.Href("/overview", new Finance.Bookings.BookingsQuery(null, null, direction, period.From, period.Through, null, null, null, null, false, false, true, true, false, null, notSavings));

    /// <summary>A budget that is near or over: its meter in the tone of its state, "{Percent} % · noch {Left}".</summary>
    private static IComponent Budget(BudgetTile b, Amounts amounts) => new ListRow(new Lead("cart", b.State == "over" ? "d" : null), new Piece((ref Html h) => h.Text(b.Name)), null)
    {
        Href = "/budgets/" + b.Id,
        Danger = b.State == "over",
        Extra = [new Piece((ref Html h) => new Meter((double)Math.Min(100m, b.Percent), 100)
        {
            Tone = b.State == "over" ? "danger" : "warn", LabelText = b.Name,
            // an over-spent budget says how much it is over, never "left"
            Text = h.Plain(b.State == "over" ? "start.budget_over" : "start.budget_percent").Replace("{percent}", decimal.Round(b.Percent, 0).ToString("0", CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{left}", amounts.Whole(h, Math.Abs(PlanText.Num(b.Left)), b.Currency), StringComparison.Ordinal),
        }.Write(ref h))],
    };
}

/// <summary>"Als Nächstes · 7 Tage": what comes in the next seven days from the rows StartService gives (contracts, pending bookings, budgets), each with its day, its mark, its words and its amount.</summary>
internal sealed class StartNext(StartAnswer a, DateOnly today, Amounts amounts, int count = 5, int days = 7, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = a.Next.Where(n => n.Day <= today.AddDays(days)).Take(count).ToList();
        StartFrame.Open(ref h, title ?? (days == 7 ? h.Plain("start.w.upcoming") : h.Plain("start.next_days").Replace("{n}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)), "start.w.upcoming", "start-next");
        if (rows.Count == 0) { new Muted(new Piece((ref Html mw) => { if (days == 7) mw.T("start.next_none"); else mw.T("start.next_none_days", "n", days.ToString(CultureInfo.InvariantCulture)); })).Write(ref h); }
        else StartFrame.Tray(ref h, [.. rows.Select(Row)]);
        StartFrame.More(ref h, "/bookings", "start.next_all");
        StartFrame.Close(ref h);
    }

    /// <summary>The day in two short lines, always as wide: which day it is (today, tomorrow, else the weekday) over its date, so every sign after it stands under the one before.</summary>
    private void Day(ref Html h, DateOnly day)
    {
        h.Open(Tag.Span); h.Class("sn-day"u8);
        h.Open(Tag.B); h.T((day.DayNumber - today.DayNumber) switch { 0 => "contracts.today", 1 => "contracts.tomorrow", -1 => "start.day_yesterday", _ => "wdays." + (day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek).ToString(CultureInfo.InvariantCulture) }); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(BudgetPieces.Day(h, day)); h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    private IComponent Row(NextTile n)
    {
        var href = (n.Source == ExpectedGenerator.BudgetSource ? "/budgets/" : n.Source == ExpectedGenerator.PendingSource ? "/bookings/" : n.Source == ExpectedGenerator.PlannedSource ? "/planned/" : n.Source == ExpectedGenerator.CardSource ? "/accounts/" : "/contracts/") + n.RefId + (n.Source == ExpectedGenerator.CardSource ? CardWords.Part : "");
        var lead = new Piece((ref Html h) =>
        {
            Day(ref h, n.Day);
            new Lead(n.Source == ExpectedGenerator.BudgetSource ? "cart" : Ic.Clock).Write(ref h);
        });
        var sub = new Piece((ref Html h) =>
        {
            h.T(n.Source == ExpectedGenerator.BudgetSource ? "booking.budget_mark" : n.Source == ExpectedGenerator.PendingSource ? "booking.pending" : n.Source == ExpectedGenerator.PlannedSource ? "booking.planned_mark" : n.Source == ExpectedGenerator.CardSource ? "booking.card_mark" : "booking.contract_mark");
            if (n.CancelBy is { } by) { h.Text(" · "); h.T("start.cancel_by", "day", PlanText.Day(by)); }
            if (n.Late) { h.Text(" · "); h.T("start.missing"); }
        });
        var amount = new Piece((ref Html h) => amounts.Signed(ref h, PlanText.Num(n.Amount), n.Currency));
        return new ListRow(lead, new Piece((ref Html h) => h.Text(n.Label)), sub, amount) { Href = href };
    }
}

/// <summary>"Letzte Buchungen": the five newest booked rows, with the mark and the title of the list of Buchungen, the category and the day under them.</summary>
internal sealed class StartLast(IReadOnlyList<BookingDto> rows, DateOnly today, Amounts amounts, string? title = null) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.w.recent");
        if (rows.Count > 0) StartFrame.Tray(ref h, [.. rows.Select(Row)]);
        StartFrame.More(ref h, "/bookings", "start.last_all");
        StartFrame.Close(ref h);
    }

    private IComponent Row(BookingDto b)
    {
        var row = new BRow(b, null, b.Currency, false);
        var sub = new Piece((ref Html h) =>
        {
            if (b.Names?.Category is { } category) { h.Text(category); h.Text(" · "); }
            if (b.Day is { } day) StartText.PastDay(ref h, day, today);
            if (b.Status == "pending") { h.Text(" · "); Badge.Write(ref h, "booking.pending", BadgeKind.Wait); }
        });
        return new ListRow(new Piece((ref Html h) => BookingRows.Lead(ref h, b)), new Piece((ref Html h) => BookingRows.Title(ref h, row)), sub, new Piece((ref Html h) => amounts.Signed(ref h, b.Value, b.Currency))) { Href = "/bookings/" + b.Id };
    }
}
