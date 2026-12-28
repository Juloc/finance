using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Verlauf" (PAGES.md): what the person did in Aufräumen, the newest first, each with "Rückgängig" for as long as it can be taken back; what was taken back stays and says so.
/// The tabs on top show one kind alone.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class HistoryPage(ReadHistory read) : Page
{
    public const string Address = "/history";
    private const string From = "from=history";

    private HistoryView _view = new([], []);
    private bool _write;
    private string? _kind;

    /// <summary>Where a step that was taken back leads: to the history when it was taken back there, else to its own page.</summary>
    public static string Back(PageContext c, string home) => c.Query("from") == "history" ? Address : home;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _kind = HistoryList.Kinds.Any(k => k.Name == c.Query("kind")) ? c.Query("kind") : null;
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("steps.title").Back(TidyPage.Href(TidyWhat.Open)).Layout("stack");
        if (_view.Entries.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Clock, "steps.none_title", "steps.none"))); return; }
        page.Add(new Capsule("steps.kinds", [new NavLink(Address, "steps.all", _kind is null) { IconName = Ic.List }, .. HistoryList.Kinds.Select(k => new NavLink(Address + "?kind=" + k.Name, k.Key, _kind == k.Name) { IconName = k.Icon })]));
        page.Add(new HistoryList(_view, _kind, _write));
    }

    /// <summary>What takes an entry back: the page of its kind does it and comes back here.</summary>
    internal static string Undo(HistoryEntry e) => e.Kind switch
    {
        HistoryKind.Category or HistoryKind.Transfer => "/tidy?undo=" + e.Undo,
        HistoryKind.Merchant => TidyNamesPage.Address + "?undo=" + e.Undo,
        HistoryKind.Apart => TidyNamesPage.Address + "?again=" + e.Undo,
        _ => TidyDoublesPage.Address + "?again=" + Uri.EscapeDataString(e.Undo),
    } + "&" + From;
}

internal sealed class HistoryList(HistoryView view, string? kind, bool write) : IComponent
{
    private readonly Dictionary<Guid, ChoiceCategory> _byId = view.Categories.ToDictionary(c => c.Id);

    /// <summary>What the tabs show one at a time.</summary>
    public static readonly (string Name, string Key, string Icon, HistoryKind[] Of)[] Kinds =
    [
        ("category", "steps.kind_category", Sym.Tag, [HistoryKind.Category, HistoryKind.Transfer]), ("merchant", "steps.kind_merchant", "cart", [HistoryKind.Merchant, HistoryKind.Apart]),
        ("double", "steps.kind_double", Ic.Copy, [HistoryKind.OnePayment, HistoryKind.TwoPayments]),
    ];

    public void Write(ref Html h)
    {
        h.Use(TidyShell.Css);
        var zone = h.Context.Zone;
        var shown = kind is null ? view.Entries : [.. view.Entries.Where(e => Kinds.First(k => k.Name == kind).Of.Contains(e.Kind))];
        if (shown.Count == 0) { new Card(null, new EmptyState(Ic.Clock, "steps.none_title", "steps.none_kind")).Write(ref h); return; }
        foreach (var day in shown.GroupBy(e => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.At, zone).DateTime)))
        {
            h.Open(Tag.Section); h.Class("tu-day"u8);
            h.Open(Tag.H2); h.DayName(day.First().At); h.Close(Tag.H2);
            StartFrame.Tray(ref h, [.. day.Select(e => (IComponent)Row(e))]);
            h.Close(Tag.Section);
        }
    }

    private ChoiceCategory? Of(Guid? id) => id is { } g && _byId.TryGetValue(g, out var c) ? c : null;

    private Avatar Mark(HistoryEntry e)
    {
        if (e.Kind == HistoryKind.Category && Of(e.CategoryId) is { } c)
        {
            var icon = c.Icon ?? Of(c.ParentId)?.Icon ?? Sym.Tag;
            return new Avatar(c.Name) { IconName = IconSprite.Has(icon) ? icon : Sym.Tag, Cat = c.Color ?? Of(c.ParentId)?.Color ?? 0, Square = true };
        }
        return new Avatar("") { IconName = Icon(e.Kind), Cat = Cat(e.Kind), Square = true };
    }

    private static string Icon(HistoryKind k) => k switch { HistoryKind.Category => Sym.Tag, HistoryKind.Transfer => Sym.Arrows, HistoryKind.Merchant => Ic.Link, HistoryKind.Apart => Ic.X, HistoryKind.OnePayment => Ic.Check, _ => Ic.List };

    private static int Cat(HistoryKind k) => k switch { HistoryKind.Category => 0, HistoryKind.Transfer => 4, HistoryKind.Merchant => 6, HistoryKind.Apart => 6, _ => 5 };

    private static string Name(in Html h, HistoryEntry e) => e.Name.Length > 0 ? e.Name : h.Plain(e.Kind == HistoryKind.Merchant ? "tidyup.merchants_n" : "tidyup.payees_n").Replace("{n}", TidyShell.Number(e.Many), StringComparison.Ordinal);

    /// <summary>What happened, in a few words: "Lebensmittel · 24 Buchungen".</summary>
    private string Said(in Html h, HistoryEntry e) => e.Kind switch
    {
        HistoryKind.Category => TidyShell.Line(Of(e.CategoryId)?.Name ?? h.Plain("steps.categories"), TidyShell.Count(h, e.Count)),
        HistoryKind.Transfer => TidyShell.Line(h.Plain("booking.transfer"), TidyShell.Count(h, e.Count)),
        HistoryKind.Merchant => TidyShell.Line(h.Plain("steps.merchant"), h.Plain("tidyup.texts_n").Replace("{n}", TidyShell.Number(e.Count), StringComparison.Ordinal)),
        HistoryKind.Apart => h.Plain("steps.apart"),
        HistoryKind.OnePayment => h.Plain("steps.one"),
        _ => h.Plain("steps.two"),
    };

    private IComponent? End(HistoryEntry e) => e.UndoneAt is null && write ? new PostButton(HistoryPage.Undo(e), "common.undo") { IconName = Ic.Undo, Mini = true } : null;

    private ListRow Row(HistoryEntry e) => new(Mark(e), new Piece((ref Html h) => h.Text(Name(h, e))),
        new Piece((ref Html h) => { h.Text(Said(h, e)); h.Text(" · "); h.Clock(e.At); if (e.UndoneAt is not null) { h.Text(" · "); h.T("steps.undone"); } }), End(e) is { } end ? [end] : []) { State = e.UndoneAt is null ? RowState.None : RowState.Past };
}
