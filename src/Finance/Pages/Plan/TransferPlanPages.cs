using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>The words of a planned transfer: when it runs and what each target gets.</summary>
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

    /// <summary>"Verträge 1.632,68 € · zusätzlich 200,00 €" under what stays, only what is there; null when nothing is kept.</summary>
    public static IComponent? Held(decimal? contracts, decimal keep, string currency) => contracts is not > 0 && keep <= 0 ? null : new Piece((ref Html h) =>
    {
        if (contracts is > 0 and var sum) h.T("transfer.stays_contracts", "amount", PlanText.Money(h, sum, currency));
        if (contracts is > 0 && keep > 0) h.Text(" · ");
        if (keep > 0) h.T("transfer.stays_extra", "amount", PlanText.Money(h, keep, currency));
    });

    public static string Percent(in Html h, decimal value) => PlanText.Number(h.Texts.Language == "de", value, "0.##");

    /// <summary>"300,00 €", "10 %", "der Rest".</summary>
    public static string Rule(in Html h, TransferPlan p, TransferPart x) =>
        x.Kind == TransferPart.Fixed ? PlanText.Money(h, x.Amount ?? 0, p.Currency)
        : x.Kind == TransferPart.Share ? h.Plain("transfer.rule_percent").Replace("{percent}", Percent(h, x.Percent ?? 0), StringComparison.Ordinal)
        : h.Plain("transfer.rule_rest");
}

/// <summary>The planned transfers (PAGES.md): a card a plan, where its money goes row by row with what the next run moves and what became of the last one, and the keys of the plan behind its menu.</summary>
[Page("/transfers", FinanzenHost.Perm.Read)]
public sealed class TransferPlansPage(ReadTransferPlans read, PauseTransferPlan pause, DeleteTransferPlan delete, AnswerHint answer, UndoHint unanswer, Finance.Banks.BankPictures pictures, TimeProvider time) : Page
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
        if (_view.Plans.Count > 0)
        {
            // two columns at most, so that a name and its amount have room; the first half at the left keeps the order on a phone
            var cards = _view.Plans.Select(p => (IComponent)new TransferPlanCard(_view, p, today, _write, pictures)).ToList();
            var left = (cards.Count + 1) / 2;
            page.Add(new CardColumns(new CardColumn([.. cards.Take(left)]), new CardColumn([.. cards.Skip(left)])));
        }
        if (_write) page.Add(new ActionBar(null, null, new LinkButton(TransferWords.New, "transfer.plan", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>One plan as a card: its name, when it runs and its menu on top; under it the flow, from the account to each target and what stays.</summary>
internal sealed class TransferPlanCard(TransferPlansView view, TransferPlan plan, DateOnly today, bool write, Finance.Banks.BankPictures pictures) : IComponent
{
    private const string Here = "/transfers";

    public void Write(ref Html h)
    {
        var runs = view.Runs.Where(r => r.Plan.Id == plan.Id).ToList();
        // the same run the preview of the window shows
        var next = view.Next.GetValueOrDefault(plan.Id);
        var last = runs.LastOrDefault(r => r != next && (r.Day <= today || r.Parts.Any(p => p.State is TransferRunPart.Met or TransferRunPart.Pending)));
        var missing = runs.Where(r => r.Day <= today.AddDays(-TransferOutlook.MissingAfter)).SelectMany(r => r.Parts.Where(p => p.State == TransferRunPart.Open && p.Amount != 0).Select(p => (Run: r, Part: p))).ToList();

        List<IComponent> flow = [Row(Sign(plan.From), Name(plan.From), new T("transfer.from_row"), null)];
        foreach (var part in plan.Parts) flow.Add(Target(part, next, last, missing));
        var amounts = next?.Parts.Select(p => p.Amount).ToList();
        var contracts = next?.Contracts;
        var whole = next?.Whole;
        // after a salary what stays always says something; from a balance only where the plan keeps something
        var holds = next is { Salary: not null } || plan.Keep + (contracts ?? 0) > 0;
        decimal? stays = holds && whole is { } there && amounts!.All(a => a is not null) ? there - amounts!.Sum(a => a!.Value) : null;
        if (stays is >= 0)
            flow.Add(Row(PartRow.Tile(Ic.Repeat, 0), new T("transfer.stays_row"), TransferWords.Held(contracts, plan.Keep, plan.Currency), Money(stays)));
        // with contracts kept it is also short when they and what stays on top do not fit
        var missed = contracts is not null && whole is { } all ? TransferPlanMath.Short(all, plan.Keep, contracts, amounts!) : Math.Max(0, -(stays ?? 0));
        if (missed > 0)
            flow.Add(Row(PartRow.Tile(Ic.Repeat, 0), new T("transfer.short_row"), null, Money(missed)));

        var head = new ListRow(new Lead(plan.Active ? Ic.Repeat : Ic.Pause), new Text(plan.Name), new Piece((ref Html w) => When(ref w, next)), write ? [new RowEnd(Keys())] : []);
        new Card(null, new RowList([head]), PartRow.Rows(flow)).Write(ref h);
    }

    /// <summary>When it runs, and the next day in words.</summary>
    private void When(ref Html h, TransferRun? next)
    {
        h.Text(TransferWords.When(h, plan, view.Contracts));
        h.Text(" · ");
        if (plan.KeepContracts)
        {
            h.T("transfer.after_contracts");
            h.Text(" · ");
        }
        if (!plan.Active) h.T("transfer.is_paused");
        else if (next is null) h.T(plan.Kind == TransferPlan.AfterIncome ? "transfer.no_salary" : "transfer.no_run");
        else h.T(plan.Kind == TransferPlan.AfterIncome ? "transfer.expected" : "transfer.next", "day", ForecastText.Day(h, next.Day, next.Day.Year != today.Year));
    }

    private Menu Keys()
    {
        var id = ("id", plan.Id.ToString("D"));
        return new Menu("transfer.menu",
            MenuItem.Link("common.edit", TransferWords.Edit(plan.Id), Ic.Edit, dialog: true),
            MenuItem.Post(plan.Active ? "transfer.pause" : "transfer.resume", Here, plan.Active ? Ic.Pause : Ic.Repeat, false, ("do", plan.Active ? "pause" : "resume"), id),
            MenuItem.Post("common.delete", Here, Ic.Trash, true, ("do", "delete"), id))
        { RowName = plan.Name };
    }

    private IComponent Name(Guid account) => view.Accounts.TryGetValue(account, out var a) ? new Text(AccountMark.NameOf(a.Face)) : new T("transfer.gone");

    private IComponent Sign(Guid account) => view.Accounts.TryGetValue(account, out var a) ? new AccountMark(a.Face, pictures) : PartRow.Tile("bank", 0);

    private Piece Money(decimal? amount) => new((ref Html w) => w.Text(amount is { } a ? PlanText.Money(w, a, plan.Currency) : "–"));

    // a paused plan is quiet
    private ListRow Row(IComponent sign, IComponent name, IComponent? sub, IComponent? amount) =>
        new(sign, name, sub, amount is null ? [] : [new RowAmount(amount)]) { State = plan.Active ? RowState.None : RowState.Past };

    /// <summary>One target: who, by which rule, what the next run moves, and quietly what became of the last one.</summary>
    private IComponent Target(TransferPart part, TransferRun? next, TransferRun? last, List<(TransferRun Run, TransferRunPart Part)> missing)
    {
        static TransferRunPart? Of(TransferRun? run, TransferPart part) => run?.Parts.FirstOrDefault(p => p.Sort == part.Sort && p.To == part.To);
        var coming = Of(next, part);
        // what the next run already has counts before what became of the last one
        var (run, state) = coming is { State: not TransferRunPart.Open } ? (next, coming) : (last, Of(last, part));
        var late = missing.Where(m => m.Part.Sort == part.Sort && m.Part.To == part.To).ToList();
        var sub = new Piece((ref Html w) =>
        {
            w.Text(TransferWords.Rule(w, plan, part));
            if (state is not null && !(state.State == TransferRunPart.Open && (late.Count > 0 || state.Amount == 0))) State(ref w, run!, state);
            foreach (var (missed, _) in late)
            {
                w.Text(" · ");
                w.T("transfer.missing", "day", ForecastText.Day(w, missed.Day, missed.Day.Year != today.Year));
            }
        });
        var amount = coming is null ? Money(part.Amount) : Money(coming.Actual ?? coming.Amount);
        List<IComponent> extra = [];
        if (write)
            foreach (var (missed, open) in late)
            {
                var key = TransferOutlook.Key(plan.Id, missed.Day, open.To);
                extra.Add(new HintAnswerKeys(new HintKey("transfer.is_done", Ic.Check, Here, [("do", "done"), ("key", key)]), new HintKey("transfer.not_this_time", Ic.X, Here, [("do", "skip"), ("key", key)])));
            }
        var back = write && state is not null ? Undoing(run!, state) : null;
        return new ListRow(Sign(part.To), Name(part.To), sub, new RowAmount(amount))
        {
            State = plan.Active ? RowState.None : RowState.Past, Extra = extra.Count > 0 ? extra : null, Fold = back is null ? null : [back],
        };
    }

    private void State(ref Html w, TransferRun run, TransferRunPart p)
    {
        w.Text(" · ");
        if (p.State == TransferRunPart.Met)
        {
            w.T("transfer.state.recognised", "day", ForecastText.Day(w, p.MetOn!.Value, p.MetOn.Value.Year != today.Year));
            if (p.Amount is { } planned && p.Actual is { } actual && actual != planned)
            {
                w.Text(" · ");
                w.T(actual > planned ? "transfer.more" : "transfer.less", "amount", PlanText.Money(w, Math.Abs(actual - planned), run.Plan.Currency));
            }
        }
        else if (p.State == TransferRunPart.Pending) w.T("transfer.state.pending", "day", ForecastText.Day(w, p.MetOn!.Value, p.MetOn.Value.Year != today.Year));
        else if (p.State == TransferRunPart.Done) w.T("transfer.state.done");
        else if (p.State == TransferRunPart.Skipped) w.T("transfer.state.skipped");
        else if (p.Reason is not null) w.T("transfer.no_balance");
        else w.T("transfer.state.open");
    }

    /// <summary>The way back of what settled a part: the booked transfer is not it after all, or the answer is taken back. It folds open under the target.</summary>
    private Form? Undoing(TransferRun run, TransferRunPart p)
    {
        var (what, key, label) = p.State switch
        {
            TransferRunPart.Met => ("refuse", TransferOutlook.RefusedKey(plan.Id, run.Day, p.Booking!.Value), "transfer.not_it"),
            TransferRunPart.Done or TransferRunPart.Skipped => ("unmark", TransferOutlook.Key(plan.Id, run.Day, p.To), "transfer.ask_again"),
            _ => ("", "", ""),
        };
        return what.Length == 0 ? null : new Form(Here, new HiddenField("do", what), new HiddenField("key", key), new Button(label, ButtonKind.Quiet) { IconName = Ic.Undo, Words = [("name", view.Accounts.GetValueOrDefault(p.To)?.Name ?? "")] }) { Layout = "" };
    }
}
