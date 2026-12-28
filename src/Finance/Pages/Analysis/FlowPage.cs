using System.Globalization;
using Base.Service;
using Base.Ui;
using Finance.Analysis;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Analyse › Geldfluss (PAGES.md): where the money of the period came from and where it went, as one picture from the same figures as Auswertung. The address holds the period and the accounts as there; <c>?in=</c> looks into one category
/// (<c>none</c> without one, <c>rest</c> the small ones together). Three looks until the owner has chosen (<see cref="Looks.MoneyFlow"/>).
/// </summary>
[Page("/analysis/flow/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 21, Kb = 150, Ms = 150)]
public sealed class FlowPage(ReadAnalysisView read, ReadLooks looks, TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private AnalysisView _view = null!;
    private DateOnly _today;
    private bool _admin;
    private char _look = Looks.First;

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Route("q")) with { Page = AnalysisAddress.FlowPage, In = AnalysisAddress.Into(c.Query("in")) };
        _today = AnalysisService.Today(time);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, _address.Ask());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_admin && await c.Run(looks, new None()) is { Ok: true } set) _look = set.Value[Looks.MoneyFlow];
    }

    public override void Define(PageBody page)
    {
        var (inside, flow) = Look();
        if (flow is null) page.Title("flow.title").HeadUnseen().Layout("stack");
        else (inside is null ? page.Title("flow.k.category_rest") : _view.Categories.FirstOrDefault(c => c.Id == inside.Id) is { } named ? page.TitleOf(named.Name) : page.Title("analysis.no_category")).Back((_address with { In = null }).Href()).HeadUnseen().Layout("stack");
        page.Add(new AnalysisCapsule("flow"));
        page.Add(new ActionBar(null, null, [new LinkButton(_address.Choose(), "analysis.period_label", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true }]));
        if (_view.Look is not { } look)
        {
            page.Add(new Notice("warn", new T("err.analysis.no_pay_day")));
            return;
        }
        if (_admin) page.Add(new LookSwitch(Looks.MoneyFlow, _look, _address.Href()));
        page.Add(new Piece((ref Html h) =>
        {
            var words = new AnalysisWords(h.Texts.Language == "de", look, _view);
            var parts = new FlowParts(look, _view, _address, words, inside, flow is null ? null : _address.In);
            var shown = flow ?? MoneyFlow.Of(look);
            h.Use(FlowParts.Css);
            h.Open(Tag.Div); h.Class("fl"u8);
            h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("fl-head"u8);
            new AnalysisPeriodHead(look.Period, _view, _address, _today).Write(ref h);
            Figures(ref h, look, words, flow, parts);
            h.Close(Tag.Div);
            if (shown.Total <= 0) new Card(null, new EmptyState(Ic.Search, "analysis.empty.title", "analysis.empty.text")).Write(ref h);
            else new FlowPicture(shown, parts, _look).Write(ref h);
            Notes(ref h, look);
            h.Close(Tag.Div);
        }));
    }

    /// <summary>What the address looks into and its flow: a category, or the small ones together (no category then); null for the whole period, also when the period does not hold it.</summary>
    private (LookCategory? Inside, MoneyFlow? Flow) Look()
    {
        if (_view.Look is not { } look || _address.In is not { } id) return default;
        if (id == AnalysisAddress.Rest) return (null, MoneyFlow.Rest(look) is { Count: > 0 } rest ? MoneyFlow.Of(rest) : null);
        return look.Categories.FirstOrDefault(c => c.Total > 0 && (id == AnalysisAddress.None ? c.Id is null : c.Id == Guid.Parse(id))) is { } inside ? (inside, MoneyFlow.Inside(inside)) : default;
    }

    /// <summary>What came in, what went out and what is left: the figures of Auswertung; inside a category what it took.</summary>
    private void Figures(ref Html h, AnalysisLookData look, AnalysisWords words, MoneyFlow? inside, FlowParts parts)
    {
        if (inside is not null)
        {
            h.Open(Tag.Div); h.Class("an-three"u8); h.Class("fl-three"u8); h.Class("fl-one"u8);
            AnalysisMonthCard.Figure(ref h, "flow.out", words.Whole(inside.From[0].Amount), parts.AllBookings);
            h.Close(Tag.Div);
            return;
        }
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

/// <summary>How a <see cref="FlowPart"/> is called, which sign and colour it has and where it leads: a category looks into itself, inside one a part leads to its bookings.</summary>
internal sealed class FlowParts(AnalysisLookData look, AnalysisView view, AnalysisAddress address, AnalysisWords words, LookCategory? inside, string? within)
{
    public const string Css = "p/FlowPage.css";

    /// <summary>What the picture looks into; null for the whole period.</summary>
    public string? In => within;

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
            case FlowPart.Category when inside is not null: return inside.Children.FirstOrDefault(k => k.Id == p.Id) is { } child ? Bookings("out", [.. Tree(child)]) : AllBookings;
            case FlowPart.Category: return (address with { In = p.Id!.Value.ToString("D") }).Href();
            case FlowPart.NoCategory: return (address with { In = "none" }).Href();
            case FlowPart.Rest when within is null: return (address with { In = "rest" }).Href();
            default: return null;
        }
    }

    /// <summary>All bookings of the category that is looked into.</summary>
    public string? AllBookings => inside is null ? null : BookingsOf(inside);

    public string BookingsOf(LookCategory c) => Bookings("out", c.Id is null ? null : c.Subtree, null, c.Id is null);

    /// <summary>The category a part stands for, with what it is made of.</summary>
    public LookCategory? Of(FlowPart p) => inside is null && p.Kind is FlowPart.Category or FlowPart.NoCategory ? look.Categories.FirstOrDefault(c => c.Id == p.Id) : null;

    public FlowParts Within(LookCategory c) => new(look, view, address, words, c, within);

    private string Bookings(string direction, Guid[]? categories, Guid? merchant = null, bool uncategorised = false) => AnalysisLinks.Bookings(look.Period, address, direction, categories, merchant, uncategorised);

    private static IEnumerable<Guid> Tree(CategoryNode n) => (n.Id is { } id ? [id] : Array.Empty<Guid>()).Concat(n.Children.SelectMany(Tree));
}
