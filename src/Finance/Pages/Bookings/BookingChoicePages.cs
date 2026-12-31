using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;
/// <summary>The category of one booking: one press chooses, with "Immer so zuordnen" over the list (the rule that gives the same category to this merchant's other bookings) for the person's own bookings.</summary>
[Page("/bookings/{id:guid}/category", FinanzenHost.Perm.Write)]
[Budget(Kb = 130)]    // one category picker is about 96 kB (every category with its own keys, base PickList)
public sealed class BookingCategoryPage(ReadBooking read, ReadBookingChoices choices, SetBookingCategory set) : Page
{
    private BookingView _view = null!;
    private BookingChoices _choices = new([], [], [], []);
    private string _from = "";

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _from = From(c.Query("from"));
        var all = await c.Run(choices, new ChoiceQuery(_view.Booking.Id));
        if (all.Ok) _choices = all.Value;
    }

    /// <summary>Where the choice was opened when it was not the booking itself: "Ordnen". Any other address is none.</summary>
    private static string From(string? asked) => asked == "/categories" ? asked : "";

    /// <summary>
    /// The version of the booking the person SAW travels in the address of the form (the picker of the base has no hidden field): a person who is not the owner changes it only if it is still that one (ARCHITECTURE 17.2),
    /// so what somebody else changed meanwhile is never overwritten unseen. The owner's own page needs none.
    /// </summary>
    public static string VersionOf(BookingView v) => v.Shared is null ? "" : "?version=" + Uri.EscapeDataString(v.Booking.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? "");

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        Guid? category = Guid.TryParse(form.Get("category"), out var g) ? g : null;
        var seen = DateTimeOffset.TryParse(c.Query("version"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v) ? v : (DateTimeOffset?)null;
        // the owner learns ("Immer so zuordnen"); a person with a share has no such box, so "always" is the owner's alone and the service refuses it for anybody else
        var done = await c.Run(set, new CategoryChange(id, category, form.Get("always") == "on", seen));
        return done.Ok ? PageResult.Redirect(From(form.Get("from")) is { Length: > 0 } from ? from : "/bookings/" + id + "/edit", done.Value.Learned ? "booking.learned" : "booking.updated") : done.Error!.Code == "booking.changed" ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.changed_hint") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = _from.Length > 0 ? _from : "/bookings/" + _view.Booking.Id + "/edit";
        var own = _view.Shared is null;
        page.Title("booking.category").AddDialog(PickWindow.Category("booking.category", $"/bookings/{_view.Booking.Id}/category" + VersionOf(_view), back, "category", _choices.Categories, _from.Length > 0 ? [("from", _from)] : [],
            _view.Booking.CategoryId?.ToString(), _choices.Recent, "contract.no_category", own, top: own ? PickWindow.Always("booking.learn") : null));
    }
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
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var ids = form.GetAll("collections").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToArray();
        var done = await c.Run(set, new CollectionsChange(id, ids));
        return done.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.updated") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/bookings/" + _booking.Id + "/edit";
        IComponent body = _choices.Collections.Count == 0
            ? new Notice("", new T("booking.no_collections"))
            : new Form($"/bookings/{_booking.Id}/collections", new CheckList("collections", "booking.collections", Form, [.. _choices.Collections.Select(x => new CheckRow(x.Id.ToString(), null, _booking.CollectionIds.Contains(x.Id), x.Name))])) { Id = id };
        page.Title("booking.collections").AddDialog(new DialogCard("booking.collections", back, [body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _choices.Collections.Count > 0 ? [new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }] : Array.Empty<IComponent>()], 's'));
    }
}
