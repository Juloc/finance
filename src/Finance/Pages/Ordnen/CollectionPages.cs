using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Collections;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a collection's bookings come to in each currency, outgoing first and incoming under it (sums are never added across currencies, nor across collections).</summary>
internal sealed class SumsText(IReadOnlyList<CollectionSum> sums) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var s in sums)
        {
            var outgoing = ImportNumber.TryParse(s.Out, ImportNumber.ThreeDigitTail.Decimal) ?? 0m;
            var incoming = ImportNumber.TryParse(s.In, ImportNumber.ThreeDigitTail.Decimal) ?? 0m;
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

    public static int? Cat(CollectionRow c) => c.Color;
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
        page.Add(new Chips("collections.filter", [new Chip("/collections", "collections.all", _status.Length == 0), .. CollectionLimits.States.Select(s => new Chip("/collections?status=" + s, "collection.state." + s, _status == s))]));
        if (_rows.Count == 0)
        {
            page.Add(new EmptyState(Ic.List, "collections.empty.title", "collections.empty.text", _write ? "/collections/new" : null, "collection.new"));
            return;
        }
        page.Add(new Card(null, new OrderRows([.. _rows.Select(x => new OrderRow("/collections/" + x.Id, x.Name, SubText(x), x.Icon ?? "folder", x.Color ?? 0, null, new SumsText(x.Sums)))])));
        page.Add(new Notice("", new T("collections.overlap")));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/collections/new", "collection.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }

    private static string SubText(CollectionRow x)
    {
        var dates = CollectionLook.Dates(x);
        return (dates.Length > 0 ? dates + " · " : "") + x.Bookings.ToString(CultureInfo.InvariantCulture) + " ·";
    }
}

/// <summary>One collection: its sums per currency (and in the report currency), what is pending, and the ways on to its bookings, to adding bookings and to its form.</summary>
[Page("/collections/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class CollectionPage(ReadCollections read, ConvertCollections convert) : Page
{
    private CollectionRow _row = null!;
    private CollectionConverted? _converted;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new CollectionsQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Rows[0];
        // the report-currency figure only when the collection holds more than one currency or one that is not the report's: with one currency the sums say it all
        if (_row.Sums.Count > 1)
        {
            var conv = await c.Run(convert, r.Value);
            if (conv.Ok) _converted = conv.Value.GetValueOrDefault(_row.Id);
        }
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_row.Name).Back("/collections").Layout("narrow stack");
        var dates = CollectionLook.Dates(_row);
        if (dates.Length > 0) page.SubOf(dates);
        if (_row.Note.Length > 0) page.Add(new Card(null, new Text(_row.Note)));
        page.Add(new Card("collection.numbers", new SumsCard(_row.Sums)));
        if (_row.Pending > 0) page.Add(new Notice("", new Say("collection.pending." + (_row.Pending == 1 ? "one" : "other"), ("n", _row.Pending.ToString(CultureInfo.InvariantCulture)))));
        if (_converted is { } c) page.Add(new Notice("", new Say("collection.in_report", ("out", c.Out.Amount + " " + MoneyText.Sign(c.Out.Currency)), ("in", c.In.Amount + " " + MoneyText.Sign(c.In.Currency)))));
        if (_row.Bookings == 0) page.Add(new EmptyState(Ic.List, "collection.empty.title", "collection.empty.text"));
        else page.Add(new Card(null, new LinkRow("collection.view_bookings", _row.Bookings.ToString(CultureInfo.InvariantCulture), "/bookings?collectionId=" + _row.Id)));
        if (_write)
            page.Add(new ActionBar(null, null,
                new LinkButton($"/collections/{_row.Id}/add", "collection.add_bookings", ButtonKind.Primary) { IconName = Ic.Plus },
                new LinkButton($"/collections/{_row.Id}/edit", "collection.edit", ButtonKind.Quiet) { IconName = Ic.Edit }));
    }

    private sealed class SumsCard(IReadOnlyList<CollectionSum> sums) : IComponent
    {
        public void Write(ref Html h)
        {
            foreach (var s in sums)
            {
                var outgoing = ImportNumber.TryParse(s.Out, ImportNumber.ThreeDigitTail.Decimal) ?? 0m;
                var incoming = ImportNumber.TryParse(s.In, ImportNumber.ThreeDigitTail.Decimal) ?? 0m;
                Line(ref h, "collection.out", outgoing, s.Currency);
                Line(ref h, "collection.in", incoming, s.Currency);
                Line(ref h, "collection.net", outgoing + incoming, s.Currency);
            }
            if (sums.Count == 0) h.T("collection.empty.title");
        }

        private static void Line(ref Html h, string key, decimal amount, string currency)
        {
            h.Open(Tag.Div); h.Class("link-row"u8);
            h.Open(Tag.Span); h.Class("link-label"u8); h.T(key); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("link-value"u8); MoneyText.Write(ref h, amount, currency, plusSign: key == "collection.in"); h.Close(Tag.Span);
            h.Close(Tag.Div);
        }
    }
}

internal static class CollectionForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, CollectionRow? c, string back, string? deleteHref)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, back,
            [new Form(action,
                new FormControl("name", "collection.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
                new FormControl("startsOn", "collection.from", state, ControlKind.Date, start: c?.StartsOn?.ToString("yyyy-MM-dd") ?? ""),
                new FormControl("endsOn", "collection.to", state, ControlKind.Date, start: c?.EndsOn?.ToString("yyyy-MM-dd") ?? ""),
                new FormSelect("status", "collection.status", state, [.. CollectionLimits.States.Select(s => new Choice(s, "collection.state." + s))], c?.Status ?? "active"),
                new MarkChoice(state.Value("color", c?.Color?.ToString(CultureInfo.InvariantCulture) ?? ""), state.Value("icon", c?.Icon ?? "")),
                new FormControl("note", "collection.note", state, ControlKind.Multiline, 2000, start: c?.Note ?? "")) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]);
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

    public override void Define(PageBody page) => page.Title("collection.new").AddDialog(CollectionForm.Dialog("collection.new", "/collections/new", Form, null, "/collections", null));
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
        page.Title("collection.edit").AddDialog(CollectionForm.Dialog("collection.edit", $"/collections/{_row.Id}/edit", Form, _row, "/collections/" + _row.Id, $"/collections/{_row.Id}/delete"));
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
        page.Title("collection.delete_title").AddDialog(new Confirm("collection.delete_title", "collection.delete_text", "name", _row.Name, "common.delete", $"/collections/{_row.Id}/delete", $"/collections/{_row.Id}/edit"));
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
        var done = await c.Run(change, new MembersChange(id, ids, false));
        return done.Ok ? PageResult.Redirect("/collections/" + id, "collection.added_bookings") : PageResult.Redirect($"/collections/{id}/add", "bulk.none");
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/collections/" + _row.Id;
        var rows = _found.Select(b => new CheckRow(b.Id.ToString(), null, false, (b.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "") + " · " + (b.Counterparty.Length > 0 ? b.Counterparty : "–") + " · " + b.Amount + " " + MoneyText.Sign(b.Currency))).ToArray();
        IComponent list = rows.Length == 0 ? new Notice("", new T("collection.nothing_to_add")) : new Form($"/collections/{_row.Id}/add", new CheckList("ids", "collection.add_bookings", Form, rows)) { Id = id };
        page.Title("collection.add_bookings").AddDialog(new DialogCard("collection.add_bookings", back,
            [new SearchForm($"/collections/{_row.Id}/add", "collections.search", _q), list], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet), .. rows.Length > 0 ? [new Button("collection.add_picked", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    /// <summary>A search that is a plain GET of the page itself (no script): a field and a button.</summary>
    private sealed class SearchForm(string action, string labelKey, string value) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Form); h.Set(Attr.Method, "get"); h.Set(Attr.Action, action); h.Class("search-row"u8);
            h.Open(Tag.Input); h.Set(Attr.Type, "search"); h.Set(Attr.NameOf, "q"); h.Set(Attr.Value, value); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Placeholder, labelKey);
            h.Open(Tag.Button); h.Set(Attr.Type, "submit"); h.Class("btn"u8); h.Class("btn-quiet"u8); Icon.Write(ref h, Ic.Search); h.Close(Tag.Button);
            h.Close(Tag.Form);
        }
    }
}
