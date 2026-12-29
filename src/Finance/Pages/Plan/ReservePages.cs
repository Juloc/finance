using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The addresses and words of the "Notgroschen" (PAGES.md).</summary>
internal static class ReserveWords
{
    public const string Href = "/goals/reserve", Edit = "/goals/reserve/edit";
    public const string Css = "p/ReservePage.css";

    public static string Money(in Html h, decimal? value, string currency) => value is { } v ? PlanText.Whole(h, v, currency) : "–";

    private static string Count(in Html h, decimal value) => PlanText.Number(h.Texts.Language == "de", value, "0.#");

    /// <summary>"Reicht 4,2 Monate"; "Reicht –" when it cannot be said.</summary>
    public static string Lasts(in Html h, Reserve r) => r.Covered is { } n
        ? h.Plain(n == 1 ? "reserve.lasts_one" : "reserve.lasts").Replace("{n}", Count(h, n), StringComparison.Ordinal)
        : h.Plain("reserve.lasts_unknown");

    public static string Months(in Html h, int n) => h.Plain(n == 1 ? "reserve.months_one" : "reserve.months_other").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public static string Basis(in Html h, Reserve r) => r.Choice.Basis == ReserveChoice.Fixed ? h.Plain("reserve.basis_fixed_sub")
        : h.Plain(r.Need.Months == 1 ? "reserve.average_one" : "reserve.average").Replace("{n}", r.Need.Months.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>"Ein Monat kostet 2.200 €": a text with its amount in it.</summary>
    public static string WithAmount(in Html h, string key, decimal? value, string currency) => h.Plain(key).Replace("{amount}", Money(h, value, currency), StringComparison.Ordinal);

    /// <summary>"9.300 € da · 3.900 € fehlen", or that the aim is reached.</summary>
    public static string Standing(in Html h, Reserve r)
    {
        var there = WithAmount(h, "reserve.there", r.Held, r.Currency);
        if (r.Missing is 0) return there + " · " + h.Plain("reserve.reached");
        return r.Lacking is > 0 ? there + " · " + WithAmount(h, "reserve.missing", r.Lacking, r.Currency) : there;
    }

    /// <summary>When the aim is reached at what is put aside; empty when it is reached or nothing can be said.</summary>
    public static string Reached(in Html h, Reserve r)
    {
        if (r.ReachedIn is not { } month) return r.Missing is > 0 && r.Saving is not > 0 ? h.Plain("reserve.no_saving") : "";
        return h.Plain("reserve.reached_in").Replace("{month}", BudgetPieces.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{amount}", Money(h, r.Saving, r.Currency), StringComparison.Ordinal);
    }
}

/// <summary>
/// <c>/goals/reserve</c>: how long the savings would last. Everything that matters stands in one card on top; what a month costs and what is there are folded under it, open beside each other on a wide window.
/// </summary>
[Page(ReserveWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 14)]
public sealed class ReservePage(ReadReserve read, BankPictures pictures) : Page
{
    private ReserveView _view = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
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
        if (r.Need.PerMonth is null && r.Need.Missing.Count == 0)
            page.Add(new Card(null, new EmptyState("piggy", "reserve.no_month", "reserve.no_month_text", _write ? ReserveWords.Edit : null, "reserve.edit")));
        else if (r.Need.PerMonth is 0)
            page.Add(new Card(null, r.Choice.Basis == ReserveChoice.Fixed
                ? new EmptyState("piggy", "reserve.no_fixed", "reserve.no_fixed_text", "/contracts", "reserve.contracts", Ic.Right)
                : new EmptyState("piggy", "reserve.no_spending", "reserve.no_spending_text", "/bookings", "nav.bookings", Ic.Right)));
        else
        {
            page.Add(new Piece((ref Html h) => Head(ref h, r)));
            List<IComponent> there = [Folded(there: true)];
            if (r.Need.PerMonth is not null) there.Insert(0, Folded(there: false));
            page.Add(there.Count == 2 ? new CardColumns(new CardColumn(there[0]), new CardColumn(there[1])) : there[0]);
        }
    }

    private static IComponent Words(string text) => new Piece((ref Html h) => h.Text(text));

    private static LinkButton Key(string textKey) => new(ReserveWords.Edit, textKey, ButtonKind.Quiet) { IconName = Ic.Sliders, Dialog = true };

    /// <summary>How long, the aim, a segment for every month of it, and what is there and missing.</summary>
    private void Head(ref Html h, Reserve r)
    {
        var (months, lasts) = (r.Choice.Months, ReserveWords.Lasts(h, r));
        h.Use("c/ShareBar.css");
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        h.Open(Tag.Div); h.Class("stack"u8);
        // the base's large total with what stands beside it
        h.Open(Tag.Div); h.Class("share-total"u8);
        h.Open(Tag.B); h.Text(lasts); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("reserve.aim_line", ("months", ReserveWords.Months(h, months))); h.Close(Tag.Span);
        if (_write) Key("reserve.change").Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("rv-segments"u8); h.Set(Attr.Role, "img"); h.Set(Attr.AriaLabel, lasts);
        // how far a month is covered: the one the savings end in is filled in part, more than the aim fills all
        for (var i = 0; i < months; i++) new El(Tag.Div, new Meter((double)Math.Clamp((r.Covered ?? 0) - i, 0, 1), 1.0) { Cat = 1, Bare = true, MinPercent = 0 }).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Strong); h.Text(ReserveWords.Standing(h, r)); h.Close(Tag.Strong);
        if (ReserveWords.Reached(h, r) is { Length: > 0 } reached) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(reached); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>One of the two folds with its sum in the closed line; open beside the other on a wide window (WideOpen.css).</summary>
    private IComponent Folded(bool there) => new Piece((ref Html h) =>
    {
        var r = _view.Reserve;
        h.Use("p/WideOpen.css");
        List<IComponent> body = [PartRow.Rows(there ? There(h, r) : Month(h, r))];
        if (there && _write) body.Add(Key("reserve.choose"));
        var fold = new FoldCard("", [.. body])
        {
            TitleText = there ? ReserveWords.WithAmount(h, "reserve.held", r.Held, r.Currency) : ReserveWords.WithAmount(h, "reserve.per_month", r.Need.PerMonth, r.Currency),
            SubText = there ? null : ReserveWords.Basis(h, r),
            Id = there ? "there" : "month",
        };
        new El(Tag.Div, fold).Class("wide-open").Write(ref h);
    });

    private const int Shown = 7;

    private List<IComponent> Month(in Html h, Reserve r)
    {
        var (costs, rest) = r.MonthRows();
        List<IComponent> rows = [];
        foreach (var cost in costs)
        {
            var category = cost.Category is { } id ? _view.Categories.GetValueOrDefault(id) : null;
            IComponent name = cost.Repaid ? new T("reserve.repaid") : category is null ? new T("reserve.no_category") : Words(category.Name);
            var sign = cost.Repaid ? PartRow.Tile(Sym.Debt, 0) : PartRow.Tile(category?.Icon is { } icon && IconSprite.Has(icon) ? icon : Sym.Tag, category?.Colour ?? 9);
            rows.Add(new PartRow(sign, name, null, Words(ReserveWords.Money(h, cost.Amount, r.Currency))));
        }
        // the largest are read at once, the small ones stand folded under one row with their sum
        if (costs.Count > Shown + 1)
        {
            var small = rows.Skip(Shown).ToList();
            rows.RemoveRange(Shown, small.Count);
            rows.Add(new PartRow(PartRow.Tile("list", 9), Words(h.Plain("reserve.more").Replace("{n}", small.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)), null, Words(ReserveWords.Money(h, costs.Skip(Shown).Sum(c => c.Amount), r.Currency))) { Body = PartRow.Rows(small) });
        }
        if (rest != 0) rows.Add(new PartRow(PartRow.Tile("list", 8), new T(rest > 0 ? "reserve.rest" : "reserve.refunds"), null, Words(ReserveWords.Money(h, rest, r.Currency))));
        return rows;
    }

    private List<IComponent> There(in Html h, Reserve r)
    {
        var (holdings, rest) = r.HeldRows();
        List<IComponent> rows = [];
        foreach (var x in holdings)
        {
            if (x.Account is { } a)
                rows.Add(new PartRow(a.Bank.Length > 0 ? new AccountMark(new(a.Name, a.Bank, "", null), pictures) : PartRow.Tile("bank", 5), Words(a.Name), null,
                    Words(a.HasBalance ? ReserveWords.Money(h, x.Amount, r.Currency) : h.Plain("reserve.no_balance"))));
            else
                rows.Add(new PartRow(PartRow.Tile("piggy", 6), Words(x.Goal!), new T("reserve.goal"), Words(ReserveWords.Money(h, x.Amount, r.Currency))));
        }
        if (rest != 0) rows.Add(new PartRow(PartRow.Tile("list", 8), new T(rest > 0 ? "reserve.over_goals" : "reserve.rest"), null, Words(ReserveWords.Money(h, rest, r.Currency))));
        return rows;
    }
}

/// <summary>The aim as a window: how many months, what a month costs and which accounts count. Saving leads back to the page.</summary>
[Page(ReserveWords.Edit, FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
[Budget(Calls = 2, Trips = 16)]
public sealed class ReserveEditPage(ReadReserve read, SaveReserve save) : Page
{
    private const string MonthsField = "months", BasisField = "basis", AccountField = "account", GoalField = "goal", FormId = "dialog-form";
    private ReserveView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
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
        return done.Ok ? PageResult.Redirect(ReserveWords.Href, "reserve.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var (r, back) = (_view.Reserve, ReserveWords.Href);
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
        page.AddDialog(new DialogCard("reserve.edit_title", back, [new Form(ReserveWords.Edit, fields) { Id = FormId }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 's'));
    }
}
