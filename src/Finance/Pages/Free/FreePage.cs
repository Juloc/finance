using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Free;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Frei bis zum Gehalt" (PAGES.md) in one of three looks (<see cref="Looks"/>): A the bar with its parts and the kinds as cards, all folded; B the calculation line by line like a receipt; C the days until payday with what is
/// left after each. Every line is the link to its own page. "Anpassen" opens <see cref="FreeEditPage"/>.
/// </summary>
[Page(FreeWords.Href, FinanzenHost.Perm.Read)]
public sealed class FreePage(ReadFree read, ReadLooks looks) : Page
{
    private FreeMoney? _free;
    private bool _write, _admin;
    private char _look = Looks.First;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _free = r.Value.Money;
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.Free];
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
        if (_admin) page.Add(new LookSwitch(Looks.Free, _look, FreeWords.Href));
        page.Add(new Piece((ref Html h) =>
        {
            var amounts = new Amounts(false);
            foreach (var (kind, text) in FreeWords.Notes(h, f, amounts)) new Notice(kind, new Piece((ref Html w) => w.Text(text))).Write(ref h);
        }));
        page.Add(_look switch { 'b' => new FreeSheet(f), 'c' => new FreeDays(f), _ => new FreeOverview(f) });
        if (_write) page.Add(new ActionBar(null, null, [new LinkButton(FreeWords.Edit, "free.edit", ButtonKind.Primary) { IconName = Ic.Sliders, Dialog = true }]) { Pill = true });
    }
}

/// <summary>"Anpassen": until when it looks, what stays untouched, which accounts count and what is taken off, by kind and line by line.</summary>
[Page(FreeWords.Edit, FinanzenHost.Perm.Write, MaxBody = 128 * 1024)]
public sealed class FreeEditPage(ReadFree read, SaveFree save) : Page
{
    private const string FormId = "free-form", UntilField = "until", DayField = "day", KeepField = "keep", AccountField = "account", KindField = "kind", LineField = "line", ShownField = "shown";
    private FreeView _view = null!;
    private FormData? _posted;

    // after a refused post the ticks are the person's, not the stored ones
    private bool Ticked(string field, string value, bool stored) => _posted is null ? stored : _posted.GetAll(field).Contains(value);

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
        _posted = form;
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
            .. shown.Where(x => Guid.TryParseExact(x, "D", out _) && !lines.Contains(x) && (kinds.Contains(KindOf(money, x)) || !_view.Choice.Takes(x)))];
        var done = await c.Run(save, new FreeChange(new(until, day, off.Count == 0 ? null : [.. off.TakeLast(FreeChoice.MostOff)], keep ?? 0), accounts));
        return done.Ok ? PageResult.Redirect(FreeWords.Href, "free.saved") : PageResult.From(done.Error!);
    }

    // the lines of a kind that is left out as a whole are not left out one by one: when it counts again, all of them do
    private static string KindOf(FreeMoney f, string line) => f.Groups.FirstOrDefault(g => g.Lines.Any(l => l.Id == line))?.Kind ?? "";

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
            new FormControl(KeepField, "free.keep", Form, ControlKind.Text, 30, choice.Keep == 0 ? "" : FormAmount.Show(choice.Keep, f.Currency)).Amount(MoneyText.Sign(f.Currency)).Hint("free.keep_hint"),
            new Piece((ref Html h) => new CheckTree("", AccountField, "free.accounts", Form, AccountGroups.Of(h, f.Accounts, a => a.Bank, Row(h, f))) { Limited = true }.Write(ref h)),
            new Muted("free.accounts_hint"),
        ];
        IComponent[] right =
        [
            new Piece((ref Html h) => new CheckTree(KindField, LineField, "free.takes", Form, Kinds(h, f, choice)).Write(ref h)),
            .. f.Groups.SelectMany(g => g.Lines).Select(l => new HiddenField(ShownField, l.Id)),
        ];
        page.AddDialog(new DialogCard("free.edit_title", FreeWords.Href, [new Form(FreeWords.Edit, new DialogCols(left, right)) { Id = FormId }], [],
            [new LinkButton(FreeWords.Href, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 'l'));
    }

    private Func<FreeAccount, bool, CheckRow> Row(in Html h, FreeMoney f)
    {
        var amounts = new Dictionary<Guid, string?>();
        foreach (var a in f.Accounts) amounts[a.Id] = a.Amount is { } v ? PlanText.Money(h, v, f.Currency) : null;
        var none = h.Plain("free.no_balance");
        return (a, alone) => new(a.Id.ToString("D"), null, Ticked(AccountField, a.Id.ToString("D"), a.On), a.Name, alone && a.Bank.Length > 0 ? a.Bank : null, End: amounts[a.Id] ?? none, Icon: "bank") { Cat = AccountRows.Colour(a.Id) };
    }

    private CheckGroup[] Kinds(in Html h, FreeMoney f, FreeChoice choice)
    {
        var rows = new CheckGroup[FreeMoney.Kinds.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var kind = FreeMoney.Kinds[i];
            var takes = Ticked(KindField, kind, choice.Takes(kind));
            var lines = f.Groups.FirstOrDefault(g => g.Kind == kind)?.Lines ?? [];
            var under = new CheckRow[lines.Count];
            for (var k = 0; k < under.Length; k++) under[k] = new(lines[k].Id, null, takes && Ticked(LineField, lines[k].Id, choice.Takes(lines[k].Id)), lines[k].Name, End: PlanText.Money(h, lines[k].Amount, f.Currency));
            rows[i] = new(kind, "free.k." + kind, null, takes, under)
                { Icon = FreeWords.Look(kind).Icon, Cat = FreeWords.Look(kind).Cat, End = lines.Count == 0 ? null : PlanText.Money(h, lines.Sum(l => l.Amount), f.Currency) };
        }
        return rows;
    }
}
