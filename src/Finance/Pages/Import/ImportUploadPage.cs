using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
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
public sealed class ImportUploadPage(ReadJob readJob, ReadImportDryRun readDry, ReadImportRows readRows, ReadImportPairs readPairs, ReadImportRunRows readRunRows, ReadImportColumns readColumns, ReadBookingChoices choices, ReadAccounts readAccounts, ReadImportBankAccounts readBanks,
    StartImportUpload upload, StartImportMap map, StartImportApply apply, TimeProvider time, Zones zones) : Page
{
    /// <summary>The value of "Nicht übernehmen" in the choice list of Zuordnen: none of the file account's rows are taken in.</summary>
    private const string SkipChoice = "skip";
    private const int RowsOfAList = 50;
    private enum State { Job, Gone, Columns, Accounts, Dups, Dry, Applied }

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
    private bool _all;
    private const int PairsOfAPage = 10;
    private ImportPairs _pairs = new(0, []);
    private DupState[] _decisions = [];
    private string _digest = "";
    private int _from;
    private IReadOnlyList<ImportPair> _taken = [];
    private Guid? _runId;
    private ImportPairs? _runRows;
    private const int RunRowsOfAPage = 50;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        _back = ImportAddress.Back(c.Query("back"));
        _step = c.Query("step") ?? "";
        _show = c.Query("show") ?? "";
        _all = c.Query("all") == "1";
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
            _digest = DryRunView.DigestOf([.. _dry.Accounts.Select(a => (a.RunId, a.Digest))]);
            _decisions = DupDecisions.Decode(c.Query("dec"), _digest, _dry.Counts.ProbablySame);
            if (_step == ImportWizard.Dups)
            {
                // the probable doubles, a page of them with the booking each is probably the same as
                _state = State.Dups;
                _from = int.TryParse(c.Query("from"), NumberStyles.None, CultureInfo.InvariantCulture, out var from) ? from : 0;
                var pairs = await c.Run(readPairs, new ImportPairsQuery(_id, _from, PairsOfAPage, true));
                if (!pairs.Ok) { c.Fail(pairs.Error!); return; }
                _pairs = pairs.Value;
                if (_decisions.Length != _pairs.Total) _decisions = new DupState[_pairs.Total];
            }
            else if (_step != ImportWizard.Accounts)
            {
                _state = State.Dry;
                // the rows the person decided are new: they go into the apply
                if (_decisions.Any(x => x == DupState.New) && await c.Run(readPairs, new ImportPairsQuery(_id, 0, int.MaxValue, false)) is { Ok: true } every)
                    _taken = [.. every.Value.Items.Where(x => x.Index < _decisions.Length && _decisions[x.Index] == DupState.New)];
                if (_show == DryRunView.Refused && c.Query("cursor") is { Length: > 0 } cursor)
                {
                    var more = await c.Run(readRows, new ImportRowsQuery(_id, _show, cursor, RowsOfAList));
                    if (!more.Ok) { c.Fail(more.Error!); return; }
                    _list = more.Value;
                }
                // one account of the file opened: the bookings that come in for it, a page of them
                if (c.QueryGuid("run") is { } run && _dry.Accounts.Any(a => a.RunId == run))
                {
                    _runId = run;
                    _from = int.TryParse(c.Query("from"), NumberStyles.None, CultureInfo.InvariantCulture, out var skip) ? skip : 0;
                    var rows = await c.Run(readRunRows, new ImportRunRowsQuery(_id, run, _from, RunRowsOfAPage));
                    if (!rows.Ok) { c.Fail(rows.Error!); return; }
                    _runRows = rows.Value;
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
                    var skip = form.Get("map." + i) == SkipChoice;
                    var chosen = !skip && Guid.TryParse(form.Get("map." + i), out var g) ? g : (Guid?)null;
                    targets.Add(new SourceMapping(key, chosen, skip));
                    // a suggestion by name is only a suggestion: posting the step confirms it (the plan is made again without the mark)
                    changedAny |= skip != (form.Get("was." + i) == SkipChoice) || chosen != (Guid.TryParse(form.Get("was." + i), out var was) ? was : null) || form.Get("sug." + i) == "1";
                }
                if (!changedAny) return PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Dups)));
                var started = await c.Run(map, new ImportMapIn(id, [.. targets]));
                return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Dups), ("job", started.Value.ToString("D")))) : PageResult.Again(Visible(started.Error!));
            }
            case "dups":
            {
                var digest = form.Get("digest") ?? "";
                var count = int.TryParse(form.Get("n"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 1_000_000 ? n : 0;
                var from = int.TryParse(form.Get("from"), NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : 0;
                var states = DupDecisions.Decode(form.Get("dec"), digest, count);
                var pick = form.Get("pick") ?? "";
                string Dups(int at) => ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Dups), ("from", at.ToString(CultureInfo.InvariantCulture)), ("dec", DupDecisions.Encode(digest, states)));
                if (pick == "all:same")
                {
                    for (var i = 0; i < states.Length; i++) if (states[i] == DupState.Open) states[i] = DupState.Same;
                    return PageResult.Redirect(Dups(from));
                }
                if (pick == "next")
                {
                    // the next page of rows; after the last, Prüfen, but only when every row is decided
                    if (from + PairsOfAPage < count) return PageResult.Redirect(Dups(from + PairsOfAPage));
                    return DupDecisions.Open(states) > 0 ? PageResult.Again(Error.Invalid("import.dups_open", "Decide every row first.")) : PageResult.Redirect(ImportAddress.To("/settings/import/" + id.ToString("D"), back, ("step", ImportWizard.Review), ("dec", DupDecisions.Encode(digest, states))));
                }
                var parts = pick.Split(':');
                var index = -1;
                if (parts.Length == 2 && parts[1] is "same" or "new" && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at < states.Length)
                {
                    index = at;
                    states[index] = parts[1] == "same" ? DupState.Same : DupState.New;
                }
                return PageResult.Redirect(Dups(from) + (index >= 0 ? "#pair-" + index.ToString(CultureInfo.InvariantCulture) : ""));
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
            State.Dups => ImportWizard.Dups,
            State.Dry => ImportWizard.Review,
            State.Applied => ImportWizard.Review,
            _ => _step is ImportWizard.Review or ImportWizard.Dups or ImportWizard.Accounts ? _step : "file",
        };
        page.Add(ImportAddress.Steps(current, csv, _back, _state is State.Dups or State.Dry or State.Accounts or State.Applied or State.Job && _step.Length > 0 ? _id.ToString("D") : null, _dry?.Counts.ProbablySame > 0, _dry?.Counts.ProbablySame > 0 ? DupDecisions.Encode(_digest, _decisions) : null));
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
            case State.Dups: Doubles(page, here); break;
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
        page.Add(new Card("import.columns", new Form(here, [.. fields, account]) { Id = "columns" }));
        page.Add(new FootBar(null, new LinkButton(ImportAddress.To("/settings/import", _back), "common.back", false) { IconName = Ic.Left }, new Button("common.next") { IconName = Ic.Right, FormId = "columns" }));
    }

    /// <summary>
    /// Zuordnen: only the accounts of the file that Finanzen did not find for sure are asked (<see cref="ImportWizard.IsSure"/>); the found ones post their choice in hidden fields, so the next plan knows them. With <c>all=1</c> every account is a
    /// question (to change one that was found). Each question is a row (the file's name, how many bookings in which period), the base's choice list with the proposal chosen and badged, and one line of why.
    /// </summary>
    private void Accounts(PageBody page, string here)
    {
        var d = _dry!;
        List<IComponent> hidden = [], questions = [];
        for (var i = 0; i < d.Accounts.Count; i++)
        {
            var (a, i0) = (d.Accounts[i], i);
            var stored = a.Skipped ? SkipChoice : (a.AccountId ?? a.BankAccountId)?.ToString() ?? "";
            var chosen = stored;
            // a match whose account keeps another currency is never proposed: the amounts would be wrong (seen live, 15 Dec 2026: a EUR file account matched by its identifier to an IDR account); "Nicht übernehmen" is the proposal then
            if (Guid.TryParse(chosen, out var proposed) && ImportWizard.CurrencyDiffers(a.Currency, _accounts.FirstOrDefault(x => x.Id == proposed)?.Currency)) chosen = SkipChoice;
            hidden.Add(new HiddenField("key." + i, a.SourceKey));
            hidden.Add(new HiddenField("was." + i, stored));
            if (AccountMatching.IsSuggestion(a.MatchedBy)) hidden.Add(new HiddenField("sug." + i, "1"));
            if (!_all && !_asked.Any(x => ReferenceEquals(x, a))) hidden.Add(new HiddenField("map." + i, chosen));
            else questions.Add(new Piece((ref Html h) => WriteAsk(ref h, a, i0, chosen)));
        }
        var found = d.Accounts.Count - _asked.Count;
        List<IComponent> body = [new Notice("accent", new Piece((ref Html h) =>
        {
            h.Open(Tag.B);
            if (_asked.Count == 0) h.T("import.found_all", ("total", Fmt.Number(ref h, d.Accounts.Count, 0)));
            else h.T("import.found_some", ("n", Fmt.Number(ref h, found, 0)), ("total", Fmt.Number(ref h, d.Accounts.Count, 0)));
            h.Close(Tag.B); h.Text(" ");
            if (_asked.Count == 0) h.T("import.found_all_text");
            else { h.T("import.found_asked", ("asked", Fmt.Number(ref h, _asked.Count, 0))); h.Text(" "); h.T("import.found_rest"); }
        }))];
        if (questions.Count > 0) body.Add(new Card("import.ask_title", new El(Tag.Ul, [.. questions]).Class("list")));
        if (!_all && found > 0) body.Add(new El(Tag.Div, new LinkButton(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Accounts), ("all", "1")), "import.show_all", ButtonKind.Quiet)).Class("form-actions"));
        page.Add(new Form(here, [.. hidden, new El(Tag.Div, [.. body]).Class("stack")]) { Id = "accounts" });
        page.Add(new FootBar(null, new LinkButton(ImportAddress.To("/settings/import", _back), "common.back", false) { IconName = Ic.Left }, new Button("common.next") { IconName = Ic.Right, FormId = "accounts" }));
    }

    /// <summary>One question of Zuordnen: the file's account (name, "N Buchungen · period"), the choice list with the proposal chosen and badged "Vorschlag", why in one line, and a warning when the account chosen has another currency.</summary>
    private void WriteAsk(ref Html h, DryAccountDto a, int i, string chosen)
    {
        var target = Guid.TryParse(chosen, out var id) ? _accounts.FirstOrDefault(x => x.Id == id)?.Currency : null;
        var differs = ImportWizard.CurrencyDiffers(a.Currency, target);
        var rows = ImportWizard.Rows(a.Counts);
        h.Open(Tag.Li); h.Class("stack"u8);
        h.Open(Tag.Div); h.Class("row"u8); h.Class("wrap"u8);
        new Lead(Ic.Help).Write(ref h);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Text(a.Name.Length > 0 ? a.Name : a.SourceKey); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8);
        h.T("import.ask_meta", ("n", Fmt.Number(ref h, rows, 0)));
        if (a.From is { } from && a.To is { } to) { h.Text(" · "); h.Text(Days.Shown(ref h, from)); if (to != from) { h.Text(" – "); h.Text(Days.Shown(ref h, to)); } }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        var found = (a.AccountId ?? a.BankAccountId) is { } fid ? _accounts.FirstOrDefault(x => x.Id == fid)?.Currency : null;
        var reason = differs ? h.Plain("import.why.currency")
            : chosen is "" or SkipChoice && ImportWizard.CurrencyDiffers(a.Currency, found) ? h.Plain("import.why.currency_new").Replace("{account}", found, StringComparison.Ordinal)
            : chosen == SkipChoice ? h.Plain("import.why.skip")
            : chosen.Length == 0 ? (a.IbanLast4 is { } last ? h.Plain("import.why.new_iban").Replace("{last4}", last, StringComparison.Ordinal) : h.Plain("import.why.new"))
            : a.MatchedBy == AccountMatching.ByName ? h.Plain("import.why.name")
            : a.MatchedBy is { } by && h.Plain("import.by." + by) is { Length: > 0 } how ? h.Plain("import.why.found").Replace("{how}", how, StringComparison.Ordinal) : null;
        new NamedSelect("map." + i, h.Plain("import.belongs_to"), Options(ref h, a, chosen), chosen, reason) { Search = true }.Write(ref h);
        if (differs) new Notice("warn", new Piece((ref Html w) => w.T("import.currency_differs", ("file", a.Currency ?? ""), ("account", target ?? "")))).Write(ref h);
        h.Close(Tag.Li);
    }

    /// <summary>
    /// What a file's account can go to: a new account (named as it would be made), or one of the person's, each as "Name · Bank · …1234 · balance", a part that is missing left out.
    /// </summary>
    private Choice[] Options(ref Html h, DryAccountDto file, string chosen)
    {
        // the name is the line, what it is (bank, kind, …1234, balance) the second line below it; free accounts first, those another row already goes to last with a badge (decision 764, the owner's wish 15 Dec)
        var made = h.Plain("import.new_account") + ": " + (file.Name.Length > 0 ? file.Name : "…") + (file.Currency is { } cur ? " (" + cur + ")" : "");
        var madeAs = MadeAs(ref h, file.NewKind, file.NewInstitution);
        var proposal = h.Plain("import.badge_proposal");
        var options = new List<Choice> { new(SkipChoice, "", Text: h.Plain("import.skip"), Sub: h.Plain("import.skip_sub"), Badge: chosen == SkipChoice ? proposal : null), new("", "", Text: made, Sub: madeAs.Length > 3 ? madeAs[3..] : null, Badge: chosen.Length == 0 ? proposal : null) };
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
            else open.Add(new Choice(id.ToString(), "", Text: name, Sub: parts.Count > 0 ? string.Join(" · ", parts) : null, Group: free, Badge: id.ToString() == chosen ? proposal : null));
        }
        foreach (var x in _accounts)
        {
            var known = _accountList.FirstOrDefault(a => a.Id == x.Id);
            List<string> parts = [];
            // the list says where the account's currency is not the file's (no script is needed to see it)
            if (ImportWizard.CurrencyDiffers(file.Currency, x.Currency)) parts.Add(h.Plain("import.currency") + " " + x.Currency);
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

    /// <summary>Where "Zurück" of Prüfen leads: the doubles (with what was decided) when there are any, else Zuordnen (a CSV chose its account with its columns: the start page).</summary>
    private string BackAddress() =>
        _dry!.Counts.ProbablySame > 0 ? ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Dups), ("dec", DupDecisions.Encode(_digest, _decisions)))
        : _dry.Format == ImportFile.Csv ? ImportAddress.To("/settings/import", _back)
        : ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Accounts));

    /// <summary>
    /// Doppelte: one entry per row of the file that is probably there already, the row and the stored booking side by side (day, amount, who, purpose, account; what differs is tinted), a line that says what is equal and what is not, and the two answers
    /// "= Dieselbe" (skip it) and "+ Neu" (take it in). The answers are submit buttons, so it works without script; each leaves the decisions in the address (<see cref="DupDecisions"/>), and the chosen sign is on the row's dot.
    /// </summary>
    private void Doubles(PageBody page, string here)
    {
        var open = DupDecisions.Open(_decisions);
        var total = _pairs.Total;
        List<IComponent> rows = [];
        foreach (var pair in _pairs.Items)
        {
            var (p, state) = (pair, pair.Index < _decisions.Length ? _decisions[pair.Index] : DupState.Open);
            rows.Add(new Piece((ref Html h) => WritePair(ref h, p, state)));
        }
        var up = _from > 0 ? ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Dups), ("from", Math.Max(0, _from - PairsOfAPage).ToString(CultureInfo.InvariantCulture)), ("dec", DupDecisions.Encode(_digest, _decisions))) : null;
        var down = _from + PairsOfAPage < total ? ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Dups), ("from", (_from + PairsOfAPage).ToString(CultureInfo.InvariantCulture)), ("dec", DupDecisions.Encode(_digest, _decisions))) : null;
        var next = new Button("common.next") { IconName = Ic.Right, FormId = "dups", Name = "pick", Value = "next" };
        List<IComponent> body =
        [
            new Notice(open > 0 ? "accent" : "ok", new Piece((ref Html h) =>
            {
                h.Open(Tag.B);
                if (open > 0) h.T("import.dups_open_count", ("open", Fmt.Number(ref h, open, 0)), ("total", Fmt.Number(ref h, total, 0)));
                else h.T("import.dups_all_decided");
                h.Close(Tag.B); h.Text(" ");
                h.T(open > 0 ? "import.dups_compare" : "import.dups_go_on");
            })),
            new Card("import.dups_title",
                new El(Tag.P, new T("import.dups_hint")).Class("muted"),
                new El(Tag.Ul, [.. rows]).Class("list"),
                new El(Tag.Div, open > 0 ? new Button("import.dups_all_same", ButtonKind.Outline) { FormId = "dups", Name = "pick", Value = "all:same" } : new Piece((ref Html h) => { })).Class("form-actions")),
        ];
        if (up is not null || down is not null) body.Add(new El(Tag.Div, [.. up is not null ? new IComponent[] { new LinkButton(up, "import.dups_earlier", ButtonKind.Quiet) { IconName = Ic.Left } } : [], .. down is not null ? new IComponent[] { new LinkButton(down, "import.dups_more", ButtonKind.Quiet) { IconName = Ic.Right } } : []]).Class("form-actions"));
        var undo = ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Accounts));
        page.Add(new Form(here, [new HiddenField("digest", _digest), new HiddenField("n", total.ToString(CultureInfo.InvariantCulture)), new HiddenField("from", _from.ToString(CultureInfo.InvariantCulture)),
            new HiddenField("dec", DupDecisions.Encode(_digest, _decisions)), new El(Tag.Div, [.. body]).Class("stack")]) { Id = "dups" });
        page.Add(new FootBar(new Piece((ref Html h) => { if (open > 0) h.T("import.dups_open_short", ("open", Fmt.Number(ref h, open, 0))); }),
            new LinkButton(_dry!.Format == ImportFile.Csv ? ImportAddress.To("/settings/import", _back) : undo, "common.back", false) { IconName = Ic.Left }, next));
    }

    private static readonly (string Key, int Field)[] PairFields = [("import.pair.day", 0), ("import.pair.amount", 1), ("import.pair.who", 2), ("import.pair.purpose", 3), ("import.pair.account", 4)];

    private void WritePair(ref Html h, ImportPair pair, DupState state)
    {
        var f = pair.File;
        var run = _dry!.Accounts.FirstOrDefault(a => a.RunId == f.RunId);
        var target = run?.AccountId is { } id ? _accounts.FirstOrDefault(a => a.Id == id)?.Name : null;
        var file = new string[5];
        var stored = new string?[5];
        var amount = f.Amount is { } a0 ? ImportNumber.Parse(a0, ImportNumber.ThreeDigitTail.Decimal) : 0m;
        file[0] = f.Day is { } day ? Days.Shown(ref h, day) : "–";
        file[1] = MoneyText.Signed(ref h, amount, f.Currency ?? "");
        (file[2], file[3], file[4]) = (f.Counterparty, f.Purpose, target ?? (run is not null && run.Name.Length > 0 ? run.Name : run?.SourceKey ?? ""));
        if (pair.Existing is { } e)
            stored = [e.Day is { } d0 ? Days.Shown(ref h, d0) : "–", MoneyText.Signed(ref h, ImportNumber.Parse(e.Amount, ImportNumber.ThreeDigitTail.Decimal), e.Currency), e.Counterparty, e.Purpose, e.Account];
        // the account is compared by identity (the shown text of the file's account and of the stored one differ), who and why by their text without case, spaces and punctuation
        var sameAccount = run?.AccountId is { } runAccount && pair.Existing?.AccountId == runAccount;
        var differs = PairFields.Select(x => x.Field switch
        {
            4 when sameAccount => false,
            2 => Counterparty.Normalise(file[2] ?? "") != Counterparty.Normalise(stored[2] ?? ""),
            3 => Ingest.PurposeNorm(file[3] ?? "") != Ingest.PurposeNorm(stored[3] ?? ""),
            _ => !string.Equals((file[x.Field] ?? "").Trim(), (stored[x.Field] ?? "").Trim(), StringComparison.OrdinalIgnoreCase),
        }).ToArray();
        var who = f.Counterparty.Length > 0 ? f.Counterparty : f.Purpose;
        h.Open(Tag.Li); h.Class("stack"u8); h.Set(Attr.Id, "pair-" + pair.Index.ToString(CultureInfo.InvariantCulture));
        h.Open(Tag.Div); h.Class("row"u8); h.Class("wrap"u8);
        // the dot carries the answer: "=" the same, "+" new, the copy sign while it is open
        h.Open(Tag.Span); h.Class("dot"u8); if (state != DupState.Open) h.Class("c"u8);
        if (state == DupState.Open) Icon.Write(ref h, Ic.Copy); else { h.Open(Tag.B); h.Text(state == DupState.Same ? "=" : "+"); h.Close(Tag.B); }
        h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Text(who); h.Text(" · "); h.Text(file[1]); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8);
        var names = new string[PairFields.Length];
        for (var i = 0; i < names.Length; i++) names[i] = h.Plain(PairFields[i].Key);
        var same = string.Join(", ", names.Where((x, i) => !differs[i]));
        var other = string.Join(", ", names.Where((x, i) => differs[i]));
        if (other.Length == 0) h.T("import.pair.all_same"); else h.T("import.pair.diff", ("same", same.Length > 0 ? same : "–"), ("other", other));
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("pair"u8);
        h.Open(Tag.Span); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("pair-head"u8); h.T("import.pair.file"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("pair-head"u8); h.T("import.pair.stored"); h.Close(Tag.Span);
        foreach (var (key, field) in PairFields)
        {
            h.Open(Tag.Span); h.Class("pair-key"u8); h.T(key); h.Close(Tag.Span);
            foreach (var text in new[] { file[field], stored[field] ?? "–" })
            {
                h.Open(Tag.Span); if (differs[field]) h.Class("pair-diff"u8); h.Text(text.Length > 0 ? text : "–"); h.Close(Tag.Span);
            }
        }
        h.Close(Tag.Div);
        if (pair.More > 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("import.pair.more", ("n", Fmt.Number(ref h, pair.More, 0))); h.Close(Tag.P); }
        h.Open(Tag.Div); h.Class("pair-choice"u8);
        foreach (var (answer, glyph, label) in new[] { (DupState.Same, "=", "import.pair.same"), (DupState.New, "+", "import.pair.new") })
        {
            h.Open(Tag.Button); h.Class("btn"u8); h.Class(state == answer ? "go"u8 : "outline"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.FormId, "dups");
            h.Set(Attr.NameOf, "pick"); h.Set(Attr.Value, pair.Index.ToString(CultureInfo.InvariantCulture) + ":" + (answer == DupState.Same ? "same" : "new"));
            h.Set(Attr.AriaPressed, state == answer ? "true" : "false");
            h.Open(Tag.B); h.Text(glyph); h.Close(Tag.B); h.Text(" "); h.T(label);
            h.Close(Tag.Button);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Li);
    }

    /// <summary>
    /// Prüfen: what the file does, in numbers and per account, and nothing is stored until "übernehmen". The notice says how many bookings come in new and how many are there already; each account is one row (the account in Finanzen in bold, where
    /// the rows came from, how many were there, how it was recognised, the balance only when it would change the account, "+N" at the end) that opens the new bookings of that account. The bar at the foot has "Zurück" and "N übernehmen".
    /// </summary>
    private void Dry(PageBody page, string here)
    {
        var d = _dry!;
        if (_changed) page.Add(new Notice("warn", new ProblemText(ImportFlow.Changed)));
        if (_changed && _job?.Result is ApplyResult { NotApplied.Count: > 0 } partial) page.Add(NotAppliedNotice(partial));
        var n = d.Counts.New + d.Counts.Enriched + _taken.Count;
        var overview = ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Review), ("dec", DupDecisions.Encode(_digest, _decisions)));
        if (_runRows is not null && _runId is { } runId)
        {
            Run(page, d.Accounts.First(a => a.RunId == runId), overview);
        }
        else if (_list is not null)
        {
            // one list further on: its own page of rows, back to the review
            page.Add(new El(Tag.H2, new T("import.refused")).Class("section-title"));
            page.Add(Refused(_list.Items, _list.Next));
        }
        else Overview(page, n, overview);
        var apply = new List<IComponent>();
        // the rows that were decided "new" in Doppelte go in with the apply (a row left open there counts as the same and stays out)
        foreach (var x in _taken) apply.Add(new HiddenField("keep", x.File.RunId.ToString("D") + ":" + (x.File.Row ?? 0).ToString(CultureInfo.InvariantCulture)));
        for (var i = 0; i < d.Accounts.Count; i++)
        {
            apply.Add(new HiddenField("run." + i, d.Accounts[i].RunId.ToString("D")));
            apply.Add(new HiddenField("digest." + i, d.Accounts[i].Digest));
        }
        page.Add(new Form(here, [.. apply]) { Id = "apply" });
        var back = new LinkButton(_runRows is not null || _list is not null ? overview : BackAddress(), "common.back", false) { IconName = Ic.Left };
        page.Add(n > 0
            ? new FootBar(null, back, new Button("import.apply", ButtonKind.Primary) { FormId = "apply", IconName = Ic.Check, Words = [("n", n.ToString(CultureInfo.InvariantCulture))] })
            : new FootBar(new T("import.none_coming.title"), back));
    }

    private void Overview(PageBody page, int n, string overview)
    {
        var d = _dry!;
        var fresh = d.Counts.New + _taken.Count;
        var refused = d.Counts.Refused.Values.Sum();
        var there = ImportWizard.Rows(d.Counts) - fresh - refused;
        page.Add(new Notice(n > 0 ? "ok" : "", new Piece((ref Html h) =>
        {
            if (n == 0) { h.Open(Tag.B); h.T("import.none_coming.title"); h.Close(Tag.B); h.Text(" "); h.T("import.none_coming.text"); return; }
            h.Open(Tag.B); h.T("import.review_new", ("n", Fmt.Number(ref h, fresh, 0))); h.Close(Tag.B); h.Text(" ");
            h.T("import.review_there", ("m", Fmt.Number(ref h, there, 0))); h.Text(" ");
            if (d.Counts.Enriched > 0) { h.T("import.review_enriched", ("e", Fmt.Number(ref h, d.Counts.Enriched, 0))); h.Text(" "); }
            h.T("import.review_nothing_saved");
        })));
        List<IComponent> rows = [];
        for (var i = 0; i < d.Accounts.Count; i++)
        {
            var a = d.Accounts[i];
            rows.Add(new Piece((ref Html h) => AccountRow(ref h, a, overview)));
        }
        page.Add(new Card("import.per_account", new El(Tag.Ul, [.. rows]).Class("list"), new El(Tag.P, new T("import.per_account_hint")).Class("muted")));
        if (refused > 0) page.Add(new Card("import.refused", Refused(d.Refused.Items, d.Refused.Next)) { Flush = true });
    }

    /// <summary>One account of the file as a row: the account of Finanzen, where its rows came from and how it was recognised, the balance when it would change the account, and "+N"; the whole row opens the new bookings of that account.</summary>
    private void AccountRow(ref Html h, DryAccountDto a, string overview)
    {
        var target = a.AccountId is { } id ? _accounts.FirstOrDefault(x => x.Id == id) : null;
        var asNew = a.AccountId is null && !a.Skipped;
        var fileName = a.Name.Length > 0 ? a.Name : a.SourceKey;
        if (a.Skipped)
        {
            // "Nicht übernehmen": the account stays in the list with +0 so it is plain that its rows are left out
            h.Open(Tag.Li);
            h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Accounts), ("all", "1")));
            new Lead(Ic.XCircle, "d").Write(ref h);
            h.Open(Tag.Div); h.Class("g"u8);
            h.Open(Tag.Span); h.Class("rn"u8); h.Open(Tag.Strong); h.Text(fileName); h.Close(Tag.Strong); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("rm"u8); h.T("import.review_skipped"); h.Close(Tag.Span);
            h.Close(Tag.Div);
            h.Open(Tag.Span); h.Class("money"u8); h.Class("zero"u8); h.Text("+0"); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Close(Tag.Li);
            return;
        }
        var name = target?.Name ?? (a.BankAccountId is not null ? fileName : h.Plain("import.new_account_named").Replace("{name}", fileName, StringComparison.Ordinal));
        var taken = _taken.Count(x => x.File.RunId == a.RunId);
        var plus = a.Counts.New + taken;
        var refused = a.Counts.Refused.Values.Sum();
        var total = ImportWizard.Rows(a.Counts);
        var there = total - plus - refused;
        var link = ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Review), ("run", a.RunId.ToString("D")), ("dec", DupDecisions.Encode(_digest, _decisions)));
        h.Open(Tag.Li);
        h.Open(Tag.A); h.Class("row"u8); h.Class("wrap"u8); h.Set(Attr.Href, link);
        new Lead(asNew ? Ic.Plus : Ic.Check, "c").Write(ref h);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.Open(Tag.Strong); h.Text(name); h.Close(Tag.Strong); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8);
        h.T("import.review_from", ("file", fileName), ("total", Fmt.Number(ref h, total, 0)), ("there", Fmt.Number(ref h, there, 0)));
        if (refused > 0) { h.Text(" · "); h.T("import.review_refused", ("k", Fmt.Number(ref h, refused, 0))); }
        if (asNew) { h.Text(" · "); if (a.BankAccountId is not null) h.T("import.turn_on"); else h.Text(h.Plain("import.made_as") + " " + (a.NewKind is { } kind ? h.Plain("kind." + kind) : "")); }
        else if (a.MatchedBy is { } by && h.Plain("import.review.by." + by) is { Length: > 0 } how) { h.Text(" · "); h.T("import.review_found", ("how", how)); }
        else { h.Text(" · "); h.T("import.review_found", ("how", h.Plain("import.review.by.chosen"))); }
        h.Close(Tag.Span);
        // the balance only when the file's figure would change the account
        if (a.Balance is { Outcome: "new" } b)
        {
            h.Open(Tag.Span); h.Class("rm"u8);
            h.T("import.balance.new", ("amount", MoneyText.Shown(ref h, ImportNumber.Parse(b.Amount, ImportNumber.ThreeDigitTail.Decimal), b.Currency)), ("day", Days.Shown(ref h, b.AsOf)));
            h.Close(Tag.Span);
        }
        if (ImportWizard.CurrencyDiffers(a.Currency, target?.Currency))
        {
            h.Open(Tag.Span); h.Class("rm"u8); h.T("import.currency_differs", ("file", a.Currency ?? ""), ("account", target?.Currency ?? "")); h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Span); h.Class("money"u8); h.Class(plus > 0 ? "in"u8 : "zero"u8); h.Text("+" + Fmt.Number(ref h, plus, 0)); h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Close(Tag.Li);
    }

    /// <summary>One account's page: the bookings that come in new for it (those decided "new" in Doppelte first), a page of them with "Weitere".</summary>
    private void Run(PageBody page, DryAccountDto a, string overview)
    {
        var rows = _runRows!;
        var target = a.AccountId is { } id ? _accounts.FirstOrDefault(x => x.Id == id)?.Name : null;
        page.Add(new El(Tag.H2, new Piece((ref Html h) => h.Text(target ?? (a.Name.Length > 0 ? a.Name : a.SourceKey)))).Class("section-title"));
        var items = new List<ImportRowDto>();
        if (_from == 0) items.AddRange(_taken.Where(x => x.File.RunId == a.RunId).Select(x => x.File));
        items.AddRange(rows.Items.Select(x => x.File));
        var next = _from + RunRowsOfAPage < rows.Total ? ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Review), ("run", a.RunId.ToString("D")), ("from", (_from + RunRowsOfAPage).ToString(CultureInfo.InvariantCulture)), ("dec", DupDecisions.Encode(_digest, _decisions))) : null;
        page.Add(Coming(items, next));
    }

    private IComponent Coming(IReadOnlyList<ImportRowDto> items, string? moreHref)
    {
        var rows = items.Select(r => new ComingRow(r)).ToArray();
        return new DayList<ComingRow>(rows, static r => r.Day, "import.coming", static (ref Html h, ComingRow r) => h.Text(r.Title(ref h)))
        {
            Sub = static (ref Html h, ComingRow r) => r.Sub(ref h),
            Amount = static (ref Html h, ComingRow r) => MoneyText.Write(ref h, r.Amount, r.Row.Currency ?? ""),
            Lead = static (ref Html h, ComingRow r) => new Avatar(r.Name).Write(ref h),
            Today = _today,
            Earlier = moreHref is null ? null : new DayMore(moreHref),
            Empty = new EmptyState(Ic.Inbox, "import.none_coming.title", "import.none_coming.text"),
            Id = "coming",
        };
    }

    /// <summary>The rows the reader refused, one line each with its reason (a list, not a table: it stands on a phone, too); "Weitere" when there are more.</summary>
    private IComponent Refused(IReadOnlyList<ImportRowDto> rows, string? next)
    {
        var lines = rows.Select(r => (IComponent)new ListRow(new Lead(Ic.XCircle, "d"),
            new Piece((ref Html h) => { if (r.Line is { } line) h.T("import.line", ("n", line.ToString(CultureInfo.InvariantCulture))); else h.Text(r.Counterparty.Length > 0 ? r.Counterparty : r.Purpose); }),
            new Piece((ref Html h) => { if (r.Reason is { } reason && h.TryT("import.reason." + reason)) { } if (r.Text is { Length: > 0 } text) { h.Text(" · "); h.Text(text); } }))).ToArray();
        var list = new RowList(lines);
        return next is null ? list : new El(Tag.Div, list, new LinkButton(ImportAddress.To("/settings/import/" + _id.ToString("D"), _back, ("step", ImportWizard.Review), ("show", DryRunView.Refused), ("cursor", next)), "import.more_rows", false) { Wide = true }).Class("stack");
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
