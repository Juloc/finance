using System.Globalization;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The notice "n Buchungen kategorisiert" on Start and Buchungen (ARCHITECTURE 13.3, PAGES.md): what the one-time fill of old bookings did, with "Ansehen" (the list), "Rückgängig" (a question, then exactly those bookings that are still as the
/// fill left them go back to no category) and "Ausblenden". Works without script: three links and one form. A person who may only read sees the count and the list.
/// </summary>
internal sealed class FillNoticePart(FillNotice notice, bool write, string back) : IComponent
{
    public void Write(ref Html h)
    {
        var id = notice.RunId;
        var line = new Say(notice.Count == 1 ? "fill.notice_one" : "fill.notice", ("n", notice.Count.ToString(CultureInfo.InvariantCulture)));
        // one row as those of "Wichtig": the sentence leads to the list (which has "Rückgängig"), the cross hides it
        var say = new Piece((ref Html w) =>
        {
            w.Open(Tag.A); w.Class("fill-line"u8); w.Set(Attr.Href, "/bookings/filled/" + id); line.Write(ref w); Icon.WriteSmall(ref w, Ic.Right); w.Close(Tag.A);
        });
        var hide = write ? new LinkButton("/bookings/filled/" + id + "/dismiss?back=" + Uri.EscapeDataString(back), "fill.dismiss", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true } : null;
        h.Open(Tag.Div); h.Set(Attr.Id, "fill-notice");
        StartFrame.Tray(ref h, [new ListRow(new Lead(Ic.CheckCircle, "ok"), say, null, hide is null ? [] : [hide])]);
        h.Close(Tag.Div);
    }
}

/// <summary>"Ansehen": the bookings the fill categorised, newest first, each as the booking page shows it; a booking the person changed since says so.</summary>
[Page("/bookings/filled/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class FillListPage(ReadFillList read) : Page
{
    private FillList _list = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new FillRef(c.RouteGuid("id")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _list = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("fill.list_title").Back("/bookings");
        List<IComponent> body =
        [
            new Piece((ref Html h) =>
            {
                h.Open(Tag.P);
                h.T(_list.Count > _list.Rows.Count ? "fill.list_part" : "fill.list_hint", ("n", _list.Rows.Count.ToString(CultureInfo.InvariantCulture)), ("total", _list.Count.ToString(CultureInfo.InvariantCulture)));
                h.Close(Tag.P);
            }),
        ];
        page.Add(new Card(null, [.. body]));
        if (_list.Rows.Count > 0) page.Add(new RowList(_list.Rows.Select(Row)) { Variant = ListVariant.Tray, Two = true });
        if (_write && _list.Open) page.Add(new ActionBar(null, null, new LinkButton("/bookings/filled/" + _list.RunId + "/undo", "fill.undo", ButtonKind.Tonal) { IconName = Ic.Refresh }));
    }

    private static IComponent Row(FillRow r)
    {
        var sub = new Piece((ref Html h) =>
        {
            h.Text((r.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "") + " · " + PlanText.Money(h, PlanText.Num(r.Amount), r.Currency) + " · ");
            if (r.Category is not null) h.Text(r.Category);
            if (r.Category is not null && r.Transfer) h.Text(", ");
            if (r.Transfer) h.T("fill.transfer");
        });
        return new ListRow(new Lead(Ic.Check), new Piece((ref Html h) => h.Text(r.Counterparty.Length == 0 ? "–" : r.Counterparty)), sub,
            r.Unchanged ? [] : [new Badge("fill.changed", "no")]) { Href = "/bookings/" + r.BookingId + "/edit" };
    }
}

/// <summary>"Rückgängig": the question first, then those bookings are set back (a flash says how many).</summary>
[Page("/bookings/filled/{id:guid}/undo", FinanzenHost.Perm.Write)]
public sealed class FillUndoPage(UndoFill undo) : Page
{
    private Guid _id;

    public override ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(undo, new FillRef(c.RouteGuid("id")));
        return done.Ok ? PageResult.Redirect("/bookings", "fill.undone") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("fill.undo_title").AddDialog(new Confirm("fill.undo_title", "fill.undo_text", null, null, "fill.undo", "/bookings/filled/" + _id + "/undo", "/bookings", danger: false));
}

/// <summary>"Ausblenden": the question first, then the notice goes and what the fill did stays.</summary>
[Page("/bookings/filled/{id:guid}/dismiss", FinanzenHost.Perm.Write)]
public sealed class FillDismissPage(DismissFill dismiss) : Page
{
    private Guid _id;
    private string _back = "/bookings";

    public override ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        _back = c.Query("back") == "/" ? "/" : "/bookings";
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(dismiss, new FillRef(c.RouteGuid("id")));
        return done.Ok ? PageResult.Redirect(c.Query("back") == "/" ? "/" : "/bookings", "fill.dismissed") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("fill.dismiss_title").AddDialog(new Confirm("fill.dismiss_title", "fill.dismiss_text", null, null, "fill.dismiss", "/bookings/filled/" + _id + "/dismiss?back=" + Uri.EscapeDataString(_back), _back, danger: false));
}
