using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Budget-Vorschläge" (PAGES.md): a budget for every category something was spent on lately, the regular ones ticked, each amount a little below what is usual and free to change; a category folds open into its subcategories,
/// which are then budgets of their own. One press makes all that are ticked, and the message takes them back. A list on a wide window, a tile for each on a narrow one; the columns of the last months carry two lines, the average and the amount that stands in the field.
/// </summary>
[Page(Address, FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
[Budget(Calls = 1, Trips = 2)]
public sealed class BudgetOffersPage(ReadBudgetProposals read, CreateBudgets create, UndoBudgets undo) : Page
{
    public const string Address = "/budgets/offers";
    internal const string FormId = "budget-offers", Take = "take", AmountOf = "amount-";

    private IReadOnlyList<BudgetOffer> _offers = [];
    private IReadOnlySet<string>? _ticked;

    // after a post with a wrong amount the page is drawn with what that post read
    public override ValueTask Load(PageContext c) => _ticked is null ? ReadAsync(c) : ValueTask.CompletedTask;

    private async ValueTask ReadAsync(PageContext c)
    {
        var r = await c.Run(read, new BudgetOffersQuery());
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
        await ReadAsync(c);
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
        page.Add(new BudgetOffersForm(_offers, Form, _ticked));
        page.Add(new ActionBar(null, null, new Button("budget.offers_make", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }) { Pill = true });
    }
}

/// <summary>The offers with their boxes and amounts. One markup at every width, <c>BudgetOffersPage.css</c> lays it out; <c>BudgetOffersPage.js</c> keeps the count, the sum and the line of the amount right while one types.</summary>
internal sealed class BudgetOffersForm(IReadOnlyList<BudgetOffer> offers, FormState state, IReadOnlySet<string>? ticked) : IComponent
{
    private static readonly Attr DataUsual = Attr.Data("usual"), DataAmount = Attr.Data("amount"), DataCount = Attr.Data("count"), DataSum = Attr.Data("sum"), DataSaved = Attr.Data("saved"), DataTop = Attr.Data("top");

    private bool On(BudgetOffer o) => ticked?.Contains(o.Key) ?? o.Regular;
    /// <summary>An offered amount is a whole figure, so it stands without cents.</summary>
    private static string Number(decimal n) => n.ToString(CultureInfo.InvariantCulture);

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css); h.Use("p/BudgetOffersPage.css"); h.Use("p/BudgetOffersPage.js");
        h.Use(FigureTile.Css);
        Total(ref h);
        h.Open(Tag.Ul); h.Class("bv-key"u8);
        h.Open(Tag.Li); h.Class("usual"u8); h.T("budget.offers_line_usual"); h.Close(Tag.Li);
        h.Open(Tag.Li); h.Class("now"u8); h.T("budget.offers_line_now"); h.Close(Tag.Li);
        h.Close(Tag.Ul);
        new Form(BudgetOffersPage.Address, new Piece(List)) { Id = BudgetOffersPage.FormId, Layout = "" }.Write(ref h);
    }

    /// <summary>What the ticked ones come to. Different currencies are never added up: then the count stands alone.</summary>
    private void Total(ref Html h)
    {
        var taken = offers.SelectMany(o => o.Parts.Where(On) is var parts && parts.Any() && !On(o) ? parts : On(o) ? [o] : []).ToList();
        var one = offers.Select(o => o.Currency).Distinct().Count() == 1;
        var sum = taken.Sum(o => FormAmount.Read(state.Value(BudgetOffersPage.AmountOf + o.Key), o.Currency, out _) ?? o.Amount);
        h.Open(Tag.Ul); h.Class("fg-list"u8); h.Class("bv-total"u8); if (one) h.Set(Attr.Data("currency"), MoneyText.Sign(offers[0].Currency));
        Figure(ref h, DataCount, taken.Count.ToString(CultureInfo.InvariantCulture), "budget.offers_count", Ic.Check, 0);
        if (one)
        {
            Figure(ref h, DataSum, PlanText.Whole(h, sum, offers[0].Currency), "budget.offers_sum", Ic.Calendar, 5);
            Figure(ref h, DataSaved, PlanText.Whole(h, Math.Max(0m, taken.Sum(o => o.Usual) - sum), offers[0].Currency), "budget.offers_saved", Sym.Piggy, 2);
        }
        h.Close(Tag.Ul);
    }

    private static void Figure(ref Html h, Attr mark, string value, string key, string icon, int cat)
    {
        h.Open(Tag.Li); new Avatar("") { IconName = icon, Cat = cat, Square = true }.Write(ref h); h.Open(Tag.Span); h.T(key); h.Close(Tag.Span); h.Open(Tag.B); h.Flag(mark); h.Text(value); h.Close(Tag.B); h.Close(Tag.Li);
    }

    private void List(ref Html h)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Ul); h.Class("bv-offers"u8);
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
        if (of is null)
        {
            h.Open(Tag.Div); h.Class("bv-spark"u8);
            var now = FormAmount.Read(state.Value(name), o.Currency, out _) ?? o.Amount;
            // room above the highest of them, so a line that is moved up stays in the picture
            var top = Math.Max(Math.Max(o.Spends.Max(), o.Usual), Math.Max(o.Amount, now)) * 1.15m;
            h.Set(DataTop, Number(top));
            new Spark([.. o.Spends.Select(v => (double)v)]) { Max = (double)top, Form = PartForm.B, Cat = BudgetPieces.Colour(o.CategoryId, o.Sign), LabelKey = "budget.offers_spark" }.Write(ref h);
            Line(ref h, "usual", o.Usual / top);
            Line(ref h, "now", now / top);
            h.Close(Tag.Div);
        }
        h.Open(Tag.Div); h.Class("bv-amount"u8);
        new AmountField(name, "budget.amount", state, o.Currency, FormAmount.Easy(o.Amount, o.Currency)) { HideLabel = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>A line across the columns at a share of their height, by the steps the base's columns have.</summary>
    private static void Line(ref Html h, string kind, decimal share)
    {
        h.Open(Tag.Span); h.Class("bv-line"u8); h.Class(kind); h.Class("sp-v-" + ((int)Math.Clamp(Math.Round(share * 100m), 0m, 100m)).ToString(CultureInfo.InvariantCulture)); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span);
    }

    private static string AmountName(BudgetOffer o) => BudgetOffersPage.AmountOf + o.Key;
}
