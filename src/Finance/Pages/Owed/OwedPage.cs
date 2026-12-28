using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Owed;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Raten und später bezahlen" (PAGES.md): what is still to be paid and what goes off month by month at the left, each purchase at the right with the link to where it is explained.</summary>
[Page(OwedWords.Href, FinanzenHost.Perm.Read)]
[Budget(Trips = 4)]
public sealed class OwedPage(ReadOwed read) : Page
{
    private OwedMoney? _owed;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _owed = r.Value.Money;
    }

    public override void Define(PageBody page)
    {
        page.Title("owed.title").Back("/").HeadUnseen();
        page.Add(new Piece((ref Html h) => h.Use(OwedWords.Css)));
        if (_owed is not { } o)
        {
            page.Add(new Card(null, new EmptyState(Ic.Check, "owed.none_title", "owed.none_text", "/", "nav.start", Ic.Right)));
            return;
        }
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("ow-page"u8);
            h.Open(Tag.Div); h.Class("ow-result"u8); h.Class("stack"u8); Result(ref h, o); h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("stack"u8);
            Part(ref h, o, "owed.rates", [.. o.Items.Where(i => i.Plan is not null)]);
            Part(ref h, o, "owed.later", [.. o.Items.Where(i => i.Plan is null)]);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }));
    }

    private static void Result(ref Html h, OwedMoney o)
    {
        var amounts = new Amounts(false);
        if (o.Short is { } s) new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.Text(OwedWords.Short(w, o, s, amounts)))).Write(ref h);
        new Card(null, new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("ow-say"u8);
            w.Open(Tag.B); w.Class("ow-sum"u8); w.Text(OwedWords.Sum(w, o, amounts)); w.Close(Tag.B);
            w.Open(Tag.Span); w.T("owed.still"); w.Close(Tag.Span);
            if (OwedWords.Next(w, o, amounts) is { } next) { w.Open(Tag.Span); w.Text(next); w.Close(Tag.Span); }
            w.Close(Tag.Div);
        })).Write(ref h);
        new Card("owed.months", new Piece((ref Html w) => OwedWords.Months(w, o, "owed-months", 200).Write(ref w))).Write(ref h);
        if (o.Missing.Count > 0) new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.T("forecast.missing", "what", string.Join(", ", o.Missing)))).Write(ref h);
    }

    private static void Part(ref Html h, OwedMoney o, string key, IReadOnlyList<OwedItem> items)
    {
        if (items.Count == 0) return;
        new Card(key, new RowList([.. items.Select(i => Row(o, i, items.Select(x => x.RefId).Distinct().Count()))])) { Flush = true }.Write(ref h);
        if (key == "owed.later") new Muted("owed.later_hint").Write(ref h);
    }

    private static ListRow Row(OwedMoney o, OwedItem i, int cards)
    {
        var end = new Piece((ref Html w) =>
        {
            // roughly known: cents would say more than there is to say
            w.Open(Tag.B); w.Class("ow-end"u8); w.Text(i.Plan is { About: true } ? w.Plain("owed.about") + " " + PlanText.Whole(w, i.Rest, i.Currency) : PlanText.Money(w, i.Rest, i.Currency)); w.Close(Tag.B);
        });
        if (i.Plan is not { } plan)
            return new ListRow(new Lead(Ic.Clock, "cat-7 cat-soft"), new Piece((ref Html w) => w.Text(i.Name)), new Piece((ref Html w) => w.T("owed.due", "day", ContractWords.Near(w, i.Next, o.Today))), end) { Href = "/bookings/" + i.RefId };
        return new ListRow(new Lead("card", "cat-4 cat-soft"), new Piece((ref Html w) => w.Text(CardWords.Merchant(i.Name))), new Piece((ref Html w) =>
        {
            w.T(plan.Left == 1 ? "owed.left_one" : "owed.left", ("n", CardWords.Number(plan.Left)), ("month", ContractWords.Month(w, i.Last, o.Today)));
            w.Text(" · "); w.T("cards.a_month", "sum", PlanText.Money(w, plan.Rate, i.Currency));
            if (cards > 1) w.Text(" · " + i.From);
        }), end)
        { Href = "/accounts/" + i.RefId + CardWords.Part, Extra = [new Meter(plan.Paid, plan.Months) { LabelKey = "cards.paid", Bare = true, Cat = 4 }] };
    }
}
