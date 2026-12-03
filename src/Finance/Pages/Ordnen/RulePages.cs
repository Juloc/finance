using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Categories;
using Finance.Jobs;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>A rule in one sentence ("Wenn Empfänger „supermarkt“ enthält, Ausgaben, der Betrag ab 5 € ist → Lebensmittel"), written in the person's language from the words of the texts.</summary>
internal sealed class RuleSentence(RuleRecord rule, IReadOnlyDictionary<Guid, string> merchants, string? target) : IComponent
{
    private static string Amount(decimal? v) => (v ?? 0).ToString("0.##", CultureInfo.InvariantCulture);

    public void Write(ref Html h)
    {
        var words = new System.Text.StringBuilder();
        switch (rule.MatchField)
        {
            case "merchant": words.Append(h.Plain("rule.if_merchant").Replace("{name}", merchants.GetValueOrDefault(rule.MerchantId ?? Guid.Empty, "?"))); break;
            case "iban": words.Append(h.Plain("rule.if_iban").Replace("{last4}", rule.IbanLast4 ?? "")); break;
            case "any" when rule.Pattern.Length == 0: words.Append(h.Plain("rule.if_any")); break;
            default: words.Append(h.Plain("rule.if").Replace("{field}", h.Plain("rule.field." + rule.MatchField)).Replace("{text}", rule.Pattern).Replace("{mode}", h.Plain("rule.mode." + rule.MatchMode))); break;
        }
        if (rule.Direction != "any") words.Append(", ").Append(h.Plain("rule.dir." + rule.Direction));
        if (rule.MinAmount is not null && rule.MaxAmount is not null) words.Append(' ').Append(h.Plain("rule.and")).Append(' ').Append(h.Plain("rule.between").Replace("{from}", Amount(rule.MinAmount)).Replace("{to}", Amount(rule.MaxAmount)));
        else if (rule.MinAmount is not null) words.Append(' ').Append(h.Plain("rule.and")).Append(' ').Append(h.Plain("rule.from").Replace("{amount}", Amount(rule.MinAmount)));
        else if (rule.MaxAmount is not null) words.Append(' ').Append(h.Plain("rule.and")).Append(' ').Append(h.Plain("rule.to").Replace("{amount}", Amount(rule.MaxAmount)));
        if (rule.Mcc is not null) words.Append(' ').Append(h.Plain("rule.and")).Append(' ').Append(h.Plain("rule.mcc").Replace("{code}", rule.Mcc));
        words.Append(" → ").Append(target ?? h.Plain("rule.target.transfer"));
        if (!rule.Stop) words.Append(" · ").Append(h.Plain("rule.then_more"));
        h.Text(words.ToString());
    }
}

/// <summary>Regeln (PAGES.md): the person's own in the order they apply, what "Immer so zuordnen" taught, and what confirmed transfers taught. A row is one sentence; its menu holds what changes it. Two calls.</summary>
[Page("/rules", FinanzenHost.Perm.Read)]
public sealed class RulesPage(ReadRules read, ReadBookingChoices choices, SetRuleEnabled enable, MoveRule move) : Page
{
    private RulesRead _rules = new([], [], new Dictionary<Guid, string>());
    private BookingChoices _choices = new([], [], [], []);
    private bool _write, _showOff;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _showOff = c.QueryFlag("off") == true;
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rules = r.Value;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Redirect("/rules");
        switch (form.Get("do"))
        {
            case "toggle":
            {
                var done = await c.Run(enable, new RuleEnabled(id, form.Get("on") == "1"));
                return done.Ok ? PageResult.Redirect(_showOff ? "/rules?off=1" : "/rules") : PageResult.Fail(done.Error!);
            }
            case "move":
            {
                var done = await c.Run(move, new RuleMove(id, form.Get("direction")));
                return done.Ok ? PageResult.Redirect("/rules") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Redirect("/rules");
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("rules.title").Back("/settings").Layout("narrow stack");
        var names = _choices.Categories.ToDictionary(x => x.Id, x => x.Name);
        var own = _rules.Rules.Where(r => r.Origin == CategoryRule.Own).ToList();
        var learned = _rules.Rules.Where(r => r.Origin != CategoryRule.Own).ToList();
        page.Add(new Chips("rules.more", new Chip(_showOff ? "/rules" : "/rules?off=1", _showOff ? "rules.hide_off" : "rules.show_off", _showOff)));
        if (_rules.Rules.Count == 0 && _rules.Memory.Count == 0)
            page.Add(new EmptyState(Ic.List, "rules.empty.title", "rules.empty.text", _write ? "/rules/new" : null, "rule.new"));
        var shownOwn = own.Where(r => _showOff || r.IsEnabled).ToList();
        if (shownOwn.Count > 0) page.Add(new OrderCard(shownOwn.Count, false, new OrderRows([.. shownOwn.Select((r, i) => Row(r, names, i == 0, i == shownOwn.Count - 1, true))])) { TitleKey = "rules.mine" });
        if (learned.Count > 0) page.Add(new OrderCard(learned.Count, true, new OrderRows([.. learned.Select(r => Row(r, names, true, true, false))])) { TitleKey = "rules.learned" });
        if (_rules.Memory.Count > 0)
        {
            var accounts = _choices.Accounts.ToDictionary(x => x.Id, x => x.Name);
            page.Add(new OrderCard(_rules.Memory.Count, true, new OrderRows([.. _rules.Memory.Select(m => new OrderRow(null, $"{accounts.GetValueOrDefault(m.AccountId, "?")} · „{m.CounterpartyNorm}“ · {(m.Direction == "in" ? "+" : "−")}", null, Sym.Arrows, 0, null,
                new Say("rules.memory_to", ("target", m.TargetAccountId is { } t ? accounts.GetValueOrDefault(t, "?") : "")), _write ? [MenuItem.Link("common.delete", $"/rules/memory/{m.Id}/delete", Ic.Trash, danger: true)] : null))])) { TitleKey = "rules.memory" });
        }
        if (_write)
            page.Add(new ActionBar(null, null, new LinkButton("/rules/new", "rule.new", ButtonKind.Primary) { IconName = Ic.Plus }, new LinkButton("/rules/reapply", "rules.reapply", ButtonKind.Quiet) { IconName = Ic.Refresh }));
    }

    private OrderRow Row(RuleRecord r, Dictionary<Guid, string> names, bool first, bool last, bool editable)
    {
        var target = r.MarkTransfer ? null : r.CategoryId is { } c && names.TryGetValue(c, out var n) ? n : "?";
        List<MenuItem> menu = [];
        if (_write)
        {
            if (editable) menu.Add(MenuItem.Link("common.edit", "/rules/" + r.Id, Ic.Edit));
            if (editable) menu.Add(MenuItem.Post(r.IsEnabled ? "rule.turn_off" : "rule.turn_on", "/rules", Ic.Eye, false, ("do", "toggle"), ("id", r.Id.ToString()), ("on", r.IsEnabled ? "0" : "1")));
            if (editable && !first) menu.Add(MenuItem.Post("category.up", "/rules", Sym.Up, false, ("do", "move"), ("id", r.Id.ToString()), ("direction", "up")));
            if (editable && !last) menu.Add(MenuItem.Post("category.down", "/rules", Ic.Down, false, ("do", "move"), ("id", r.Id.ToString()), ("direction", "down")));
            if (editable) menu.Add(MenuItem.Separator());
            menu.Add(MenuItem.Link("common.delete", $"/rules/{r.Id}/delete", Ic.Trash, danger: true));
        }
        return new(_write && editable ? "/rules/" + r.Id : null, "", null, r.MarkTransfer ? Sym.Arrows : _choices.Categories.FirstOrDefault(x => x.Id == r.CategoryId)?.Icon ?? Sym.Tag, _choices.Categories.FirstOrDefault(x => x.Id == r.CategoryId)?.Color ?? 0, null,
            null, [.. menu], !r.IsEnabled) { TitleBody = new RuleSentence(r, _rules.Merchants, target) };
    }
}

internal static class RuleForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, RuleRecord? r, BookingChoices choices, IReadOnlyDictionary<Guid, string> merchantNames, string? deleteHref)
    {
        const string id = "dialog-form";
        var fields = CategoryRule.Fields.Select(f => new Choice(f, "rule.field." + f)).ToArray();
        var modes = CategoryRule.Modes.Select(m => new Choice(m, "rule.mode." + m)).ToArray();
        var directions = CategoryRule.Directions.Select(d => new Choice(d, "rule.dir." + d)).ToArray();
        var categories = new List<Choice> { new("", "rule.no_category") };
        categories.AddRange(choices.Categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && choices.Categories.FirstOrDefault(y => y.Id == p) is { } parent ? parent.Name + " › " : "") + x.Name)));
        var merchants = new List<Choice> { new("", "common.none") };
        merchants.AddRange(merchantNames.Select(m => new Choice(m.Key.ToString(), "", Text: m.Value)).OrderBy(c => c.Text, StringComparer.OrdinalIgnoreCase));
        return new DialogCard(titleKey, "/rules",
            [new Form(action,
                new FormSelect("matchField", "rule.applies_to", state, fields, r?.MatchField ?? "counterparty"),
                new FormSelect("matchMode", "rule.mode", state, modes, r?.MatchMode ?? "contains"),
                new FormControl("pattern", "rule.text", state, maxLength: 200, start: r?.Pattern ?? "").Hint("rule.text_hint"),
                new FormSelect("merchantId", "rule.pick_merchant", state, [.. merchants], r?.MerchantId?.ToString() ?? "") { Search = true },
                new FormControl("iban", "rule.field.iban", state, maxLength: 40, start: "").Hint("rule.iban_hint").Hints("off").Raw("characters"),
                .. r?.IbanLast4 is { } last ? new IComponent[] { new Notice("", new Say("rule.iban_kept", ("last4", last))) } : [],
                new FormSelect("direction", "rule.direction", state, directions, r?.Direction ?? "any"),
                new FormControl("minAmount", "rule.min_amount", state, maxLength: 30, start: r?.MinAmount?.ToString(CultureInfo.InvariantCulture) ?? "").Hints("off", "decimal"),
                new FormControl("maxAmount", "rule.max_amount", state, maxLength: 30, start: r?.MaxAmount?.ToString(CultureInfo.InvariantCulture) ?? "").Hints("off", "decimal"),
                new FormControl("mcc", "rule.field.mcc", state, maxLength: 10, start: r?.Mcc ?? ""),
                new FormSelect("categoryId", "rule.target", state, [.. categories], r?.CategoryId?.ToString() ?? "") { Search = true },
                new FormSwitch("markTransfer", "rule.mark_transfer", state, r?.MarkTransfer ?? false),
                new FormSwitch("more", "rule.more_rules", state, !(r?.Stop ?? true)),
                new FormSwitch("isEnabled", "rule.enabled", state, r?.IsEnabled ?? true)) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/rules", "common.cancel", ButtonKind.Quiet), new Button("rule.preview", ButtonKind.Quiet) { FormId = id, FormAction = "/rules/preview" }, new Button("common.save", ButtonKind.Primary) { FormId = id }], 'l');
    }

    public static RuleInput Read(FormData f) => new(f.Get("isEnabled") == "on", f.Get("matchField"), f.Get("matchMode"), f.Get("pattern"), Guid.TryParse(f.Get("merchantId"), out var m) ? m : null, f.Get("iban") is { Length: > 0 } iban ? iban : null,
        f.Get("direction"), Decimal(f.Get("minAmount")), Decimal(f.Get("maxAmount")), f.Get("mcc"), Guid.TryParse(f.Get("categoryId"), out var c) ? c : null, f.Get("markTransfer") == "on", f.Get("more") != "on");

    private static decimal? Decimal(string text) => ImportNumber.TryParse(text.Trim(), ImportNumber.ThreeDigitTail.Decimal);
}

[Page("/rules/new", FinanzenHost.Perm.Write)]
public sealed class RuleNewPage(ReadBookingChoices choices, ReadRules read, CreateRule create) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private IReadOnlyDictionary<Guid, string> _merchants = new Dictionary<Guid, string>();

    public override async ValueTask Load(PageContext c)
    {
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
        var r = await c.Run(read, default);
        if (r.Ok) _merchants = r.Value.Merchants;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, RuleForm.Read(form));
        return made.Ok ? PageResult.Redirect("/rules", "rule.saved") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("rule.new").AddDialog(RuleForm.Dialog("rule.new", "/rules/new", Form, null, _choices, _merchants, null));
}

[Page("/rules/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class RuleEditPage(ReadRules read, ReadBookingChoices choices, UpdateRule update) : Page
{
    private RulesRead _rules = null!;
    private RuleRecord _rule = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rules = r.Value;
        if (_rules.Rules.FirstOrDefault(x => x.Id == c.RouteGuid("id") && x.Origin == CategoryRule.Own) is not { } found) { c.Fail(Error.NotFound()); return; }
        _rule = found;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(update, new RuleUpdate(c.RouteGuid("id") ?? Guid.Empty, RuleForm.Read(form)));
        return done.Ok ? PageResult.Redirect("/rules", "rule.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("rule.edit").AddDialog(RuleForm.Dialog("rule.edit", "/rules/" + _rule.Id, Form, _rule, _choices, _rules.Merchants, $"/rules/{_rule.Id}/delete"));
}

/// <summary>"Passt auf n von m": the rule as the form describes it is counted over the person's bookings, with three examples; nothing is saved.</summary>
[Page("/rules/preview", FinanzenHost.Perm.Write, PostOnly = true)]
public sealed class RulePreviewPage(PreviewRule preview) : Page
{
    private RulePreview? _result;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var input = RuleForm.Read(form);
        // a rule on an IBAN that is already kept cannot be counted before it is saved: only the typed one can
        var done = await c.Run(preview, input);
        if (!done.Ok) return done.Error!.Code is "rules.busy" or "rules.too_slow" ? PageResult.Redirect("/rules/new", "err." + done.Error.Code) : PageResult.From(done.Error);
        _result = done.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var r = _result!;
        List<IComponent> body = [new Notice("ok", new Say("rule.preview.count", ("n", r.Matches.ToString(CultureInfo.InvariantCulture)), ("total", r.Total.ToString(CultureInfo.InvariantCulture))))];
        if (r.Examples.Count > 0) body.Add(new OrderRows([.. r.Examples.Select(e => new OrderRow(null, e.Counterparty.Length > 0 ? e.Counterparty : "–", e.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), Sym.Tag, 0, null,
            new MoneyAmount(e.Amount, e.Currency)))]));
        page.Title("rule.preview").AddDialog(new DialogCard("rule.preview", "/rules", [.. body], [], [new LinkButton("/rules", "common.close", ButtonKind.Quiet)]));
    }
}

/// <summary>An amount as the services give it (text), drawn as money.</summary>
internal sealed class MoneyAmount(string amount, string currency) : IComponent
{
    public void Write(ref Html h) => MoneyText.Write(ref h, ImportNumber.TryParse(amount, ImportNumber.ThreeDigitTail.Decimal) ?? 0m, currency);
}

[Page("/rules/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class RuleDeletePage(DeleteRule delete) : Page
{
    private Guid _id;

    public override ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/rules", "rule.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("rule.delete_title").AddDialog(new Confirm("rule.delete_title", "rule.delete_text", null, null, "common.delete", $"/rules/{_id}/delete", "/rules"));
}

/// <summary>Forgetting what a confirmed transfer taught asks first: the next booking of that counterparty is looked at afresh.</summary>
[Page("/rules/memory/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class TransferMemoryDeletePage(DeleteTransferMemory delete) : Page
{
    private Guid _id;

    public override ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/rules", "rule.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("rules.memory_forget").AddDialog(new Confirm("rules.memory_forget", "rules.memory_forget_text", null, null, "common.delete", $"/rules/memory/{_id}/delete", "/rules"));
}

/// <summary>"Erneut anwenden": the check first (what would change, what stays because the person set it), then "Übernehmen". Both run beside the request and the page they lead to shows how far they are.</summary>
[Page("/rules/reapply", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ReapplyPage(StartReapply start) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(start, new ReapplyInput(form.Get("do") != "apply"));
        return started.Ok ? PageResult.Redirect("/rules/reapply/" + started.Value) : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("reapply.title").AddDialog(new DialogCard("reapply.title", "/rules", [new T("reapply.protected")], [],
            [new LinkButton("/rules", "common.cancel", ButtonKind.Quiet), new PostButton("/rules/reapply", "reapply.check") { Fields = [("do", "check")], Mini = false, Kind = ButtonKind.Primary }]));
}

/// <summary>What a run shows: the progress while it works, then what it found (or did) and, after a check, the button that applies it.</summary>
internal sealed class ReapplyBody(Guid job, ReapplyView view) : IComponent
{
    public void Write(ref Html h)
    {
        if (view.State == "running")
        {
            h.Open(Tag.P); h.T(view.DryRun ? "reapply.checking" : "reapply.applying"); h.Close(Tag.P);
            if (view.Total > 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("reapply.step", [("done", (int)view.Done), ("total", (int)view.Total)]); h.Close(Tag.P); }
            return;
        }
        if (view.Error is { } error) { new Notice("danger", new T("err." + error.Code)).Write(ref h); return; }
        var o = view.Outcome!;
        if (o.Applied) { new Notice("ok", new Say("reapply.done", ("n", o.Changes.ToString(CultureInfo.InvariantCulture)))).Write(ref h); return; }
        if (o.Changes == 0) { new Notice("", new T("reapply.nothing")).Write(ref h); return; }
        new Notice("", new Say("reapply.summary", ("changes", o.Changes.ToString(CultureInfo.InvariantCulture)), ("protected", o.Protected.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
        if (o.Examples.Count > 0)
            new OrderRows([.. o.Examples.Select(e => new OrderRow(null, e.Counterparty.Length > 0 ? e.Counterparty : "–", e.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), Sym.Tag, 0, null, new MoneyAmount(e.Amount, e.Currency)))]).Write(ref h);
        PostButton.Write(ref h, "/rules/reapply", "reapply.apply", ButtonKind.Primary, null, false, [("do", "apply")]);
    }
}

/// <summary>The progress of a run, as a page of its own address (a link works without script) and as the region the live stream asks again.</summary>
[Page("/rules/reapply/{job:guid}", FinanzenHost.Perm.Write)]
public sealed class ReapplyRunPage(ReadReapply read) : Page
{
    private Guid _job;
    private ReapplyView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        _job = c.RouteGuid("job") ?? Guid.Empty;
        var r = await c.Run(read, new ById(_job));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page) =>
        page.Title("reapply.title").AddDialog(new DialogCard("reapply.title", "/rules", [new LiveRegion(ReapplyRuns.Region, $"/rules/reapply/{_job}/state", "/api/live/jobs", new ReapplyBody(_job, _view))], [],
            [new LinkButton("/rules", "common.close", ButtonKind.Quiet)]));
}

[Part("/rules/reapply/{job:guid}/state", FinanzenHost.Perm.Write)]
public sealed class ReapplyRunPart(ReadReapply read) : Part
{
    private Guid _job;
    private ReapplyView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        _job = c.RouteGuid("job") ?? Guid.Empty;
        var r = await c.Run(read, new ById(_job));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override IComponent Define() => new ReapplyBody(_job, _view);
}
