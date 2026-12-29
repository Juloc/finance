using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>The words of a planned transfer: when it runs and where the money goes, as sentences.</summary>
internal static class TransferWords
{
    public const string New = "/transfers/new";
    public static string Edit(Guid id) => "/transfers/" + id.ToString("D") + "/edit";

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string When(in Html h, TransferPlan p, IReadOnlyDictionary<Guid, string> contracts) => p.Kind switch
    {
        TransferPlan.AfterIncome => (p.IncomeContractId is { } c && contracts.TryGetValue(c, out var salary) ? h.Plain("transfer.after_named").Replace("{name}", salary, StringComparison.Ordinal) : h.Plain("transfer.after"))
            + (p.DelayDays == 0 ? "" : " (" + (p.DelayDays == 1 ? h.Plain("transfer.delay_one") : h.Plain("transfer.delay").Replace("{n}", N(p.DelayDays), StringComparison.Ordinal)) + ")"),
        TransferPlan.Monthly => h.Plain("transfer.monthly").Replace("{day}", N(p.DayOfMonth!.Value), StringComparison.Ordinal),
        TransferPlan.Weekly => h.Plain("transfer.weekly").Replace("{day}", h.Plain("transfer.weekday." + N(p.Weekday!.Value)), StringComparison.Ordinal),
        _ => h.Plain("transfer.once").Replace("{day}", PlanText.Day(p.OnceOn!.Value), StringComparison.Ordinal),
    };

    public static string Name(in Html h, IReadOnlyDictionary<Guid, string> names, Guid id) => names.TryGetValue(id, out var n) ? n : h.Plain("transfer.gone");

    public static string Percent(in Html h, decimal value) => PlanText.Number(h.Texts.Language == "de", value, "0.##");

    public static string Target(in Html h, TransferPlan p, TransferPart x, IReadOnlyDictionary<Guid, string> names)
    {
        var key = x.Kind == TransferPart.Fixed ? "transfer.to_fixed" : x.Kind == TransferPart.Share ? "transfer.to_percent" : "transfer.to_rest";
        return h.Plain(key).Replace("{amount}", x.Amount is { } a ? PlanText.Money(h, a, p.Currency) : "", StringComparison.Ordinal).Replace("{percent}", x.Percent is { } pc ? Percent(h, pc) : "", StringComparison.Ordinal)
            .Replace("{name}", Name(h, names, x.To), StringComparison.Ordinal);
    }

    /// <summary>"Wenn das Gehalt kommt: 300,00 € auf Tagesgeld, der Rest auf Gemeinschaftskonto".</summary>
    public static string Sentence(in Html h, TransferPlan p, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, string> contracts)
    {
        var parts = new List<string>(p.Parts.Count);
        foreach (var x in p.Parts) parts.Add(Target(h, p, x, names));
        return When(h, p, contracts) + ": " + (parts.Count == 0 ? h.Plain("transfer.no_target") : string.Join(", ", parts));
    }
}

/// <summary>A planned transfer by the person's own words (PAGES.md): a card a plan, its targets with what the next run moves and what became of the last one, and the keys of the plan.</summary>
[Page("/transfers", FinanzenHost.Perm.Read)]
public sealed class TransferPlansPage(ReadTransferPlans read, PauseTransferPlan pause, DeleteTransferPlan delete, AnswerHint answer, UndoHint unanswer, TimeProvider time) : Page
{
    private const string Here = "/transfers";
    private TransferPlansView _view = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        static HintAction Back(string undo) => new(Here + "?undo=" + undo, "contracts.back", Post: true);
        static PageResult Said<T>(Result<T> done, string says, string? undo) => done.Ok ? PageResult.Redirect(Here, says, action: undo is null ? null : Back(undo)) : PageResult.Fail(done.Error!);
        if (c.Query("undo") is { } what)
        {
            var id = c.QueryGuid("id") ?? Guid.Empty;
            return what switch
            {
                "pause" => Said(await c.Run(pause, new TransferPlanSwitch(id, true)), "contracts.undone", null),
                "resume" => Said(await c.Run(pause, new TransferPlanSwitch(id, false)), "contracts.undone", null),
                "delete" => Said(await c.Run(delete, new TransferPlanSwitch(id, true)), "contracts.undone", null),
                "answer" => Said(await c.Run(unanswer, new HintDismiss(c.Query("k"))), "contracts.undone", null),
                _ => PageResult.Fail(Error.Invalid("invalid", "The request is not valid.")),
            };
        }
        var plan = Guid.TryParse(form.Get("id"), out var g) ? g : Guid.Empty;
        var key = form.Get("key");
        var undoAnswer = "answer&k=" + Uri.EscapeDataString(key);
        return form.Get("do") switch
        {
            "pause" => Said(await c.Run(pause, new TransferPlanSwitch(plan, false)), "transfer.paused", "pause&id=" + plan.ToString("D")),
            "resume" => Said(await c.Run(pause, new TransferPlanSwitch(plan, true)), "transfer.resumed", "resume&id=" + plan.ToString("D")),
            "delete" => Said(await c.Run(delete, new TransferPlanSwitch(plan, false)), "transfer.deleted", "delete&id=" + plan.ToString("D")),
            "done" => Said(await c.Run(answer, new HintAnswer(key, "done")), "transfer.marked_done", undoAnswer),
            "skip" => Said(await c.Run(answer, new HintAnswer(key, "ignored")), "transfer.skipped", undoAnswer),
            "refuse" => Said(await c.Run(answer, new HintAnswer(key, "ignored")), "transfer.refused", undoAnswer),
            "unmark" => Said(await c.Run(unanswer, new HintDismiss(key)), "contracts.undone", null),
            _ => PageResult.Fail(Error.Invalid("invalid", "The request is not valid.")),
        };
    }

    public override void Define(PageBody page)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.Title("transfer.title").Back("/forecast").Layout("stack");
        if (_view.Plans.Count == 0) page.Add(new EmptyState(Ic.Repeat, "transfer.empty.title", "transfer.empty.text", _write ? TransferWords.New : null, "transfer.plan") { Dialog = true });
        foreach (var p in _view.Plans) page.Add(new TransferPlanCard(_view, p, today, _write));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton(TransferWords.New, "transfer.plan", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>One plan as a set-in tray: the sentence, the next run with its amounts, the state of the last run and what is missing.</summary>
internal sealed class TransferPlanCard(TransferPlansView view, TransferPlan plan, DateOnly today, bool write) : IComponent
{
    private const string Here = "/transfers";

    public void Write(ref Html h)
    {
        h.Use("p/PlannedPage.css");
        var runs = view.Runs.Where(r => r.Plan.Id == plan.Id).ToList();
        var next = runs.FirstOrDefault(r => r.Day >= today && r.Parts.Any(p => p.State == TransferRunPart.Open));
        var last = runs.LastOrDefault(r => r.Day <= today && r != next);
        var missing = runs.Where(r => r.Day <= today.AddDays(-TransferOutlook.MissingAfter)).SelectMany(r => r.Parts.Where(p => p.State == TransferRunPart.Open && p.Amount != 0).Select(p => (Run: r, Part: p))).ToList();

        h.Open(Tag.Section); h.Class("pv-tray"u8);
        new BlockTitle(new Text(plan.Name)).Write(ref h);
        h.Open(Tag.P); h.Text(TransferWords.Sentence(h, plan, view.Names, view.Contracts)); h.Close(Tag.P);
        h.Open(Tag.P); h.Class("muted"u8); h.Text(TransferWords.Name(h, view.Names, plan.From) + " · ");
        if (!plan.Active) h.T("transfer.is_paused");
        else if (next is not null) h.T("transfer.next", "day", PlanText.Day(next.Day));
        else h.T(plan.Kind == TransferPlan.AfterIncome ? "transfer.no_salary" : "transfer.no_run");
        h.Close(Tag.P);
        if (plan.Keep > 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("transfer.keeps", "amount", PlanText.Money(h, plan.Keep, plan.Currency)); h.Close(Tag.P); }

        if (next is not null) PartRow.Tray(ref h, next.Parts.Select(p => Row(next, p, false)));
        if (last is not null)
        {
            h.Open(Tag.P); h.Class("muted"u8); h.T("transfer.last", "day", PlanText.Day(last.Day)); h.Close(Tag.P);
            PartRow.Tray(ref h, last.Parts.Where(p => p.Amount != 0 || p.State != TransferRunPart.Open).Select(p => Row(last, p, true)));
            if (write) foreach (var p in last.Parts) Undoing(ref h, last, p);
        }
        foreach (var (run, part) in missing)
        {
            new Notice("warn", new Say("transfer.missing", ("name", TransferWords.Name(h, view.Names, part.To)), ("day", PlanText.Day(run.Day)))).Write(ref h);
            if (!write) continue;
            var key = TransferOutlook.Key(plan.Id, run.Day, part.To);
            new HintAnswerKeys(new HintKey("transfer.is_done", Ic.Check, Here, [("do", "done"), ("key", key)]), new HintKey("transfer.not_this_time", Ic.X, Here, [("do", "skip"), ("key", key)])).Write(ref h);
        }

        if (write)
        {
            h.Use("c/DialogHost.js");
            h.Open(Tag.Div); h.Class("cluster"u8);
            new LinkButton(TransferWords.Edit(plan.Id), "common.edit", ButtonKind.Neutral) { IconName = Ic.Edit, Dialog = true }.Write(ref h);
            Key(ref h, plan.Active ? "pause" : "resume", plan.Active ? "transfer.pause" : "transfer.resume", plan.Active ? Ic.Clock : Ic.Repeat, ButtonKind.Neutral);
            Key(ref h, "delete", "common.delete", Ic.Trash, ButtonKind.QuietDanger);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    }

    private void Key(ref Html h, string what, string label, string icon, ButtonKind kind) =>
        new Form(Here, new HiddenField("do", what), new HiddenField("id", plan.Id.ToString("D")), new Button(label, kind) { IconName = icon }) { Layout = "" }.Write(ref h);

    /// <summary>The way back of what settled a part: the booked transfer is not it after all, or the answer is taken back.</summary>
    private void Undoing(ref Html h, TransferRun run, TransferRunPart p)
    {
        var (what, key, label) = p.State switch
        {
            TransferRunPart.Met => ("refuse", TransferOutlook.RefusedKey(plan.Id, run.Day, p.Booking!.Value), "transfer.not_it"),
            TransferRunPart.Done or TransferRunPart.Skipped => ("unmark", TransferOutlook.Key(plan.Id, run.Day, p.To), "transfer.ask_again"),
            _ => ("", "", ""),
        };
        if (what.Length == 0) return;
        new Form(Here, new HiddenField("do", what), new HiddenField("key", key), new Button(label, ButtonKind.Quiet) { IconName = Ic.Undo, Words = [("name", view.Names.GetValueOrDefault(p.To, ""))] }) { Layout = "" }.Write(ref h);
    }

    private PartRow Row(TransferRun run, TransferRunPart p, bool past)
    {
        var name = new Piece((ref Html w) => w.Text(TransferWords.Name(w, view.Names, p.To)));
        var sub = new Piece((ref Html w) =>
        {
            if (p.State == TransferRunPart.Met)
            {
                w.T("transfer.state.met", "day", PlanText.Day(p.MetOn!.Value));
                if (p.Amount is { } planned && p.Actual is { } actual && actual != planned)
                {
                    w.Text(" · ");
                    w.T(actual > planned ? "transfer.more" : "transfer.less", "amount", PlanText.Money(w, Math.Abs(actual - planned), run.Plan.Currency));
                }
            }
            else if (p.State == TransferRunPart.Done) w.T("transfer.state.done");
            else if (p.State == TransferRunPart.Skipped) w.T("transfer.state.skipped");
            else if (p.Reason is not null) w.T("transfer.no_balance");
            else if (past) w.T("transfer.state.open");
            else w.T("transfer.on", "day", PlanText.Day(run.Day));
        });
        var amount = p.Actual ?? p.Amount;
        return new PartRow(PartRow.Tile(p.State == TransferRunPart.Met ? Ic.Check : Ic.Repeat, 1), name, sub,
            new Piece((ref Html w) => w.Text(amount is { } a ? PlanText.Money(w, a, run.Plan.Currency) : "–"))) { Quiet = p.State == TransferRunPart.Skipped };
    }
}
