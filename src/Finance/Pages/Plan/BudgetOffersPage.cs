using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Budget-Vorschläge" (PAGES.md): a budget for every category something was spent on lately, the regular ones ticked, each amount a little below what is usual and free to change; a category folds open into its subcategories,
/// which are then budgets of their own. One press makes all that are ticked, and the message takes them back. Three looks (<see cref="Looks.BudgetOffers"/>): A a list, B a tile for each, C how much less for all at once.
/// </summary>
// the offers in one trip, and for an administrator the look
[Page(Address, FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
[Budget(Calls = 2, Trips = 3)]
public sealed class BudgetOffersPage(ReadBudgetProposals read, CreateBudgets create, UndoBudgets undo, ReadLooks looks) : Page
{
    public const string Address = "/budgets/offers";
    internal const string FormId = "budget-offers", Take = "take", AmountOf = "amount-";

    private IReadOnlyList<BudgetOffer> _offers = [];
    private IReadOnlySet<string>? _ticked;
    private char _look = Looks.First;
    private int _less = BudgetProposals.Less;
    private bool _admin;

    // after a post with a wrong amount the page is drawn with what that post read
    public override ValueTask Load(PageContext c) => _ticked is null ? ReadAsync(c, c.Query("less")) : ValueTask.CompletedTask;

    private async ValueTask ReadAsync(PageContext c, string? less)
    {
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.BudgetOffers];
        // how much less is a choice of look C alone: the others always offer a tenth less
        if (_look == 'c' && int.TryParse(less, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && BudgetProposals.Levels.Contains(n)) _less = n;
        var r = await c.Run(read, new BudgetOffersQuery(_less));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _offers = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.Query("undo") is { } made)
        {
            var back = await c.Run(undo, new BudgetsMade(long.TryParse(made, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0));
            return back.Ok || back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, back.Ok ? "budget.offers_undone" : "budget.offers_undone_gone") : PageResult.Fail(back.Error);
        }
        // what an offer counts is read again, never taken from the form: only which ones and how much is the person's
        await ReadAsync(c, form.Get("less"));
        _ticked = form.GetAll(Take).ToHashSet(StringComparer.Ordinal);
        List<BudgetRequest> wanted = [];
        var wrong = new Dictionary<string, string>();
        foreach (var top in _offers)
        {
            var parts = top.Parts.Where(p => _ticked.Contains(p.Key)).ToList();
            // subcategories stand for their category: both together would count the same money twice
            foreach (var o in parts.Count > 0 ? parts : _ticked.Contains(top.Key) ? [top] : [])
            {
                var typed = form.Get(AmountOf + o.Key);
                var amount = FormAmount.Read(typed, o.Currency, out _);
                if (amount is not > 0 || !Money.Of(amount.Value, o.Currency).Ok) wrong[AmountOf + o.Key] = string.IsNullOrWhiteSpace(typed) ? Validator.Required : Validator.NotValid;
                else wanted.Add(Request(o, amount.Value));
            }
        }
        if (wrong.Count > 0) return PageResult.From(Error.Invalid("invalid", "The request is not valid.") with { Fields = wrong });
        if (wanted.Count == 0) return PageResult.Redirect(Address, "budget.offers_none");
        var done = await c.Run(create, new BudgetsRequest(wanted));
        return done.Ok
            ? PageResult.Redirect("/budgets", wanted.Count == 1 ? "budget.added" : "budget.offers_made", [("n", wanted.Count)], new HintAction(Address + "?undo=" + done.Value.ToString(CultureInfo.InvariantCulture), "common.undo", Post: true))
            : PageResult.From(done.Error!);
    }

    /// <summary>The monthly budget an offer stands for.</summary>
    internal static BudgetRequest Request(BudgetOffer o, decimal amount) =>
        new(o.Name, amount, o.Currency, "monthly", null, null, null, null, "off", "first", null, true, [new ScopeCategoryRequest(o.CategoryId, o.Whole)], [], [], []);

    public override void Define(PageBody page)
    {
        page.Title("budget.offers_title").Back("/budgets");
        if (_offers.Count == 0)
        {
            page.Add(new EmptyState(Ic.Spark, "budget.offers_empty", "budget.offers_empty_text", "/budgets/new", "budget.new"));
            return;
        }
        page.Add(new BudgetOffersForm(_offers, Form, _look, _less, _ticked, _admin ? new LookSwitch(Looks.BudgetOffers, _look, Address) : null));
        page.Add(new ActionBar(null, null, new Button("budget.offers_make", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }) { Pill = true });
    }
}

/// <summary>The offers with their boxes and amounts. The markup of a row is the same in every look; <c>BudgetOffersPage.css</c> lays it out, <c>BudgetOffersPage.js</c> keeps the count and the sum on top right.</summary>
internal sealed class BudgetOffersForm(IReadOnlyList<BudgetOffer> offers, FormState state, char look, int less, IReadOnlySet<string>? ticked, LookSwitch? looks) : IComponent
{
    private static readonly Attr DataUsual = Attr.Data("usual"), DataAmount = Attr.Data("amount"), DataCount = Attr.Data("count"), DataSum = Attr.Data("sum"), DataSaved = Attr.Data("saved");

    private bool On(BudgetOffer o) => ticked?.Contains(o.Key) ?? o.Regular;
    /// <summary>An offered amount is a whole figure, so it stands without cents.</summary>
    private static string Number(decimal n) => n.ToString(CultureInfo.InvariantCulture);

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css); h.Use("p/BudgetOffersPage.css"); h.Use("p/BudgetOffersPage.js");
        h.Open(Tag.Div); h.Class("bv-top"u8);
        Total(ref h);
        looks?.Write(ref h);
        h.Close(Tag.Div);
        if (look == 'c') Levels(ref h);
        new Form(BudgetOffersPage.Address, new HiddenField("less", less.ToString(CultureInfo.InvariantCulture)), new Piece(List)) { Id = BudgetOffersPage.FormId, Layout = "" }.Write(ref h);
    }

    /// <summary>What the ticked ones come to. Different currencies are never added up: then the count stands alone.</summary>
    private void Total(ref Html h)
    {
        var taken = offers.SelectMany(o => o.Parts.Where(On) is var parts && parts.Any() && !On(o) ? parts : On(o) ? [o] : []).ToList();
        var one = offers.Select(o => o.Currency).Distinct().Count() == 1;
        var sum = taken.Sum(o => FormAmount.Read(state.Value(BudgetOffersPage.AmountOf + o.Key), o.Currency, out _) ?? o.Amount);
        h.Open(Tag.Div); h.Class("bv-total"u8); if (one) h.Set(Attr.Data("currency"), MoneyText.Sign(offers[0].Currency));
        Figure(ref h, DataCount, taken.Count.ToString(CultureInfo.InvariantCulture), "budget.offers_count");
        if (one)
        {
            Figure(ref h, DataSum, PlanText.Whole(h, sum, offers[0].Currency), "budget.offers_sum");
            Figure(ref h, DataSaved, PlanText.Whole(h, Math.Max(0m, taken.Sum(o => o.Usual) - sum), offers[0].Currency), "budget.offers_saved");
        }
        h.Close(Tag.Div);
    }

    private static void Figure(ref Html h, Attr mark, string value, string key)
    {
        h.Open(Tag.P); h.Open(Tag.B); h.Flag(mark); h.Text(value); h.Close(Tag.B); h.Gap(); h.Open(Tag.Span); h.T(key); h.Close(Tag.Span); h.Close(Tag.P);
    }

    /// <summary>Look C: how much less than usual, for all at once.</summary>
    private void Levels(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bv-levels"u8);
        h.Open(Tag.H2); h.T("budget.offers_less"); h.Close(Tag.H2);
        new Capsule("budget.offers_less", [.. BudgetProposals.Levels.Select(n => new NavLink(BudgetOffersPage.Address + "?less=" + n.ToString(CultureInfo.InvariantCulture), "budget.less_" + n.ToString(CultureInfo.InvariantCulture), n == less))]).Write(ref h);
        h.Close(Tag.Div);
    }

    private void List(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bv-room"u8);
        h.Open(Tag.Ul); h.Class("bv-offers"u8); h.Class(look switch { 'b' => "tiles"u8, 'c' => "short"u8, _ => "rows"u8 });
        foreach (var o in offers)
        {
            h.Open(Tag.Li);
            Row(ref h, o, null);
            if (o.Parts.Count > 0)
            {
                h.Open(Tag.Details); h.Class("bv-parts"u8); if (o.Parts.Any(p => ticked?.Contains(p.Key) == true)) h.Flag(Attr.Open);
                h.Open(Tag.Summary); h.T("budget.offers_parts"); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
                h.Open(Tag.Ul);
                foreach (var p in o.Parts) { h.Open(Tag.Li); Row(ref h, p, o); h.Close(Tag.Li); }
                h.Close(Tag.Ul);
                h.Close(Tag.Details);
            }
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    private void Row(ref Html h, BudgetOffer o, BudgetOffer? of)
    {
        var name = AmountName(o);
        var on = of is null ? On(o) && !(ticked is not null && o.Parts.Any(On)) : ticked?.Contains(o.Key) == true;
        h.Open(Tag.Div); h.Class("bv-row"u8);
        h.Open(Tag.Label); h.Class("bv-who"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, BudgetOffersPage.Take); h.Set(Attr.Value, o.Key); h.Set(DataUsual, Number(o.Usual)); if (on) h.Flag(Attr.Checked);
        if (of is null) BudgetPieces.Sign(ref h, o.Name, o.CategoryId, o.Sign);
        h.Open(Tag.Span); h.Class("bv-name"u8);
        h.Open(Tag.B); if (of is not null && !o.Whole) h.T("budget.offers_alone"); else h.Text(o.Name); h.Close(Tag.B);
        h.Open(Tag.Small); h.T("budget.offers_usual", "amount", PlanText.Whole(h, o.Usual, o.Currency)); if (o.Months < BudgetProposals.MinMonths) { h.Text(" · "); h.T("budget.offers_months", ("n", o.Months.ToString(CultureInfo.InvariantCulture)), ("of", BudgetProposals.Window.ToString(CultureInfo.InvariantCulture))); } h.Close(Tag.Small);
        h.Close(Tag.Span);
        h.Close(Tag.Label);
        if (of is null && look != 'c')
        {
            h.Open(Tag.Div); h.Class("bv-spark"u8);
            new Spark([.. o.Spends.Select(v => (double)v)]) { Form = PartForm.B, Cat = BudgetPieces.Colour(o.CategoryId, o.Sign), LabelKey = "budget.offers_spark" }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Open(Tag.Div); h.Class("bv-amount"u8);
        new FormControl(name, "budget.amount", state, ControlKind.Text, 30, Number(o.Amount)).LabelHidden().Hints("off", "decimal").Write(ref h);
        h.Open(Tag.Span); h.Text(MoneyText.Sign(o.Currency)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static string AmountName(BudgetOffer o) => BudgetOffersPage.AmountOf + o.Key;
}
