using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Setup;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// Start, draft B "Banking" (PAGES.md, plans/START-B.md) as the widgets the person arranged (ARCHITECTURE 16.11): by default the money that is available, the hints as chips, the month so far, the next seven days and the last bookings.
/// Every figure is the answer of the function that owns it (<see cref="StartService"/>); the page only lays them out. One column on a phone; on a wide screen a widget of width 1 stands beside the next one, a widget of width 2 has the row.
/// "Anpassen" (<c>/?edit=1</c>) is the same page in its edit mode: the widgets as rows with up, down, settings and remove, and the bar to add one or start again. It works without script (PAGE-01): every step is a form.
/// </summary>
[Page("/", FinanzenHost.Perm.Read)]
// measured with budget-seed.sql: 2 calls, 47 trips (StartService opens its own connections, 0.x stores), under 100 kB; 55 trips is the measure plus a margin. Stopgap: the reads move onto the request's connection in M7
// the setup reminder is one more read of its own (ReadSetup, one statement and the installation settings): 3 calls
[Budget(Calls = 3, Trips = 60, Kb = 100, Ms = 150)]
public sealed class StartPage(ReadStart start, ReadBookings bookings, EditStartLayout edit, ReadSetup setup, TimeProvider time) : Page
{
    private StartScreen _screen = null!;
    private StartAnswer _answer = null!;
    private IReadOnlyList<BookingDto> _last = [];
    private DateOnly _today;
    private bool _write, _editing;
    private SetupView? _setup;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _editing = _write && c.Query("edit") == "1";
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var a = await c.Run(start, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        (_screen, _answer) = (a.Value, a.Value.Answer);
        // the reminder of the guided setup: only for a person who began it and has not finished or hidden it (a failure of this read leaves the page without the reminder)
        if (_write && !_editing && _answer.HasAccounts && await c.Run(setup, new None()) is { Ok: true } s && s.Value.Marks is { Started: true, Dismissed: false } && !SetupPlan.Finished(s.Value.Marks, s.Value.Facts)) _setup = s.Value;
        if (!_answer.HasAccounts || _editing) return;
        // the newest booked rows. NoFuture only leaves the future apart (it is no filter), so the page asks for the days up to today, takes a few more rows than it shows (a pending card payment that already happened is a latest booking, DECISIONS); WholeDays false so that the cap holds
        var most = _screen.Layout.Where(w => w.Kind == "recent").Select(w => int.Parse(StartLayout.Setting(w, "rows"), System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
        if (most == 0) return;
        var b = await c.Run(bookings, new BookingsQuery(To: _today, NoFuture: true, Limit: 25, WholeDays: false));
        if (!b.Ok) { c.Fail(b.Error!); return; }
        _last = [.. b.Value.Rows.Where(r => r.Day is { } d && d <= _today).Take(most)];
    }

    /// <summary>One step of the edit mode: move a widget up or down, or take it away; every one is one call of <see cref="EditStartLayout"/> and the page shows itself again in edit mode.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = form.Get("do");
        if (what is not ("up" or "down" or "remove")) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "Unknown action."));
        var done = await c.Run(edit, new StartLayoutEdit(what, form.Get("id")));
        return done.Ok ? PageResult.Redirect("/?edit=1", what == "remove" ? "start.removed" : "start.moved") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var a = _answer;
        page.Title("nav.start").WithoutHead().Add(new HiddenHeading("nav.start"));
        if (!a.HasAccounts)
        {
            // a person who can write is led into the guided setup first; the two ways without it (an account by hand, a file) stay beside it
            List<IComponent> parts = [_write ? new EmptyState(Ic.Inbox, "guide.start.empty_title", "guide.start.empty_text", "/einrichtung", "guide.start.empty_action", Ic.Right) : new EmptyState(Ic.Inbox, "start.none.title", "start.none.text")];
            if (_write) { parts.Add(new LinkButton("/accounts/new", "account.new", ButtonKind.Tonal) { IconName = Ic.Plus }); parts.Add(new LinkButton("/settings/import", "start.import", ButtonKind.Tonal) { IconName = Sym.Upload }); }
            page.Add(new Card(null, [.. parts]));
            return;
        }
        if (_editing)
        {
            DefineEdit(page);
            return;
        }
        if (_setup is { } open)
        {
            var counted = SetupPlan.Counted(open.Marks.Way);
            page.Add(new Notice("", new Say("guide.start.notice", ("n", SetupPlan.DoneCount(open.Marks, open.Facts).ToString(System.Globalization.CultureInfo.InvariantCulture)), ("m", counted.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))), new Text(" "),
                new LinkButton("/einrichtung", "guide.start.go", ButtonKind.Tonal) { IconName = Ic.Right, Mini = true }));
        }
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("start-grid"u8);
            foreach (var w in _screen.Layout)
            {
                h.Open(Tag.Div); h.Class("start-w"u8); if (w.Width == 2) h.Class("w2"u8);
                Widget(w).Write(ref h);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
        }));
        if (a.Failed.Count > 0) page.Add(new Piece(static (ref Html h) => { h.Open(Tag.P); h.Class("rm"u8); h.T("start.parts_incomplete"); h.Close(Tag.P); }));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/?edit=1", "start.edit", ButtonKind.Quiet) { IconName = Ic.Sliders }, new LinkButton("/bookings/new", "booking.new", ButtonKind.Primary) { IconName = Ic.Plus }) { InHeadWide = true });
    }

    /// <summary>The part of the page that a widget is: the part of draft B, with the settings of the widget.</summary>
    private IComponent Widget(StartWidget w)
    {
        int Number(string key) => int.Parse(StartLayout.Setting(w, key), System.Globalization.CultureInfo.InvariantCulture);
        return w.Kind switch
        {
            "available" => new StartHero(_answer),
            "hints" => new StartHints(_answer.Hints, Number("rows")),
            "month" => new StartMonth(_answer, _today, w.Title),
            "upcoming" => new StartNext(_answer, _today, Number("rows"), Number("days"), w.Title),
            "recent" => new StartLast([.. _last.Take(Number("rows"))], _today, w.Title),
            _ => new Piece(static (ref Html _) => { }),
        };
    }

    /// <summary>"Anpassen": the widgets as rows in their order, each with up, down, settings and remove, a line that says how many of how many there are, and the bar with "Fertig", "Widget hinzufügen" and "Zurücksetzen".</summary>
    private void DefineEdit(PageBody page)
    {
        var layout = _screen.Layout;
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
            h.Open(Tag.H2); h.Class("ct"u8); h.T("start.edit"); h.Close(Tag.H2);
            h.Open(Tag.P); h.Class("rm"u8); h.Class("start-edit-note"u8); h.T("start.edit_count", ("n", layout.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("max", StartLayout.MaxWidgets.ToString(System.Globalization.CultureInfo.InvariantCulture))); h.Close(Tag.P);
            if (layout.Count == 0) { h.Open(Tag.P); h.T("start.edit_empty"); h.Close(Tag.P); }
            else new RowList(layout.Select((w, i) => Row(w, i, layout.Count))).Write(ref h);
            h.Open(Tag.P); h.Class("rm"u8); h.Class("start-edit-note"u8); h.T("start.edit_phone"); h.Close(Tag.P);
            h.Close(Tag.Section);
        }));
        page.Add(new ActionBar(null, null,
            new LinkButton("/start/reset", "start.reset", ButtonKind.Quiet) { IconName = Ic.Refresh },
            new LinkButton("/start/add", "start.add", ButtonKind.Tonal) { IconName = Ic.Plus },
            new LinkButton("/", "start.done", ButtonKind.Primary) { IconName = Ic.Check }) { Pill = true });
    }

    private static IComponent Row(StartWidget w, int index, int count)
    {
        var kind = StartLayout.Find(w.Kind)!;
        var sub = new Piece((ref Html h) =>
        {
            h.T("start.w." + w.Kind + ".d");
            foreach (var s in kind.Settings) { h.Text(" · "); h.T("start.set." + s.Key + "." + StartLayout.Setting(w, s.Key)); }
        });
        IComponent Step(string what, string icon, string label, bool on) =>
            new Form("/", [new HiddenField("do", what), new HiddenField("id", w.Id), new Button(label, ButtonKind.Quiet) { IconName = icon, IconOnly = true }]) { Layout = "" }.When(on);
        IComponent[] end =
        [
            Step("up", Sym.Up, "start.up", index > 0),
            Step("down", Ic.Down, "start.down", index < count - 1),
            new LinkButton("/start/widget/" + w.Id, "start.settings", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true },
            Step("remove", Ic.Trash, "start.remove", true),
        ];
        var name = new Piece((ref Html h) => { if (w.Title is { } t) h.Text(t); else h.T("start.w." + w.Kind); });
        return new ListRow(new Lead(kind.Icon), name, sub, end);
    }
}

internal static class FormWhen
{
    /// <summary>The form, or nothing where the step is not possible (the first widget has no "up"); the row keeps its width.</summary>
    public static IComponent When(this Form form, bool on) => on ? form : new Piece(static (ref Html _) => { });
}
