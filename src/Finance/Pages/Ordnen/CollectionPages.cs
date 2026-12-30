using Finance.Analysis;
using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Collections;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a collection's bookings come to in each currency, outgoing first and incoming under it (sums are never added across currencies, nor across collections).</summary>
internal sealed class SumsText(IReadOnlyList<CollectionSum> sums) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var s in sums)
        {
            var outgoing = (ImportNumber.TryParse(s.Out, ImportNumber.ThreeDigitTail.Decimal, out var o) ? o : 0m);
            var incoming = (ImportNumber.TryParse(s.In, ImportNumber.ThreeDigitTail.Decimal, out var i) ? i : 0m);
            h.Open(Tag.Span); MoneyText.Write(ref h, outgoing, s.Currency); h.Close(Tag.Span);
            if (incoming != 0) { h.Open(Tag.Span); MoneyText.Write(ref h, incoming, s.Currency, plusSign: true); h.Close(Tag.Span); }
        }
    }
}

internal static class CollectionLook
{
    public static string Dates(CollectionRow c) => (c.StartsOn, c.EndsOn) switch
    {
        ({ } a, { } b) => a.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " – " + b.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        ({ } a, null) => a.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " –",
        (null, { } b) => "– " + b.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        _ => "",
    };

}

/// <summary>Sammlungen (PAGES.md): a trip, a project, a second way to gather bookings beside the category. A row is the collection with its dates, how many bookings and its sums per currency; the footer says why the sums never meet. One trip.</summary>
[Page("/collections", FinanzenHost.Perm.Read)]
public sealed class CollectionsPage(ReadCollections read) : Page
{
    private IReadOnlyList<CollectionRow> _rows = [];
    private string _status = "";
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _status = CollectionLimits.States.Contains(c.Query("status") ?? "") ? c.Query("status")! : "";
        var r = await c.Run(read, new CollectionsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rows = [.. r.Value.Rows.Where(x => _status.Length == 0 || x.Status == _status)];
    }

    public override void Define(PageBody page)
    {
        page.Title("collections.title").Layout("stack");
        page.Add(new AnalysisCapsule("collections"));
        page.Add(new Chips("collections.filter", [new Chip("/collections", "collections.all", _status.Length == 0), .. CollectionLimits.States.Select(s => new Chip("/collections?status=" + s, "collection.state." + s, _status == s))]));
        if (_rows.Count == 0 && _status.Length > 0) page.Add(new EmptyState(Ic.List, "collections.nothing.title", "list.nothing.text"));
        else if (_rows.Count == 0)
        {
            page.Add(new EmptyState(Ic.List, "collections.empty.title", "collections.empty.text", _write ? "/collections/new" : null, "collection.new"));
            return;
        }
        if (_rows.Count > 0)
        {
            page.Add(new OrderRows([.. _rows.Select(x => new OrderRow("/collections/" + x.Id, x.Name, CollectionLook.Dates(x) is { Length: > 0 } d ? d : null, x.Icon ?? "folder", x.Color ?? 0, null, new SumsText(x.Sums), false, "collections.bookings", x.Bookings))]) { Wide = true });
            page.Add(new Notice("", new T("collections.overlap")));
        }
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/collections/new", "collection.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>One collection, to read: what it cost and brought in, what it was spent on, its latest bookings; adding bookings and its form are in the bar.</summary>
[Page("/collections/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 6, Trips = 14)]    // the converted sums and what it was spent on are read on their own connections (the report currency, the rows, the rates)
public sealed class CollectionPage(ReadCollections read, ConvertCollections convert, ReadCollectionParts parts, ReadCategories categories, ReadBookings bookings, Finance.Banks.BankPictures pictures) : Page
{
    private CollectionRow _row = null!;
    private CollectionConverted? _converted;
    private CollectionParts _parts = null!;
    private IReadOnlyList<Category> _categories = [];
    private BookingsView _bookings = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new CollectionsQuery(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Rows[0];
        // the report-currency figure only when the collection holds more than one currency: with one the sums say it all
        if (_row.Sums.Count > 1)
        {
            var conv = await c.Run(convert, r.Value);
            if (conv.Ok) _converted = conv.Value.GetValueOrDefault(_row.Id);
        }
        var p = await c.Run(parts, new ById(id));
        var all = await c.Run(categories, default);
        var b = await c.Run(bookings, ThingParts.Latest(null, null, id));
        if (!p.Ok || !all.Ok || !b.Ok) { c.Fail((p.Error ?? all.Error ?? b.Error)!); return; }
        (_parts, _categories, _bookings) = (p.Value, all.Value.Items, b.Value);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_row.Name).Back("/collections").HeadUnseen();
        var here = "/collections/" + _row.Id;
        var dates = CollectionLook.Dates(_row);
        IComponent sub = dates.Length > 0 ? new Text(dates) : new T("collection.state." + _row.Status);
        var head = new ResultHead(new Avatar(_row.Name) { IconName = _row.Icon is { } own && IconSprite.Has(own) ? own : "folder", Cat = _row.Color ?? 0, Size = AvatarSize.PageHead }, _row.Name, sub, Figures());
        List<IComponent> left = [];
        if (_row.Note.Length > 0) left.Add(new ResultPart("collection.note", new Text(_row.Note)));
        left.AddRange(Spent());
        if (_row.Sums.Count > 1) left.Add(new ResultPart("collection.numbers", new SumsCard(_row.Sums)));
        List<IComponent> right = [ThingParts.Bookings(_bookings, new BookingsQuery(CollectionId: _row.Id), pictures)];
        if (_row.Pending > 0) right.Add(new Muted(new Say("collection.pending." + (_row.Pending == 1 ? "one" : "other"), ("n", _row.Pending.ToString(CultureInfo.InvariantCulture)))));
        page.Add(new ResultScreen(head, [.. left], [.. right]));
        if (_write)
            page.Add(new ActionBar(null, null,
                new LinkButton(here + "/add", "collection.add_bookings", ButtonKind.Primary) { IconName = Ic.Plus },
                new LinkButton(here + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit, Dialog = true },
                new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }) { Pill = true });
    }

    /// <summary>What went out, what came in and what is left between them: in its one currency, or in the report currency when it holds several.</summary>
    private ResultFigure[] Figures()
    {
        static decimal Num(string value) => ImportNumber.TryParse(value, ImportNumber.ThreeDigitTail.Decimal, out var n) ? n : 0m;
        var (paid, received, currency) = _converted is { } c ? (PlanText.Num(c.Out.Amount), PlanText.Num(c.In.Amount), c.Out.Currency)
            : _row.Sums.Count == 1 ? (Num(_row.Sums[0].Out), Num(_row.Sums[0].In), _row.Sums[0].Currency) : (0m, 0m, _parts.Currency);
        // a sum without the amounts that lack a rate is never shown as if it were whole (a missing rate is 'incomplete', never 1:1 or 0)
        IComponent? left = _converted is { } v && (!v.Out.Complete || !v.In.Complete) ? new Say("total.missing", ("what", string.Join(", ", v.Out.Missing.Keys.Union(v.In.Missing.Keys).Order()))) : null;
        Piece Whole(decimal value) => new((ref Html h) => h.Text(PlanText.Money(h, value, currency)));
        return
        [
            new("collection.out", Whole(Math.Abs(paid)), new Piece((ref Html h) => h.Plural("categories.bookings", (int)Math.Min(_row.Bookings, int.MaxValue)))),
            new("collection.in", Whole(received)),
            new("collection.net", Whole(paid + received), left),
        ];
    }

    /// <summary>What it was spent on, by main category, the largest first.</summary>
    private IComponent[] Spent()
    {
        var byId = _categories.ToDictionary(x => x.Id);
        Guid Root(Guid id) { while (byId.TryGetValue(id, out var c) && c.ParentId is { } up) id = up; return id; }
        var sums = _parts.Parts.GroupBy(p => Root(p.Category)).Select(g => (Category: byId.GetValueOrDefault(g.Key), Sum: g.Sum(p => p.Spending))).Where(x => x.Sum > 0).OrderByDescending(x => x.Sum).ToList();
        if (sums.Count == 0) return [];
        var rows = new ResultRows(sums.Select(x => new ResultRow(
            new Avatar(x.Category?.Name ?? "") { IconName = x.Category?.Icon is { } icon && IconSprite.Has(icon) ? icon : Sym.Tag, Cat = x.Category?.Color ?? 0, Size = AvatarSize.Tray },
            x.Category is { } c ? new Text(c.Name) : new T("category.none"), null, new Piece((ref Html h) => h.Text(PlanText.Money(h, x.Sum, _parts.Currency))),
            BookingsAddress.Href("/bookings", x.Category is { } of ? new BookingsQuery(CollectionId: _row.Id, CategoryIds: [.. byId.Keys.Where(k => Root(k) == of.Id)]) : new BookingsQuery(CollectionId: _row.Id, Uncategorised: true)))));
        return [new ResultPart("collection.spent_on", rows) { Bare = true }, .. _parts.Missing.Count == 0 ? Array.Empty<IComponent>() : [new Muted(new Say("wealth.without", ("what", string.Join(", ", _parts.Missing))))]];
    }

    private sealed class SumsCard(IReadOnlyList<CollectionSum> sums) : IComponent
    {
        public void Write(ref Html h)
        {
            List<ValueLine> lines = [];
            foreach (var s in sums)
            {
                var outgoing = ImportNumber.TryParse(s.Out, ImportNumber.ThreeDigitTail.Decimal, out var o) ? o : 0m;
                var incoming = ImportNumber.TryParse(s.In, ImportNumber.ThreeDigitTail.Decimal, out var i) ? i : 0m;
                lines.Add(new(new Text(s.Currency), new Piece((ref Html w) => MoneyText.Write(ref w, outgoing + incoming, s.Currency, plusSign: true))));
            }
            new ValuesBox([.. lines]).Write(ref h);
        }
    }
}

internal static class CollectionForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, CollectionRow? c, string back)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, back,
            [new Form(action, new FormGrid(
                new FormControl("name", "collection.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
                new FormSelect("status", "collection.status", state, [.. CollectionLimits.States.Select(s => new Choice(s, "collection.state." + s))], c?.Status ?? "active") { Dropdown = true },
                new FormControl("startsOn", "collection.from", state, ControlKind.Date, start: c?.StartsOn?.ToString("yyyy-MM-dd") ?? ""),
                new FormControl("endsOn", "collection.to", state, ControlKind.Date, start: c?.EndsOn?.ToString("yyyy-MM-dd") ?? ""),
                new MarkChoice(state, CategoryDefaults.Marks, c?.Color?.ToString(CultureInfo.InvariantCulture) ?? "", c?.Icon ?? ""),
                new FormWide(new FormControl("note", "collection.note", state, ControlKind.Multiline, 2000, start: c?.Note ?? "")))) { Id = id }],
            [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l');
    }

    public static CollectionInput Read(FormData f) => new(f.Get("name"), f.Get("note"), int.TryParse(f.Get("color"), out var c) ? c : null, f.Get("icon"),
        DateOnly.TryParseExact(f.Get("startsOn"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) ? a : null,
        DateOnly.TryParseExact(f.Get("endsOn"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? b : null, f.Get("status"));
}

[Page("/collections/new", FinanzenHost.Perm.Write)]
public sealed class CollectionNewPage(CreateCollection create) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, CollectionForm.Read(form));
        return made.Ok ? PageResult.Redirect("/collections/" + made.Value.Id, "collection.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("collection.new").AddDialog(CollectionForm.Dialog("collection.new", "/collections/new", Form, null, "/collections"));
}

[Page("/collections/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class CollectionEditPage(ReadCollections read, UpdateCollection update) : Page
{
    private CollectionRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new CollectionsQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Rows[0];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(update, new CollectionUpdate(id, CollectionForm.Read(form)));
        return done.Ok ? PageResult.Redirect("/collections/" + id, "collection.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("collection.edit").AddDialog(CollectionForm.Dialog("collection.edit", $"/collections/{_row.Id}/edit", Form, _row, "/collections/" + _row.Id));
}

/// <summary>The question before a collection is deleted: its bookings stay, a budget's scope that names it refuses.</summary>
[Page("/collections/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class CollectionDeletePage(ReadCollections read, DeleteCollection delete) : Page
{
    private CollectionRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new CollectionsQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Rows[0];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, new ById(id));
        if (done.Ok) return PageResult.Redirect("/collections", "collection.deleted");
        return done.Error!.Code == "collection.in_use" ? PageResult.Redirect($"/collections/{id}/edit", "err.collection.in_use") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("collection.delete_title").AddDialog(new Confirm("collection.delete_title", "collection.delete_text", "name", _row.Name, "common.delete", $"/collections/{_row.Id}/delete", $"/collections/{_row.Id}/edit") { IconName = Ic.Trash });
}

/// <summary>Adds bookings to a collection: a search (the person's own words), then the bookings found, each a tick; those already in it are left out.</summary>
// the search is the list of Buchungen (its two trips: the rows, then the balances of their days) and the collection's own read: four trips, one more than the default
[Budget(Trips = 4)]
[Page("/collections/{id:guid}/add", FinanzenHost.Perm.Write)]
public sealed class CollectionAddPage(ReadCollections readCollection, ReadBookings readBookings, ChangeCollectionMembers change) : Page
{
    private const int Found = 40;
    private CollectionRow _row = null!;
    private List<BookingDto> _found = [];
    private string _q = "";

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        _q = (c.Query("q") ?? "").Trim();
        var r = await c.Run(readCollection, new CollectionsQuery(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Rows[0];
        var list = await c.Run(readBookings, new BookingsQuery(Q: _q.Length > 0 ? _q : null, From: _row.StartsOn, To: _row.EndsOn, NoFuture: true, Limit: Found * 2, WholeDays: false));
        if (list.Ok) _found = [.. list.Value.Rows.Where(b => !b.CollectionIds.Contains(id)).Take(Found)];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var ids = form.GetAll("ids").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return PageResult.Redirect($"/collections/{id}/add", "bulk.none");
        // what went wrong is the service's own answer (not found, forbidden, too many, pending), not one fixed text
        var done = await c.Run(change, new MembersChange(id, ids, false));
        return done.Ok ? PageResult.Redirect("/collections/" + id, "collection.added_bookings") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/collections/" + _row.Id;
        IComponent list = _found.Count == 0 ? new Notice("", new T("collection.nothing_to_add")) : new Form($"/collections/{_row.Id}/add", new Piece((ref Html h) => new CheckList("ids", "collection.add_bookings", Form, Rows(h)).Write(ref h))) { Id = id };
        page.Title("collection.add_bookings").AddDialog(new DialogCard("collection.add_bookings", back,
            [new El(Tag.Div, new FilterBar("collection.add_bookings", $"/collections/{_row.Id}/add", []) { SearchValue = _q, SearchPlaceholderKey = "bookings.search" }, list).Class("stack")], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _found.Count > 0 ? [new Button("collection.add_picked", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    private CheckRow[] Rows(in Html h)
    {
        var rows = new CheckRow[_found.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var b = _found[i];
            rows[i] = new(b.Id.ToString(), null, false, b.Counterparty.Length > 0 ? b.Counterparty : h.Plain("tax.no_name"), b.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), PlanText.Money(h, PlanText.Num(b.Amount), b.Currency));
        }
        return rows;
    }
}
