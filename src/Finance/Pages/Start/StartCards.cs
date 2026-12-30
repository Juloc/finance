using System.Globalization;
using Base.Ui;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Hints;
using Finance.Start;
using Hint = Finance.Hints.Hint;

namespace Finance.Pages;

/// <summary>
/// How an amount reads on Start. With "Beträge verbergen" (<see cref="Hidden"/>) the server writes "•••• €" instead of every amount, so no amount is in the page at all and nothing flashes before a script could hide it.
/// </summary>
internal readonly record struct Amounts(bool Hidden)
{
    private const string Dots = "••••";

    public string Whole(in Html h, decimal amount, string currency) => Hidden ? Dots + " " + MoneyText.Sign(currency) : PlanText.Whole(h, amount, currency);

    public string Money(in Html h, decimal amount, string currency) => Hidden ? Dots + " " + MoneyText.Sign(currency) : PlanText.Money(h, amount, currency);

    /// <summary>An amount with its sign and colour, as a list shows it.</summary>
    public void Signed(ref Html h, decimal amount, string currency)
    {
        if (Hidden) Base.Ui.Money.Write(ref h, Dots + " " + MoneyText.Sign(currency), Base.Ui.MoneyTone.Zero);
        else MoneyText.Write(ref h, amount, currency);
    }
}

/// <summary>The heading above a card of the draft, and the link under it.</summary>
internal static class StartFrame
{
    /// <param name="keys">What can be done with the card, beside its name.</param>
    public static void Open(ref Html h, string? title, string key, string? cls = null, IComponent? keys = null)
    {
        h.Open(Tag.Section); h.Class("sp-card"u8); if (cls is not null) h.Class(cls);
        if ((title ?? h.Plain(key)).Length > 18) h.Class("sp-longtitle"u8);
        if (keys is not null) { h.Open(Tag.Div); h.Class("sp-title-row"u8); }
        h.Open(Tag.H2); h.Class("sp-title"u8); if (title is null) h.T(key); else h.Text(title); h.Close(Tag.H2);
        if (keys is not null) { keys.Write(ref h); h.Close(Tag.Div); }
    }

    public static void Close(ref Html h) => h.Close(Tag.Section);

    /// <summary>
    /// A picture on a card: as high as is usual, or, on a card with a height of its own (<paramref name="cells"/> steps of 40 px), all the room there is, more or less than usual. <paramref name="draw"/> gets the least height of
    /// the plot (what stands around it takes up to 290 px). A picture with a target line keeps that height (its names are placed by it); every other one fills the room.
    /// </summary>
    public static void Plot(ref Html h, int usual, int? cells, bool target, PlotOf draw)
    {
        h.Open(Tag.Div); h.Class("sp-plot"u8); if (usual > 230) h.Class("sp-plot-l"u8);
        // so low that the names of the colours would leave no picture: pointing at it still names them
        if (cells <= Low + 1) h.Class("sp-own-one"u8);
        draw(ref h, cells is { } n ? Math.Clamp(n * 40 - 290, 100, 400) : target ? usual : 100);
        h.Close(Tag.Div);
    }

    /// <summary>A quiet line under a picture; a low card leaves it away.</summary>
    public static void Note(ref Html h, string text) { h.Open(Tag.P); h.Class("muted"u8); h.Class("sp-note"u8); h.Text(text); h.Close(Tag.P); }

    /// <summary>Up to this many steps a card is low: the picture has the room of the names of its colours and of the link.</summary>
    public const int Low = 6;

    public delegate void PlotOf(ref Html h, int height);

    /// <summary>The rows of a card, each raised, in one tray.</summary>
    public static void Tray(ref Html h, IReadOnlyList<IComponent> rows)
    {
        h.Use("p/Tray.css");
        h.Open(Tag.Div); h.Class("sp-tray"u8);
        new RowList(rows).Write(ref h);
        h.Close(Tag.Div);
    }

    public static void More(ref Html h, string href, string key) => new MoreLink(href, key, Ic.Right).Write(ref h);

    /// <summary>"Dezember": the month by its name.</summary>
    public static string Month(in Html h, DateOnly day) => BudgetPieces.Month(h, day);
}

/// <summary>One figure as a card of its own: net worth, income, spending, what is left of this month, or what the accounts hold.</summary>
internal sealed class StartFigure(string kind, StartBoard board, Amounts amounts, string? title) : IComponent
{
    public void Write(ref Html h)
    {
        var b = board;
        var month = b.Months.Count > 0 ? b.Months[^1] : new StartMonthPoint(b.Today, 0, 0);
        var name = StartFrame.Month(h, b.Today);
        var before = StartFrame.Month(h, new DateOnly(b.Today.Year, b.Today.Month, 1).AddMonths(-1));
        var inMonth = h.Plain("start.t.in_month").Replace("{month}", name, StringComparison.Ordinal);
        var left = month.Income - month.Spending;
        var (icon, colour, href, value, sub) = kind switch
        {
            "worth" => ("coins", 6, "/wealth", b.Worth is { } worth ? amounts.Whole(h, worth, b.Currency) : "–",
                b.Worth is null ? h.Plain("start.t.incomplete") : b.WorthBefore is not { } was ? h.Plain("start.t.today")
                : h.Plain(b.Worth > was ? "start.t.more" : b.Worth < was ? "start.t.less" : "start.t.same").Replace("{amount}", amounts.Whole(h, Math.Abs(b.Worth.Value - was), b.Currency), StringComparison.Ordinal).Replace("{month}", before, StringComparison.Ordinal)),
            "income" => ("arrow-down", 2, "/analysis", amounts.Whole(h, month.Income, b.Currency), inMonth),
            "spending" => ("arrow-up", 5, "/analysis", amounts.Whole(h, month.Spending, b.Currency), Spent(h, month.Spending, inMonth)),
            "left" => ("wallet", 0, "/analysis", amounts.Whole(h, left, b.Currency),
                left < 0 ? h.Plain("start.t.over") : month.Income <= 0 ? inMonth
                : h.Plain("start.t.share").Replace("{percent}", Math.Round(left / month.Income * 100, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture), StringComparison.Ordinal)),
            _ => Held(h),
        };
        // a figure made with an old price says from which day it is
        if (kind is "worth" or "balance" && b.PriceOf is { } old) sub += " · " + WealthText.PriceOf(h.Texts, old);
        new FigureTile(icon, colour, title ?? h.Plain("start.w." + kind), value, sub, href).Write(ref h);
    }

    private string Spent(in Html h, decimal spending, string inMonth)
    {
        var less = board.SpendingBefore - spending;
        return board.SpendingBefore == 0 ? inMonth
            : h.Plain(less > 0 ? "start.t.less_by" : less < 0 ? "start.t.more_by" : "start.t.same_by")
                .Replace("{amount}", amounts.Whole(h, Math.Abs(less), board.Currency), StringComparison.Ordinal).Replace("{day}", BudgetPieces.Day(h, board.BeforeThrough), StringComparison.Ordinal);
    }

    // what the accounts that count have booked, in the report currency first, and what is free of it; another currency is named beside it, never added
    private (string Icon, int Colour, string Href, string Value, string Sub) Held(in Html h)
    {
        var sums = board.Held.OrderByDescending(s => s.Currency == board.Currency).ToList();
        if (sums.Count == 0) return ("bank", 0, "/accounts", "–", h.Plain("start.accounts_none"));
        var sub = h.Plain("start.balance_free").Replace("{amount}", amounts.Whole(h, sums[0].Free, sums[0].Currency), StringComparison.Ordinal);
        foreach (var other in sums.Skip(1)) sub += " · " + amounts.Whole(h, other.Booked, other.Currency);
        return ("bank", 0, "/accounts", amounts.Whole(h, sums[0].Booked, sums[0].Currency), sub);
    }
}

/// <summary>
/// "Wichtig": at most five of the hints there are, the most urgent first (their rank: a bank that needs the person, a budget, a deadline, then the rest), each with a mark, what it is about, a second line in words and its day or figure at the right.
/// </summary>
internal sealed class StartImportant(StartAnswer answer, StartBoard board, Amounts amounts, int rows, string? title) : IComponent
{
    /// <summary>The line about notifications on this device (<see cref="StartDeviceLine"/>); null for none.</summary>
    public bool? DeviceLine { get; init; }

    private sealed record Line(string Icon, int Colour, string Href, Draw Title, Draw? Sub, Draw? End);

    private delegate void Draw(ref Html h);

    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.imp");
        StartWindows.Use(ref h, answer.Hints);
        var items = answer.Hints.Items.Take(rows).ToList();
        if (items.Count == 0) new Muted("start.imp.none").Write(ref h);
        else
        {
            var list = new List<IComponent>();
            foreach (var hint in items)
            {
                var line = Of(h, hint);
                list.Add(new ListRow(new Avatar() { IconName = line.Icon, Cat = line.Colour, Square = true }, new Piece((ref Html w) => line.Title(ref w)),
                    line.Sub is { } sub ? new Piece((ref Html w) => sub(ref w)) : null, line.End is { } end ? [new Piece((ref Html w) => end(ref w))] : []) { Href = line.Href });
            }
            StartFrame.Tray(ref h, list);
        }
        if (answer.Hints.Incomplete) new Muted("start.hints_incomplete").Write(ref h);
        if (items.Count > 0 && DeviceLine is { } shown) new StartDeviceLine(shown).Write(ref h);
        StartFrame.Close(ref h);
    }

    private Line Of(in Html h, Hint hint)
    {
        var parts = hint.Key.Split(':');
        if (hint.Code == "hint.doubles")
        {
            var n = int.Parse(hint.Args["n"], CultureInfo.InvariantCulture);
            return new("repeat", 0, hint.Link, (ref Html w) => w.Plural("merge.stand_twice_n", n), null, null);
        }
        if (hint.Code == "hint.double")
            return new("repeat", 0, hint.Link, (ref Html w) => w.T("start.imp.double"),
                (ref Html w) => w.T("start.imp.double_sub", ("name", hint.Args["name"]), ("amount", amounts.Money(w, PlanText.Num(hint.Args["amount"]), hint.Args["currency"])), ("days", Days2(w, hint))), null);
        if (hint.Code is "hint.planned" or "hint.planned_late")
            return new(Ic.Calendar, 5, hint.Link, (ref Html w) => w.T(hint.Code == "hint.planned" ? "planned.is_it" : "start.imp.planned_late"),
                (ref Html w) => w.T("start.imp.planned_sub", ("name", hint.Args["name"]), ("amount", amounts.Money(w, PlanText.Num(hint.Args["amount"]), hint.Args["currency"]))), null);
        if (parts is ["budget", var budgetId, ..] && Guid.TryParseExact(budgetId, "N", out var bid) && board.AllBudgets.FirstOrDefault(x => x.Id == bid) is { } budget)
        {
            var sign = board.Budgets.FirstOrDefault(x => x.Row.Id == bid);
            var over = budget.State == "over";
            var (spent, effective) = (PlanText.Num(budget.Spent), PlanText.Num(budget.Effective));
            return new(sign?.Icon ?? "gauge", sign?.Colour ?? 1, hint.Link,
                (ref Html w) => w.T(over ? "start.imp.budget_over" : "start.imp.budget_near", "name", budget.Name),
                (ref Html w) =>
                {
                    w.T("start.imp.budget_sub", ("spent", amounts.Whole(w, spent, budget.Currency)), ("effective", amounts.Whole(w, effective, budget.Currency)));
                    if (budget.DaysLeft > 0) { w.Text(", "); w.T(budget.DaysLeft == 1 ? "start.imp.day_left" : "start.imp.days_left", "n", budget.DaysLeft.ToString(CultureInfo.InvariantCulture)); }
                },
                (ref Html w) => BudgetPieces.Tag(ref w, over ? "danger" : "warn", decimal.Round(budget.Percent, 0).ToString("0", CultureInfo.InvariantCulture) + " %"));
        }
        if (parts is ["contract", var contractId, _, var kind] && Guid.TryParseExact(contractId, "N", out var cid) && board.Contracts.FirstOrDefault(x => x.Id == cid) is { } contract)
        {
            var today = board.Today;
            if (kind == "deadline" && contract.CancelBy is { } by)
            {
                var days = by.DayNumber - today.DayNumber;
                var year = contract.RenewMonths == 12 || (contract.RenewMonths is null && contract.Cycle == "yearly" && contract.Interval == 1);
                return new("clock", 8, hint.Link,
                    (ref Html w) => w.T("start.imp.cancel", ("name", contract.Name), ("day", w.Plain("booking.short_day").Replace("{day}", by.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", StartFrame.Month(w, by), StringComparison.Ordinal))),
                    contract.AutoRenews ? (ref Html w) => w.T(year ? "start.imp.renews_year" : "start.imp.renews", "amount", amounts.Money(w, PlanText.Num(contract.PerYear), contract.Currency)) : null,
                    (ref Html w) => BudgetPieces.Tag(ref w, "warn", days == 0 ? w.Plain("start.imp.today") : w.Plain(days == 1 ? "start.imp.in_day" : "start.imp.in_days").Replace("{n}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
            }
            if (kind == "stopped" && contract.StoppedSince is { } since)
                return new("clock", 5, hint.Link, (ref Html w) => w.T("contracts.hint.stopped_t", "name", contract.Name),
                    (ref Html w) => w.T("contracts.hint.stopped_sub", ("month", ContractWords.Month(w, since, today)), ("amount", amounts.Money(w, PlanText.Num(contract.Amount), contract.Currency)), ("cycle", ContractWords.Rhythm(w, contract.Cycle, contract.Interval))),
                    (ref Html w) => w.Text(Days.Near(ref w, since)));
            if (kind == "missing" && contract.MissingSince is { } missed)
                return new("clock", 5, hint.Link, (ref Html w) => w.T("contracts.hint.missing_t", "name", contract.Name),
                    (ref Html w) =>
                    {
                        var amount = amounts.Money(w, PlanText.Num(contract.Amount), contract.Currency);
                        if (contract.Cycle == "weekly") w.T("contracts.hint.missing_week", ("amount", amount), ("cycle", ContractWords.Rhythm(w, contract.Cycle, contract.Interval)));
                        else w.T("contracts.hint.missing_day", ("amount", amount), ("day", contract.DueAnchor.Day.ToString(CultureInfo.InvariantCulture)));
                    },
                    (ref Html w) => w.Text(Days.Near(ref w, missed)));
        }
        if (parts is ["price", var changeId] && Guid.TryParseExact(changeId, "N", out var pid) && board.Changes.FirstOrDefault(x => x.Id == pid) is { } price)
        {
            var (from, to) = (PlanText.Num(price.OldAmount), PlanText.Num(price.NewAmount));
            var up = price.Percent >= 0;
            return new(up ? "arrow-up" : "arrow-down", 5, hint.Link,
                (ref Html w) => w.T(up ? "contracts.hint.dearer" : "contracts.hint.cheaper", "name", price.ContractName),
                (ref Html w) => w.T("contracts.hint.price_sub", ("to", amounts.Money(w, to, price.Currency)), ("from", amounts.Money(w, from, price.Currency)), ("month", StartFrame.Month(w, price.DetectedOn))),
                (ref Html w) =>
                {
                    w.Open(Tag.Span); w.Class("sp-change"u8); if (up) w.Class("sp-dearer"u8);
                    Icon.Write(ref w, up ? "arrow-up" : "arrow-down");
                    w.Text(amounts.Whole(w, Math.Abs(to - from), price.Currency));
                    w.Close(Tag.Span);
                });
        }
        if (hint.Code == "hint.short")
            return new("bank", 8, hint.Link, (ref Html w) => w.T("start.imp.short", "name", hint.Args["name"]),
                (ref Html w) => w.T("start.imp.short_sub", ("day", ContractWords.Near(w, DateOnly.ParseExact(hint.Args["day"], "yyyy-MM-dd", CultureInfo.InvariantCulture), board.Today)),
                    ("amount", amounts.Money(w, PlanText.Num(hint.Args["amount"]), hint.Args["currency"]))), (ref Html w) => BudgetPieces.Tag(ref w, "danger", w.Plain("start.imp.short_tag")));
        var (icon, colour) = parts[0] switch
        {
            "bank" => ("bank", 3), "transfers" => ("repeat", 0), "forecast" => ("chart", 8), "spending" => ("chart", 3), "tax" => ("file", 6), "rename" => ("link", 4), "contract" or "price" => ("clock", 5), _ => ("info", 9),
        };
        return new(icon, colour, hint.Link, (ref Html w) => Sentence(ref w, hint), null, null);
    }

    /// <summary>The days of the two bookings: "3. und 4. Dez.", one day once, two months each with its own.</summary>
    private static string Days2(in Html h, Hint hint)
    {
        var (first, second) = (DateOnly.ParseExact(hint.Args["day"], "yyyy-MM-dd", CultureInfo.InvariantCulture), DateOnly.ParseExact(hint.Args["day2"], "yyyy-MM-dd", CultureInfo.InvariantCulture));
        static string Fill(string text, DateOnly day, string month) => text.Replace("{day}", day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", month, StringComparison.Ordinal);
        var shortDay = h.Plain("booking.short_day");
        if (first == second) return Fill(shortDay, first, StartFrame.Month(h, first));
        if (first.Month == second.Month && first.Year == second.Year)
            return h.Plain("start.imp.double_same_month").Replace("{a}", first.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{b}", second.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", StartFrame.Month(h, first), StringComparison.Ordinal);
        return h.Plain("start.imp.double_days").Replace("{a}", Fill(shortDay, first, StartFrame.Month(h, first)), StringComparison.Ordinal).Replace("{b}", Fill(shortDay, second, StartFrame.Month(h, second)), StringComparison.Ordinal);
    }

    /// <summary>The sentence of a hint with its words filled in, its amounts hidden when the person wants that.</summary>
    private void Sentence(ref Html h, Hint hint) => h.Text(StartHintWords.Of(h, hint, amounts));
}

/// <summary>The script and the dialog of the base for the hints that open a window over Start.</summary>
internal static class StartWindows
{
    public static void Use(ref Html h, StartHints hints)
    {
        if (!hints.Items.Any(x => x.Code is "hint.double" or "hint.planned" or "hint.planned_late")) return;
        h.Use("c/DialogHost.js");
        h.Use("p/StartPage.js");
    }
}

/// <summary>The words of a hint as the sentence wants them: a day as dd.MM.yyyy, an amount with its currency sign, the name of the category.</summary>
internal static class StartHintWords
{
    public static string Of(in Html h, Hint hint, Amounts amounts)
    {
        var currency = hint.Args.GetValueOrDefault("currency", "EUR");
        // a count of one has its own text where the language needs it ("1 possible transfer is waiting"): the key with "_one", else the key itself
        var key = hint.Args.GetValueOrDefault("n") == "1" && h.Texts.TryGet(hint.Code + "_one", out _) ? hint.Code + "_one" : hint.Code;
        var text = h.Plain(key);
        foreach (var a in hint.Args)
        {
            if (a.Key == "categoryId") continue;
            var value = a.Value;
            if (a.Key == "day" && DateOnly.TryParseExact(a.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) value = PlanText.Day(d);
            else if (a.Key is "amount" or "usual" && PlanText.TryNum(a.Value, out var n)) value = amounts.Money(h, n, currency);
            else if (a.Key == "percent" && PlanText.TryNum(a.Value, out var share)) value = PlanText.Number(h.Texts.Language == "de", share, "0.#");
            text = text.Replace("{" + a.Key + "}", value, StringComparison.Ordinal);
        }
        return text;
    }
}

/// <summary>The budgets, the most urgent first: its mark, its name, what is left and a bar.</summary>
internal sealed class StartBudgets(StartBoard board, Amounts amounts, int rows, string? title) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "plan.budgets");
        if (board.Budgets.Count == 0) new Muted("start.budgets_none").Write(ref h);
        else
        {
            var list = new List<IComponent>();
            foreach (var line in board.Budgets.Take(rows))
            {
                var row = line.Row;
                var left = PlanText.Num(row.Left);
                list.Add(new ListRow(new Avatar(row.Name) { IconName = IconSprite.Has(line.Icon ?? "") ? line.Icon : "gauge", Cat = line.Colour, Square = true }, new Piece((ref Html w) =>
                {
                    // the bar draws a share, never the amounts: they would stand in its attributes
                    new Meter((double)Math.Clamp(row.Percent, 0, 100), 100)
                    {
                        Cat = line.Colour, Tone = row.State == "over" ? "danger" : "", LabelText = row.Name,
                        Text = w.Plain(left < 0 ? "budget.row_over" : "start.budget_left").Replace("{amount}", amounts.Whole(w, Math.Abs(left), row.Currency), StringComparison.Ordinal),
                    }.Write(ref w);
                }), null) { Href = "/budgets/" + row.Id });
            }
            StartFrame.Tray(ref h, list);
        }
        StartFrame.More(ref h, "/budgets", "start.budgets_all");
        StartFrame.Close(ref h);
    }
}

/// <summary>This month's spending by category, the largest first, each with a bar against the largest.</summary>
internal sealed class StartCategories(StartBoard board, Amounts amounts, int rows, string? title) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.cat", "sp-cats");
        if (board.Categories.Count == 0) new Muted("start.cat_none").Write(ref h);
        else
        {
            var most = board.Categories[0].Amount;
            var list = new List<IComponent>();
            foreach (var c in board.Categories.Take(rows))
            {
                var share = (double)Math.Round(c.Amount / most * 100, 0, MidpointRounding.AwayFromZero);
                list.Add(new ListRow(new Avatar(c.Name ?? "?") { IconName = c.Icon is { } sign && IconSprite.Has(sign) ? sign : "tag", Cat = c.Colour, Square = true }, new Piece((ref Html w) =>
                    new Meter(share, 100) { Cat = c.Colour, LabelText = c.Name ?? w.Plain("start.cat_without"), Text = amounts.Whole(w, c.Amount, board.Currency) }.Write(ref w)), null) { Href = "/analysis" });
            }
            StartFrame.Tray(ref h, list);
        }
        StartFrame.More(ref h, "/analysis", "start.analysis");
        StartFrame.Close(ref h);
    }
}

/// <summary>
/// Income and spending of twelve months in one chart (the base's columns in grooves), above it what is left of this month and, in red words, the newest earlier month that spent more than came in.
/// With the amounts hidden the chart draws shares of its highest column and its axis has no numbers.
/// </summary>
internal sealed class StartFlow(StartBoard board, Amounts amounts, string? title, string id, int? cells = null) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.flow", "sp-flow");
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
        var months = board.Months;
        if (months.Count == 0 || months.All(m => m.Income == 0 && m.Spending == 0)) new EmptyState(Ic.Clock, "start.flow_none") { Compact = true }.Write(ref h);
        else
        {
            var now = months[^1];
            var left = now.Income - now.Spending;
            h.Open(Tag.P); h.Class("sp-flow-head"u8);
            h.Open(Tag.B); h.Class(left < 0 ? "sp-minus"u8 : "sp-plus"u8); h.Text((left > 0 ? "+" : left < 0 ? "−" : "") + amounts.Whole(h, Math.Abs(left), board.Currency)); h.Close(Tag.B);
            h.Open(Tag.Span); h.T(left < 0 ? "start.flow_minus" : "start.flow_left", "month", StartFrame.Month(h, now.Month)); h.Close(Tag.Span);
            if (months.SkipLast(1).LastOrDefault(m => m.Spending > m.Income) is { } red)
            {
                h.Open(Tag.Span); h.Class("sp-minus"u8); h.Class("sp-flow-more"u8); h.T("start.flow_over", ("month", StartFrame.Month(h, red.Month)), ("amount", amounts.Whole(h, red.Spending - red.Income, board.Currency))); h.Close(Tag.Span);
            }
            h.Close(Tag.P);
            StartFrame.Plot(ref h, 190, cells, false, (ref Html w, int high) => new MonthsChart(id, [.. months.Select(m => new MonthFlow(m.Month, m.Income, m.Spending))], board.Currency, amounts) { Height = high }.Write(ref w));
        }
        if (cells is null or > StartFrame.Low) StartFrame.More(ref h, "/analysis", "start.analysis");
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }
}

/// <summary>The net worth over twelve months as a plate. With the amounts hidden it draws shares and its axis has no numbers.</summary>
internal sealed class StartWorthLine(StartBoard board, Amounts amounts, string? title, string id, int? cells = null) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.worth", "sp-worth");
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
        var known = board.WorthLine.Where(p => p.Total is not null).ToList();
        if (known.Count < 2) new EmptyState(Ic.Clock, "start.worth_none") { Compact = true }.Write(ref h);
        else
        {
            var top = amounts.Hidden ? Math.Max(1, known.Max(p => p.Total!.Value)) : 0;
            // from the first month that is known: a later one that is not stays a gap, and a plate has no gaps, so the course is a line then
            var from = board.WorthLine.SkipWhile(p => p.Total is null).ToList();
            var gaps = from.Any(p => p.Total is null);
            var points = new Base.Ui.ChartPoint[from.Count];
            for (var i = 0; i < points.Length; i++)
                points[i] = new(BudgetPieces.ShortMonth(h, from[i].Month), [from[i].Total is { } total ? Math.Max(0, amounts.Hidden ? (double)Math.Round(total / top * 100, 0) : (double)total) : double.NaN]);
            var german = h.Texts.Language == "de";
            var hidden = amounts.Hidden;
            StartFrame.Plot(ref h, 270, cells, false, (ref Html w, int high) => new Chart(id, [ChartSeries.Keyed("nav.wealth") with { Cat = 6 }], points)
            {
                Kind = gaps ? ChartKind.Lines : ChartKind.Area, AreaForm = AreaForm.Plate, Height = high, Format = v => hidden ? "" : PlanText.Number(german, (decimal)v, "#,##0"),
            }.Write(ref w));
            if (board.WorthComputed) StartFrame.Note(ref h, h.Plain("start.worth_computed"));
            if (board.PriceOf is { } old) StartFrame.Note(ref h, WealthText.PriceOf(h.Texts, old));
        }
        if (cells is null or > StartFrame.Low) StartFrame.More(ref h, "/wealth", "nav.wealth");
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }
}
