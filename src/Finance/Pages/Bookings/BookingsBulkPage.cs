using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// What is done to the chosen rows of Buchungen. The list is a form that posts each chosen row's id in the BODY (never in the address, so 500 rows travel as well as 5) and the pressed action (<c>do</c>) here. What is not an id is
/// dropped and a repeated one counts once. An action that needs nothing more is done at once; one that needs a choice (a category, a collection, a note) or that cannot be taken back (delete) answers with the question as a page
/// (DIALOG-01) that posts the same ids again with <c>confirm=1</c>, and then ONE service does it in ONE transaction. The answer says what happened: how many were changed, kept and not possible. More than 500 rows are refused
/// with a hint, never cut. Another person's id changes nothing and is counted as "not possible" (DATA-03).
/// </summary>
[Page("/bookings/bulk", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 64 * 1024)]
public sealed class BookingsBulkPage(ReadBookingChoices choices, BulkOrder bulk, NoteBookings note, DeleteBookings delete) : Page
{
    /// <summary>The actions that are done at once, and the ones that ask first.</summary>
    private static readonly string[] AtOnce = ["confirm_category", "ignore", "unignore"], Asks = ["category", "collection", "note", "delete"];

    private enum Step { Ask, Answer }

    private Step _step;
    private string _action = "";
    private List<string> _ids = [];
    // a line of a list over all accounts that stands for a linked transfer carries both bookings' ids
    private int _moves;
    private string _back = "/bookings";
    private BookingChoices _choices = new([], [], [], []);
    private BulkOutcome _outcome = new(0, 0, 0);

    public static string Back(string? back) => back is { Length: > 0 } && RequestChecks.IsLocalPath(back) ? back : "/bookings";

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _back = Back(c.Query("back"));
        // what is not an id is dropped, and a repeated one counts once
        var sent = form.GetAll("ids").ToList();
        _moves = int.TryParse(form.Get("moves"), out var said) && said > 0 ? said : sent.Where(x => x.Contains(',')).Select(x => string.Join(',', x.Split(',').Order(StringComparer.Ordinal))).Distinct().Count();
        var ids = sent.SelectMany(x => x.Split(',')).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToArray();
        _ids = [.. ids.Select(x => x.ToString())];
        _action = form.Get("do");
        if (ids.Length == 0) return PageResult.Redirect(_back, "bulk.none");
        if (ids.Length > BulkOrder.MaxBulk) return PageResult.Redirect(_back, "bulk.too_many");
        if (!AtOnce.Contains(_action) && !Asks.Contains(_action)) return PageResult.Redirect(_back);
        var confirmed = form.Get("confirm") == "1";
        if (Asks.Contains(_action) && !confirmed)
        {
            _step = Step.Ask;
            if (await ReadChoicesAsync(c) is { } failed) return PageResult.Fail(failed);
            return PageResult.Render();
        }
        var done = _action switch
        {
            "note" => await c.Run(note, new NoteBulk(ids, form.Get("note"))),
            "delete" => await c.Run(delete, new IdsBulk(ids)),
            "category" => await c.Run(bulk, new BulkChange(ids, "category", Guid.TryParse(form.Get("category"), out var cat) ? cat : null, null)),
            "collection" => await c.Run(bulk, new BulkChange(ids, form.Get("mode") == "remove" ? "collection_remove" : "collection_add", null, Guid.TryParse(form.Get("collectionId"), out var col) ? col : null)),
            _ => await c.Run(bulk, new BulkChange(ids, _action, null, null)),
        };
        if (!done.Ok)
        {
            // a field that is wrong shows the question again with the words; anything else is said, not hidden
            // (the choices are read again: Post runs on a fresh page and Load has nothing, so the question would come back without its list; POST-4)
            if (done.Error!.Fields is { Count: > 0 } && Asks.Contains(_action))
            {
                _step = Step.Ask;
                if (await ReadChoicesAsync(c) is { } failed) return PageResult.Fail(failed);
                return PageResult.From(done.Error);
            }
            return PageResult.Fail(done.Error);
        }
        _step = Step.Answer;
        _outcome = done.Value;
        return PageResult.Render();
    }

    /// <summary>The categories and collections the question offers, for the two actions that ask for one; the error when they cannot be read.</summary>
    private async ValueTask<Error?> ReadChoicesAsync(PageContext c)
    {
        if (_action is not ("category" or "collection")) return null;
        var all = await c.Run(choices, new ChoiceQuery());
        if (!all.Ok) return all.Error;
        _choices = all.Value;
        return null;
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var action = "/bookings/bulk?back=" + Uri.EscapeDataString(_back);
        List<(string, string)> pairs = [("do", _action), ("confirm", "1"), ("moves", _moves.ToString(CultureInfo.InvariantCulture)), .. _ids.Select(x => ("ids", x))];
        // what the selected lines stand for, when some of them are transfers of two bookings each
        IComponent[] counted = _moves == 0 ? [] : [new Say("bulk.moves", ("t", _moves.ToString(CultureInfo.InvariantCulture)), ("n", _ids.Count.ToString(CultureInfo.InvariantCulture)))];
        var hidden = pairs.Select(x => (IComponent)new HiddenField(x.Item1, x.Item2)).ToList();
        if (_step == Step.Answer)
        {
            var (changed, kept, other) = (_outcome.Changed.ToString(CultureInfo.InvariantCulture), _outcome.Unchanged.ToString(CultureInfo.InvariantCulture), _outcome.NotFound.ToString(CultureInfo.InvariantCulture));
            List<IComponent> body = [new Say(_action == "delete" ? "bulk.result_delete" : "bulk.result", ("changed", changed), ("kept", kept), ("other", other))];
            body.AddRange(counted);
            if (_action == "delete" && _outcome.Unchanged > 0) body.Add(new Notice("warn", new T("bulk.delete_kept")));
            page.Title("bulk.result_title").AddDialog(new DialogCard("bulk.result_title", _back, [.. body], [], [new LinkButton(_back, "common.close", ButtonKind.Primary)], 's'));
            return;
        }
        switch (_action)
        {
            case "delete":
                page.Title("bulk.delete_title").AddDialog(new Confirm("bulk.delete_title", _moves == 0 ? "bulk.delete_text" : "bulk.delete_text_moves", "n", _ids.Count.ToString(CultureInfo.InvariantCulture), "common.delete", action, _back) { QuestionValues = _moves == 0 ? null : [("t", _moves.ToString(CultureInfo.InvariantCulture)), ("n", _ids.Count.ToString(CultureInfo.InvariantCulture))], IconName = Ic.Trash, Fields = pairs });
                return;
            case "category":
                page.Title("bulk.category").AddDialog(PickWindow.Category("bulk.category", action, _back, "category", _choices.Categories, pairs, null, _choices.Recent, "contract.no_category"));
                return;
            case "collection":
                IComponent body = _choices.Collections.Count == 0
                    ? new Notice("", new T("bulk.no_collections"))
                    : new Form(action, [.. hidden, new FormSelect("collectionId", "bulk.to_collection", Form, [.. _choices.Collections.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name))], _choices.Collections[0].Id.ToString()) { Dropdown = true },
                        new FormSegmented("mode", "bulk.mode", Form, [new Choice("add", "bulk.add"), new Choice("remove", "bulk.remove")], "add")]) { Id = id };
                page.Title("bulk.to_collection").AddDialog(Dialog("bulk.to_collection", [.. counted, body], id, _choices.Collections.Count > 0));
                return;
            default:
                page.Title("bulk.note").AddDialog(Dialog("bulk.note", [.. counted, new Form(action, [.. hidden, new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note).Autofocus()]) { Id = id }], id, true));
                return;
        }
    }

    private DialogCard Dialog(string titleKey, IComponent[] body, string formId, bool canSave) =>
        new(titleKey, _back, body, [], [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. canSave ? [new Button("common.save", ButtonKind.Primary) { FormId = formId, IconName = Ic.Check }] : Array.Empty<IComponent>()], 's');
}
