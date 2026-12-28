using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Verlauf" (PAGES.md): what the person did in Aufräumen, the newest first, each with "Rückgängig" for as long as it can be taken back; what was taken back stays and says so. Three looks (<see cref="Looks.History"/>): A a list for each day,
/// B a tile for each, C a list for each kind.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class HistoryPage(ReadHistory read, ReadLooks looks) : Page
{
    public const string Address = "/history";
    private const string From = "from=history";

    private HistoryView _view = new([], []);
    private bool _write, _admin;
    private char _look = Looks.First;

    /// <summary>Where a step that was taken back leads: to the history when it was taken back there, else to its own page.</summary>
    public static string Back(PageContext c, string home) => c.Query("from") == "history" ? Address : home;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.History];
    }

    public override void Define(PageBody page)
    {
        page.Title("steps.title").Back(TidyPage.Href(TidyWhat.Open)).Layout("stack");
        if (_view.Entries.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Clock, "steps.none_title", "steps.none"))); return; }
        if (_admin) page.Add(new LookSwitch(Looks.History, _look, Address));
        page.Add(new HistoryList(_view, _look, _write));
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

internal sealed class HistoryList(HistoryView view, char look, bool write) : IComponent
{
    private readonly Dictionary<Guid, ChoiceCategory> _byId = view.Categories.ToDictionary(c => c.Id);

    public void Write(ref Html h)
    {
        h.Use(TidyShell.Css);
        switch (look)
        {
            case 'b': Tiles(ref h); break;
            case 'c': Kinds(ref h); break;
            default: Days(ref h); break;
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

    private IComponent? End(HistoryEntry e) => e.UndoneAt is not null ? new Badge("steps.undone", BadgeKind.Neutral) : write ? new PostButton(HistoryPage.Undo(e), "common.undo") { IconName = Ic.Undo, Mini = true } : null;

    private ListRow Row(HistoryEntry e, bool day) => new(Mark(e), new Piece((ref Html h) => h.Text(Name(h, e))),
        new Piece((ref Html h) => { h.Text(Said(h, e)); h.Text(" · "); if (day) { h.DayName(e.At); h.Text(", "); } h.Clock(e.At); }), End(e) is { } end ? [end] : []) { State = e.UndoneAt is null ? RowState.None : RowState.Past };

    private void Days(ref Html h)
    {
        var zone = h.Context.Zone;
        foreach (var day in view.Entries.GroupBy(e => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.At, zone).DateTime)))
        {
            h.Open(Tag.Section); h.Class("tu-day"u8);
            h.Open(Tag.H2); h.DayName(day.First().At); h.Close(Tag.H2);
            new Card(null, new RowList([.. day.Select(e => Row(e, false))])).Write(ref h);
            h.Close(Tag.Section);
        }
    }

    private void Tiles(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("tu-cards"u8);
        foreach (var e in view.Entries)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("tu-who"u8);
            Mark(e).Write(ref h);
            h.Open(Tag.Span); h.Class("tu-what"u8); h.Open(Tag.B); h.Text(Name(h, e)); h.Close(Tag.B); h.Open(Tag.Small); h.Text(Said(h, e)); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("tu-when"u8);
            h.Open(Tag.Small); h.DayName(e.At); h.Text(", "); h.Clock(e.At); h.Close(Tag.Small);
            End(e)?.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    private void Kinds(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tu-kinds"u8);
        foreach (var (key, kinds) in new[] { ("steps.kind_category", new[] { HistoryKind.Category, HistoryKind.Transfer }), ("steps.kind_merchant", [HistoryKind.Merchant, HistoryKind.Apart]), ("steps.kind_double", [HistoryKind.OnePayment, HistoryKind.TwoPayments]) })
        {
            var rows = view.Entries.Where(e => kinds.Contains(e.Kind)).ToList();
            if (rows.Count == 0) continue;
            new Card(key, new RowList([.. rows.Select(e => Row(e, true))])).Write(ref h);
        }
        h.Close(Tag.Div);
    }
}
