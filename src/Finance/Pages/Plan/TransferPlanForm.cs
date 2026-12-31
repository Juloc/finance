using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>What the window of a plan holds as text, by the name of its field.</summary>
internal static class TransferFields
{
    public const string Remove = "remove", Contracts = "keepContracts";
    public static readonly string[] Simple = [FormState.FormField, "rows", "name", "fromId", "kind", "salary", "delay", "day", "weekday", "onceOn", "startsOn", "endsOn", "keep", Contracts];
    private static readonly string[] PerRow = ["to", "what", "value", "percent"];
    public static IEnumerable<string> All => Simple.Concat(Enumerable.Range(0, TransferPlanInput.MaxParts).SelectMany(i => PerRow.Select(n => n + i)));

    /// <summary>The fields of a stored plan, or of a new one; <paramref name="to"/>: the account a new one already goes to.</summary>
    public static Dictionary<string, string> Of(TransferPlan? p, DateOnly today, Guid? to = null)
    {
        static string N(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "";
        static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var f = new Dictionary<string, string>
        {
            ["rows"] = N(Math.Max(1, p?.Parts.Count ?? 0)), ["name"] = p?.Name ?? "", ["fromId"] = p?.From.ToString() ?? "", ["kind"] = p?.Kind ?? TransferPlan.AfterIncome, ["salary"] = p?.IncomeContractId?.ToString() ?? "",
            ["delay"] = N(p?.DelayDays ?? 0), ["day"] = N(p?.DayOfMonth ?? 1), ["weekday"] = N(p?.Weekday ?? 1), ["onceOn"] = Iso(p?.OnceOn ?? today.AddDays(7)), ["startsOn"] = Iso(p?.StartsOn ?? today), ["endsOn"] = Iso(p?.EndsOn),
            ["keep"] = p is { Keep: > 0 } ? FormAmount.Show(p.Keep, p.Currency) : "",
            // a new plan keeps the contracts; a stored one stays as it was saved
            [Contracts] = p is null || p.KeepContracts ? "1" : "",
        };
        if (p is null && to is { } target) f["to0"] = target.ToString();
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

    public static int Rows(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, TransferPlanInput.MaxParts) : 1;

    /// <summary>What was posted, as the window shows it again, after "Weiteres Ziel", the sign that removes a target or "Vorschau" (<paramref name="what"/>).</summary>
    public static Dictionary<string, string> Typed(FormData form, string what)
    {
        var typed = All.ToDictionary(n => n, n => form.Get(n));
        var rows = Rows(form.Get("rows"));
        if (what == "more") rows = Math.Min(TransferPlanInput.MaxParts, rows + 1);
        else if (what.StartsWith(Remove, StringComparison.Ordinal) && int.TryParse(what.AsSpan(Remove.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var gone) && gone < rows && rows > 1)
        {
            // the targets after it move up, the last place is empty again
            for (var i = gone; i < rows; i++)
                foreach (var n in PerRow) typed[n + i] = i + 1 < rows ? typed[n + (i + 1)] : "";
            rows--;
        }
        typed["rows"] = rows.ToString(CultureInfo.InvariantCulture);
        // a new target starts with an amount: without a choice there would be no field for it
        for (var i = 0; i < rows; i++)
            if (typed["what" + i].Length == 0) typed["what" + i] = TransferPart.Fixed;
        return typed;
    }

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
        return new(f.Get("name"), Id("fromId"), f.Get("kind"), Id("salary"), Whole("delay"), Whole("day"), Whole("weekday"), PlanText.ReadDay(f.Get("onceOn")), once ? null : PlanText.ReadDay(f.Get("startsOn")), PlanText.ReadDay(f.Get("endsOn")), keep, parts, f.Get(Contracts) == "1");
    }

    /// <summary>
    /// The same plan as far as it can be shared out already: the targets that are complete, and nothing that does not change where the money goes. Null without an account to take from.
    /// </summary>
    public static TransferPlanRequest? Complete(TransferPlanRequest r, DateOnly today)
    {
        var (targets, rest) = (new HashSet<Guid>(), false);
        var parts = new List<TransferPartRequest>();
        foreach (var p in r.Parts ?? [])
        {
            if (p.To is not { } to || to == r.FromId || targets.Contains(to)) continue;
            if (p.Kind == TransferPart.Rest ? rest : p.Kind == TransferPart.Share ? p.Percent is not (> 0 and <= 100) : p.Amount is not > 0) continue;
            targets.Add(to);
            rest |= p.Kind == TransferPart.Rest;
            parts.Add(p);
        }
        // with no target yet the account and its contracts can be looked at
        if (r.FromId is null) return null;
        var kind = TransferPlan.Kinds.Contains(r.Kind) ? r.Kind : TransferPlan.AfterIncome;
        // when it runs is taken as entered, so the preview is the run the plan will make; what is not valid yet gets a usable value
        var starts = r.StartsOn ?? today;
        return new("-", r.FromId, kind, r.IncomeContractId, r.DelayDays is >= 0 and <= TransferPlanInput.MaxDelay ? r.DelayDays : 0, r.DayOfMonth is >= 1 and <= 31 ? r.DayOfMonth : 1, r.Weekday is >= 1 and <= 7 ? r.Weekday : 1,
            r.OnceOn is { } once && once <= today.AddYears(10) ? once : today, starts, r.EndsOn >= starts ? r.EndsOn : null, r.Keep is >= 0 ? r.Keep : 0, parts, r.KeepContracts, r.PlanId);
    }

    /// <summary>The fields a refusal of the service names, as the window calls them.</summary>
    public static Error Marked(Error error, IEnumerable<string> wrong)
    {
        // "the rest only once" is about a target; its choice shows no words, its account does
        if (error.Fields is { } fields)
            error = error with { Fields = fields.ToDictionary(x => x.Key.StartsWith("kind", StringComparison.Ordinal) && x.Key.Length > 4 ? "to" + x.Key[4..] : x.Key, x => x.Value) };
        return wrong.Aggregate(error, FormAmount.Wrong);
    }
}

/// <summary>
/// The window of a planned transfer (PAGES.md): at the left what is entered (from which account, when, where to, one block a target, and the rest behind "Mehr Angaben"), at the right where every euro would go; on a phone one under the other.
/// "Weiteres Ziel", the sign that removes a target and "Vorschau" send the form to the server, so all of it works without script.
/// </summary>
internal sealed class TransferPlanWindow(FormState state, IReadOnlyDictionary<string, string> start, TransferFormView choices, TransferPreview? preview, BankPictures pictures, string action) : IComponent
{
    public const string FormId = "dialog-form";

    private string Start(string name) => start.GetValueOrDefault(name, "");
    private string Value(string name) => state.Value(name, Start(name));

    public void Write(ref Html h) => new Form(action, Body()) { Id = FormId }.Write(ref h);

    private IComponent Body()
    {
        // every condition is registered as the page is built, before the choice that marks it is written (ShownWhen); there is room for 16, four of "when" and two a target
        var rows = TransferFields.Rows(Value("rows"));
        var accounts = choices.Accounts.ToDictionary(a => a.Id.ToString(), a => a.Currency ?? "EUR");
        var from = Picks.Account("fromId", "transfer.from", state, choices.Accounts, Guid.TryParse(Start("fromId"), out var f) ? f : null, "transfer.choose_account", pictures: pictures);
        var when = When();
        var targets = Enumerable.Range(0, rows).Select(i => Target(i, rows)).ToList();
        var more = More();
        var keep = Keep(accounts);
        var entered = new Piece((ref Html h) =>
        {
            // the key that Enter presses: the first one of the form
            h.Open(Tag.Button); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "do"); h.Set(Attr.Value, "save"); h.Flag(Attr.Hidden); h.Close(Tag.Button);
            new HiddenField("rows", rows.ToString(CultureInfo.InvariantCulture)).Write(ref h);
            h.Open(Tag.Div); h.Class("stack"u8);
            from.Write(ref h);
            when.Write(ref h);
            h.Open(Tag.H3); h.T("transfer.where"); h.Close(Tag.H3);
            PartRow.Tray(ref h, [.. targets, keep]);
            if (rows < TransferPlanInput.MaxParts) new Button("transfer.more_target", ButtonKind.Neutral) { IconName = Ic.Plus, Name = "do", Value = "more", NoValidate = true }.Write(ref h);
            more.Write(ref h);
            h.Close(Tag.Div);
        });
        return new DialogCols([entered], [new Piece(Preview)]);
    }

    private IComponent When()
    {
        IComponent salary = new HiddenField("salary", Value("salary"));
        // one salary is nothing to choose
        if (choices.Incomes.Count > 1)
        {
            var salaries = choices.Incomes.Select(x => new PickRow(x.Id.ToString(), x.Name) { Icon = Ic.Clock, Colour = AccountRows.Colour(x.Id) }).ToList();
            salary = new ShownWhen(state, "kind", [TransferPlan.AfterIncome], new PickField("salary", "transfer.salary", state, salaries) { Start = Start("salary"), NoneKey = "transfer.any_salary", NoneIcon = Ic.Clock });
        }
        var monthly = new ShownWhen(state, "kind", [TransferPlan.Monthly], new FormControl("day", "transfer.day_field", state, ControlKind.Number, start: Start("day")).Range("1", "31"));
        var weekly = new ShownWhen(state, "kind", [TransferPlan.Weekly], new FormSelect("weekday", "transfer.weekday_field", state, [.. Enumerable.Range(1, 7).Select(n => new Choice(n.ToString(CultureInfo.InvariantCulture), "transfer.weekday." + n.ToString(CultureInfo.InvariantCulture)))], Start("weekday")) { Dropdown = true });
        var once = new ShownWhen(state, "kind", [TransferPlan.Once], new FormControl("onceOn", "transfer.once_field", state, ControlKind.Date, start: Start("onceOn")));
        var kind = new FormSegmented("kind", "transfer.when", state, [new Choice(TransferPlan.AfterIncome, "transfer.kind.after_income"), new Choice(TransferPlan.Monthly, "transfer.kind.day"), new Choice(TransferPlan.Weekly, "transfer.kind.weekly"), new Choice(TransferPlan.Once, "transfer.kind.once")], Start("kind"));
        return new El(Tag.Div, kind, salary, monthly, weekly, once).Class("stack");
    }

    /// <summary>One target: its account over the whole width, under it in one row how much and the figure; for the rest there stands what it comes to.</summary>
    private IComponent Target(int i, int rows)
    {
        var n = i.ToString(CultureInfo.InvariantCulture);
        var taken = Enumerable.Range(0, rows).Any(j => j != i && Value("what" + j.ToString(CultureInfo.InvariantCulture)) == TransferPart.Rest);
        var mine = Value("what" + n) == TransferPart.Rest;
        var fixedValue = new ShownWhen(state, "what" + n, [TransferPart.Fixed], // no sign in the field: it shares a narrow row with the segments, and a sign would leave no room for the figure
            new AmountField("value" + n, "transfer.value_fixed", state, "", Start("value" + n)));
        var share = new FormControl("percent" + n, "transfer.value_percent", state, ControlKind.Text, 8, Start("percent" + n)).Hints("off", "decimal");
        // a percentage stays one of the whole salary, also where the contracts are left on the account
        if (Value(TransferFields.Contracts) == "1" && Value("kind") == TransferPlan.AfterIncome) share.Hint("transfer.percent_hint");
        var percent = new ShownWhen(state, "what" + n, [TransferPart.Share], share);
        var to = Guid.TryParse(Value("to" + n), out var target) ? target : (Guid?)null;
        var comes = new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("field"u8);
            h.Open(Tag.Span); h.Class("field-label"u8); h.T("transfer.value_rest"); h.Close(Tag.Span);
            var amount = preview?.Parts.FirstOrDefault(x => x.To == to).Amount;
            h.Open(Tag.B); h.Text(amount is { } a ? PlanText.Money(h, a, preview!.Currency) : "–"); h.Close(Tag.B);
            h.Close(Tag.Div);
        });
        var rest = new ShownWhen(state, "what" + n, [TransferPart.Fixed], new ShownWhen(state, "what" + n, [TransferPart.Share], comes) { Not = true }) { Not = true };
        List<Choice> ways = [new(TransferPart.Fixed, "transfer.what.fixed"), new(TransferPart.Share, "transfer.what.percent")];
        // the rest goes to one target only
        if (mine || !taken) ways.Add(new(TransferPart.Rest, "transfer.what.rest"));
        var what = new FormSegmented("what" + n, "transfer.what", state, [.. ways], start.GetValueOrDefault("what" + n, TransferPart.Fixed));
        var account = Picks.Account("to" + n, "transfer.to", state, choices.Accounts, Guid.TryParse(Start("to" + n), out var id) ? id : null, "transfer.choose_account", pictures: pictures);
        return new Piece((ref Html h) =>
        {
            h.Use("p/AmountField.css");     // am-two: what stretches, and a figure beside it
            h.Open(Tag.Li); h.Open(Tag.Div); h.Class("row"u8); h.Open(Tag.Div); h.Class("g"u8); h.Class("stack"u8);
            h.Open(Tag.Div); if (rows > 1) { h.Class("am-two"u8); h.Class("am-end"u8); }
            account.Write(ref h);
            if (rows > 1) new Button("transfer.remove_target", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true, Name = "do", Value = TransferFields.Remove + n, NoValidate = true }.Write(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("am-two"u8); h.Class("am-wide"u8);
            what.Write(ref h);
            new El(Tag.Div, fixedValue, percent, rest).Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div); h.Close(Tag.Div); h.Close(Tag.Li);
        });
    }

    /// <summary>
    /// The last row of the targets, open: what stays on the account. The contracts until the next salary with their switch (a press on the row lists them), and what stays on top.
    /// </summary>
    private IComponent Keep(IReadOnlyDictionary<string, string> accounts)
    {
        var field = new AmountField("keep", "transfer.keep", state, "EUR", Start("keep")) { Of = ["fromId"], Accounts = accounts, Starts = start, HintKey = "transfer.keep_hint" };
        var currency = preview?.Currency ?? accounts.GetValueOrDefault(Value("fromId"), "EUR");
        var on = new FormSwitch(TransferFields.Contracts, "transfer.keep_contracts", state, Start(TransferFields.Contracts) == "1") { HideLabel = true };
        var payments = preview?.Contracts ?? [];
        // after a salary there is no sum without a salary
        var known = preview is { } shown && (!shown.Salary || shown.Day is not null);
        // worked out for the account and the day the window was drawn with: after a change of them a dash and a line under the name say so (TransferPlanForm.js)
        var count = Staled((ref Html h) =>
        {
            if (preview is null) h.T("transfer.payments_unknown");
            else if (!known) h.T("transfer.preview_no_salary");
            else if (payments.Count == 1) h.T("transfer.payments_one");
            else h.T("transfer.payments", "n", payments.Count.ToString(CultureInfo.InvariantCulture));
        }, (ref Html h) => h.T("transfer.recounted"));
        var sum = Staled((ref Html h) => h.Text(known ? PlanText.Money(h, preview!.ContractSum, currency) : "–"), Dash);
        var listed = payments.Select(k => (IComponent)new ListRow(null, new Text(k.Name), new Piece((ref Html h) => h.Text(PlanText.Day(k.Day))), new RowAmount(new Piece((ref Html h) => h.Text(PlanText.Money(h, k.Amount, currency)))))).ToList();
        listed.AddRange(Beside(currency));
        var fold = new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Set(Stale, "new");
            new RowList(listed).Write(ref h);
            h.Close(Tag.Div);
        });
        var contracts = new ListRow(on, new T("transfer.keep_contracts"), count, new RowAmount(sum)) { Fold = listed.Count > 0 ? [fold] : null };
        var total = Staled((ref Html h) =>
        {
            var extra = FormAmount.Read(Value("keep"), currency, out var no) is { } a && !no ? a : 0;
            h.Text(PlanText.Money(h, extra + (Value(TransferFields.Contracts) == "1" ? preview?.ContractSum ?? 0 : 0), currency));
        }, Dash);
        return new ListRow(null, new T("transfer.stays_fold"), null, new RowAmount(total)) { Fold = [new RowList([contracts]), field], Open = true };
    }

    private static readonly Attr Stale = Attr.Data("kc");

    private delegate void Writer(ref Html h);

    private static void Dash(ref Html h) => h.Text("–");

    /// <summary>A part that was worked out, and what stands there instead once the account or the day was changed.</summary>
    private static Piece Staled(Writer fresh, Writer stale) => new((ref Html h) =>
    {
        h.Use("p/TransferPlanForm.js");
        h.Open(Tag.Span); h.Set(Stale, "new");
        fresh(ref h);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Set(Stale, "old"); h.Flag(Attr.Hidden);
        stale(ref h);
        h.Close(Tag.Span);
    });

    /// <summary>What goes off in the same time and is not taken off: a quiet line each, leading there.</summary>
    private IEnumerable<IComponent> Beside(string currency)
    {
        if (preview is not { } p) yield break;
        foreach (var card in p.Beside.Cards)
            yield return new ListRow(null, new Piece((ref Html h) => h.T(card.About ? "transfer.card_about" : "transfer.card", ("day", ForecastText.Day(h, card.Day, false)), ("amount", PlanText.Money(h, card.Amount, currency)))), null)
            { Href = "/accounts/" + card.Card.ToString("D") + CardWords.Part, State = RowState.Past };
        if (p.Beside.Loose > 0)
            yield return new ListRow(null, new Piece((ref Html h) => h.T(p.Beside.Loose == 1 ? "transfer.loose_one" : "transfer.loose", ("n", p.Beside.Loose.ToString(CultureInfo.InvariantCulture)), ("amount", PlanText.Money(h, p.Beside.LooseSum, currency)))), null)
            { Href = "/contracts?group=account", State = RowState.Past };
    }

    /// <summary>"Mehr Angaben": what few plans need, with what stands in it as the second line.</summary>
    private IComponent More()
    {
        var delay = new ShownWhen(state, "kind", [TransferPlan.AfterIncome], new FormControl("delay", "transfer.delay_field", state, ControlKind.Number, start: Start("delay")).Range("0", TransferPlanInput.MaxDelay.ToString(CultureInfo.InvariantCulture)));
        var span = new ShownWhen(state, "kind", [TransferPlan.Once],
            new FormControl("startsOn", "transfer.starts", state, ControlKind.Date, start: Start("startsOn")),
            new FormControl("endsOn", "transfer.ends", state, ControlKind.Date, start: Start("endsOn"))) { Not = true };
        return new Piece((ref Html h) =>
        {
            var made = Made(h);
            var name = new FormControl("name", "transfer.name", state, maxLength: TransferPlanInput.MaxName, start: Start("name")).Hints("off").PlaceholderValue(made);
            var kind = Value("kind");
            var values = new List<string>();
            if (kind == TransferPlan.AfterIncome && Value("delay") is { Length: > 0 } days && days != "0") values.Add(h.Plain("transfer.more_days").Replace("{n}", days, StringComparison.Ordinal));
            if (kind != TransferPlan.Once && PlanText.ReadDay(Value("startsOn")) is { } from) values.Add(h.Plain("transfer.more_from").Replace("{day}", PlanText.Day(from), StringComparison.Ordinal));
            if (kind != TransferPlan.Once && PlanText.ReadDay(Value("endsOn")) is { } to) values.Add(h.Plain("transfer.more_until").Replace("{day}", PlanText.Day(to), StringComparison.Ordinal));
            values.Add(Value("name").Trim() is { Length: > 0 } own ? own : made);
            var open = new[] { "delay", "startsOn", "endsOn", "name" }.Any(x => state.Error(x) is not null);
            new FoldCard("form.more", delay, span, name) { SubText = string.Join(" · ", values), Open = open }.Write(ref h);
        });
    }

    /// <summary>The name the app gives the plan as it is entered now (the same as <see cref="TransferNames.Made"/>).</summary>
    private string Made(in Html h)
    {
        var kind = TransferPlan.Kinds.Contains(Value("kind")) ? Value("kind") : TransferPlan.AfterIncome;
        var day = kind switch
        {
            TransferPlan.Monthly => Value("day"),
            TransferPlan.Weekly => h.Plain("transfer.weekday." + (int.TryParse(Value("weekday"), NumberStyles.None, CultureInfo.InvariantCulture, out var w) && w is >= 1 and <= 7 ? w : 1).ToString(CultureInfo.InvariantCulture)),
            TransferPlan.Once => PlanText.ReadDay(Value("onceOn")) is { } on ? PlanText.Day(on) : "",
            _ => "",
        };
        return h.Plain("transfer.made." + kind).Replace("{day}", day, StringComparison.Ordinal);
    }

    /// <summary>Where the money goes: what there is on top, every target with its share, and what stays; together they are what there is, to the cent.</summary>
    private void Preview(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        h.Open(Tag.H3); h.T("transfer.preview"); h.Close(Tag.H3);
        if (preview is not { Parts.Count: > 0 } p) new Muted(new T("transfer.preview_empty")).Write(ref h);
        else
        {
            if (p.Whole is null) new Muted(new T(p.Salary ? "transfer.preview_no_salary" : "transfer.no_balance")).Write(ref h);
            var rows = new List<IComponent>();
            if (p.Whole is { } whole)
            {
                var today = p.Today;
                var name = p.Salary ? "transfer.salary_row" : p.Day == today ? "transfer.balance_row" : "transfer.balance_later";
                var when = p.Day is { } day && (p.Salary || day != today) ? new Piece((ref Html w) => w.T(p.Salary && !p.Expected ? "transfer.salary_on" : "transfer.expected_on", "day",
                    p.Salary && !p.Expected ? PlanText.Day(day) : ForecastText.Day(w, day, day.Year != today.Year))) : null;
                rows.Add(new PartRow(PartRow.Tile(Ic.Coin, 2), new T(name), when, Money(whole, p.Currency)));
            }
            var cat = 0;
            foreach (var x in p.Parts)
            {
                var account = choices.Named.GetValueOrDefault(x.To);
                rows.Add(new PartRow(account is null ? PartRow.Tile("bank", 0) : new AccountMark(account.Face, pictures), account is null ? new T("transfer.gone") : new Text(AccountMark.NameOf(account.Face)), null, Money(x.Amount, p.Currency)) { Bar = Share(x.Amount, p.Whole, ++cat) });
            }
            // one row for all that stays, so the rows add up to what there is
            if (p.Stays is { } stays)
            {
                if (stays >= 0)
                    rows.Add(new PartRow(PartRow.Tile(Ic.Repeat, 0), new T("transfer.stays_row"), TransferWords.Held(p.Kept ? p.ContractSum : null, p.Keep, p.Currency), Money(stays, p.Currency)) { Bar = Share(stays, p.Whole, 0) });
                // with contracts kept it is also short when they and what stays on top do not fit
                if ((p.Kept ? p.Short : Math.Max(0, -stays)) is > 0 and var missing)
                    rows.Add(new PartRow(PartRow.Tile(Ic.Repeat, 0), new T("transfer.short_row"), null, Money(missing, p.Currency)));
            }
            PartRow.Tray(ref h, rows);
        }
        new Button("transfer.preview", ButtonKind.Neutral) { IconName = Ic.Calculator, Name = "do", Value = "preview", NoValidate = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    private static (double From, double To, int Cat)? Share(decimal? amount, decimal? whole, int cat) => amount is { } a && whole is > 0 and var w ? (0, (double)(a * 100 / w), cat) : null;

    private static Piece Money(decimal? amount, string currency) => new((ref Html w) => w.Text(amount is { } a ? PlanText.Money(w, a, currency) : "–"));
}

/// <summary>The window of a plan, new or changed: what both pages share. "Weiteres Ziel", a removed target and "Vorschau" show the window again with what was typed.</summary>
public abstract class TransferPlanFormPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, BankPictures pictures, PersonDay days) : Page
{
    private TransferFormView _choices = new([], [], null, new Dictionary<Guid, TransferAccount>());
    private TransferPreview? _preview;
    private FormState? _typed;

    private DateOnly Today => days.Today;
    /// <summary>The account a new plan already goes to.</summary>
    private protected Guid? To { get; set; }

    private protected async ValueTask<bool> Begin(PageContext c, Guid? id)
    {
        var r = await c.Run(read, new TransferFormQuery(id));
        if (!r.Ok) { c.Fail(r.Error!); return false; }
        _choices = r.Value;
        return true;
    }

    private protected async ValueTask Look(PageContext c)
    {
        if (_choices.Stored is { } p)
            await Show(c, new TransferPlanRequest(p.Name, p.From, p.Kind, p.IncomeContractId, p.DelayDays, p.DayOfMonth, p.Weekday, p.OnceOn, p.StartsOn, p.EndsOn, p.Keep, [.. p.Parts.Select(x => new TransferPartRequest(x.To, x.Kind, x.Amount, x.Percent))], p.KeepContracts, p.Id));
        // one account is no choice: it is the one the money comes from
        else if (_choices.Accounts is [var only])
            await Show(c, new TransferPlanRequest(null, only.Id, TransferPlan.AfterIncome, KeepContracts: true));
    }

    /// <summary>The preview of what can be shared out so far, when anything can.</summary>
    private async ValueTask Show(PageContext c, TransferPlanRequest request)
    {
        if (TransferFields.Complete(request, Today) is not { } complete) return;
        var r = await c.Run(preview, complete);
        if (r.Ok) _preview = r.Value;
    }

    private protected async ValueTask<PageResult> Send(PageContext c, FormData form, Guid? id)
    {
        if (!await Begin(c, id)) return PageResult.Fail(c.Error!);
        var from = _choices.Accounts.FirstOrDefault(a => a.Id.ToString() == form.Get("fromId"));
        var currency = from?.Currency ?? "EUR";
        var request = TransferFields.Read(form, currency, out var wrong) with { PlanId = id };
        var what = form.Get("do");
        // a target that is removed is not shared out any more
        var shown = what.StartsWith(TransferFields.Remove, StringComparison.Ordinal) && int.TryParse(what.AsSpan(TransferFields.Remove.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var gone)
            ? request with { Parts = [.. (request.Parts ?? []).Where((_, i) => i != gone)] } : request;
        await Show(c, shown);
        if (what == "more" || what.StartsWith(TransferFields.Remove, StringComparison.Ordinal))
        {
            _typed = FormState.Failed(TransferFields.Typed(form, what), new Dictionary<string, string>(), focus: false);
            return PageResult.Render();
        }
        if (what == "preview")
        {
            var whole = request with { Name = "-" };
            var r = wrong.Count == 0 ? await c.Run(preview, whole) : FormAmount.Refused(wrong[0]);
            if (!r.Ok) return PageResult.From(TransferFields.Marked(r.Error!, wrong));
            _preview = r.Value;
            _typed = FormState.Failed(TransferFields.Typed(form, what), new Dictionary<string, string>(), focus: false);
            return PageResult.Render();
        }
        if (wrong.Count > 0) return PageResult.From(wrong.Skip(1).Aggregate(FormAmount.Refused(wrong[0]), FormAmount.Wrong));
        var saved = await c.Run(save, new TransferPlanSave(id, request));
        return saved.Ok ? PageResult.Redirect("/transfers", id is null ? "transfer.added" : "transfer.saved") : PageResult.From(TransferFields.Marked(saved.Error!, []));
    }

    private protected void Window(PageBody page, string titleKey, string action)
    {
        var state = _typed ?? Form;
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, "/transfers", [new TransferPlanWindow(state, TransferFields.Of(_choices.Stored, Today, To), _choices, _preview, pictures, action)], [],
            [new LinkButton("/transfers", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = TransferPlanWindow.FormId }], 'l'));
    }
}

[Page("/transfers/new", FinanzenHost.Perm.Write)]
public sealed class TransferPlanNewPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, BankPictures pictures, PersonDay days) : TransferPlanFormPage(read, preview, save, pictures, days)
{
    private string _action = "/transfers/new";

    public override async ValueTask Load(PageContext c)
    {
        Target(c);
        if (await Begin(c, null)) await Look(c);
    }

    /// <summary>"?to=": the account that needs the money already stands as the target.</summary>
    private void Target(PageContext c)
    {
        To = c.QueryGuid("to");
        if (To is { } to) _action = "/transfers/new?to=" + to.ToString("D");
    }

    public override ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Target(c);
        return Send(c, form, null);
    }

    public override void Define(PageBody page) => Window(page, "transfer.new", _action);
}

[Page("/transfers/{id:guid}/edit", FinanzenHost.Perm.Write)]
[Budget(Calls = 3, Trips = 5)]    // the form, the plans with the draft, and the two trips of the forecast's plan for the preview
public sealed class TransferPlanEditPage(ReadTransferForm read, PreviewTransferPlan preview, SaveTransferPlan save, BankPictures pictures, PersonDay days) : TransferPlanFormPage(read, preview, save, pictures, days)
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
