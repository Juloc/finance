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
            default: words.Append(h.Plain("rule.if").Replace("{field}", h.Plain("rule.field." + (rule.MatchField == "counterparty_norm" ? "counterparty" : rule.MatchField))).Replace("{text}", rule.Pattern).Replace("{mode}", h.Plain("rule.mode." + rule.MatchMode))); break;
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
public sealed class RulesPage(ReadRules read, ReadBookingChoices choices, SetRuleEnabled enable, MoveRule move, Finance.Banks.BankPictures pictures) : Page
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
                // Post runs without Load: the flag is read from the address here, not from a field Load set (POST-2)
                return done.Ok ? PageResult.Redirect(c.QueryFlag("off") == true ? "/rules?off=1" : "/rules") : PageResult.Fail(done.Error!);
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
        page.Title("rules.title").Layout("stack");
        page.Add(new OrderCapsule("rules"));
        var names = _choices.Categories.ToDictionary(x => x.Id, x => x.Name);
        var own = _rules.Rules.Where(r => r.Origin == CategoryRule.Own).ToList();
        var learned = _rules.Rules.Where(r => r.Origin != CategoryRule.Own).ToList();
        page.Add(new Chips("rules.more", new Chip(_showOff ? "/rules" : "/rules?off=1", _showOff ? "rules.hide_off" : "rules.show_off", _showOff)));
        if (_rules.Rules.Count == 0 && _rules.Memory.Count == 0)
            page.Add(new EmptyState(Ic.List, "rules.empty.title", "rules.empty.text", _write ? "/rules/new" : null, "rule.new"));
        var shownOwn = own.Where(r => _showOff || r.IsEnabled).ToList();
        if (shownOwn.Count > 0) page.Add(new OrderCard(shownOwn.Count, false, new OrderRows([.. shownOwn.Select(r => Row(r, names, true))])) { TitleKey = "rules.mine" });
        if (learned.Count > 0) page.Add(new OrderCard(learned.Count, true, new OrderRows([.. learned.Select(r => Row(r, names, false))]) { Wide = true }) { TitleKey = "rules.learned" });
        if (_rules.Memory.Count > 0)
        {
            var accounts = _choices.Accounts.ToDictionary(x => x.Id, x => x.Name);
            var listed = _choices.Accounts.ToDictionary(x => x.Id);
            page.Add(new OrderCard(_rules.Memory.Count, true, new OrderRows([.. _rules.Memory.Select(m => new OrderRow(null, $"{accounts.GetValueOrDefault(m.AccountId, "?")} · „{m.CounterpartyNorm}“ · {(m.Direction == "in" ? "+" : "−")}", null, Sym.Arrows, 0, null,
                new Say("rules.memory_to", ("target", m.TargetAccountId is { } t ? accounts.GetValueOrDefault(t, "?") : ""))) {
                    Href = _write ? $"/rules/memory/{m.Id}/delete" : null,
                    TitleBody = listed.GetValueOrDefault(m.AccountId) is { } own ? new Piece((ref Html h) => { AccountMark.Of(own, pictures).Write(ref h); h.Text($" · „{m.CounterpartyNorm}“ · {(m.Direction == "in" ? "+" : "−")}"); }) : null,
                })]) { Wide = true }) { TitleKey = "rules.memory" });
        }
        if (_write)
            page.Add(new ActionBar(null, null, new LinkButton("/rules/new", "rule.new", ButtonKind.Primary) { IconName = Ic.Plus }, new LinkButton("/rules/reapply", "rules.reapply", ButtonKind.Quiet) { IconName = Ic.Refresh }));
    }

    private OrderRow Row(RuleRecord r, Dictionary<Guid, string> names, bool editable)
    {
        var target = r.MarkTransfer ? null : r.CategoryId is { } c && names.TryGetValue(c, out var n) ? n : "?";
        return new(!_write ? null : editable ? "/rules/" + r.Id : $"/rules/{r.Id}/delete", "", null, r.MarkTransfer ? Sym.Arrows : _choices.Categories.FirstOrDefault(x => x.Id == r.CategoryId)?.Icon ?? Sym.Tag, _choices.Categories.FirstOrDefault(x => x.Id == r.CategoryId)?.Color ?? 0, null,
            null, !r.IsEnabled) { TitleBody = new RuleSentence(r, _rules.Merchants, target) };
    }
}

internal static class RuleForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, RuleRecord? r, BookingChoices choices, IReadOnlyDictionary<Guid, string> merchantNames, string? deleteHref, params IComponent[] more)
    {
        const string id = "dialog-form";
        var fields = CategoryRule.Fields.Where(f => f != "counterparty_norm").Select(f => new Choice(f, "rule.field." + f)).ToArray();
        var modes = CategoryRule.Modes.Select(m => new Choice(m, "rule.mode." + m)).ToArray();
        var directions = CategoryRule.Directions.Select(d => new Choice(d, "rule.dir." + d)).ToArray();
        var merchants = new List<Choice> { new("", "common.none") };
        merchants.AddRange(merchantNames.Select(m => new Choice(m.Key.ToString(), "", Text: m.Value)).OrderBy(c => c.Text, StringComparer.OrdinalIgnoreCase));
        // what is asked follows what the rule looks at: words, a merchant or an account number (the conditions are registered before the choice that marks them is written)
        var words = new ShownWhen(state, "matchField", ["any", "counterparty", "purpose", "mcc"], new FormGrid(
            new FormSelect("matchMode", "rule.mode", state, modes, r?.MatchMode ?? "contains") { Dropdown = true },
            new FormControl("pattern", "rule.text", state, maxLength: 200, start: r?.Pattern ?? "").Hint("rule.text_hint")));
        var merchant = new ShownWhen(state, "matchField", ["merchant"], new FormSelect("merchantId", "rule.pick_merchant", state, [.. merchants], r?.MerchantId?.ToString() ?? "") { Search = true });
        var iban = new FormControl("iban", "rule.field.iban", state, maxLength: 40, start: "").Hints("off").Raw("characters");
        var account = new ShownWhen(state, "matchField", ["iban"], r?.IbanLast4 is { } last ? iban.Hint("rule.iban_kept", ("last4", last)) : iban.Hint("rule.iban_hint"));
        var field = new FormSelect("matchField", "rule.applies_to", state, fields, r?.MatchField is { } at && at != "counterparty_norm" ? at : "counterparty") { Dropdown = true };
        var narrowed = r is { Direction: not "any" } or { MinAmount: not null } or { MaxAmount: not null } or { Mcc.Length: > 0 } || new[] { "minAmount", "maxAmount", "mcc" }.Any(n => state.Value(n, "").Length > 0) || state.Value("direction", "any") != "any";
        return new DialogCard(titleKey, "/rules",
            [new El(Tag.Div, new Form(action, new FormGrid(
                field, Picks.Category("categoryId", "rule.target", state, choices.Categories, r?.CategoryId, "rule.no_category", choices.Recent),
                new FormWide(new El(Tag.Div, words, merchant, account)),
                new FoldCard("rule.only_when", new FormGrid(
                    new AmountField("minAmount", "rule.min_amount", state, "", r?.MinAmount?.ToString(CultureInfo.InvariantCulture) ?? ""),
                    new AmountField("maxAmount", "rule.max_amount", state, "", r?.MaxAmount?.ToString(CultureInfo.InvariantCulture) ?? ""),
                    new FormSelect("direction", "rule.direction", state, directions, r?.Direction ?? "any") { Dropdown = true },
                    new FormControl("mcc", "rule.field.mcc", state, maxLength: 10, start: r?.Mcc ?? ""))) { Open = narrowed },
                new FormSwitch("markTransfer", "rule.mark_transfer", state, r?.MarkTransfer ?? false),
                new FormSwitch("more", "rule.more_rules", state, !(r?.Stop ?? true)),
                new FormSwitch("isEnabled", "rule.enabled", state, r?.IsEnabled ?? true))) { Id = id }, new KeyRow([new Button("rule.preview", ButtonKind.Tonal) { IconName = Ic.Eye, FormId = id, FormAction = "/rules/preview" }, .. more])).Class("stack")],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/rules", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l');
    }

    /// <summary>The form as the service takes it. A field that is not shown for what the rule looks at is posted all the same and does not count (a merchant that was chosen before the choice was changed).</summary>
    public static RuleInput Read(FormData f) => new(f.Get("isEnabled") == "on", f.Get("matchField"), f.Get("matchMode"), f.Get("pattern"), f.Get("matchField") == "merchant" && Guid.TryParse(f.Get("merchantId"), out var m) ? m : null, f.Get("matchField") == "iban" && f.Get("iban") is { Length: > 0 } iban ? iban : null,
        f.Get("direction"), Decimal(f.Get("minAmount")), Decimal(f.Get("maxAmount")), f.Get("mcc"), Guid.TryParse(f.Get("categoryId"), out var c) ? c : null, f.Get("markTransfer") == "on", f.Get("more") != "on");

    /// <summary>The bounds of a rule are amounts of money: "1.000" is a thousand (ORDNEN-5), "0,125" an eighth (AI-7).</summary>
    private static decimal? Decimal(string? text) => ImportNumber.TryParse(text?.Trim(), ImportNumber.ThreeDigitTail.Grouping, out var amount) ? amount : null;

    /// <summary>The bounds that were typed and are no number: the form comes back with those fields marked, and nothing is saved, counted or previewed with a bound left out (an empty field is no bound, a wrong one is an error).</summary>
    public static Error? Bad(FormData f)
    {
        var v = new Validator();
        foreach (var name in new[] { "minAmount", "maxAmount" })
            if (!string.IsNullOrWhiteSpace(f.Get(name)) && Decimal(f.Get(name)) is null) v.Fail(name, Validator.NotValid);
        return v.Error;
    }
}

[Page("/rules/new", FinanzenHost.Perm.Write)]
[Budget(Kb = 135)]    // one category picker is about 96 kB (every category with its own keys, base PickList)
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
        if (RuleForm.Bad(form) is { } bad) return PageResult.From(bad);
        var made = await c.Run(create, RuleForm.Read(form));
        return made.Ok ? PageResult.Redirect("/rules", "rule.saved") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("rule.new").AddDialog(RuleForm.Dialog("rule.new", "/rules/new", Form, null, _choices, _merchants, null));
}

[Page("/rules/{id:guid}", FinanzenHost.Perm.Write)]
[Budget(Kb = 135)]    // one category picker is about 96 kB (every category with its own keys, base PickList)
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
        if (RuleForm.Bad(form) is { } bad) return PageResult.From(bad);
        var done = await c.Run(update, new RuleUpdate(c.RouteGuid("id") ?? Guid.Empty, RuleForm.Read(form)));
        return done.Ok ? PageResult.Redirect("/rules", "rule.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("rule.edit").AddDialog(RuleForm.Dialog("rule.edit", "/rules/" + _rule.Id, Form, _rule, _choices, _rules.Merchants, $"/rules/{_rule.Id}/delete",
            new PostButton("/rules", "category.up") { IconName = Sym.Up, Fields = [("do", "move"), ("id", _rule.Id.ToString()), ("direction", "up")] },
            new PostButton("/rules", "category.down") { IconName = Ic.Down, Fields = [("do", "move"), ("id", _rule.Id.ToString()), ("direction", "down")] }));
}

/// <summary>"Passt auf n von m": the rule as the form describes it is counted over the person's bookings, with three examples; nothing is saved.</summary>
[Page("/rules/preview", FinanzenHost.Perm.Write, PostOnly = true)]
public sealed class RulePreviewPage(PreviewRule preview) : Page
{
    private RulePreview? _result;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // this page has no form of its own to show again (Post runs without Load, and a re-render has no result to draw): a wrong field sends the person to the rule form with the plain notice (ORDNEN-3)
        if (RuleForm.Bad(form) is not null) return PageResult.Redirect("/rules/new", "err.invalid");
        var input = RuleForm.Read(form);
        // a rule on an IBAN that is already kept cannot be counted before it is saved: only the typed one can
        var done = await c.Run(preview, input);
        if (!done.Ok)
            return done.Error!.Code is "rules.busy" or "rules.too_slow" ? PageResult.Redirect("/rules/new", "err." + done.Error.Code)
                : done.Error.Fields is { Count: > 0 } ? PageResult.Redirect("/rules/new", "err.invalid") : PageResult.Fail(done.Error);
        _result = done.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var r = _result!;
        List<IComponent> body = [new Notice("ok", new Say("rule.preview.count", ("n", r.Matches.ToString(CultureInfo.InvariantCulture)), ("total", r.Total.ToString(CultureInfo.InvariantCulture))))];
        if (r.Examples.Count > 0) body.Add(new OrderRows([.. r.Examples.Select(e => new OrderRow(null, e.Counterparty.Length > 0 ? e.Counterparty : "–", e.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), Sym.Tag, 0, null,
            new MoneyAmount(e.Amount, e.Currency)))]));
        page.Title("rule.preview").AddDialog(new DialogCard("rule.preview", "/rules", [.. body], [], [new LinkButton("/rules", "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>An amount as the services give it (text), drawn as money.</summary>
internal sealed class MoneyAmount(string amount, string currency) : IComponent
{
    public void Write(ref Html h) => MoneyText.Write(ref h, ImportNumber.TryParse(amount, ImportNumber.ThreeDigitTail.Decimal, out var number) ? number : 0m, currency);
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
        page.Title("rule.delete_title").AddDialog(new Confirm("rule.delete_title", "rule.delete_text", null, null, "common.delete", $"/rules/{_id}/delete", "/rules") { IconName = Ic.Trash });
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
        page.Title("rules.memory_forget").AddDialog(new Confirm("rules.memory_forget", "rules.memory_forget_text", null, null, "common.delete", $"/rules/memory/{_id}/delete", "/rules") { IconName = Ic.Trash });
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
            [new LinkButton("/rules", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new PostButton("/rules/reapply", "reapply.check") { IconName = Ic.Check, Fields = [("do", "check")], Mini = false, Kind = ButtonKind.Primary }]));
}

/// <summary>What an ended run shows: what it found (or did) and, after a check, the button that applies it.</summary>
internal sealed class ReapplyBody(ReapplyOutcome o) : IComponent
{
    public void Write(ref Html h)
    {
        if (o.Applied) { new Notice("ok", new Say("reapply.done", ("n", o.Changes.ToString(CultureInfo.InvariantCulture)))).Write(ref h); return; }
        if (o.Changes == 0 && o.Protected == 0) { new Notice("", new T("reapply.nothing")).Write(ref h); return; }
        new Notice("", new Say("reapply.summary", ("changes", o.Changes.ToString(CultureInfo.InvariantCulture)), ("protected", o.Protected.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
        if (o.Examples.Count > 0)
            new OrderRows([.. o.Examples.Select(e => new OrderRow(null, e.Counterparty.Length > 0 ? e.Counterparty : "–", e.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), Sym.Tag, 0, null, new MoneyAmount(e.Amount, e.Currency)))]).Write(ref h);
        if (o.Changes > 0) PostButton.Write(ref h, "/rules/reapply", "reapply.apply", ButtonKind.Primary, null, false, [("do", "apply")]);
    }
}

/// <summary>A run, as a page of its own address: the job panel (progress, failure, "gone") while it works, what it found when it ended.</summary>
[Page("/rules/reapply/{job:guid}", FinanzenHost.Perm.Write)]
public sealed class ReapplyRunPage(ReadJob read) : Page
{
    private Guid _job;
    private JobView? _view;

    public override async ValueTask Load(PageContext c)
    {
        _job = c.RouteGuid("job") ?? Guid.Empty;
        var r = await c.Run(read, new ById(_job));
        _view = r.Ok ? r.Value : null;
    }

    public override void Define(PageBody page)
    {
        var here = "/rules/reapply/" + _job;
        IComponent body = _view is { State: "done", Result: ReapplyOutcome outcome } ? new ReapplyBody(outcome) : JobAddress.Region(_job, _view, here, "/rules/reapply");
        page.Title("reapply.title").AddDialog(new DialogCard("reapply.title", "/rules", [body], [], [new LinkButton("/rules", "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}
