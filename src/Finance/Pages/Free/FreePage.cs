using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Free;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Frei bis zum Gehalt" (PAGES.md): the figure, the bar with its parts and the kinds as cards. Every line is the link to its own page. "Anpassen" opens <see cref="FreeEditPage"/>.
/// </summary>
[Page(FreeWords.Href, FinanzenHost.Perm.Read)]
public sealed class FreePage(ReadFree read, ReadLooks looks) : Page
{
    private FreeMoney? _free;
    private bool _write, _admin;
    private char _look = Looks.First;
    private string? _part;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _free = r.Value.Money;
        _part = c.Query("part");
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } set) _look = set.Value[Looks.FreePage];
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
            var amounts = new Amounts(false);
            foreach (var (kind, text) in FreeWords.Notes(h, f, amounts)) new Notice(kind, new Piece((ref Html w) => w.Text(text))).Write(ref h);
        }));
        if (_admin) page.Add(new LookSwitch(Looks.FreePage, _look, FreeWords.Href));
        page.Add(new FreeOverview(f, _look, _part));
        if (_write) page.Add(new ActionBar(null, null, [new LinkButton(FreeWords.Edit, "free.edit", ButtonKind.Primary) { IconName = Ic.Sliders, Dialog = true }]) { Pill = true });
    }
}

/// <summary>"Anpassen": until when it looks, what stays untouched, which accounts count and what is taken off, by kind and line by line.</summary>
[Page(FreeWords.Edit, FinanzenHost.Perm.Write, MaxBody = 128 * 1024)]
[Budget(Calls = 3, Trips = 7)]
public sealed class FreeEditPage(ReadFree read, ReadSigns signs, SaveFree save) : Page
{
    private const string FormId = "free-form", UntilField = "until", DayField = "day", KeepField = "keep", AccountField = "account", KindField = "kind", LineField = "line", ShownField = "shown";
    private FreeView _view = null!;
    private FormData? _posted;
    private IReadOnlyDictionary<Guid, Sign> _signs = new Dictionary<Guid, Sign>();

    // after a refused post the ticks are the person's, not the stored ones
    private bool Ticked(string field, string value, bool stored) => _posted is null ? stored : _posted.GetAll(field).Contains(value);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_view.Money is not { } f) return;
        var seen = await c.Run(signs, [.. f.Groups.SelectMany(g => g.Lines).Select(l => Guid.TryParseExact(l.Id, "D", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()]);
        if (seen.Ok) _signs = seen.Value;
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
        page.Add(new Piece((ref Html h) => h.Use(FreeWords.Css)));
        IComponent[] parts =
        [
            new El(Tag.Div,
                new FormSegmented(UntilField, "free.reach", Form, [new(FreeChoice.Salary, "free.reach_salary") { IconName = "wallet" }, new(FreeChoice.Month, "free.reach_month") { IconName = Ic.Calendar }, new(FreeChoice.OwnDay, "free.reach_day") { IconName = Ic.Edit }], choice.Until),
                new ShownWhen(Form, UntilField, [FreeChoice.OwnDay], new FormControl(DayField, "free.day_of_month", Form, ControlKind.Number, 2, choice.Day.ToString(CultureInfo.InvariantCulture)).Hint("free.day_hint")),
                new AmountField(KeepField, "free.keep", Form, f.Currency, choice.Keep == 0 ? "" : FormAmount.Show(choice.Keep, f.Currency))).Class("fe-top"),
            new El(Tag.Div,
                new Piece((ref Html h) => new CheckTree("", AccountField, "free.accounts", Form, Accounts(h, f)).Write(ref h)),
                new El(Tag.Div,
                    new Piece((ref Html h) => new CheckTree(KindField, LineField, "free.comes", Form, [Kind(h, f, choice, "income")]).Write(ref h)),
                    new Piece((ref Html h) => { if (f.Waits.Count > 0) StartFrame.Tray(ref h, [.. f.Waits.Select(w => FreePart.Waiting(f, w))]); }),
                    new Piece((ref Html h) => new CheckTree(KindField, LineField, "free.goes", Form, Goes(h, f, choice)).Write(ref h))).Class("fe-kinds")).Class("fe-areas"),
            .. f.Groups.SelectMany(g => g.Lines).Select(l => new HiddenField(ShownField, l.Id)),
        ];
        page.AddDialog(new DialogCard("free.edit_title", FreeWords.Href, [new Form(FreeWords.Edit, parts) { Id = FormId, Layout = "fe" }], [],
            [new LinkButton(FreeWords.Href, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 'l'));
    }

    private List<TickGroup> Accounts(in Html h, FreeMoney f)
    {
        var amounts = new Dictionary<Guid, string>();
        foreach (var a in f.Accounts) amounts[a.Id] = a.Amount is { } v ? PlanText.Money(h, v, f.Currency) : h.Plain("free.no_balance");
        return AccountGroups.Of(f.Accounts, a => a.Bank, (a, mark) => new Tick(a.Id.ToString("D"), a.Name, Ticked(AccountField, a.Id.ToString("D"), a.On), mark, null, amounts[a.Id]),
            a => new Avatar(a.Name) { IconName = "bank", Cat = a.Bank.Length > 0 ? BankLook.Tone(a.Bank) : AccountRows.Colour(a.Id), Square = true });
    }

    private TickGroup[] Goes(in Html h, FreeMoney f, FreeChoice choice)
    {
        List<TickGroup> all = [];
        foreach (var kind in FreeMoney.Kinds) if (kind != "income") all.Add(Kind(h, f, choice, kind));
        return [.. all];
    }

    /// <summary>One kind with its lines, each with the sign of its category or its own; one without shows the sign of the kind.</summary>
    private TickGroup Kind(in Html h, FreeMoney f, FreeChoice choice, string kind)
    {
        var takes = Ticked(KindField, kind, choice.Takes(kind));
        var look = FreeWords.Look(kind);
        List<Tick> under = [];
        foreach (var l in f.Groups.FirstOrDefault(g => g.Kind == kind)?.Lines ?? [])
        {
            var sign = Guid.TryParseExact(l.Id, "D", out var id) ? _signs.GetValueOrDefault(id) : null;
            under.Add(new Tick(l.Id, l.Name, takes && Ticked(LineField, l.Id, choice.Takes(l.Id)),
                new Avatar(l.Name) { IconName = sign?.Icon is { } icon && IconSprite.Has(icon) ? icon : look.Icon, Cat = (sign?.Color ?? look.Cat) % 10, Square = true }, null, PlanText.Money(h, l.Amount, f.Currency)));
        }
        return new TickGroup(kind, h.Plain("free.k." + kind), takes, new Avatar(h.Plain("free.k." + kind)) { IconName = look.Icon, Cat = look.Cat, Square = true }, under);
    }
}
