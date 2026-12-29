using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The addresses and words of the "Notgroschen" (PAGES.md). Which look is shown stands in the address alone (<c>?look=a|b|c</c>).</summary>
internal static class ReserveWords
{
    public const string Href = "/goals/reserve", Edit = "/goals/reserve/edit";
    public const string Css = "p/ReservePage.css";

    public static string Look(string? look) => look is "b" or "c" ? look : "a";

    public static string At(string address, string look) => look == "a" ? address : address + "?look=" + look;

    public static string Money(in Html h, decimal? value, string currency) => value is { } v ? PlanText.Whole(h, v, currency) : "–";

    private static string Count(in Html h, decimal value) => PlanText.Number(h.Texts.Language == "de", value, "0.#");

    /// <summary>"Reicht 4,2 Monate"; "Reicht –" when it cannot be said.</summary>
    public static string Lasts(in Html h, Reserve r) => r.Covered is { } n
        ? h.Plain(n == 1 ? "reserve.lasts_one" : "reserve.lasts").Replace("{n}", Count(h, n), StringComparison.Ordinal)
        : h.Plain("reserve.lasts_unknown");

    public static string Months(in Html h, int n) => h.Plain(n == 1 ? "reserve.months_one" : "reserve.months_other").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public static string Basis(in Html h, Reserve r) => r.Choice.Basis == ReserveChoice.Fixed ? h.Plain("reserve.basis_fixed_sub")
        : h.Plain(r.Need.Months == 1 ? "reserve.average_one" : "reserve.average").Replace("{n}", r.Need.Months.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>When the aim is reached, or that it is; empty when nothing can be said.</summary>
    public static string Reached(in Html h, Reserve r)
    {
        if (r.Missing is 0) return h.Plain("reserve.reached");
        if (r.ReachedIn is not { } month) return r.Missing is > 0 && r.Saving is not > 0 ? h.Plain("reserve.no_saving") : "";
        return h.Plain("reserve.reached_in").Replace("{month}", BudgetPieces.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{amount}", Money(h, r.Saving, r.Currency), StringComparison.Ordinal);
    }
}

/// <summary>
/// <c>/goals/reserve</c>: how long the savings would last, what is missing to the aim and the aim itself. Three looks of the same figures, chosen by the address for the owner to choose from.
/// </summary>
[Page(ReserveWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 14)]
public sealed class ReservePage(ReadReserve read) : Page
{
    private const int CostsShown = 4;
    private ReserveView _view = null!;
    private string _look = "a";
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _look = ReserveWords.Look(c.Query("look"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        var r = _view.Reserve;
        page.Title("reserve.title").Back("/goals").HeadUnseen();
        page.Add(new Piece((ref Html h) => h.Use(ReserveWords.Css)));
        if (r.Accounts.Count == 0)
        {
            page.Add(new Card(null, new EmptyState("piggy", "reserve.no_account", "reserve.no_account_text", "/accounts", "nav.accounts", Ic.Right)));
            return;
        }
        if (r.MissingRates.Count > 0)
            page.Add(new Notice("warn", new Say("reserve.no_rate", ("currency", string.Join(", ", r.MissingRates)))));
        var edit = ReserveWords.At(ReserveWords.Edit, _look);
        if (r.Need.PerMonth is null && r.Need.Missing.Count == 0)
            page.Add(new Card(null, new EmptyState("piggy", "reserve.no_month", "reserve.no_month_text", _write ? edit : null, "reserve.edit")));
        else if (r.Need.PerMonth is 0)
            page.Add(new Card(null, r.Choice.Basis == ReserveChoice.Fixed
                ? new EmptyState("piggy", "reserve.no_fixed", "reserve.no_fixed_text", "/contracts", "reserve.contracts", Ic.Right)
                : new EmptyState("piggy", "reserve.no_spending", "reserve.no_spending_text", "/bookings", "nav.bookings", Ic.Right)));
        else
            page.Add(new Piece((ref Html h) => { if (_look == "b") Months(ref h, r); else if (_look == "c") Columns(ref h, r); else Plain(ref h, r); }));
        if (_write) page.Add(new ActionBar(null, null, [new LinkButton(edit, "reserve.edit", ButtonKind.Primary) { IconName = Ic.Sliders, Dialog = true }]) { Pill = true });
    }

    private static IComponent Words(string text) => new Piece((ref Html h) => h.Text(text));

    private static PartRow Row(string icon, int cat, IComponent name, string? sub, string end) =>
        new(PartRow.Tile(icon, cat), name, string.IsNullOrEmpty(sub) ? null : Words(sub), Words(end));

    /// <summary>The head of looks a and c; <paramref name="when"/>: the line under it also says when the aim is reached (a look without a part that says it).</summary>
    private static ResultHead Head(in Html h, Reserve r, bool when, params ResultFigure[] figures)
    {
        var name = h.Plain("reserve.title");
        if (when && ReserveWords.Reached(h, r) is { Length: > 0 } reached) name += " · " + reached;
        return new(new Avatar(h.Plain("reserve.title")) { IconName = "piggy", Cat = 1 }, ReserveWords.Lasts(h, r), Words(name), figures);
    }

    private static ResultFigure AimFigure(in Html h, Reserve r) => new("reserve.aim", Words(ReserveWords.Money(h, r.Aim, r.Currency)), Words(ReserveWords.Months(h, r.Choice.Months)));

    /// <summary>Look a: the head, the bar to the aim and beside it how it is worked out.</summary>
    private static void Plain(ref Html h, Reserve r)
    {
        var c = r.Currency;
        List<IComponent> progress = [];
        if (r.Held is { } held && r.Aim is > 0 and var aim)
        {
            var percent = Math.Floor(Math.Min(held, aim) * 100 / aim).ToString("0", CultureInfo.InvariantCulture);
            progress.Add(new Meter((double)Math.Min(held, aim), (double)aim) { Cat = 1, LabelKey = "reserve.held", Text = percent + " %" });
        }
        if (r.Missing is > 0) progress.Add(new ResultFacts([("reserve.missing", Words(ReserveWords.Money(h, r.Missing, c)))]));
        if (ReserveWords.Reached(h, r) is { Length: > 0 } reached) progress.Add(new Muted(new Piece((ref Html w) => w.Text(reached))));

        List<IComponent> rows =
        [
            Row("receipt", 3, new T("reserve.per_month"), ReserveWords.Basis(h, r), ReserveWords.Money(h, r.Need.PerMonth, c)),
            Row("calendar", 4, new T("reserve.aim"), ReserveWords.Months(h, r.Choice.Months) + " × " + ReserveWords.Money(h, r.Need.PerMonth, c), ReserveWords.Money(h, r.Aim, c)),
            Row("bank", 5, new T("reserve.on_accounts"), null, ReserveWords.Money(h, r.OnAccounts, c)),
            Row("coins", 1, new T("reserve.held"), null, ReserveWords.Money(h, r.Held, c)),
        ];
        if (r.InGoals is not 0) rows.Insert(3, Row("piggy", 6, new T("reserve.in_goals"), string.Join(", ", r.TakenByGoals.Select(g => g.Name)), ReserveWords.Money(h, -r.InGoals, c)));
        if (r.Saving is > 0 and var saving) rows.Add(Row("arrows", 2, new T("reserve.saving"), h.Plain("reserve.saving_sub"), ReserveWords.Money(h, saving, c)));

        new ResultScreen(Head(h, r, false, new ResultFigure("reserve.held", Words(ReserveWords.Money(h, r.Held, c))), AimFigure(h, r)),
            [new ResultPart("reserve.to_aim", [.. progress])],
            [new ResultPart("reserve.how", PartRow.Rows(rows)) { Bare = true }]).Write(ref h);
    }

    /// <summary>Look b: a segment for every month of the aim, the covered ones filled, and the figures under them.</summary>
    private static void Months(ref Html h, Reserve r)
    {
        var (c, months) = (r.Currency, r.Choice.Months);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("rv-months"u8);
        h.Open(Tag.H2); h.Text(ReserveWords.Lasts(h, r)); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("muted"u8); h.T("reserve.aim_line", ("months", ReserveWords.Months(h, months)), ("amount", ReserveWords.Money(h, r.Aim, c))); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("rv-segments"u8); h.Set(Attr.Role, "img"); h.Set(Attr.AriaLabel, ReserveWords.Lasts(h, r));
        // how far a month is covered: the one the savings end in is filled in part
        for (var i = 0; i < months; i++) new El(Tag.Div, new Meter((double)Math.Clamp((r.Covered ?? 0) - i, 0, 1), 1.0) { Cat = 1, Bare = true, MinPercent = 0 }).Write(ref h);
        h.Close(Tag.Div);
        if (ReserveWords.Reached(h, r) is { Length: > 0 } reached) { h.Open(Tag.Span); h.Text(reached); h.Close(Tag.Span); }
        h.Close(Tag.Section);
        new FigureTiles(
            new FigureTile("coins", 1, h.Plain("reserve.held"), ReserveWords.Money(h, r.Held, c)),
            new FigureTile("receipt", 3, h.Plain("reserve.per_month"), ReserveWords.Money(h, r.Need.PerMonth, c), ReserveWords.Basis(h, r)),
            new FigureTile("flag", 4, h.Plain("reserve.missing"), ReserveWords.Money(h, r.Missing, c))).Write(ref h);
    }

    /// <summary>Look c: under the result what is there beside what a month costs.</summary>
    private void Columns(ref Html h, Reserve r)
    {
        var c = r.Currency;
        List<IComponent> have = [];
        foreach (var a in r.Accounts.Where(a => a.Counts))
            have.Add(Row("bank", 5, Words(a.Name), null, a.HasBalance ? ReserveWords.Money(h, a.Amount, c) : h.Plain("reserve.no_balance")));
        foreach (var (name, amount) in r.TakenByGoals)
            have.Add(Row("piggy", 6, Words(name), h.Plain("reserve.goal"), ReserveWords.Money(h, -amount, c)));

        List<IComponent> cost = [];
        var (largest, rest) = Reserve.Largest(r.Need, CostsShown);
        var at = 0;
        foreach (var p in largest)
            cost.Add(Row("tag", GoalsScreen.Colours[at++ % GoalsScreen.Colours.Length], p.Category is { } id && _view.Categories.TryGetValue(id, out var name) ? Words(name) : new T("reserve.no_category"), null, ReserveWords.Money(h, p.PerMonth, c)));
        if (r.Need.Repaid > 0) cost.Add(Row(Sym.Debt, 0, new T("reserve.repaid"), null, ReserveWords.Money(h, r.Need.Repaid, c)));
        if (rest > 0) cost.Add(Row("list", 8, new T("reserve.rest"), null, ReserveWords.Money(h, rest, c)));

        new ResultScreen(Head(h, r, true, AimFigure(h, r), new ResultFigure("reserve.missing", Words(ReserveWords.Money(h, r.Missing, c)))),
            [new ResultPart("reserve.held", PartRow.Rows(have)) { Bare = true, Right = Words(ReserveWords.Money(h, r.Held, c)) }],
            [new ResultPart("reserve.per_month", PartRow.Rows(cost)) { Bare = true, Right = Words(ReserveWords.Money(h, r.Need.PerMonth, c)) }]).Write(ref h);
    }
}

/// <summary>The aim as a window: how many months, what a month costs and which accounts count. Saving leads back to the look it was opened from.</summary>
[Page(ReserveWords.Edit, FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
[Budget(Calls = 2, Trips = 16)]
public sealed class ReserveEditPage(ReadReserve read, SaveReserve save) : Page
{
    private const string MonthsField = "months", BasisField = "basis", AccountField = "account", GoalField = "goal", FormId = "dialog-form";
    private ReserveView _view = null!;
    private string _look = "a";

    public override async ValueTask Load(PageContext c)
    {
        _look = ReserveWords.Look(c.Query("look"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (c.Error is not null) return PageResult.Fail(c.Error);
        var accounts = _view.Reserve.Accounts;
        if (!int.TryParse(form.Get(MonthsField), NumberStyles.None, CultureInfo.InvariantCulture, out var months)) return PageResult.From(FormAmount.Refused(MonthsField));
        if (!CheckList.TryRead(form, AccountField, [.. accounts.Select(a => new CheckRow(a.Id.ToString("D"), null))], out var ticked) || (accounts.Count > 0 && ticked.Count == 0))
            return PageResult.From(FormAmount.Refused(AccountField));
        // an account the form did not show (switched off for now) stays left out
        List<Guid> off = [.. (_view.Reserve.Choice.Off ?? []).Where(id => accounts.All(a => a.Id != id)), .. accounts.Where(a => !ticked.Contains(a.Id.ToString("D"))).Select(a => a.Id)];
        var goals = _view.Reserve.Goals;
        if (!CheckList.TryRead(form, GoalField, [.. goals.Select(g => new CheckRow(g.Id.ToString("D"), null))], out var reserve)) return PageResult.From(FormAmount.Refused(GoalField));
        var done = await c.Run(save, new ReserveChoice(months, form.Get(BasisField), off.Count == 0 ? null : [.. off.TakeLast(ReserveChoice.MostOff)]) { Goals = goals.Count == 0 ? _view.Reserve.Choice.Goals : [.. reserve.Select(Guid.Parse)] });
        return done.Ok ? PageResult.Redirect(ReserveWords.At(ReserveWords.Href, _look), "reserve.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var (r, back) = (_view.Reserve, ReserveWords.At(ReserveWords.Href, _look));
        page.Title("reserve.edit_title");
        var rows = new Piece((ref Html h) =>
        {
            List<CheckRow> accounts = [];
            foreach (var a in r.Accounts)
                accounts.Add(new CheckRow(a.Id.ToString("D"), null, a.Counts, a.Name, End: a.HasBalance ? ReserveWords.Money(h, a.Amount, r.Currency) : h.Plain("reserve.no_balance"), Icon: "bank"));
            if (accounts.Count > 0) new CheckList(AccountField, "reserve.accounts", Form, [.. accounts]).Write(ref h);
            // a goal that is not ticked holds money for something else: it is taken off
            if (r.Goals.Count > 0) new CheckList(GoalField, "reserve.goals", Form, [.. r.Goals.Select(g => new CheckRow(g.Id.ToString("D"), null, g.IsReserve, g.Name, Icon: "piggy"))]).Write(ref h);
        });
        IComponent[] fields =
        [
            new FormControl(MonthsField, "reserve.months", Form, ControlKind.Number, 2, r.Choice.Months.ToString(CultureInfo.InvariantCulture)).Hint("reserve.months_hint"),
            new FormSegmented(BasisField, "reserve.basis", Form, [new(ReserveChoice.All, "reserve.basis_all"), new(ReserveChoice.Fixed, "reserve.basis_fixed")], r.Choice.Basis),
            rows,
        ];
        page.AddDialog(new DialogCard("reserve.edit_title", back, [new Form(ReserveWords.At(ReserveWords.Edit, _look), fields) { Id = FormId }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 's'));
    }
}
