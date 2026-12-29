using System.Globalization;
using Base.Ui;
using Finance.Goals;
using Finance.Start;

namespace Finance.Pages;

/// <summary>"Ausgegeben seit Monatsanfang": what was spent from the first to each day, this month against the one before. With the amounts hidden the chart draws shares and its axis has no numbers.</summary>
internal sealed class StartSoFar(StartBoard board, Amounts amounts, string? title, string id, int? cells = null) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.w.sofar");
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
        var (now, before) = (board.SoFar, board.SoFarBefore);
        if (now.All(v => v == 0) && before.All(v => v == 0)) new EmptyState(Ic.Clock, "start.flow_none") { Compact = true }.Write(ref h);
        else
        {
            var top = amounts.Hidden ? Math.Max(1, now.Concat(before).Max()) : 0;
            double Value(IReadOnlyList<decimal> of, int i) => i >= of.Count ? double.NaN : Math.Max(0, amounts.Hidden ? (double)Math.Round(of[i] / top * 100, 0) : (double)of[i]);
            var points = new Base.Ui.ChartPoint[Math.Max(now.Count, before.Count)];
            for (var i = 0; i < points.Length; i++) points[i] = new((i + 1).ToString(CultureInfo.InvariantCulture) + ".", [Value(before, i), Value(now, i)]);
            var german = h.Texts.Language == "de";
            var hidden = amounts.Hidden;
            var first = new DateOnly(board.Today.Year, board.Today.Month, 1);
            StartFrame.Plot(ref h, 260, cells, false, (ref Html w, int high) => new Chart(id, [ChartSeries.Keyed("day.mon." + first.AddMonths(-1).Month.ToString(CultureInfo.InvariantCulture)) with { Cat = 9 }, ChartSeries.Keyed("day.mon." + first.Month.ToString(CultureInfo.InvariantCulture)) with { Cat = 0 }], points)
            {
                Kind = ChartKind.Lines, Height = high, Format = v => hidden ? "" : PlanText.Number(german, (decimal)v, "#,##0"),
            }.Write(ref w));
        }
        if (cells is null or > StartFrame.Low) StartFrame.More(ref h, "/analysis", "start.analysis");
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }
}

/// <summary>"Konten": each account with its bank and balance.</summary>
internal sealed class StartAccounts(StartBoard board, Amounts amounts, int rows, string? title, Finance.Banks.BankPictures pictures) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.w.accounts");
        if (board.Accounts.Count == 0) new Muted("start.accounts_none").Write(ref h);
        else
        {
            var list = new List<IComponent>();
            var faces = Finance.Accounts.AccountFaces.Of(board.Accounts.Select(a => (a.Id, new Finance.Accounts.AccountFace(a.Name, a.Institution, a.Kind, null))));
            foreach (var a in board.Accounts.Take(rows))
                list.Add(new ListRow(new AccountMark(faces[a.Id], pictures), new Piece((ref Html w) => w.Text(AccountMark.NameOf(faces[a.Id]))),
                    a.PriceOf is { } old ? new Piece((ref Html w) => w.Text(WealthText.PriceOf(w.Texts, old))) : null,
                    new Piece((ref Html w) => w.Text(a.Balance is { } value ? amounts.Money(w, value, a.Currency) : "–"))) { Href = a.Kind == "depot" ? DepotPage.Address(a.Id) : "/accounts/" + a.Id });
            StartFrame.Tray(ref h, list);
        }
        StartFrame.More(ref h, "/accounts", "start.accounts_all");
        StartFrame.Close(ref h);
    }
}

/// <summary>"Sparziele": each goal with a bar, what is saved of its target.</summary>
internal sealed class StartGoals(StartBoard board, Amounts amounts, int rows, string? title) : IComponent
{
    public void Write(ref Html h)
    {
        StartFrame.Open(ref h, title, "start.w.goals");
        if (board.Goals.Count == 0) new Muted("start.goals_none").Write(ref h);
        else
        {
            // the colours of the page of the goals: by the order they were made in
            var colours = board.Goals.OrderBy(g => g.Id).Select((g, i) => (g.Id, Cat: GoalsScreen.Colours[i % GoalsScreen.Colours.Length])).ToDictionary(x => x.Id, x => x.Cat);
            var list = new List<IComponent>();
            foreach (var goal in board.Goals.Take(rows))
            {
                var (saved, target) = (PlanText.Num(goal.Saved), PlanText.Num(goal.Target));
                list.Add(new ListRow(new Avatar(goal.Name) { IconName = goal.Icon is { } sign && IconSprite.Has(sign) ? sign : "piggy", Cat = colours[goal.Id], Square = true }, new Piece((ref Html w) =>
                    new Meter((double)Math.Clamp(goal.Percent, 0, 100), 100)
                    {
                        Cat = colours[goal.Id], LabelText = goal.Name,
                        Text = saved >= target ? w.Plain("start.goal_reached").Replace("{amount}", amounts.Whole(w, saved, goal.Currency), StringComparison.Ordinal)
                            : w.Plain("start.goal_of").Replace("{saved}", amounts.Whole(w, saved, goal.Currency), StringComparison.Ordinal).Replace("{target}", amounts.Whole(w, target, goal.Currency), StringComparison.Ordinal),
                    }.Write(ref w)), null) { Href = "/goals/" + goal.Id });
            }
            StartFrame.Tray(ref h, list);
        }
        StartFrame.More(ref h, "/goals", "start.goals_all");
        StartFrame.Close(ref h);
    }
}
