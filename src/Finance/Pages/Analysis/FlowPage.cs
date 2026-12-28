using System.Globalization;
using Base.Service;
using Base.Ui;
using Finance.Analysis;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Analyse › Geldfluss (PAGES.md): where the money of the period came from and where it went, as one picture from the same figures as Auswertung. The address holds the period and the accounts as there; <c>?in=</c> opens one category in the
/// picture (<c>none</c> without one, <c>rest</c> the small ones together): its parts stand in its place, all else stays.
/// </summary>
[Page("/analysis/flow/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 21, Kb = 150, Ms = 150)]
public sealed class FlowPage(ReadAnalysisView read, TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private AnalysisView _view = null!;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Route("q")) with { Page = AnalysisAddress.FlowPage, In = AnalysisAddress.Into(c.Query("in")) };
        _today = AnalysisService.Today(time);
        var r = await c.Run(read, _address.Ask());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    // a part opens and closes in its place: the answer is the address that says what is open, and only the picture is put in anew
    public override ValueTask<PageResult> Post(PageContext c, FormData form) =>
        ValueTask.FromResult(PageResult.Redirect((AnalysisAddress.Read(c.Route("q")) with { Page = AnalysisAddress.FlowPage, In = AnalysisAddress.Into(form.Get(FlowPicture.Field)) }).Href()));

    public override void Define(PageBody page)
    {
        page.Title("flow.title").HeadUnseen().Layout("stack");
        page.Add(new AnalysisCapsule("flow"));
        var opened = Opened();
        var period = new LinkButton(_address.Choose(), "analysis.period_label", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true };
        page.Add(new ActionBar(null, null, [period]));
        if (_view.Look is not { } look)
        {
            page.Add(new Notice("warn", new T("err.analysis.no_pay_day")));
            return;
        }
        page.Add(new SwapPart(FlowPicture.Part, new Piece((ref Html h) =>
        {
            var words = new AnalysisWords(h.Texts.Language == "de", look, _view);
            var flow = MoneyFlow.Of(look);
            h.Use(FlowParts.Css);
            h.Open(Tag.Div); h.Class("fl"u8);
            h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("fl-head"u8);
            new AnalysisPeriodHead(look.Period, _view, _address, _today).Write(ref h);
            Figures(ref h, look, words);
            h.Close(Tag.Div);
            if (flow.Total <= 0) new Card(null, new EmptyState(Ic.Search, "analysis.empty.title", "analysis.empty.text")).Write(ref h);
            else new FlowPicture(flow, new FlowParts(look, _view, _address, words, null), opened is { } o ? new FlowOpen(o.Part, o.Flow, new FlowParts(look, _view, _address, words, o.Inside) { Rest = o.Part.Kind == FlowPart.Rest }, o.Inside is { } one ? FlowParts.All(look, _address, one) : null) : null, (_address with { In = null }).Href()).Write(ref h);
            Notes(ref h, look);
            h.Close(Tag.Div);
        })));
    }

    /// <summary>The part of the picture the address opens, and what it is made of; null when nothing is opened, also when the period does not hold it. A category that is one of the small ones opens those.</summary>
    private (FlowPart Part, MoneyFlow Flow, LookCategory? Inside)? Opened()
    {
        if (_view.Look is not { } look || _address.In is not { } id) return null;
        var whole = MoneyFlow.Of(look);
        var inside = id == AnalysisAddress.Rest ? null : look.Categories.FirstOrDefault(c => c.Total > 0 && (id == AnalysisAddress.None ? c.Id is null : c.Id == Guid.Parse(id)));
        if (id != AnalysisAddress.Rest && inside is null) return null;
        var part = inside is null ? null : whole.To.FirstOrDefault(p => p.Kind is FlowPart.Category or FlowPart.NoCategory && p.Id == inside.Id);
        if (part is null && MoneyFlow.Rest(look) is { Count: > 0 } small) (part, inside) = (whole.To.First(p => p.Kind == FlowPart.Rest), null);
        if (part is null) return null;
        return (part, inside is null ? MoneyFlow.Of(MoneyFlow.Rest(look)) : MoneyFlow.Inside(inside), inside);
    }

    /// <summary>What came in, what went out and what is left: the figures of Auswertung.</summary>
    private void Figures(ref Html h, AnalysisLookData look, AnalysisWords words)
    {
        var f = look.Figures;
        var left = f.Saved.Amount;
        h.Open(Tag.Div); h.Class("an-three"u8); h.Class("fl-three"u8);
        AnalysisMonthCard.Figure(ref h, "flow.in", words.Whole(f.Income.Amount), AnalysisLinks.Bookings(look.Period, _address, "in"));
        AnalysisMonthCard.Figure(ref h, "flow.out", words.Whole(f.Spending.Amount), AnalysisLinks.Bookings(look.Period, _address, "out", notSavings: true));
        AnalysisMonthCard.Figure(ref h, left < 0 ? "flow.over" : "flow.kept", words.Whole(Math.Abs(left)), null);
        h.Close(Tag.Div);
    }

    private static void Notes(ref Html h, AnalysisLookData look)
    {
        if (look.Missing.Count == 0 && look.Pending == 0) return;
        h.Open(Tag.Div); h.Class("fl-notes"u8);
        if (look.Missing.Count > 0) { h.Open(Tag.P); h.T("flow.incomplete", "what", WealthText.Missing(h.Texts, look.Missing.ToDictionary(m => m, _ => 1))); h.Close(Tag.P); }
        if (look.Pending > 0) { h.Open(Tag.P); h.Plural("analysis.pending", (int)Math.Min(look.Pending, int.MaxValue)); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }
}

/// <summary>How a <see cref="FlowPart"/> is called, which sign and colour it has and where it leads: a category opens in the picture, what is inside one leads to its bookings.</summary>
internal sealed class FlowParts(AnalysisLookData look, AnalysisView view, AnalysisAddress address, AnalysisWords words, LookCategory? inside)
{
    public const string Css = "p/FlowPage.css";

    /// <summary>These are the small categories of the opened "Weitere Kategorien": each leads to its bookings.</summary>
    public bool Rest { get; init; }

    public AnalysisWords Words => words;

    public string Name(in Html h, FlowPart p) => p.Kind switch
    {
        FlowPart.Income or FlowPart.Category => words.CategoryOf(p.Id)?.Name ?? h.Plain("analysis.no_category"),
        FlowPart.Payer or FlowPart.Merchant => words.Merchant(p.Id) ?? h.Plain("analysis.no_merchant"),
        FlowPart.NoIncome or FlowPart.NoCategory => h.Plain("analysis.no_category"),
        FlowPart.NoMerchant => h.Plain("analysis.no_merchant"),
        _ => h.Plain("flow.k." + p.Kind),
    };

    public int Cat(FlowPart p) => p.Kind switch
    {
        FlowPart.Income or FlowPart.Category or FlowPart.Own => words.CategoryOf(p.Id) is null ? 0 : words.Color(p.Id),
        FlowPart.Payer or FlowPart.NoIncome or FlowPart.RestIncome or FlowPart.Left or FlowPart.Refund => 2,
        FlowPart.Merchant or FlowPart.NoMerchant or FlowPart.RestMerchants => inside is null ? 0 : words.Color(inside.Id),
        FlowPart.NoCategory => 0,       // as Auswertung shows it
        FlowPart.SetAside => 4,
        FlowPart.Debt => 6,
        FlowPart.Balance => 8,
        _ => 9,
    };

    public string Icon(FlowPart p)
    {
        if (p.Kind is FlowPart.Income or FlowPart.Category or FlowPart.Own && words.CategoryOf(p.Id) is { } c)
        {
            var icon = c.Icon ?? words.CategoryOf(c.ParentId)?.Icon ?? Sym.Tag;
            return IconSprite.Has(icon) ? icon : Sym.Tag;
        }
        return p.Kind switch
        {
            FlowPart.Payer or FlowPart.NoIncome or FlowPart.RestIncome => "arrow-down",
            FlowPart.Refund => "undo",
            FlowPart.Left or FlowPart.Balance => "wallet",
            FlowPart.SetAside => "coins",
            FlowPart.Debt => "bank",
            FlowPart.Merchant or FlowPart.NoMerchant or FlowPart.RestMerchants => "cart",
            _ => Sym.Tag,
        };
    }

    public string Share(FlowPart p, decimal total)
    {
        var part = total <= 0 ? 0 : p.Amount / total * 100;
        return part < 1 ? "< 1 %" : decimal.Round(part, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " %";
    }

    /// <summary>Where a part leads; null for what no list shows (what is left, what came from the balance, several together).</summary>
    public string? Href(FlowPart p)
    {
        switch (p.Kind)
        {
            case FlowPart.Income: return Bookings("in", [p.Id!.Value]);
            case FlowPart.Payer: return Bookings("in", null, p.Id, true);
            case FlowPart.NoIncome when look.Income.All(i => i.Merchant is null): return Bookings("in", null, null, true);      // the list cannot leave out those with a merchant
            case FlowPart.SetAside: return Bookings("out", [.. AnalysisService.SavingsTree(view.Categories)]);
            case FlowPart.Merchant: return Bookings("out", inside?.Id is null ? null : inside.Subtree, p.Id, inside?.Id is null);
            case FlowPart.Own: return Bookings("out", [p.Id!.Value]);
            case FlowPart.Category when inside is not null: return inside.Children.FirstOrDefault(k => k.Id == p.Id) is { } child ? Bookings("out", [.. Tree(child)]) : All(look, address, inside);
            case FlowPart.Category when Rest: return Bookings("out", look.Categories.FirstOrDefault(c => c.Id == p.Id)?.Subtree);
            case FlowPart.NoCategory when Rest: return Bookings("out", null, null, true);
            case FlowPart.Category or FlowPart.NoCategory when inside is null && Of(p) is { } whole && Opens(p) is null: return All(look, address, whole);
            default: return null;
        }
    }

    private LookCategory? Of(FlowPart p) => look.Categories.FirstOrDefault(c => c.Id == p.Id);

    /// <summary>What opens a part in the picture (the <c>?in=</c> of the address): a category made of several things, or the small ones together; null for a part that leads somewhere or nowhere.</summary>
    public string? Opens(FlowPart p) => inside is not null || Rest ? null : p.Kind switch
    {
        FlowPart.Rest => AnalysisAddress.Rest,
        FlowPart.Category or FlowPart.NoCategory when Of(p) is { } c && MoneyFlow.Inside(c).To.Count > 1 => p.Id?.ToString("D") ?? AnalysisAddress.None,
        _ => null,
    };

    /// <summary>All bookings of a category, or those without one.</summary>
    public static string All(AnalysisLookData look, AnalysisAddress address, LookCategory of) => AnalysisLinks.Bookings(look.Period, address, "out", of.Id is null ? null : of.Subtree, null, of.Id is null);

    private string Bookings(string direction, Guid[]? categories, Guid? merchant = null, bool uncategorised = false) => AnalysisLinks.Bookings(look.Period, address, direction, categories, merchant, uncategorised);

    private static IEnumerable<Guid> Tree(CategoryNode n) => (n.Id is { } id ? [id] : Array.Empty<Guid>()).Concat(n.Children.SelectMany(Tree));
}
