using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Free;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Frei bis zum Gehalt" (PAGES.md): the figure with its bar at the left, at the right everything it is made of, group by group, each line the link to its own page. "Anpassen" opens <see cref="FreeEditPage"/>.
/// </summary>
[Page(FreeWords.Href, FinanzenHost.Perm.Read)]
public sealed class FreePage(ReadFree read) : Page
{
    private const int OpenRows = 5;
    private FreeMoney? _free;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _free = r.Value.Money;
    }

    public override void Define(PageBody page)
    {
        page.Title(_free is { End: "salary" or "late" } or null ? "free.title" : "free.title_day").Back("/").HeadUnseen();
        page.Add(new Piece((ref Html h) => h.Use(FreeWords.Css)));
        if (_free is not { } f)
        {
            page.Add(new Card(null, new EmptyState("wallet", "free.none_title", "free.none_text", "/accounts", "nav.accounts", Ic.Right)));
            return;
        }
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("fr-page"u8);
            h.Open(Tag.Div); h.Class("fr-result"u8); h.Class("stack"u8); Result(ref h, f); h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("fr-groups"u8); h.Class("stack"u8);
            Accounts(f).Write(ref h);
            foreach (var g in f.Groups) Group(h, f, g).Write(ref h);
            if (f.Keep > 0) new Card(null, new RowList([new ListRow(new Lead(Sym.Shield), new T("free.keep"), new T("free.keep_line"), new Piece((ref Html w) => MoneyText.Write(ref w, -f.Keep, f.Currency)))])) { Flush = true }.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton(FreeWords.Edit, "free.edit", ButtonKind.Primary) { IconName = Ic.Sliders, Dialog = true }));
    }

    private static void Result(ref Html h, FreeMoney f)
    {
        var amounts = new Amounts(false);
        List<ItemFigure> foot = [new("free.there", new Piece((ref Html w) => w.Text(amounts.Money(w, f.Held, f.Currency))))];
        if (f.In > 0) foot.Add(new("free.k.income", new Piece((ref Html w) => w.Text("+" + amounts.Money(w, f.In, f.Currency)))));
        if (f.PerDay > 0 && f.End != "late") foot.Add(new("free.day", new Piece((ref Html w) => w.Text(amounts.Money(w, f.PerDay, f.Currency)))));
        new Card(null, new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("fr-figure"u8);
            w.Open(Tag.B); if (f.Free < 0) w.Class("fr-short"u8); w.Text(FreeWords.Figure(w, f, amounts)); w.Close(Tag.B);
            w.Open(Tag.Span); w.Text(FreeWords.Until(w, f) + " · " + FreeWords.Day(w, f, amounts)); w.Close(Tag.Span);
            w.Close(Tag.Div);
            new Base.Ui.ShareBar("free.calc", FreeWords.Shares(w, f, amounts)) { Foot = foot }.Write(ref w);
        })).Write(ref h);
        foreach (var (kind, text) in FreeWords.Notes(h, f, amounts)) new Notice(kind, new Piece((ref Html w) => w.Text(text))).Write(ref h);
    }

    private static FoldCard Accounts(FreeMoney f)
    {
        var on = f.Accounts.Where(a => a.On).ToList();
        return new FoldCard("free.there", new RowList(on.Select(a => new ListRow(new Lead("bank"), new Piece((ref Html w) => w.Text(a.Name)), a.Bank.Length > 0 || a.Amount is null ? new Piece((ref Html w) => { w.Text(a.Bank); if (a.Amount is null) { if (a.Bank.Length > 0) w.Text(" · "); w.T("free.no_balance"); } }) : null,
            new Piece((ref Html w) => { if (a.Amount is { } v) MoneyText.Write(ref w, v, f.Currency); })) { Href = "/accounts/" + a.Id })))
        {
            Lead = new Lead("wallet"), SubPlural = ("free.accounts_n", on.Count), Open = on.Count <= OpenRows,
            Values = new Piece((ref Html w) => w.Text(PlanText.Money(w, f.Held, f.Currency))),
        };
    }

    private static FoldCard Group(in Html h, FreeMoney f, FreeGroup g)
    {
        var rows = g.Lines.Select(l => new ListRow(FreeWords.Tile(g.Kind), new Piece((ref Html w) => w.Text(l.Name)), new Piece((ref Html w) =>
        {
            if (!l.On) { w.T("free.off"); return; }
            if (g.Kind == FreeMoney.Budgets) { w.T("free.budget_line"); return; }
            if (g.Kind == FreeMoney.Goals) { w.T("free.goal_line"); return; }
            if (l.Late) { w.T("free.due"); return; }        // the plan has it on today, its own day is on its page
            w.Text(ContractWords.Near(w, l.Day, f.Today));
            if (l.Times > 1) w.Text(" · " + l.Times.ToString(CultureInfo.InvariantCulture) + "×");
        }), new Piece((ref Html w) => MoneyText.Write(ref w, l.Amount, f.Currency, plusSign: true))) { Href = FreeWords.LinkOf(g.Kind, l.Id), State = l.On ? RowState.None : RowState.Off });
        return new FoldCard("free.k." + g.Kind, new RowList(rows))
        {
            Lead = FreeWords.Tile(g.Kind), SubPlural = ("free.lines_n", g.Lines.Count), Open = g.Lines.Count <= OpenRows,
            Values = g.On ? new Piece((ref Html w) => MoneyText.Write(ref w, g.Sum, f.Currency, plusSign: true)) : new T("free.off"),
        };
    }
}

/// <summary>"Anpassen": until when it looks, what stays untouched, which accounts count and what is taken off, by kind and line by line.</summary>
[Page(FreeWords.Edit, FinanzenHost.Perm.Write, MaxBody = 128 * 1024)]
public sealed class FreeEditPage(ReadFree read, SaveFree save) : Page
{
    private const string FormId = "free-form", UntilField = "until", DayField = "day", KeepField = "keep", AccountField = "account", KindField = "kind", LineField = "line", ShownField = "shown";
    private FreeView _view = null!;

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
        if (_view.Money is not { } money) return PageResult.Redirect(FreeWords.Href);
        var until = FreeChoice.Ends.Contains(form.Get(UntilField)) ? form.Get(UntilField) : FreeChoice.Salary;
        var day = 1;
        if (until == FreeChoice.OwnDay && (!int.TryParse(form.Get(DayField), NumberStyles.None, CultureInfo.InvariantCulture, out day) || day is < 1 or > 31)) return PageResult.From(FormAmount.Refused(DayField));
        var keep = FormAmount.Read(form.Get(KeepField), money.Currency, out var wrong);
        if (wrong) return PageResult.From(FormAmount.Refused(KeepField));

        // as long as nothing is changed every account follows the rule, and one that is added later counts by it; a change is the person's own word about all that stood there
        var ticked = form.GetAll(AccountField).ToHashSet(StringComparer.Ordinal);
        if (!money.Accounts.Any(a => ticked.Contains(a.Id.ToString("D")))) return PageResult.From(FormAmount.Refused(AccountField));
        List<(Guid, bool)> accounts = money.Accounts.All(a => ticked.Contains(a.Id.ToString("D")) == a.On) ? [] : [.. money.Accounts.Select(a => (a.Id, ticked.Contains(a.Id.ToString("D"))))];
        // a line that was left out and does not fall due in this span stays left out: only what the form showed is decided by it
        var shown = form.GetAll(ShownField).ToHashSet(StringComparer.Ordinal);
        var (kinds, lines) = (form.GetAll(KindField), form.GetAll(LineField));
        List<string> off = [.. FreeMoney.Kinds.Where(k => !kinds.Contains(k)), .. (_view.Choice.Off ?? []).Where(x => !FreeMoney.Kinds.Contains(x) && !shown.Contains(x)),
            .. shown.Where(x => Guid.TryParseExact(x, "D", out _) && !lines.Contains(x))];
        var done = await c.Run(save, new FreeChange(new(until, day, off.Count == 0 ? null : [.. off.TakeLast(FreeChoice.MostOff)], keep ?? 0), accounts));
        return done.Ok ? PageResult.Redirect(FreeWords.Href, "free.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("free.edit_title");
        if (_view.Money is not { } f)
        {
            page.AddDialog(new DialogCard("free.edit_title", FreeWords.Href, [new Muted("free.none_text")], [], [new LinkButton(FreeWords.Href, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 's'));
            return;
        }
        var choice = _view.Choice;
        IComponent[] left =
        [
            new FormSegmented(UntilField, "free.reach", Form, [new(FreeChoice.Salary, "free.reach_salary"), new(FreeChoice.Month, "free.reach_month"), new(FreeChoice.OwnDay, "free.reach_day")], choice.Until),
            new ShownWhen(Form, UntilField, [FreeChoice.OwnDay], new FormControl(DayField, "free.day_of_month", Form, ControlKind.Number, 2, choice.Day.ToString(CultureInfo.InvariantCulture)).Hint("free.day_hint")),
            new FormControl(KeepField, "free.keep", Form, ControlKind.Text, 30, choice.Keep == 0 ? "" : FormAmount.Show(choice.Keep, f.Currency)).Hints("off", "decimal").Hint("free.keep_hint"),
            new Piece((ref Html h) => new CheckList(AccountField, "free.accounts", Form, Rows(h, f)).Write(ref h)),
            new Muted("free.accounts_hint"),
        ];
        var lines = f.Groups.SelectMany(g => g.Lines.Select(l => (g.Kind, Line: l))).ToList();
        IComponent[] right =
        [
            new Piece((ref Html h) => new CheckList(KindField, "free.takes", Form, Kinds(h, f, choice)).Write(ref h)),
            .. lines.Select(l => new HiddenField(ShownField, l.Line.Id)),
            .. lines.Count == 0 ? Array.Empty<IComponent>() : [new FoldCard("free.single", new Piece((ref Html h) => new CheckList(LineField, "free.single_label", Form, Lines(h, f, choice, lines)).Write(ref h))) { Quiet = true, Open = lines.Any(l => !choice.Takes(l.Line.Id)) }],
        ];
        page.AddDialog(new DialogCard("free.edit_title", FreeWords.Href, [new Form(FreeWords.Edit, new DialogCols(left, right)) { Id = FormId }], [],
            [new LinkButton(FreeWords.Href, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 'l'));
    }

    private static CheckRow[] Rows(in Html h, FreeMoney f)
    {
        var rows = new CheckRow[f.Accounts.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var a = f.Accounts[i];
            rows[i] = new(a.Id.ToString("D"), null, a.On, a.Name, a.Bank.Length > 0 ? a.Bank : null, End: a.Amount is { } v ? PlanText.Money(h, v, f.Currency) : h.Plain("free.no_balance"));
        }
        return rows;
    }

    private static CheckRow[] Kinds(in Html h, FreeMoney f, FreeChoice choice)
    {
        var rows = new CheckRow[FreeMoney.Kinds.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var kind = FreeMoney.Kinds[i];
            var sum = f.Groups.FirstOrDefault(g => g.Kind == kind)?.Lines.Where(l => choice.Takes(l.Id)).Sum(l => l.Amount) ?? 0;
            rows[i] = new(kind, "free.k." + kind, choice.Takes(kind), End: sum == 0 ? null : PlanText.Money(h, sum, f.Currency), Icon: FreeWords.Look(kind).Icon) { Cat = FreeWords.Look(kind).Cat };
        }
        return rows;
    }

    private static CheckRow[] Lines(in Html h, FreeMoney f, FreeChoice choice, List<(string Kind, FreeLine Line)> lines)
    {
        var rows = new CheckRow[lines.Count];
        for (var i = 0; i < rows.Length; i++) rows[i] = new(lines[i].Line.Id, null, choice.Takes(lines[i].Line.Id), lines[i].Line.Name, h.Plain("free.k." + lines[i].Kind), PlanText.Money(h, lines[i].Line.Amount, f.Currency));
        return rows;
    }
}
