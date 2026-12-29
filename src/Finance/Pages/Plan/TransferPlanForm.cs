using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>What the window of a plan holds as text, by the name of its field.</summary>
internal static class TransferFields
{
    public static readonly string[] Simple = [FormState.FormField, "rows", "name", "fromId", "kind", "salary", "delay", "day", "weekday", "onceOn", "startsOn", "endsOn", "keep"];
    public static IEnumerable<string> All => Simple.Concat(Enumerable.Range(0, TransferPlanInput.MaxParts).SelectMany(i => new[] { "to" + i, "what" + i, "value" + i, "percent" + i }));

    /// <summary>The fields of a stored plan, or of a new one.</summary>
    public static Dictionary<string, string> Of(TransferPlan? p, DateOnly today)
    {
        static string N(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "";
        static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var f = new Dictionary<string, string>
        {
            ["rows"] = N(Math.Max(2, p?.Parts.Count ?? 0)), ["name"] = p?.Name ?? "", ["fromId"] = p?.From.ToString() ?? "", ["kind"] = p?.Kind ?? TransferPlan.AfterIncome, ["salary"] = p?.IncomeContractId?.ToString() ?? "",
            ["delay"] = N(p?.DelayDays ?? 0), ["day"] = N(p?.DayOfMonth ?? 1), ["weekday"] = N(p?.Weekday ?? 1), ["onceOn"] = Iso(p?.OnceOn ?? today.AddDays(7)), ["startsOn"] = Iso(p?.StartsOn ?? today), ["endsOn"] = Iso(p?.EndsOn),
            ["keep"] = p is { Keep: > 0 } ? FormAmount.Show(p.Keep, p.Currency) : "",
        };
        for (var i = 0; i < (p?.Parts.Count ?? 0); i++)
        {
            var x = p!.Parts[i];
            f["to" + i] = x.To.ToString();
            f["what" + i] = x.Kind;
            f["value" + i] = x.Amount is { } a ? FormAmount.Show(a, p.Currency) : "";
            f["percent" + i] = x.Percent is { } pc ? pc.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',') : "";
        }
        return f;
    }

    public static int Rows(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, TransferPlanInput.MaxParts) : 2;

    /// <summary>What was posted. Text that is no number is named in <paramref name="wrong"/>. Rows at the end that hold nothing are left out.</summary>
    public static TransferPlanRequest Read(FormData f, string currency, out List<string> wrong)
    {
        var bad = new List<string>();
        Guid? Id(string name) => Guid.TryParse(f.Get(name), out var g) ? g : null;
        int? Whole(string name) => int.TryParse(f.Get(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : f.Get(name).Length == 0 ? null : -1;
        decimal? Amount(string name)
        {
            var value = FormAmount.Read(f.Get(name), currency, out var no);
            if (no) bad.Add(name);
            return value;
        }
        var parts = new List<TransferPartRequest>();
        var filled = 0;
        for (var i = 0; i < Rows(f.Get("rows")); i++)
        {
            var what = f.Get("what" + i) is { Length: > 0 } w ? w : TransferPart.Fixed;
            decimal? percent = null;
            if (what == TransferPart.Share && f.Get("percent" + i).Trim().TrimEnd('%').Trim() is { Length: > 0 } text)
            {
                if (PlanText.TryNum(text.Replace(',', '.'), out var p)) percent = p; else bad.Add("value" + i);
            }
            parts.Add(new(Id("to" + i), what, what == TransferPart.Fixed ? Amount("value" + i) : null, percent));
            if (parts[^1].To is not null || f.Get("value" + i).Length > 0 || f.Get("percent" + i).Length > 0 || what == TransferPart.Rest) filled = parts.Count;
        }
        parts.RemoveRange(filled, parts.Count - filled);
        var keep = Amount("keep");
        var once = f.Get("kind") == TransferPlan.Once;
        wrong = bad;
        return new(f.Get("name"), Id("fromId"), f.Get("kind"), Id("salary"), Whole("delay"), Whole("day"), Whole("weekday"), PlanText.ReadDay(f.Get("onceOn")), once ? null : PlanText.ReadDay(f.Get("startsOn")), PlanText.ReadDay(f.Get("endsOn")), keep, parts);
    }

    public static Error Marked(Error error, IEnumerable<string> wrong) => wrong.Aggregate(error, FormAmount.Wrong);
}

/// <summary>
/// The window of a planned transfer (PAGES.md): its name and the account it comes from, when it runs (each way shows only its own fields), the targets row by row, what stays, and where every euro would go.
/// "Weiteres Ziel" and "Vorschau" send the form to the server, so both work without script.
/// </summary>
internal sealed class TransferPlanWindow(FormState state, IReadOnlyDictionary<string, string> start, TransferFormView choices, TransferPreview? preview, string action) : IComponent
{
    public const string FormId = "dialog-form";

    private string Start(string name) => start.GetValueOrDefault(name, "");

    public void Write(ref Html h)
    {
        h.Use("p/BudgetForm.css");
        new Form(action, Body()) { Id = FormId }.Write(ref h);
    }

    private IComponent Body()
    {
        // every condition is registered as the page is built, before the choice that marks it is written (ShownWhen)
        var rows = TransferFields.Rows(state.Value("rows", Start("rows")));
        var accounts = choices.Accounts.ToDictionary(a => a.Id.ToString(), a => a.Currency ?? "EUR");
        var when = When();
        var targets = Enumerable.Range(0, rows).Select(i => Row(i, accounts)).ToList();
        var keep = new AmountField("keep", "transfer.keep", state, "EUR", Start("keep")) { Of = ["fromId"], Accounts = accounts, Starts = start, HintKey = "transfer.keep_hint" };
        return new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("bf"u8);
            new HiddenField("rows", rows.ToString(CultureInfo.InvariantCulture)).Write(ref h);
            h.Open(Tag.Div); h.Class("bf-cols"u8);
            new FormControl("name", "transfer.name", state, maxLength: TransferPlanInput.MaxName, start: Start("name")).Required().Hints("off").Placeholder("transfer.name_example").Autofocus().Write(ref h);
            Picks.Account("fromId", "transfer.from", state, choices.Accounts, Guid.TryParse(Start("fromId"), out var from) ? from : null, "transfer.choose_account").Write(ref h);
            h.Close(Tag.Div);
            when.Write(ref h);
            foreach (var row in targets) row.Write(ref h);
            if (rows < TransferPlanInput.MaxParts) new Button("transfer.more_target", ButtonKind.Neutral) { IconName = Ic.Plus, Name = "do", Value = "more", NoValidate = true }.Write(ref h);
            keep.Write(ref h);
            Preview(ref h);
            h.Close(Tag.Div);
        });
    }

    private IComponent When()
    {
        var salaries = choices.Incomes.Select(x => new PickRow(x.Id.ToString(), x.Name) { Icon = Ic.Clock, Colour = AccountRows.Colour(x.Id) }).ToList();
        var after = new ShownWhen(state, "kind", [TransferPlan.AfterIncome], new El(Tag.Div,
            new PickField("salary", "transfer.salary", state, salaries) { Start = Start("salary"), NoneKey = "transfer.any_salary", NoneIcon = Ic.Clock },
            new FormControl("delay", "transfer.delay_field", state, ControlKind.Number, start: Start("delay")).Range("0", TransferPlanInput.MaxDelay.ToString(CultureInfo.InvariantCulture))).Class("bf-cols"));
        var monthly = new ShownWhen(state, "kind", [TransferPlan.Monthly], new FormControl("day", "transfer.day_field", state, ControlKind.Number, start: Start("day")).Range("1", "31"));
        var weekly = new ShownWhen(state, "kind", [TransferPlan.Weekly], new FormSelect("weekday", "transfer.weekday_field", state, [.. Enumerable.Range(1, 7).Select(n => new Choice(n.ToString(CultureInfo.InvariantCulture), "transfer.weekday." + n.ToString(CultureInfo.InvariantCulture)))], Start("weekday")) { Dropdown = true });
        var once = new ShownWhen(state, "kind", [TransferPlan.Once], new FormControl("onceOn", "transfer.once_field", state, ControlKind.Date, start: Start("onceOn")));
        var span = new ShownWhen(state, "kind", [TransferPlan.Once], new El(Tag.Div,
            new FormControl("startsOn", "transfer.starts", state, ControlKind.Date, start: Start("startsOn")),
            new FormControl("endsOn", "transfer.ends", state, ControlKind.Date, start: Start("endsOn"))).Class("bf-cols")) { Not = true };
        var kind = new FormSegmented("kind", "transfer.when", state, [new Choice(TransferPlan.AfterIncome, "transfer.kind.after_income"), new Choice(TransferPlan.Monthly, "transfer.kind.day"), new Choice(TransferPlan.Weekly, "transfer.kind.weekly"), new Choice(TransferPlan.Once, "transfer.kind.once")], Start("kind"));
        return new El(Tag.Div, kind, after, monthly, weekly, once, span).Class("bf-col");
    }

    private IComponent Row(int i, IReadOnlyDictionary<string, string> accounts)
    {
        var n = i.ToString(CultureInfo.InvariantCulture);
        var fixedValue = new ShownWhen(state, "what" + n, [TransferPart.Fixed], new AmountField("value" + n, "transfer.amount", state, "EUR", Start("value" + n)) { Of = ["fromId"], Accounts = accounts, Starts = start });
        var percent = new ShownWhen(state, "what" + n, [TransferPart.Share], new FormControl("percent" + n, "transfer.percent", state, ControlKind.Text, 8, Start("percent" + n)).Hints("off", "decimal"));
        var what = new FormSegmented("what" + n, "transfer.what", state, [new Choice(TransferPart.Fixed, "transfer.what.fixed"), new Choice(TransferPart.Share, "transfer.what.percent"), new Choice(TransferPart.Rest, "transfer.what.rest")],
            start.GetValueOrDefault("what" + n, TransferPart.Fixed));
        var to = Picks.Account("to" + n, "transfer.to", state, choices.Accounts, Guid.TryParse(Start("to" + n), out var id) ? id : null, "transfer.choose_account");
        return new El(Tag.Div, to, what, new El(Tag.Div, fixedValue, percent).Class("bf-col")).Class("bf-three");
    }

    private void Preview(ref Html h)
    {
        new Button("transfer.preview", ButtonKind.Neutral) { IconName = Ic.Calculator, Name = "do", Value = "preview", NoValidate = true }.Write(ref h);
        if (preview is not { } p) return;
        h.Open(Tag.Div); h.Class("bf-col"u8);
        h.Open(Tag.P); h.Class("muted"u8);
        if (p.Whole is not { } whole) h.T(p.Salary ? "transfer.preview_no_salary" : "transfer.no_balance");
        else if (p.Salary) h.T("transfer.preview_salary", ("amount", PlanText.Money(h, whole, p.Currency)), ("day", PlanText.Day(p.SalaryDay!.Value)));
        else h.T("transfer.preview_balance", "amount", PlanText.Money(h, whole, p.Currency));
        h.Close(Tag.P);
        var names = choices.Accounts.ToDictionary(a => a.Id, a => a.Name);
        var rows = new List<PartRow>();
        foreach (var x in p.Parts) rows.Add(Line(TransferWords.Name(h, names, x.To), x.Amount, p.Currency));
        if (p.Stays is { } stays)
        {
            var from = Guid.TryParse(state.Value("fromId", Start("fromId")), out var f) ? names.GetValueOrDefault(f, "") : "";
            var words = h.Plain(stays < 0 ? "transfer.short_by" : "transfer.stays").Replace("{name}", from, StringComparison.Ordinal);
            rows.Add(Line(words, Math.Abs(stays), p.Currency));
        }
        PartRow.Tray(ref h, rows);
        h.Close(Tag.Div);
    }

    private static PartRow Line(string name, decimal? amount, string currency) =>
        new(null, new Text(name), null, new Piece((ref Html w) => w.Text(amount is { } a ? PlanText.Money(w, a, currency) : "–")));
}

/// <summary>The window of a plan, new or changed: what both pages share. A press on "Weiteres Ziel" or "Vorschau" shows the window again with what was typed.</summary>
public abstract class TransferPlanFormPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, TimeProvider time) : Page
{
    private TransferFormView _choices = new([], [], null);
    private TransferPreview? _preview;
    private FormState? _typed;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);
    private protected TransferFormView Choices => _choices;

    private protected async ValueTask<bool> Begin(PageContext c, Guid? id)
    {
        var r = await c.Run(read, new TransferFormQuery(id));
        if (!r.Ok) { c.Fail(r.Error!); return false; }
        _choices = r.Value;
        return true;
    }

    private protected async ValueTask Look(PageContext c)
    {
        var fields = TransferFields.Of(_choices.Stored, Today);
        if (_choices.Stored is null) return;
        var r = await c.Run(preview, new TransferPlanRequest(_choices.Stored.Name, _choices.Stored.From, _choices.Stored.Kind, _choices.Stored.IncomeContractId, _choices.Stored.DelayDays, _choices.Stored.DayOfMonth, _choices.Stored.Weekday,
            _choices.Stored.OnceOn is { } on && on < Today ? Today : _choices.Stored.OnceOn, _choices.Stored.StartsOn, _choices.Stored.EndsOn, _choices.Stored.Keep, [.. _choices.Stored.Parts.Select(p => new TransferPartRequest(p.To, p.Kind, p.Amount, p.Percent))]));
        if (r.Ok) _preview = r.Value;
    }

    private protected async ValueTask<PageResult> Send(PageContext c, FormData form, Guid? id)
    {
        if (!await Begin(c, id)) return PageResult.Fail(c.Error!);
        var from = _choices.Accounts.FirstOrDefault(a => a.Id.ToString() == form.Get("fromId"));
        var request = TransferFields.Read(form, from?.Currency ?? "EUR", out var wrong);
        var what = form.Get("do");
        if (what is "more" or "preview")
        {
            var typed = TransferFields.All.ToDictionary(n => n, n => form.Get(n));
            if (what == "more") typed["rows"] = Math.Min(TransferPlanInput.MaxParts, TransferFields.Rows(form.Get("rows")) + 1).ToString(CultureInfo.InvariantCulture);
            var r = wrong.Count == 0 ? await c.Run(preview, request) : FormAmount.Refused(wrong[0]);
            if (r.Ok) _preview = r.Value;
            else if (what == "preview") return PageResult.From(TransferFields.Marked(r.Error!, wrong));
            _typed = FormState.Failed(typed, new Dictionary<string, string>(), focus: false);
            return PageResult.Render();
        }
        if (wrong.Count > 0) return PageResult.From(wrong.Skip(1).Aggregate(FormAmount.Refused(wrong[0]), FormAmount.Wrong));
        var saved = await c.Run(save, new TransferPlanSave(id, request));
        return saved.Ok ? PageResult.Redirect("/transfers", id is null ? "transfer.added" : "transfer.saved") : PageResult.From(saved.Error!);
    }

    private protected void Window(PageBody page, string titleKey, string action)
    {
        var state = _typed ?? Form;
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, "/transfers", [new TransferPlanWindow(state, TransferFields.Of(_choices.Stored, Today), _choices, _preview, action)], [],
            [new LinkButton("/transfers", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = TransferPlanWindow.FormId }], 'l'));
    }
}

[Page("/transfers/new", FinanzenHost.Perm.Write)]
public sealed class TransferPlanNewPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, TimeProvider time) : TransferPlanFormPage(read, preview, save, time)
{
    public override async ValueTask Load(PageContext c) => await Begin(c, null);

    public override ValueTask<PageResult> Post(PageContext c, FormData form) => Send(c, form, null);

    public override void Define(PageBody page) => Window(page, "transfer.new", "/transfers/new");
}

[Page("/transfers/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class TransferPlanEditPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, TimeProvider time) : TransferPlanFormPage(read, preview, save, time)
{
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        if (await Begin(c, _id)) await Look(c);
    }

    public override ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return Send(c, form, _id);
    }

    public override void Define(PageBody page) => Window(page, "transfer.edit", TransferWords.Edit(_id));
}
