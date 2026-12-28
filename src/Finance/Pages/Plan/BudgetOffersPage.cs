using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Budget-Vorschläge" (PAGES.md): a budget for every category something was spent on lately, the regular ones ticked, each amount a little below what is usual and free to change; a category folds open into its subcategories,
/// which are then budgets of their own. One press makes all that are ticked, and the message takes them back. Three figures stay on top while the list is gone through. An administrator chooses the look: A the columns of the last months, red what is above the amount in the field; B a bar, the amount as a share of what is usual;
/// C a slim row that shows its months and subcategories when it is opened.
/// </summary>
[Page(Address, FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
[Budget(Calls = 2, Trips = 3)]
public sealed class BudgetOffersPage(ReadBudgetProposals read, CreateBudgets create, UndoBudgets undo, ReadLooks looks) : Page
{
    public const string Address = "/budgets/offers";
    internal const string FormId = "budget-offers", Take = "take", AmountOf = "amount-";

    private IReadOnlyList<BudgetOffer> _offers = [];
    private IReadOnlySet<string>? _ticked;
    private bool _admin;
    private char _look = Looks.First;

    // after a post with a wrong amount the page is drawn with what that post read
    public override ValueTask Load(PageContext c) => _ticked is null ? ReadAsync(c) : ValueTask.CompletedTask;

    private async ValueTask ReadAsync(PageContext c)
    {
        var r = await c.Run(read, new BudgetOffersQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _offers = r.Value;
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } set) _look = set.Value[Looks.BudgetOffers];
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
        page.Add(new BudgetOffersForm(_offers, _look, Form, _ticked) { Switch = _admin ? new LookSwitch(Looks.BudgetOffers, _look, Address) : null });
        page.Add(new ActionBar(null, null, new Button("budget.offers_make", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }) { Pill = true });
    }
}

/// <summary>The offers with their boxes and amounts. One markup at every width, <c>BudgetOffersPage.css</c> lays it out; <c>BudgetOffersPage.js</c> keeps the figures on top and the picture of the row right while one types.</summary>
internal sealed class BudgetOffersForm(IReadOnlyList<BudgetOffer> offers, char look, FormState state, IReadOnlySet<string>? ticked) : IComponent
{
    private static readonly Attr DataUsual = Attr.Data("usual"), DataTop = Attr.Data("top");

    /// <summary>Stands under the figures: they cover what is above them on a phone.</summary>
    public LookSwitch? Switch { get; init; }

    private bool On(BudgetOffer o) => ticked?.Contains(o.Key) ?? o.Regular;
    /// <summary>An offered amount is a whole figure, so it stands without cents.</summary>
    private static string Number(decimal n) => n.ToString(CultureInfo.InvariantCulture);

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css); h.Use("p/BudgetOffersPage.css"); h.Use("p/BudgetOffersPage.js");
        Total(ref h);
        if (Switch is not null || look == 'a')
        {
            h.Open(Tag.Div); h.Class("bv-head"u8);
            Switch?.Write(ref h);
            if (look == 'a') { h.Open(Tag.P); h.Class("bv-key"u8); h.T("budget.offers_over"); h.Close(Tag.P); }
            h.Close(Tag.Div);
        }
        new Form(BudgetOffersPage.Address, new Piece(List)) { Id = BudgetOffersPage.FormId, Layout = "" }.Write(ref h);
    }

    /// <summary>What the ticked ones come to. Different currencies are never added up: then the count stands alone.</summary>
    private void Total(ref Html h)
    {
        var taken = offers.SelectMany(o => o.Parts.Where(On) is var parts && parts.Any() && !On(o) ? parts : On(o) ? [o] : []).ToList();
        var one = offers.Select(o => o.Currency).Distinct().Count() == 1;
        var sum = taken.Sum(o => FormAmount.Read(state.Value(BudgetOffersPage.AmountOf + o.Key), o.Currency, out _) ?? o.Amount);
        var tiles = new List<FigureTile> { new(Ic.Check, 0, h.Plain("budget.offers_count"), taken.Count.ToString(CultureInfo.InvariantCulture)) };
        if (one)
        {
            tiles.Add(new(Ic.Calendar, 5, h.Plain("budget.offers_sum"), PlanText.Whole(h, sum, offers[0].Currency)));
            tiles.Add(new(Sym.Piggy, 2, h.Plain("budget.offers_saved"), PlanText.Whole(h, Math.Max(0m, taken.Sum(o => o.Usual) - sum), offers[0].Currency)));
        }
        h.Open(Tag.Div); h.Class("bv-total"u8); if (one) h.Set(Attr.Data("currency"), MoneyText.Sign(offers[0].Currency));
        new FigureTiles([.. tiles]).Write(ref h);
        h.Close(Tag.Div);
    }

    private void List(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("bv-offers"u8); h.Class("bv-" + look);
        foreach (var o in offers)
        {
            h.Open(Tag.Li);
            Row(ref h, o, null);
            if (o.Parts.Count > 0 || look == 'c')
            {
                h.Open(Tag.Details); h.Class("bv-parts"u8); if (o.Parts.Any(p => ticked?.Contains(p.Key) == true)) h.Flag(Attr.Open);
                h.Open(Tag.Summary); h.AttrT(Attr.AriaLabel, look == 'c' ? "budget.offers_more" : "budget.offers_parts"); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
                h.Open(Tag.Div); h.Class("bv-open"u8);
                if (look == 'c') Months(ref h, o);
                if (o.Parts.Count > 0)
                {
                    h.Open(Tag.Ul);
                    foreach (var p in o.Parts) { h.Open(Tag.Li); Row(ref h, p, o); h.Close(Tag.Li); }
                    h.Close(Tag.Ul);
                }
                h.Close(Tag.Div);
                h.Close(Tag.Details);
            }
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    private void Row(ref Html h, BudgetOffer o, BudgetOffer? of)
    {
        var name = AmountName(o);
        var on = of is null ? On(o) && !(ticked is not null && o.Parts.Any(On)) : ticked?.Contains(o.Key) == true;
        h.Open(Tag.Div); h.Class("bv-row"u8);
        h.Open(Tag.Label); h.Class("bv-who"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, BudgetOffersPage.Take); h.Set(Attr.Value, o.Key); h.Set(DataUsual, Number(o.Usual)); if (on) h.Flag(Attr.Checked);
        BudgetPieces.Sign(ref h, o.Name, o.CategoryId, o.Sign);
        h.Open(Tag.Span); h.Class("bv-name"u8);
        h.Open(Tag.B); if (of is not null && !o.Whole) h.T("budget.offers_alone"); else h.Text(o.Name); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(Facts(h, o)); h.Close(Tag.Small);
        h.Close(Tag.Span);
        h.Close(Tag.Label);
        var now = FormAmount.Read(state.Value(name), o.Currency, out _) ?? o.Amount;
        if (look == 'a') Columns(ref h, o, now);
        else if (look == 'b') new Meter((double)Math.Min(now, o.Usual), (double)o.Usual) { Inline = true, InlineSize = MeterSize.Narrow, Cat = Colour(o), LabelKey = "budget.offers_share" }.Write(ref h);
        h.Open(Tag.Div); h.Class("bv-amount"u8);
        new AmountField(name, "budget.amount", state, o.Currency, FormAmount.Easy(o.Amount, o.Currency)) { HideLabel = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>"Durchschnitt 90 € · in 2 von 6 Monaten · 4 Unterkategorien".</summary>
    private static string Facts(in Html h, BudgetOffer o)
    {
        var facts = new List<string> { Said(h, "budget.offers_usual", "{amount}", PlanText.Whole(h, o.Usual, o.Currency).Replace(' ', '\u00a0')) };
        if (o.Months < BudgetProposals.MinMonths) facts.Add(Said(h, "budget.offers_months", "{n}", Number(o.Months)).Replace("{of}", Number(BudgetProposals.Window), StringComparison.Ordinal));
        if (o.Parts.Count > 0) facts.Add(Said(h, "budget.offers_parts_n", "{n}", Number(o.Parts.Count)));
        return string.Join(" · ", facts);
    }

    private static string Said(in Html h, string key, string name, string value) => h.Plain(key).Replace(name, value, StringComparison.Ordinal);

    private static int Colour(BudgetOffer o) => BudgetPieces.Colour(o.CategoryId, o.Sign);

    /// <summary>The columns of the last months; the same ones in red lie over them, cut off at the amount in the field.</summary>
    private static void Columns(ref Html h, BudgetOffer o, decimal now)
    {
        // room above the highest of them, so an amount that is moved up stays in the picture
        var top = Math.Max(o.Spends.Max(), Math.Max(o.Usual, now)) * 1.1m;
        double[] spends = [.. o.Spends.Select(v => (double)v)];
        h.Open(Tag.Div); h.Class("bv-spark"u8); h.Set(DataTop, Number(top));
        new Spark(spends) { Max = (double)top, Form = PartForm.B, Cat = Colour(o), LabelKey = "budget.offers_spark" }.Write(ref h);
        h.Open(Tag.Div); h.Class("bv-over"u8); h.Class("sp-v-" + Number((int)Math.Clamp(Math.Round(now / top * 100m), 0m, 100m))); h.Set(Attr.AriaHidden, "true");
        new Spark(spends) { Max = (double)top, Form = PartForm.B, Tone = "danger" }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>The same months large, each with its name and amount.</summary>
    private static void Months(ref Html h, BudgetOffer o)
    {
        var first = BudgetProposals.ClosedMonths(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).DateTime));
        var moments = new List<SparkMoment>();
        for (var i = 0; i < o.Spends.Count; i++) moments.Add(new(BudgetPieces.ShortMonth(h, first[i]), PlanText.Whole(h, o.Spends[i], o.Currency)));
        h.Open(Tag.Div); h.Class("bv-months"u8);
        new Spark([.. o.Spends.Select(v => (double)v)]) { Form = PartForm.B, Cat = Colour(o), LabelKey = "budget.offers_spark", Moments = moments }.Write(ref h);
        h.Close(Tag.Div);
    }

    private static string AmountName(BudgetOffer o) => BudgetOffersPage.AmountOf + o.Key;
}
