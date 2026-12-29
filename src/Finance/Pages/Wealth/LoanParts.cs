using System.Globalization;
using Base.Ui;
using Finance.Loans;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the page of one loan is made of, as read once.</summary>
internal sealed record LoanView(LoanRow Loan, IReadOnlyList<ChoiceName> Accounts, LoanOverview? Overview, DateOnly Today, bool Write)
{
    public Finance.Banks.BankPictures? Pictures { get; init; }
    public string ExtraText { get; init; } = "";
    public string ExtraOn { get; init; } = "";
    public bool ExtraWrong { get; init; }
    public ExtraEffect? Effect { get; init; }

    /// <summary>The year of the plan that is asked for open (<c>?year=</c>).</summary>
    public int? Year { get; init; }

    /// <summary>The look of the page (<see cref="Looks"/>); null is the page as it was.</summary>
    public string? Look { get; init; }

    /// <summary>"Mehr zahlen" with every payment and not only once.</summary>
    public bool Every { get; init; }

    /// <summary>An address of this page (or of one of its windows) with the look kept.</summary>
    public string Kept(string address) => Looks.With(address, Look);

    public string Here => "/wealth/loans/" + Loan.Id;

    public decimal? Open => Overview?.DebtToday ?? (Loan.Debt is { } d ? PlanText.Num(d.Amount) : null);

    /// <summary>What was borrowed: the original amount when the person gave it, else the first debt that was stated.</summary>
    public decimal? Borrowed => Loan.OriginalAmount is { } original ? PlanText.Num(original)
        : Loan.Figures is { Count: > 0 } figures ? PlanText.Num(figures.MinBy(f => f.AsOf)!.Amount) : null;

    /// <summary>The day the sums are counted from when they do not reach back to the beginning; null when they do.</summary>
    public DateOnly? CountedFrom => Loan.BeganFrom == LoanBegan.Figure ? null : Overview?.SinceOn;

    public bool HasPlan => Loan.Payment is not null && Overview is { PlanRuns: true };
}

/// <summary>The parts of the page of one loan (PAGES.md), in the order they are read.</summary>
internal static class LoanParts
{
    public const string PlanId = "plan";

    /// <summary>Up to this many payments every year of the plan folds open in the page; a longer plan opens one year at a time, by its address.</summary>
    internal const int AllFold = 120;

    /// <summary>Repayment in the calm blue of the loan's sign, interest in amber, in the chart, the cost bar and the bar of what is paid off; the fees in the quietest colour of the fixed row (it has no grey).</summary>
    internal const int PrincipalCat = 0, InterestCat = 1, FeesCat = 9;

    /// <summary>How many years after the running one stand in the page before the rest folds.</summary>
    private const int NextYears = 4;

    public static IComponent Screen(LoanView v, FormState state)
    {
        List<IComponent> main = [], side = [];
        if (v.HasPlan && v.Overview!.Payments.Count > 0) main.Add(PerYear(v));
        if (Cost(v) is { } cost) side.Add(cost);
        if (v.HasPlan && v.Overview!.PaymentsLeft > 0) side.Add(More(v, state));
        var head = Head(v);
        return new Piece((ref Html h) =>
        {
            h.Use(ContractWords.Css);
            h.Open(Tag.Div); h.Class("vc"u8);
            head.Write(ref h);
            // on a wide window the chart, and beside it what it costs and "Mehr zahlen"; alone, one of the two takes the width
            if (main.Count > 0 && side.Count > 0) new MainSide([.. main], [.. side]).Write(ref h);
            else foreach (var part in main.Concat(side)) part.Write(ref h);
            if (v.Loan is { Kind: "overdraft", Payment: null }) new Notice("", new T("loan.overdraft_hint")).Write(ref h);
            if (v.HasPlan && v.Overview!.Payments.Count > 0) Plan(v).Write(ref h);
            new CountsRow(v.Kept(v.Here), v.Loan.InNetWorth, v.Write, "loan.in_net_worth").Write(ref h);
            Details(v).Write(ref h);
            h.Close(Tag.Div);
        });
    }

    internal static string Month(in Html h, DateOnly d) => h.Plain("booking.month." + d.Month.ToString(CultureInfo.InvariantCulture)) + " " + d.Year.ToString(CultureInfo.InvariantCulture);

    internal static string Fill(string text, params (string Name, string Value)[] values) => values.Aggregate(text, (t, v) => t.Replace("{" + v.Name + "}", v.Value, StringComparison.Ordinal));

    /// <summary>The sign and the kind (the page's title has the name), what is open and beside it when it is over, a bar of what is paid off and the payments as three facts: all of it on a phone without scrolling.</summary>
    internal static Piece Head(LoanView v) => new((ref Html h) =>
    {
        var (l, o, cur) = (v.Loan, v.Overview, v.Loan.Currency);
        h.Use("c/ShareBar.css");
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        h.Open(Tag.Div); h.Class("stack"u8);
        h.Open(Tag.Div); h.Class("cluster"u8);
        new Avatar(l.Name) { IconName = Sym.Debt, Cat = 0, Square = true, Size = AvatarSize.Small }.Write(ref h);
        h.Open(Tag.Span); h.Class("muted"u8); h.T("loan.kind." + l.Kind); h.Close(Tag.Span);
        h.Close(Tag.Div);

        var open = v.Open;
        var done = open is 0;
        var last = o?.Payments.LastOrDefault(p => p.Paid && p.Row.Remaining == 0);
        h.Open(Tag.Div); h.Class("share-total"u8);
        h.Open(Tag.Div); h.Class("share-total"u8);
        h.Open(Tag.B); h.T("loan.open_now", "amount", open is { } debt ? PlanText.Whole(h, debt, cur) : "–"); h.Close(Tag.B);
        h.Close(Tag.Div);
        if (done)
        {
            h.Open(Tag.Div); h.Class("share-total"u8);
            h.Open(Tag.Span); if (last is null) h.T("loan.free_done"); else h.T("loan.free_done_in", "month", Month(h, last.Row.Day)); h.Close(Tag.Span);
            h.Close(Tag.Div);
        }
        else if (v.HasPlan && o!.PayoffOn is { } end)
        {
            h.Open(Tag.Div); h.Class("share-total"u8);
            h.Open(Tag.Span); h.T("loan.free_in"); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(Month(h, end)); h.Close(Tag.B);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);

        // drawn down further than was borrowed (a line of credit) has nothing paid off to show
        if (l.Kind != "overdraft" && v.Borrowed is { } borrowed and > 0 && open is { } owed && owed <= borrowed)
        {
            var paid = borrowed - owed;
            new Meter((double)paid, (double)borrowed) { Cat = PrincipalCat, Bare = true, MinPercent = 0, LabelKey = "loan.bar_paid" }.Write(ref h);
            var since = l.OriginalAmount is null ? v.CountedFrom : null;
            h.Open(Tag.Strong);
            h.Text(Fill(h.Plain(since is null ? "loan.paid_of" : "loan.paid_of_since"), ("paid", PlanText.Whole(h, paid, cur)), ("borrowed", PlanText.Whole(h, borrowed, cur)), ("day", since is { } s ? PlanText.Day(s) : "")));
            h.Close(Tag.Strong);
        }

        if (!done && l.Payment is not null) new Facts([.. PaymentFacts(h, v)]) { Cells = true }.Write(ref h);
        else if (!done && l is { Kind: "overdraft", Rate: { } rate } && open is { } drawn)
        {
            // an overdraft (Dispo, Rahmenkredit) has no plan: the interest on the balance as it stands
            var digits = Money.Digits(cur);
            var year = Math.Round(drawn * PlanText.Num(rate) / 100m, digits, MidpointRounding.AwayFromZero);
            h.Open(Tag.Span); h.Class("muted"u8);
            h.Text(PlanText.Together(Fill(h.Plain("loan.overdraft_line"), ("month", PlanText.Money(h, Math.Round(year / 12m, digits, MidpointRounding.AwayFromZero), cur)), ("year", PlanText.Money(h, year, cur)))));
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    });

    /// <summary>The payment, the next day and how many are left.</summary>
    internal static List<(string, IComponent)> PaymentFacts(in Html h, LoanView v)
    {
        var (l, o) = (v.Loan, v.Overview);
        List<(string, IComponent)> facts = [("loan.payment", new Text(PlanText.Money(h, PlanText.Num(l.Payment!), l.Currency) + (l.Cycle is { } cycle ? " " + CycleWords(h, cycle, l.Interval) : "")))];
        if (v.HasPlan && o!.Payments.FirstOrDefault(p => !p.Paid) is { } next)
        {
            facts.Add(("loan.fact_next", new Text(PlanText.Day(next.Row.Day))));
            facts.Add(("loan.fact_left", new Text(o.PaymentsLeft.ToString(CultureInfo.InvariantCulture))));
        }
        return facts;
    }

    internal static string CycleWords(in Html h, string cycle, int interval)
    {
        var words = h.Plain("loan.cycle." + cycle);
        return interval > 1 ? words + " × " + interval.ToString(CultureInfo.InvariantCulture) : words;
    }

    /// <summary>The payments of the plan by the year: what of them is interest, what repays, and what is owed at the year's end.</summary>
    internal static IReadOnlyList<(int Year, decimal Interest, decimal Principal, decimal Left, IReadOnlyList<LoanPaymentRow> Months)> Years(LoanOverview o) =>
        [.. o.Payments.GroupBy(p => p.Row.Day.Year).OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Sum(p => p.Row.Interest), g.Sum(p => p.Row.Principal), g.MaxBy(p => p.Row.Day)!.Row.Remaining, (IReadOnlyList<LoanPaymentRow>)[.. g.OrderBy(p => p.Row.Day)]))];

    /// <summary>One column a year, interest and repayment on top of each other; what is owed at the end of a year and whether it is over stand in the column's tip.</summary>
    private static ResultPart PerYear(LoanView v) => new("loan.years_chart", new Piece((ref Html h) =>
    {
        var (cur, german) = (v.Loan.Currency, h.Texts.Language == "de");
        var years = Years(v.Overview!);
        var points = new Base.Ui.ChartPoint[years.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var y = years[i];
            var label = y.Year.ToString(CultureInfo.InvariantCulture);
            var when = y.Year < v.Today.Year ? "loan.year_done" : y.Year > v.Today.Year ? "loan.year_coming" : "loan.year_running";
            points[i] = new(label, [(double)y.Interest, (double)y.Principal],
                label + " (" + h.Plain(when) + ") · " + Fill(h.Plain("loan.year_line"), ("interest", PlanText.Money(h, y.Interest, cur)), ("principal", PlanText.Money(h, y.Principal, cur))) + " · " + Fill(h.Plain("booking.split_rest"), ("amount", PlanText.Whole(h, y.Left, cur))));
        }
        new Chart("loan-years", [ChartSeries.Keyed("loan.interest_series") with { Cat = InterestCat }, ChartSeries.Keyed("loan.principal_series") with { Cat = PrincipalCat }], points)
        {
            Kind = ChartKind.BarsStacked, Height = 190, Format = value => PlanText.Number(german, (decimal)value, "#,##0"),
        }.Write(ref h);
    })) { Bare = true };

    /// <summary>One bar of what was borrowed, what the interest adds and the fees, each amount once; nothing when the loan costs nothing or nothing can be said.</summary>
    internal static ResultPart? Cost(LoanView v)
    {
        if (v.Loan.Payment is null || v.Overview is not { PlanRuns: true } o || v.Borrowed is not { } borrowed) return null;
        var interest = o.InterestPaid + o.InterestLeft;
        if (interest == 0 && o.Fees == 0) return null;
        return new ResultPart("loan.costs", new Piece((ref Html h) =>
        {
            var cur = v.Loan.Currency;
            List<Share> shares = [new(h.Plain("loan.borrowed"), (double)borrowed, PlanText.Whole(h, borrowed, cur), PrincipalCat)];
            if (interest != 0) shares.Add(new(h.Plain("loan.interest_series"), (double)interest, PlanText.Whole(h, interest, cur), InterestCat));
            if (o.Fees != 0) shares.Add(new(h.Plain("loan.fees"), (double)o.Fees, PlanText.Whole(h, o.Fees, cur), FeesCat));
            new Base.Ui.ShareBar("loan.costs", [.. shares]).Write(ref h);
            if (v.CountedFrom is { } from) new Muted(new Say("loan.interest_from", ("day", PlanText.Day(from)))).Write(ref h);
        }));
    }

    /// <summary>"Mehr zahlen": an amount and a day, the answer in words and figures, and the key that plans it as a payment.</summary>
    internal static ResultPart More(LoanView v, FormState state) => new("loan.extra", [.. MoreParts(v, state)]);

    /// <summary>What <see cref="More"/> is made of, for a place that has its card already.</summary>
    internal static List<IComponent> MoreParts(LoanView v, FormState state)
    {
        var cur = v.Loan.Currency;
        var day = v.ExtraOn.Length > 0 ? v.ExtraOn : v.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<IComponent> inner =
        [
            new Form(v.Here, [
                .. v.Look is { } look ? new IComponent[] { new HiddenField(Looks.Field, look) } : [],
                .. v.Look == "c" ? new IComponent[] { new FormSegmented("how", "loan.lk_how", state, [new("once", "loan.lk_once"), new("every", "loan.lk_every")], v.Every ? "every" : "once") } : [],
                new AmountField("extra", "loan.extra_amount", state, cur, v.ExtraText),
                new FormControl("on", "loan.extra_on", state, ControlKind.Date, start: day),
                new Button("loan.extra_show", ButtonKind.Tonal) { IconName = Ic.Refresh },
            ]) { Get = true },
        ];
        if (v.ExtraWrong) inner.Add(new Notice("warn", new T("loan.extra_wrong")));
        else if (v.Effect is { } e && FormAmount.Read(v.ExtraText, cur, out _) is { } amount)
        {
            inner.Add(new Piece((ref Html h) =>
            {
                List<string> answer = [];
                var months = e is { OldPayoffOn: { } old, NewPayoffOn: { } sooner } ? (old.Year - sooner.Year) * 12 + old.Month - sooner.Month : 0;
                if (e.DebtAfter == 0) answer.Add(h.Plain("loan.extra_at_once"));
                else if (months > 0) answer.Add(Fill(h.Plain(months == 1 ? "loan.extra_sooner_one" : "loan.extra_sooner_n"), ("n", months.ToString(CultureInfo.InvariantCulture))));
                answer.Add(Fill(h.Plain("loan.extra_less"), ("saved", PlanText.Money(h, e.InterestSaved, cur))));
                h.Open(Tag.P); h.Open(Tag.Strong); h.Text(string.Join(", ", answer)); h.Close(Tag.Strong); h.Close(Tag.P);
            }));
            inner.Add(new Muted("loan.extra_not_saved"));
            if (v.Write && !v.Every)
                inner.Add(new Piece((ref Html h) =>
                {
                    var name = Fill(h.Plain("loan.extra_name"), ("name", v.Loan.Name));
                    new Form(v.Kept(v.Here), [new HiddenField("do", "plan"), new HiddenField("name", name.Length > Finance.Planned.PlannedInput.MaxName ? name[..Finance.Planned.PlannedInput.MaxName] : name),
                        new HiddenField("amount", FormAmount.Show(amount, cur)), new HiddenField("day", day),
                        new KeyRow(new Button("loan.extra_plan", ButtonKind.Neutral) { IconName = Ic.Calendar })]).Write(ref h);
                }));
        }
        return inner;
    }

    /// <summary>
    /// The plan by years, a row a year that folds open to its months: the running year first, over the whole width and open, the next four closed (two columns where there is room), the years before and after folded under one row each.
    /// Years are in whole money, months to the cent.
    /// </summary>
    private static ResultPart Plan(LoanView v) => new("loan.schedule", new Piece((ref Html h) =>
    {
        var (o, cur) = (v.Overview!, v.Loan.Currency);
        var years = Years(o);
        var at = Math.Max(0, years.TakeWhile(y => y.Year < v.Today.Year).Count());
        if (at == years.Count) at = years.Count - 1;
        var shown = v.Year is { } asked && years.Any(y => y.Year == asked) ? asked : years[at].Year;
        var all = o.Payments.Count <= AllFold;
        string Split(in Html w, decimal interest, decimal principal) => PlanText.Together(Fill(w.Plain("loan.year_line"), ("interest", PlanText.Money(w, interest, cur)), ("principal", PlanText.Money(w, principal, cur))));
        string Rest(in Html w, decimal rest) => Fill(w.Plain("booking.split_rest"), ("amount", PlanText.Whole(w, rest, cur)));
        var rows = new List<PartRow>(years.Count);
        foreach (var y in years)
        {
            var (sub, rest) = (PlanText.Together(Fill(h.Plain("loan.year_line"), ("interest", PlanText.Whole(h, y.Interest, cur)), ("principal", PlanText.Whole(h, y.Principal, cur)))), Rest(h, y.Left));
            var open = y.Year == shown;
            IComponent? months = !all && !open ? null : PartRow.Rows(y.Months.Select(p => new PartRow(null, new Text(PlanText.Day(p.Row.Day)),
                new Piece((ref Html w) => w.Text(Split(w, p.Row.Interest, p.Row.Principal))), new Piece((ref Html w) => w.Text(Rest(w, p.Row.Remaining))))));
            // no sign before a year: the line under it has the width of a phone to itself
            rows.Add(new PartRow(null, new Text(y.Year.ToString(CultureInfo.InvariantCulture)), new Text(sub), new Text(rest))
                { Body = months, Open = open, Href = months is null ? v.Kept(v.Here + "?year=" + y.Year.ToString(CultureInfo.InvariantCulture) + "#" + PlanId) : null });
        }
        var next = Math.Min(NextYears, years.Count - at - 1);
        h.Open(Tag.Div); h.Set(Attr.Id, PlanId); h.Class("stack"u8); h.Class("s"u8);
        if (at > 0) More(ref h, "loan.years_before", 0, at);
        PartRow.Tray(ref h, [rows[at]]);
        if (next > 0) PartRow.Tray(ref h, rows.GetRange(at + 1, next), two: true);
        if (at + 1 + next < years.Count) More(ref h, "loan.years_more", at + 1 + next, years.Count - at - 1 - next);
        h.Close(Tag.Div);

        // several years as one row that opens in place, saying what is owed after the last of them
        void More(ref Html w, string key, int from, int count)
        {
            var folded = rows.GetRange(from, count);
            var words = Fill(w.Plain(key + (count == 1 ? "_one" : "_n")), ("n", count.ToString(CultureInfo.InvariantCulture)));
            PartRow.Tray(ref w, [new PartRow(null, new Text(words), null, new Text(Rest(w, years[from + count - 1].Left)))
                { Body = PartRow.Rows(folded, two: true), Open = years.Skip(from).Take(count).Any(y => y.Year == shown) }]);
        }
    })) { Bare = true };

    /// <summary>What was entered, folded; the closed line says the values.</summary>
    internal static Piece Details(LoanView v) => new((ref Html h) =>
    {
        var (l, cur) = (v.Loan, v.Loan.Currency);
        var german = h.Texts.Language == "de";
        var rate = l.Rate is { } r ? PlanText.Number(german, PlanText.Num(r), "0.###") + " %" : null;
        var account = l.AccountId is { } id ? v.Accounts.FirstOrDefault(a => a.Id == id) : null;
        List<string> said = [];
        if (rate is not null) said.Add(Fill(h.Plain("loan.sum_rate"), ("rate", rate)));
        if (l.FirstPaymentOn is { } first) said.Add(Fill(h.Plain("loan.sum_first"), ("day", PlanText.Day(first))));
        if ((l.StartedOn ?? l.BeganOn) is { } began) said.Add(Fill(h.Plain("loan.sum_start"), ("day", PlanText.Day(began))));
        if (l.ContractId is not null) said.Add(h.Plain("loan.sum_contract"));
        if (l.Note.Length > 0) said.Add(l.Note);
        static IComponent? Day(DateOnly? day) => day is { } d ? new Text(PlanText.Day(d)) : null;
        new FoldCard("contract.details", new ResultFacts(
        [
            ("loan.interest", rate is null ? null : new Text(rate)),
            ("loan.first_payment", Day(l.FirstPaymentOn)),
            ("loan.start_on", Day(l.StartedOn ?? l.BeganOn)),
            ("loan.original", l.OriginalAmount is { } original ? new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(original), cur))) : null),
            ("loan.ends_on", Day(l.EndsOn)),
            ("loan.account", account is null ? null : new Link("/accounts/" + account.Id.ToString("D"), AccountMark.Of(account, v.Pictures))),
            ("loan.contract", l.ContractId is { } contract ? new Link("/contracts/" + contract.ToString("D"), new T("loan.open_contract")) : null),
            ("loan.note", l.Note.Length > 0 ? new Text(l.Note) : null),
        ])) { SubText = string.Join(" · ", said) }.Write(ref h);
    });
}
