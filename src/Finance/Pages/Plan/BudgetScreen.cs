using System.Globalization;
using Base.Core;
using Base.Ui;
using Finance.Budgets;

namespace Finance.Pages;

/// <summary>
/// One budget to read (draft "Budget A"): what is left and per day, the spending since the period began against an even course, the bookings it counts, the last periods, where the
/// money went and what counts. A phone shows them in this order, a computer in three columns.
/// </summary>
internal sealed class BudgetScreen(BudgetDetail detail, bool write, Finance.Banks.BankPictures pictures) : IComponent
{
    private const int Shown = 50;

    private BudgetRow B => detail.Row;
    private BudgetPeriodLook Look => detail.Look!;
    private string Here => "/budgets/" + B.Id;

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css);
        h.Open(Tag.Div); h.Class("bo"u8);
        h.Open(Tag.Div); h.Class("bg-col"u8); h.Class("bo-head"u8); Head(ref h); Course(ref h); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bg-col"u8); h.Class("bo-list"u8); Bookings(ref h); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bg-col"u8); h.Class("bo-rest"u8); if (B.Period != "project") Periods(ref h); Rests(ref h); Where(ref h); Counts(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Open(ref Html h, string title, string? right = null)
    {
        h.Open(Tag.Div); h.Class("bg-block"u8);
        h.Open(Tag.H2); h.Class("bg-title"u8);
        h.Open(Tag.Span); h.Text(title); h.Close(Tag.Span);
        if (right is not null) { h.Open(Tag.B); h.Text(right); h.Close(Tag.B); }
        h.Close(Tag.H2);
    }

    private static void Card(ref Html h) { h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); }
    private static void EndCard(ref Html h) { h.Close(Tag.Section); h.Close(Tag.Div); }

    private void Head(ref Html h)
    {
        var (left, currency, cat) = (PlanText.Num(B.Left), B.Currency, BudgetPieces.Colour(B.Id, Look.Sign));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("bo-card"u8);
        h.Open(Tag.Div); h.Class("bo-top"u8);
        h.Open(Tag.Span); h.Class("bo-sign"u8); BudgetPieces.Sign(ref h, B.Name, B.Id, Look.Sign, AvatarSize.PageHead); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("bo-who"u8);
        h.Open(Tag.H2); h.Text(B.Name); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("muted"u8); h.Text(BudgetPieces.Span(h, B.PeriodStart, B.PeriodEnd)); new AccountMarks(B.Scope.Accounts, Look.Faces, pictures) { NameOne = true }.Write(ref h); h.Close(Tag.Span);
        h.Close(Tag.Div);
        BudgetPieces.State(ref h, B.State);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bg-big"u8);
        // a tap on the figure opens the overview of the bookings it is made of
        h.Open(Tag.A); h.Set(Attr.Href, "/overview?budget=" + B.Id.ToString("D"));
        h.Open(Tag.B); if (left < 0) h.Class("bg-red"u8); h.Text(BudgetPieces.Short(h, Math.Abs(left), currency)); h.Close(Tag.B);
        h.Close(Tag.A);
        h.Open(Tag.Span);
        if (left < 0) { h.Class("bg-red"u8); h.T("budget.over_word"); }
        else if (B.DaysLeft <= 0) h.T("budget.left_word");
        else h.T(B.DaysLeft == 1 ? "budget.left_one" : "budget.left_days", "days", B.DaysLeft.ToString(CultureInfo.InvariantCulture));
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        BudgetPieces.Meter(ref h, B, cat);
        h.Open(Tag.Div); h.Class("bo-two"u8);
        Figure(ref h, PlanText.Money(h, B.PerDay is { } perDay ? PlanText.Num(perDay) : 0, currency), "budget.per_day_possible");
        var passed = Look.Days.Count;
        Figure(ref h, PlanText.Money(h, passed == 0 ? 0 : Math.Round(PlanText.Num(B.Spent) / passed, 2, MidpointRounding.AwayFromZero), currency), "budget.per_day_sofar");
        h.Close(Tag.Div);
        BudgetPieces.Notes(ref h, B);
        h.Close(Tag.Section);
    }

    private static void Figure(ref Html h, string value, string key)
    {
        h.Open(Tag.Div); h.Open(Tag.B); h.Text(value); h.Close(Tag.B); h.Open(Tag.Span); h.Class("muted"u8); h.T(key); h.Close(Tag.Span); h.Close(Tag.Div);
    }

    /// <summary>"Seit Monatsanfang": the spending added up day by day against the same amount spread evenly over the period.</summary>
    private void Course(ref Html h)
    {
        // one day makes no course: what was spent on it stands beside it
        if (Look.Days.Count < 2 && PlanText.Num(B.Spent) > 0) return;
        Open(ref h, h.Plain(B.Period == "monthly" ? "budget.since_month" : "budget.since_start"));
        Card(ref h);
        if (Look.Days.Count < 2 || Look.Days.All(d => d.Spent == 0)) new EmptyState(Ic.Clock, "budget.course_none") { Compact = true }.Write(ref h);
        else
        {
            var effective = PlanText.Num(B.Effective);
            var days = B.PeriodEnd.DayNumber - B.PeriodStart.DayNumber + 1;
            var points = new Base.Ui.ChartPoint[Look.Days.Count];
            for (var i = 0; i < points.Length; i++)
            {
                var (day, spent) = Look.Days[i];
                var even = Math.Round(Math.Max(0, effective) * (day.DayNumber - B.PeriodStart.DayNumber + 1) / days, 2, MidpointRounding.AwayFromZero);
                var name = i == points.Length - 1 ? BudgetPieces.Day(h, day) : day.Day.ToString(CultureInfo.InvariantCulture) + ".";
                points[i] = new(name, [(double)even, (double)spent], BudgetPieces.Day(h, day));
            }
            var (language, currency) = (h.Texts.Language, B.Currency);
            new Chart("budget-course", [ChartSeries.Keyed("budget.even") with { Cat = 9 }, ChartSeries.Keyed("budget.legend_spent") with { Cat = BudgetPieces.Colour(B.Id, Look.Sign) }], points)
            { Bare = true, Legend = ChartLegend.UnderReversed, AreaForm = AreaForm.Band, Height = 210, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref h);
        }
        EndCard(ref h);
    }

    private void Bookings(ref Html h)
    {
        Open(ref h, h.Plain("budget.bookings"), PlanText.Money(h, -PlanText.Num(B.Spent), B.Currency));
        if (Look.Bookings.Count == 0)
        {
            Card(ref h);
            new EmptyState(Ic.List, "budget.counted_none") { Compact = true }.Write(ref h);
            EndCard(ref h);
            return;
        }
        h.Open(Tag.Div); h.Class("bg-tray"u8); h.Class("bo-rows"u8);
        var currency = B.Currency;
        new RowList([.. Look.Bookings.Take(Shown).Select(c => new ListRow(
            new Piece((ref Html w) => BookingRows.Lead(ref w, c.Booking)),
            new Piece((ref Html w) => w.Text(c.Booking.Counterparty.Length > 0 ? BookingRows.Name(c.Booking) : c.Booking.PurposeShown)),
            new Piece((ref Html w) =>
            {
                if (c.Booking.Day is { } day) w.Text(BudgetPieces.Day(w, day));
                if (c.Booking.Names?.Account is { } account) { w.Text(" · "); AccountMark.Line(ref w, Look.Faces.GetValueOrDefault(c.Booking.AccountId), account, pictures); }
            }),
            [new Piece((ref Html w) => MoneyText.Write(ref w, c.Amount, currency, plusSign: true))]) { Href = "/bookings/" + c.Booking.Id })]).Write(ref h);
        h.Close(Tag.Div);
        if (Look.Count > Shown)
        {
            h.Open(Tag.P); h.Class("bo-more"u8);
            h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("sm"u8); h.Set(Attr.Href, "/overview?budget=" + B.Id.ToString("D"));
            h.T("budget.all_bookings", "n", Look.Count.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.A);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }

    private void Periods(ref Html h)
    {
        Open(ref h, h.Plain(B.Period == "monthly" ? "budget.months" : "budget.periods"));
        Card(ref h);
        var amount = PlanText.Num(B.Amount);
        var months = Look.Months.SkipWhile(m => !m.Ran || m.Spent == 0).ToList();
        if (months.Count == 0) new EmptyState(Ic.Clock, "budget.history_none") { Compact = true }.Write(ref h);
        else
        {
            var bars = new List<LimitBar>();
            foreach (var m in Look.Months) bars.Add(new(BudgetPieces.PeriodName(h, B.Period, m.Start), m.Ran ? amount : 0, m.Spent));
            new LimitChart("budget-periods", bars, 130, BudgetPieces.Colour(B.Id, Look.Sign)).Write(ref h);
            Sentence(ref h, amount);
        }
        EndCard(ref h);
    }

    /// <summary>"November 62 € und Juli 10 € drüber, im Schnitt 334 €": the closed periods in words.</summary>
    private void Sentence(ref Html h, decimal amount)
    {
        var closed = Look.Months.Take(Look.Months.Count - 1).SkipWhile(m => m.Spent == 0).Where(m => m.Ran).ToList();
        if (closed.Count == 0) return;
        var average = BudgetPieces.Short(h, Math.Round(closed.Average(m => m.Spent), 2, MidpointRounding.AwayFromZero), B.Currency);
        var over = closed.Where(m => m.Spent > amount).OrderByDescending(m => m.Spent - amount).Take(2).ToList();
        var names = new List<string>();
        foreach (var m in over) names.Add((B.Period == "monthly" ? BudgetPieces.Month(h, m.Start) : BudgetPieces.PeriodName(h, B.Period, m.Start)) + " " + BudgetPieces.Short(h, m.Spent - amount, B.Currency));
        h.Open(Tag.P); h.Class("bg-note"u8); h.Class("bo-sentence"u8);
        h.T(over.Count == 0 ? "budget.never_over" : "budget.over_list", ("list", string.Join(" " + h.Plain("budget.and") + " ", names)), ("average", average));
        h.Close(Tag.P);
    }

    /// <summary>"Wo": the merchants with their sums, from the bookings above.</summary>
    private void Where(ref Html h)
    {
        var places = Look.Bookings.GroupBy(c => c.Booking.Counterparty.Length > 0 ? BookingRows.Name(c.Booking) : c.Booking.PurposeShown, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Name: g.Key, Sum: -g.Sum(c => c.Amount), Count: g.Count())).Where(p => p.Sum > 0).OrderByDescending(p => p.Sum).Take(6).ToList();
        if (places.Count == 0) return;
        Open(ref h, h.Plain("budget.where"));
        Card(ref h);
        h.Open(Tag.Ul); h.Class("bo-where"u8); h.Class("cat-" + BudgetPieces.Colour(B.Id, Look.Sign).ToString(CultureInfo.InvariantCulture));
        foreach (var p in places)
        {
            h.Open(Tag.Li); h.Open(Tag.I); h.Close(Tag.I);
            h.Open(Tag.Span);
            var name = p.Name.Length > 0 ? p.Name : h.Plain("booking.no_name");
            if (p.Count > 1) h.T("budget.where_n", ("name", name), ("n", p.Count.ToString(CultureInfo.InvariantCulture))); else h.Text(name);
            h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(PlanText.Money(h, p.Sum, B.Currency)); h.Close(Tag.B);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (Look.Count > Look.Bookings.Count) { h.Open(Tag.P); h.Class("bg-note"u8); h.T("budget.where_newest", "n", Look.Bookings.Count.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.P); }
        EndCard(ref h);
    }

    /// <summary>What the closed periods gave to the savings goal, each with its way back.</summary>
    private void Rests(ref Html h)
    {
        if (detail.Rests.Count == 0) return;
        Open(ref h, h.Plain("budget.rests"));
        Card(ref h);
        h.Open(Tag.Ul); h.Class("bo-rests"u8);
        foreach (var r in detail.Rests)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Span); h.Text(B.Period == "monthly" ? BudgetPieces.Month(h, r.PeriodStart) + " " + r.PeriodStart.Year.ToString(CultureInfo.InvariantCulture) : h.Plain("budget.valid_from").Replace("{day}", PlanText.Day(r.PeriodStart), StringComparison.Ordinal)); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(PlanText.Money(h, r.Amount, B.Currency)); h.Close(Tag.B);
            if (write) new Form(Here, new HiddenField("rest", r.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), new Button("budget.rest_back", ButtonKind.Quiet) { IconName = Ic.Undo }) { Layout = "" }.Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        EndCard(ref h);
    }

    /// <summary>"Zählt dazu": what counts, the carry and from when it holds. A row of the scope opens its choice.</summary>
    private void Counts(ref Html h)
    {
        var n = detail.Names;
        Open(ref h, h.Plain("budget.counts"));
        Card(ref h);
        h.Open(Tag.Dl); h.Class("bo-facts"u8);
        var all = h.Plain("budget.all");
        foreach (var (kind, names) in new[] { ("categories", n.Categories), ("accounts", n.Accounts), ("merchants", n.Merchants), ("collections", n.Collections) })
        {
            // collections only when the budget names some; else the way to choose them stands in the menu of the page
            if (kind == "collections" && names.Count == 0) continue;
            Fact(ref h, kind == "categories" && names.Count == 1 ? "budget.fact.category" : "budget.scope." + kind, names.Count == 0 ? all : string.Join(", ", names), write ? Here + "/scope/" + kind : null);
        }
        if (B.Period != "project")
        {
            Fact(ref h, "budget.rest", B.Carry is "positive" or "full"
                ? B.CarryCap is { } cap ? h.Plain("budget.rest_is.capped").Replace("{amount}", BudgetPieces.Short(h, PlanText.Num(cap), B.Currency), StringComparison.Ordinal) : h.Plain("budget.rest_is.collect")
                : detail.GoalName is { } goal ? h.Plain("budget.rest_is.goal").Replace("{name}", goal, StringComparison.Ordinal) : h.Plain("budget.rest_is.none"), detail.GoalName is null || B.RestGoalId is not { } to ? null : "/goals/" + to);
            Fact(ref h, "budget.over_is", h.Plain(B.Carry is "negative" or "full" ? "budget.over_is.off" : "budget.over_is.none"), null);
        }
        if (B.Period != "monthly") Fact(ref h, "budget.period", h.Plain("budget.period." + B.Period), null);
        var holds = (B.StartsOn, B.EndsOn) switch
        {
            (null, null) => h.Plain("budget.valid_open"),
            ({ } from, null) => h.Plain("budget.valid_from").Replace("{day}", PlanText.Day(from), StringComparison.Ordinal),
            (null, { } to) => h.Plain("budget.valid_until").Replace("{day}", PlanText.Day(to), StringComparison.Ordinal),
            ({ } from, { } to) => PlanText.Day(from) + " – " + PlanText.Day(to),
        };
        Fact(ref h, "budget.valid", holds, null);
        h.Close(Tag.Dl);
        EndCard(ref h);
    }

    private static void Fact(ref Html h, string key, string value, string? href)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
        h.Open(Tag.Dd);
        if (href is null) h.Text(value);
        else { h.Open(Tag.A); h.Set(Attr.Href, href); h.Text(value); h.Close(Tag.A); }
        h.Close(Tag.Dd);
        h.Close(Tag.Div);
    }
}
