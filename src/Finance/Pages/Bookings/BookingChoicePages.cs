using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The categories as the picker of the base takes them: the person's own, the archived ones left out, a root and its children (the tree has two levels), each with the colour and the symbol of its mark.</summary>
internal static class Picker
{
    public static PickerItem[] Items(BookingChoices choices)
    {
        var parentOf = choices.Categories.ToDictionary(x => x.Id);
        return [.. choices.Categories.Where(x => !x.Archived).OrderBy(x => x.ParentId is null ? 0 : 1).Select(x =>
        {
            var colour = x.Color ?? (x.ParentId is { } p && parentOf.TryGetValue(p, out var parent) ? parent.Color : null) ?? -1;
            var icon = x.Icon ?? (x.ParentId is { } q && parentOf.TryGetValue(q, out var par) ? par.Icon : null);
            return new PickerItem(x.Id.ToString(), x.Name, x.ParentId?.ToString(), colour, icon is not null && Base.Ui.IconSprite.Has(icon) ? icon : null);
        })];
    }
}

/// <summary>The category of one booking: the picker of the base as a page, with "Immer so zuordnen" (the rule that gives the same category to this merchant's other bookings) for the person's own bookings.</summary>
[Page("/bookings/{id:guid}/category", FinanzenHost.Perm.Write)]
public sealed class BookingCategoryPage(ReadBooking read, ReadBookingChoices choices, SetBookingCategory set) : Page
{
    private BookingView _view = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        var all = await c.Run(choices, new None());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        Guid? category = Guid.TryParse(form.Get("category"), out var g) ? g : null;
        var done = await c.Run(set, new CategoryChange(id, category, form.Get("always") == "on" && current.Value.Shared is null, current.Value.Shared is not null ? current.Value.Booking.UpdatedAt : null));
        return done.Ok ? PageResult.Redirect("/bookings/" + id, done.Value.Learned ? "booking.learned" : "booking.updated") : done.Error!.Code == "booking.changed" ? PageResult.Redirect("/bookings/" + id, "booking.changed_hint") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("booking.category").Back("/bookings/" + _view.Booking.Id).Layout("narrow stack").Add(new CategoryPicker($"/bookings/{_view.Booking.Id}/category", "category", Picker.Items(_choices))
        {
            Value = _view.Booking.CategoryId?.ToString(), CancelHref = "/bookings/" + _view.Booking.Id, AlwaysKey = _view.Shared is null ? "booking.learn" : null, NewHref = _view.Shared is null ? "/categories" : null,
        });
}

/// <summary>A category for the chosen bookings: the same picker; the chosen ids travel in the address (a few dozen at most, the page of the list holds sixty).</summary>
[Page("/bookings/bulk/category", FinanzenHost.Perm.Write)]
public sealed class BulkCategoryPage(ReadBookingChoices choices, BulkBookings bulk) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private string _ids = "", _back = "/bookings";

    public override async ValueTask Load(PageContext c)
    {
        _ids = c.Query("ids") ?? "";
        _back = Back(c.Query("back"));
        var all = await c.Run(choices, new None());
        if (all.Ok) _choices = all.Value;
    }

    public static string Back(string? back) => back is { Length: > 0 } && Base.Service.RequestChecks.IsLocalPath(back) ? back : "/bookings";

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = (c.Query("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToArray();
        Guid? category = Guid.TryParse(form.Get("category"), out var cat) ? cat : null;
        var done = await c.Run(bulk, new BulkChange(ids, "category", category, null, null));
        return done.Ok ? PageResult.Redirect(Back(c.Query("back")), "bulk.done") : PageResult.Redirect(Back(c.Query("back")), null);
    }

    public override void Define(PageBody page) =>
        page.Title("bulk.category").Back(_back).Layout("narrow stack").Add(new CategoryPicker("/bookings/bulk/category?ids=" + Uri.EscapeDataString(_ids) + "&back=" + Uri.EscapeDataString(_back), "category", Picker.Items(_choices)) { CancelHref = _back });
}

/// <summary>The collections of one booking: a check box for each, the person's own.</summary>
[Page("/bookings/{id:guid}/collections", FinanzenHost.Perm.Write)]
public sealed class BookingCollectionsPage(ReadBooking read, ReadBookingChoices choices, SetBookingCollections set) : Page
{
    private BookingDto _booking = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _booking = r.Value.Booking;
        var all = await c.Run(choices, new None());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var ids = form.GetAll("collections").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToArray();
        var done = await c.Run(set, new CollectionsChange(id, ids));
        return done.Ok ? PageResult.Redirect("/bookings/" + id, "booking.updated") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/bookings/" + _booking.Id;
        IComponent body = _choices.Collections.Count == 0
            ? new Notice("", new T("booking.no_collections"))
            : new Form(back + "/collections", new CheckList("collections", "booking.collections", Form, [.. _choices.Collections.Select(x => new CheckRow(x.Id.ToString(), null, _booking.CollectionIds.Contains(x.Id), x.Name))])) { Id = id };
        page.Title("booking.collections").AddDialog(new DialogCard("booking.collections", back, [body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet), .. _choices.Collections.Count > 0 ? [new Button("common.save", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()], 's'));
    }
}

/// <summary>Add the chosen bookings to a collection or take them out of it.</summary>
[Page("/bookings/bulk/collection", FinanzenHost.Perm.Write)]
public sealed class BulkCollectionPage(ReadBookingChoices choices, BulkBookings bulk) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private string _ids = "", _back = "/bookings";

    public override async ValueTask Load(PageContext c)
    {
        _ids = c.Query("ids") ?? "";
        _back = BulkCategoryPage.Back(c.Query("back"));
        var all = await c.Run(choices, new None());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = (c.Query("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToArray();
        var done = await c.Run(bulk, new BulkChange(ids, form.Get("mode") == "remove" ? "collection_remove" : "collection_add", null, Guid.TryParse(form.Get("collectionId"), out var col) ? col : null, null));
        return done.Ok ? PageResult.Redirect(BulkCategoryPage.Back(c.Query("back")), "bulk.done") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var action = "/bookings/bulk/collection?ids=" + Uri.EscapeDataString(_ids) + "&back=" + Uri.EscapeDataString(_back);
        IComponent body = _choices.Collections.Count == 0
            ? new Notice("", new T("bulk.no_collections"))
            : new Form(action, new FormSelect("collectionId", "bulk.to_collection", Form, [.. _choices.Collections.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name))], _choices.Collections[0].Id.ToString()),
                new FormSegmented("mode", "bulk.mode", Form, [new Choice("add", "bulk.add"), new Choice("remove", "bulk.remove")], "add")) { Id = id };
        page.Title("bulk.to_collection").AddDialog(new DialogCard("bulk.to_collection", _back, [body], [], [new LinkButton(_back, "common.cancel", ButtonKind.Quiet), .. _choices.Collections.Count > 0 ? [new Button("common.save", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()], 's'));
    }
}

/// <summary>One note for the chosen bookings (it replaces what each had).</summary>
[Page("/bookings/bulk/note", FinanzenHost.Perm.Write)]
public sealed class BulkNotePage(BulkBookings bulk) : Page
{
    private string _ids = "", _back = "/bookings";

    public override ValueTask Load(PageContext c)
    {
        _ids = c.Query("ids") ?? "";
        _back = BulkCategoryPage.Back(c.Query("back"));
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = (c.Query("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToArray();
        var done = await c.Run(bulk, new BulkChange(ids, "note", null, null, form.Get("note")));
        return done.Ok ? PageResult.Redirect(BulkCategoryPage.Back(c.Query("back")), "bulk.done") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("bulk.note").AddDialog(new DialogCard("bulk.note", _back,
            [new Form("/bookings/bulk/note?ids=" + Uri.EscapeDataString(_ids) + "&back=" + Uri.EscapeDataString(_back), new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note).Autofocus()) { Id = id }], [],
            [new LinkButton(_back, "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }], 's'));
    }
}
