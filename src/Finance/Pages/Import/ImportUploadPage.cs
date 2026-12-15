using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Imports;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The upload's page, steps two and three of the import (PAGES.md): which column is what and which account (a CSV), which account is which and which balances recompute (the rest), and the dry run as day cards like Buchungen
/// with the four counts, the rows that are refused and the rows that are probably there ("übernehmen" takes the ticked ones in anyway). It is the page the upload's job leads to: while the job runs (<c>?job=</c>, or the upload's own
/// id) it shows its progress live and is read again when the job ends. Everything is in the address (<c>step</c>, <c>show</c>, <c>cursor</c>, <c>back</c>), so a reload or a lost connection comes back to the same place.
/// </summary>
[Page("/settings/import/{id:guid}", FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
public sealed class ImportUploadPage(ReadJob readJob, ReadImportDryRun readDry, ReadImportRows readRows, ReadImportColumns readColumns, ReadBookingChoices choices, ReadAccounts readAccounts, ReadImportBankAccounts readBanks,
    StartImportUpload upload, StartImportMap map, StartImportApply apply, TimeProvider time, Zones zones) : Page
{
    private const int RowsOfAList = 50;
    private enum State { Job, Gone, Columns, Accounts, Dry, Applied }

    private State _state = State.Gone;
    private Guid _id, _jobId;
    private string _back = "/settings", _step = "", _show = "";
    private JobView? _job;
    private bool _changed;
    private DryRunDto? _dry;
    private Page<ImportRowDto>? _list;
    private ColumnsDto? _columns;
    private IReadOnlyList<ChoiceName> _accounts = [];
    private IReadOnlyList<AccountDto> _accountList = [];
    private IReadOnlyList<Finance.Banks.BankAccountOffer> _offAccounts = [];
    private DateOnly _today;
    private IReadOnlyList<DryAccountDto> _asked = [];

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        _back = ImportAddress.Back(c.Query("back"));
        _step = c.Query("step") ?? "";
        _show = c.Query("show") ?? "";
        // without a job in the address the upload's own id is asked: ReadJob answers the latest apply or map of that upload first, so no dry run is rebuilt while one writes and a finished one shows how it ended
        _jobId = c.QueryGuid("job") ?? _id;
        _today = PersonDay.Of(zones, time, c.Caller);
        if (await c.Run(readJob, new ById(_jobId)) is { Ok: true } found)
        {
            _job = found.Value;
            if (_job.State is "running" or "failed") { _state = State.Job; return; }
            if (_job.Outcome is "applied" or "partial") { _state = State.Applied; return; }
            _changed = _job.Outcome == "changed";
        }
        else if (_jobId != _id) _job = null;
        var dry = await c.Run(readDry, new ById(_id));
        if (dry.Ok && dry.Value.Accounts.Count > 0)
        {
            _dry = dry.Value;
            var csv = _dry.Format == ImportFile.Csv;
            // which accounts of the file are asked about needs the currencies of the person's accounts
            await LoadAccounts(c, full: false);
            _asked = ImportWizard.Asked(_dry, id => _accounts.FirstOrDefault(a => a.Id == id)?.Currency);
            // the step is in the address; without one the first that has something to ask (a CSV is one account chosen with its columns, so it goes on at once), a step with nothing to ask is skipped
            if (_step.Length == 0) _step = _changed ? ImportWizard.Review : ImportWizard.Next(_dry, _asked.Count, csv);
            if (_step == ImportWizard.Dups && _dry.Counts.ProbablySame == 0) _step = ImportWizard.Review;
            if (_step == ImportWizard.Accounts && csv) _step = ImportWizard.Review;
            if (_step != ImportWizard.Accounts)
            {
                _state = State.Dry;
                if (_show is DryRunView.Coming or DryRunView.ProbablySame or DryRunView.Refused && c.Query("cursor") is { Length: > 0 } cursor)
                {
                    var more = await c.Run(readRows, new ImportRowsQuery(_id, _show, cursor, RowsOfAList));
                    if (!more.Ok) { c.Fail(more.Error!); return; }
                    _list = more.Value;
                }
            }
            else
            {
                _state = State.Accounts;
                await LoadAccounts(c, full: true);
            }
            return;
        }
        if (await c.Run(readColumns, new ById(_id)) is { Ok: true } waiting)
        {
            _columns = waiting.Value;
            _state = State.Columns;
            await LoadAccounts(c, full: false);
        }
    }

    /// <summary>The person's accounts (name, currency); <paramref name="full"/> also with what the choice list of Zuordnen says of each (bank, kind, last four, balance) and the bank accounts that are not turned on yet.</summary>
    private async ValueTask LoadAccounts(PageContext c, bool full)
    {
        if (_accounts.Count == 0)
        {
            var all = await c.Run(choices, new ChoiceQuery());
            if (!all.Ok) { c.Fail(all.Error!); return; }
            _accounts = [.. all.Value.Accounts.Where(a => a.Extra?.EndsWith(":hidden", StringComparison.Ordinal) != true)];
        }
        if (!full) return;
        // the accounts step names each account with its bank, its last four characters and its balance (the choices carry only the name)
        if (await c.Run(readAccounts, new AccountsQuery(null, 200)) is { Ok: true } list) _accountList = [.. list.Value.Accounts.Where(a => a.IsActive)];
        // the bank accounts the person has not turned on yet can be chosen too: the apply turns one on
        if (await c.Run(readBanks, new None()) is { Ok: true } banks) _offAccounts = [.. banks.Value.Where(b => b.AccountId is null)];
    }

    // ---- what the forms post ----

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var back = ImportAddress.Back(c.Query("back"));
        switch (form.Get("_form"))
        {
            case "columns":
            {
                var roles = new List<string>();
                while (form.Get("role." + roles.Count) is { Length: > 0 } role) roles.Add(role);
                var started = await c.Run(upload, new ImportUploadIn(null, null, Guid.TryParse(form.Get("account"), out var account) ? account : null, string.Join(',', roles), id));
                return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + started.Value.ToString("D"), back)) : PageResult.Again(Visible(started.Error!));
            }
            case "accounts":
            {
                var targets = new List<SourceMapping>();
                var changedAny = false;
                for (var i = 0; form.Get("key." + i) is { Length: > 0 } key; i++)
                {
                    var chosen = Guid.TryParse(form.Get("map." + i), out var g) ? g : (Guid?)null;
                    targets.Add(new SourceMapping(key, chosen));
                    // a suggestion by name is only a suggestion: posting the step confirms it (the plan is made again without the mark)
                    changedAny |= chosen != (Guid.TryParse(form.Get("was." + i), out var was) ? was : null) || form.Get("sug." + i) == "1";
                }
                if (!changedAny) return PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Dups)));
                var started = await c.Run(map, new ImportMapIn(id, [.. targets]));
                return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Dups), ("job", started.Value.ToString("D")))) : PageResult.Again(Visible(started.Error!));
            }
            case "apply":
            {
                var keeps = form.GetAll("keep").Select(k => k.Split(':')).Where(p => p.Length == 2 && Guid.TryParse(p[0], out _) && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(p => (Run: Guid.Parse(p[0]), Row: int.Parse(p[1], CultureInfo.InvariantCulture))).ToArray();
                var runs = new List<ApplyRun>();
                for (var i = 0; Guid.TryParse(form.Get("run." + i), out var run); i++) runs.Add(new ApplyRun(run, form.Get("digest." + i), [.. keeps.Where(k => k.Run == run).Select(k => k.Row)]));
                var started = await c.Run(apply, new ImportApplyIn(id, [.. runs]));
                return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", "dry"), ("job", started.Value.ToString("D")))) : PageResult.Again(Visible(started.Error!));
            }
            default:
                return PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back));
        }
    }

    /// <summary>An error with a field is told in words at the top (the forms of this page have no field of their own for it): the field's own code names the text.</summary>
    private static Error Visible(Error e) => e.Fields is { Count: > 0 } f && f.Values.FirstOrDefault(v => v.Contains('.')) is { } code ? new Error(ErrorKind.Invalid, code, e.Message) : e;

    // ---- the page ----

    public override void Define(PageBody page)
    {
        var here = ImportAddress.To("/settings/import/" + _id.ToString("D"), _back);
        var csv = _columns is not null || _dry?.Format == ImportFile.Csv;
        page.Title("import.title").Back(_back).Layout("narrow stack");
        var current = _state switch
        {
            State.Columns or State.Accounts => ImportWizard.Accounts,
            State.Dry => _step == ImportWizard.Dups ? ImportWizard.Dups : ImportWizard.Review,
            State.Applied => ImportWizard.Review,
            _ => _step is ImportWizard.Review or ImportWizard.Dups or ImportWizard.Accounts ? _step : "file",
        };
        page.Add(ImportAddress.Steps(current, csv, _back, _state is State.Dry or State.Accounts or State.Applied or State.Job && _step.Length > 0 ? _id.ToString("D") : null, _dry?.Counts.ProbablySame > 0));
        if (ImportAddress.Problem(Form) is { } problem) page.Add(problem);
        switch (_state)
        {
            case State.Job:
                var then = ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, [.. _step.Length > 0 ? new[] { ("step", _step) } : [], .. _jobId != _id ? new[] { ("job", _jobId.ToString("D")) } : []]);
                page.Add(JobAddress.Region(_jobId, _job, then, ImportAddress.To("/settings/import", _back)));
                break;
            case State.Applied:
                var done = (ApplyResult)_job!.Result!;
                if (done.NotApplied.Count > 0) page.Add(NotAppliedNotice(done));
                page.Add(new Card("import.done_title", new El(Tag.P, new Say("import.done", ("n", (done.Counts.New + done.Counts.Enriched + done.Counts.Kept).ToString(CultureInfo.InvariantCulture)))),
                    new El(Tag.Div, new LinkButton(_back, "import.go_back", true) { IconName = Ic.Right }, new LinkButton(ImportAddress.To("/settings/import", _back), "import.another", false) { IconName = Ic.Plus }).Class("form-actions")));
                break;
            case State.Columns: Columns(page, here); break;
            case State.Accounts: Accounts(page, here); break;
            case State.Dry: Dry(page, here); break;
            default: page.Add(new Card(null, new EmptyState(Ic.Clock, "import.gone.title", "import.gone.text", ImportAddress.To("/settings/import", _back), "import.again", Ic.Refresh))); break;
        }
    }

    /// <summary>The accounts of an apply are applied one after the other, each on its own: what stopped it leaves the ones before it written, and this says how many are and how many are not (the dry run lists the open ones).</summary>
    private static Notice NotAppliedNotice(ApplyResult r)
    {
        var say = new Say("import.partial", ("done", r.Accounts.ToString(CultureInfo.InvariantCulture)), ("rest", r.NotApplied.Count.ToString(CultureInfo.InvariantCulture)));
        return r.Stopped is { } why ? new Notice("warn", say, new ProblemText(why)) : new Notice("warn", say);
    }

    private void Columns(PageBody page, string here)
    {
        var c = _columns!;
        page.Add(new Notice("", new Say("import.csv_recognised", ("encoding", c.Encoding), ("separator", c.Separator == "\t" ? "Tab" : c.Separator))));
        List<IComponent> fields = [];
        var roles = CsvReader.Roles.Select(r => new Choice(r, "import.role." + r)).ToArray();
        for (var i = 0; i < c.Headers.Count; i++)
        {
            var sample = string.Join(" · ", c.Rows.Select(r => i < r.Count ? r[i] : "").Where(x => x.Length > 0).Take(3));
            var name = c.Headers[i].Length > 0 ? c.Headers[i] : "#" + (i + 1).ToString(CultureInfo.InvariantCulture);
            fields.Add(new NamedSelect("role." + i, name, roles, Form.Value("role." + i, i < c.Roles.Count ? c.Roles[i] : CsvReader.Ignore), sample.Length > 0 ? sample : null));
        }
        var accountChoices = new List<Choice> { new("", "import.choose_account") };
        accountChoices.AddRange(_accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name + (a.Currency is { } cur ? " (" + cur + ")" : ""))));
        IComponent account = _accounts.Count == 0
            ? new El(Tag.Div, new El(Tag.P, new T("import.csv_no_account")), new LinkButton("/accounts/new", "account.new", false) { IconName = Ic.Plus }).Class("stack")
            : new FormSelect("account", "import.csv_account", Form, [.. accountChoices], Form.Value("account", c.AccountId?.ToString() ?? "")).Hint("import.csv_account_hint");
        page.Add(new Card("import.columns", new Form(here, [.. fields, account, new El(Tag.Div,
            new LinkButton(ImportAddress.To("/settings/import", _back), "common.back", false) { IconName = Ic.Left }, new Button("import.see_dry") { IconName = Ic.Right, FormId = "columns" }).Class("form-actions")]) { Id = "columns" }));
    }

    private void Accounts(PageBody page, string here)
    {
        var d = _dry!;
        List<IComponent> rows = [];
        for (var i = 0; i < d.Accounts.Count; i++)
        {
            var (a, i0) = (d.Accounts[i], i);
            var sub = string.Join(" · ", new[] { a.IbanLast4 is { } last ? "…" + last : null, a.Currency }.Where(x => x is not null));
            rows.Add(new HiddenField("key." + i, a.SourceKey));
            var chosen = (a.AccountId ?? a.BankAccountId)?.ToString() ?? "";
            rows.Add(new HiddenField("was." + i, chosen));
            if (AccountMatching.IsSuggestion(a.MatchedBy)) rows.Add(new HiddenField("sug." + i, "1"));
            var why = chosen.Length > 0 && a.MatchedBy is { } by ? "import.by." + by : null;
            rows.Add(new Piece((ref Html h) => new NamedSelect("map." + i0, a.Name.Length > 0 ? a.Name : a.SourceKey, Options(ref h, a), chosen, sub.Length > 0 ? sub : null, why) { Search = true, HintPart = (ref Html h2) => BalanceHint(ref h2, a) }.Write(ref h)));
        }
        page.Add(new Card("import.which_account", new Form(here, [.. rows, new El(Tag.Div,
            new LinkButton(ImportAddress.To("/settings/import", _back), "common.back", false) { IconName = Ic.Left }, new Button("import.see_dry") { IconName = Ic.Right, FormId = "accounts" }).Class("form-actions")]) { Id = "accounts" }));
    }

    /// <summary>What becomes of the balance of the file's account, as the end of the hint line of its row (the words of the former balance card).</summary>
    private static void BalanceHint(ref Html h, DryAccountDto a)
    {
        if (a.Balance is not { } b) h.T("import.balance.none");
        else if (b.Outcome == "new") h.T("import.balance.new", ("amount", MoneyText.Shown(ref h, ImportNumber.Parse(b.Amount, ImportNumber.ThreeDigitTail.Decimal), b.Currency)), ("day", b.AsOf.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)));
        else if (b.Outcome == "same") h.T("import.balance.same", ("amount", MoneyText.Shown(ref h, ImportNumber.Parse(b.Amount, ImportNumber.ThreeDigitTail.Decimal), b.Currency)));
        else { h.T("import.balance.refused"); h.Text(" "); if (b.Reason is { } reason && h.TryT("import.reason." + reason)) { } }
    }

    /// <summary>
    /// What a file's account can go to: a new account (named as it would be made), or one of the person's, each as "Name · Bank · …1234 · balance", a part that is missing left out.
    /// </summary>
    private Choice[] Options(ref Html h, DryAccountDto file)
    {
        // the name is the line, what it is (bank, kind, …1234, balance) the second line below it; free accounts first, those another row already goes to last with a badge (decision 764, the owner's wish 15 Dec)
        var made = h.Plain("import.new_account") + ": " + (file.Name.Length > 0 ? file.Name : "…") + (file.Currency is { } cur ? " (" + cur + ")" : "");
        var madeAs = MadeAs(ref h, file.NewKind, file.NewInstitution);
        var options = new List<Choice> { new("", "", Text: made, Sub: madeAs.Length > 3 ? madeAs[3..] : null) };
        var takenBy = new Dictionary<Guid, string>();
        foreach (var other in _dry!.Accounts)
            if (!ReferenceEquals(other, file) && (other.AccountId ?? other.BankAccountId) is { } id) takenBy.TryAdd(id, other.Name.Length > 0 ? other.Name : other.SourceKey);
        var (free, taken) = (h.Plain("import.group_free"), h.Plain("import.group_taken"));
        var badge = h.Plain("import.badge_taken");
        List<Choice> open = [], gone = [];
        void Add(ref Html h, Guid id, string name, List<string> parts)
        {
            if (takenBy.TryGetValue(id, out var by))
            {
                parts.Add(h.Plain("import.taken_by") + " „" + by + "“");
                gone.Add(new Choice(id.ToString(), "", Text: name, Sub: string.Join(" · ", parts), Badge: badge, Group: taken));
            }
            else open.Add(new Choice(id.ToString(), "", Text: name, Sub: parts.Count > 0 ? string.Join(" · ", parts) : null, Group: free));
        }
        foreach (var x in _accounts)
        {
            var known = _accountList.FirstOrDefault(a => a.Id == x.Id);
            List<string> parts = [];
            if (known is not null)
            {
                if (known.Institution.Length > 0 && !string.Equals(known.Institution, x.Name, StringComparison.OrdinalIgnoreCase)) parts.Add(known.Institution);
                parts.Add(h.Plain("kind." + known.Kind));
                if (known.IbanLast4 is { } last && !x.Name.Contains("…" + last, StringComparison.Ordinal)) parts.Add("…" + last);      // the name may carry it already (two accounts of one name)
                if (known.Balance is { } b) parts.Add(MoneyText.Shown(ref h, b.Value, b.Currency));
            }
            Add(ref h, x.Id, x.Name, parts);
        }
        foreach (var off in _offAccounts)
        {
            List<string> parts = [];
            if (off.Institution.Length > 0 && !string.Equals(off.Institution, off.DisplayName, StringComparison.OrdinalIgnoreCase)) parts.Add(off.Institution);
            if (off.IbanLast4 is { } last && !off.DisplayName.Contains("…" + last, StringComparison.Ordinal)) parts.Add("…" + last);
            parts.Add(h.Plain("import.bank_off"));
            Add(ref h, off.BankAccountId, off.DisplayName, parts);
        }
        return [.. options, .. open, .. gone];
    }

    /// <summary>" · wird angelegt als Tagesgeld bei DKB": what an account made from the file is; the bank is "Bank unbekannt" when none is known.</summary>
    private static string MadeAs(ref Html h, string? kind, string? institution)
    {
        if (kind is null) return "";
        var text = " · " + h.Plain("import.made_as") + " " + h.Plain("kind." + kind);
        // the bank is always said: the one the account gets, or plainly that none is known
        return institution is { Length: > 0 } ? text + " " + h.Plain("import.at") + " " + institution : text + " · " + h.Plain("import.bank_unknown");
    }

    private void Dry(PageBody page, string here)
    {
        var d = _dry!;
        if (_changed) page.Add(new Notice("warn", new ProblemText(ImportFlow.Changed)));
        if (_changed && _job?.Result is ApplyResult { NotApplied.Count: > 0 } partial) page.Add(NotAppliedNotice(partial));
        if (_list is not null)
        {
            // one list further on: its own page of rows, back to the dry run
            var title = _show == DryRunView.Coming ? "import.coming" : _show == DryRunView.ProbablySame ? "import.probably_same" : "import.refused";
            page.Add(new El(Tag.H2, new T(title)).Class("section-title"));
            page.Add(_show == DryRunView.Coming ? Coming(_list) : List(_show, _list.Items, d, null, _list.Next));
            page.Add(new El(Tag.Div, new LinkButton(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", "dry")), "import.back_to_dry", false)).Class("form-actions"));
            return;
        }
        var refused = d.Counts.Refused.Values.Sum();
        page.Add(new NumberStrip("import.counts",
            new NumberBox(Ic.Plus, d.Counts.New, "import.count.new"), new NumberBox(Ic.Edit, d.Counts.Enriched, "import.count.enriched"),
            new NumberBox(Ic.Copy, d.Counts.ProbablySame, "import.count.probably_same"), new NumberBox(Ic.XCircle, refused, "import.count.refused")));
        if (refused > 0) page.Add(new Card("import.refused", List(DryRunView.Refused, d.Refused.Items, d, null, d.Refused.Next)) { Flush = true });
        List<IComponent> body = [];
        var apply = new List<IComponent>();
        if (d.Counts.ProbablySame > 0)
        {
            apply.Add(new El(Tag.P, new T("import.probably_same_hint")).Class("muted"));
            apply.Add(new Card("import.probably_same", List(DryRunView.ProbablySame, d.ProbablySame.Items, d, "keep", d.ProbablySame.Next)) { Flush = true });
        }
        for (var i = 0; i < d.Accounts.Count; i++)
        {
            apply.Add(new HiddenField("run." + i, d.Accounts[i].RunId.ToString("D")));
            apply.Add(new HiddenField("digest." + i, d.Accounts[i].Digest));
        }
        var n = d.Counts.New + d.Counts.Enriched;
        if (d.Accounts.Any(a => a.AccountId is null)) page.Add(new Card("import.made_title", new MadeList(d.Accounts.Where(a => a.AccountId is null).ToArray())));
        page.Add(new El(Tag.H2, new T("import.coming")).Class("section-title"));
        page.Add(Coming(d.Coming));
        List<IComponent> actions = [new LinkButton(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", _dry!.Format == ImportFile.Csv ? "dry" : "accounts")), "common.back", false)];
        if (n > 0 || d.Counts.ProbablySame > 0) actions.Add(new Button("import.apply", ButtonKind.Primary) { FormId = "apply", IconName = Ic.Check, Words = [("n", n.ToString(CultureInfo.InvariantCulture))] });
        else actions.Add(new Notice("", new T("import.none_coming.text")));
        page.Add(new Form(here, [.. apply, new El(Tag.Div, [.. actions]).Class("form-actions")]) { Id = "apply" });
    }

    private IComponent Coming(Page<ImportRowDto> coming)
    {
        var rows = coming.Items.Select(r => new ComingRow(r)).ToArray();
        var more = coming.Next is { } next ? new DayMore(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", "dry"), ("show", DryRunView.Coming), ("cursor", next))) : (DayMore?)null;
        return new DayList<ComingRow>(rows, static r => r.Day, "import.coming", static (ref Html h, ComingRow r) => h.Text(r.Title(ref h)))
        {
            Sub = static (ref Html h, ComingRow r) => r.Sub(ref h),
            Amount = static (ref Html h, ComingRow r) => MoneyText.Write(ref h, r.Amount, r.Row.Currency ?? ""),
            Lead = static (ref Html h, ComingRow r) => new Avatar(r.Name).Write(ref h),
            Today = _today,
            Earlier = more,
            Empty = new EmptyState(Ic.Inbox, "import.none_coming.title", "import.none_coming.text"),
            Id = "coming",
        };
    }

    /// <summary>A list of the dry run in the look of a table: the probably-same rows with a tick (taken in anyway), the refused rows with their reason.</summary>
    private IComponent List(string kind, IReadOnlyList<ImportRowDto> rows, DryRunDto d, string? tick, string? next)
    {
        Column<ImportRowDto>[] columns = kind == DryRunView.Refused
            ?
            [
                new("import.col.row", static (ref Html h, ImportRowDto r) => { if (r.Line is { } line) h.T("import.line", ("n", line.ToString(CultureInfo.InvariantCulture))); else h.Text(r.Counterparty.Length > 0 ? r.Counterparty : r.Purpose); }),
                new("import.col.reason", static (ref Html h, ImportRowDto r) => { if (r.Reason is { } reason && h.TryT("import.reason." + reason)) { } if (r.Text is { Length: > 0 } text) { h.Text(" · "); h.Text(text); } }) { OwnLine = true },
            ]
            :
            [
                new("import.col.keep", (ref Html h, ImportRowDto r) =>
                {
                    if (tick is null) return;
                    h.Open(Tag.Label); h.Class("check"u8);
                    h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, tick); h.Set(Attr.Value, r.RunId.ToString("D") + ":" + (r.Row ?? 0).ToString(CultureInfo.InvariantCulture));
                    h.Open(Tag.Span); h.Class("sr-only"u8); h.T("import.keep"); h.Close(Tag.Span);
                    h.Close(Tag.Label);
                }),
                new("import.col.row", static (ref Html h, ImportRowDto r) => h.Text(r.Counterparty.Length > 0 ? r.Counterparty : r.Purpose.Length > 0 ? r.Purpose : "")),
                new("import.col.day", static (ref Html h, ImportRowDto r) => { if (r.Day is { } day) h.Text(ImportAddress.Day(day)); }) { PhoneHide = true },
                new("import.col.amount", static (ref Html h, ImportRowDto r) => { if (r.Amount is { } amount) MoneyText.Write(ref h, ImportNumber.Parse(amount, ImportNumber.ThreeDigitTail.Decimal), r.Currency ?? ""); }) { End = true },
            ];
        var table = new Table<ImportRowDto>(rows, columns, "import.none_coming.title") { LabelKey = kind == DryRunView.Refused ? "import.refused" : "import.probably_same" };
        if (next is null) return table;
        return new El(Tag.Div, table, new LinkButton(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", "dry"), ("show", kind), ("cursor", next)), "import.more_rows", false) { Wide = true }).Class("stack");
    }
}

/// <summary>A row of the coming bookings: the day, the words and the amount as the day list writes them.</summary>
internal sealed class ComingRow(ImportRowDto row)
{
    public ImportRowDto Row => row;
    public DateOnly Day => row.Day ?? DateOnly.MinValue;
    public string Name => row.Counterparty.Length > 0 ? row.Counterparty : row.Purpose;
    public decimal Amount => row.Amount is { } a ? ImportNumber.Parse(a, ImportNumber.ThreeDigitTail.Decimal) : 0m;

    public string Title(ref Html h) => Name.Length > 0 ? Name : "";

    public void Sub(ref Html h)
    {
        if (row.Counterparty.Length > 0 && row.Purpose.Length > 0) { h.Text(row.Purpose); h.Text(" · "); }
        h.T(row.Outcome == Ingest.Enriches ? "import.count.enriched" : "import.count.new");
    }
}

/// <summary>The accounts of the file that are made when it is applied, each as "Name · wird angelegt als Tagesgeld bei DKB", or as a bank account that is turned on.</summary>
internal sealed class MadeList(IReadOnlyList<DryAccountDto> accounts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("list"u8);
        foreach (var a in accounts)
        {
            h.Open(Tag.Li); h.Class("row"u8);
            h.Open(Tag.Span); h.Class("row-main"u8);
            h.Open(Tag.Strong); h.Text(a.Name.Length > 0 ? a.Name : a.SourceKey); h.Close(Tag.Strong);
            h.Open(Tag.Span); h.Class("muted"u8); h.Text(" · ");
            if (a.BankAccountId is not null) h.T("import.turn_on");
            else
            {
                h.T("import.made_as"); h.Text(" "); h.Text(a.NewKind is { } kind ? h.Plain("kind." + kind) : "");
                if (a.NewInstitution is { Length: > 0 } inst) { h.Text(" "); h.T("import.at"); h.Text(" " + inst); }
                else { h.Text(" · "); h.T("import.bank_unknown"); }
            }
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
