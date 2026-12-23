using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Jetzt aktualisieren" of a bank connection (a row's menu or button): starts the read beside the request and leads to the page that shows it (<see cref="BankReadPage"/>). It reads now with the person's own browser headers; it bypasses the cadence,
/// never the rest after a rate limit (ARCHITECTURE 6.8).
/// </summary>
[Page("/settings/banks/{id:guid}/refresh", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class BankRefreshPage(StartBankRead start) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(start, new BankReadStart(c.RouteGuid("id"), null, PsuContext.Of(c.Request.HttpContext)));
        return started.Ok ? PageResult.Redirect($"/settings/banks/read/{started.Value.Job}") : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) { }
}

/// <summary>
/// "Alle aktualisieren" of a group on Konten: starts the read of each bank connection posted (one <c>id</c> field each) beside the request, one job each, and leads to the page that shows them all (<see cref="BankReadsPage"/>); with one connection it
/// is the page of that read. Each read is started the way <see cref="BankRefreshPage"/> starts it, so the lock of a connection still keeps the same bank from being read twice at once. The person comes back to <c>back</c> (Konten).
/// </summary>
[Page("/settings/banks/refresh", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class BankRefreshManyPage(StartBankRead start) : Page
{
    private const int Most = 12;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = form.Get("back") is { Length: > 0 } given && RequestChecks.IsLocalPath(given) ? given : "/settings/banks";
        var psu = PsuContext.Of(c.Request.HttpContext);
        var jobs = new List<Guid>();
        Error? first = null;
        foreach (var id in form.GetAll("id").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(Most))
        {
            var started = await c.Run(start, new BankReadStart(id, null, psu));
            if (started.Ok) jobs.Add(started.Value.Job); else first ??= started.Error;
        }
        if (jobs.Count == 0) return first is null ? PageResult.Redirect(back) : PageResult.Fail(first);
        var to = jobs.Count == 1 ? $"/settings/banks/read/{jobs[0]}" : "/settings/banks/reads?jobs=" + string.Join(',', jobs);
        return PageResult.Redirect(to + (to.Contains('?') ? "&" : "?") + "back=" + Uri.EscapeDataString(back));
    }

    public override void Define(PageBody page) { }
}

/// <summary>The reads a group's refresh started, one card each with the bank's name, each following its own read live and leading back to where the person started.</summary>
[Page("/settings/banks/reads", FinanzenHost.Perm.Read)]
public sealed class BankReadsPage(ReadBankRead read, ReadBanks banks) : Page
{
    private readonly List<(Guid Job, string Bank, BankReadView View)> _reads = [];
    private string _back = "/settings/banks";

    public override async ValueTask Load(PageContext c)
    {
        _back = BankPageParts.Back(c);
        var jobs = (c.Query("jobs") ?? "").Split(',').Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(12).ToList();
        var names = await c.Run(banks, new None());
        foreach (var job in jobs)
        {
            var result = await c.Run(read, new ById(job));
            if (!result.Ok) continue;
            var name = names.Ok ? names.Value.Connections.FirstOrDefault(x => x.Id == result.Value.ConnectionId)?.Institution ?? "" : "";
            _reads.Add((job, name, result.Value));
        }
        if (_reads.Count == 0) c.Redirect(_back);
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.read.title").Back(_back).Layout("narrow stack");
        foreach (var (job, bank, view) in _reads)
            page.Add(new Card(null,
                new BlockTitle(new Text(bank)),
                new LiveRegion(BankReads.Region, $"/settings/banks/read/{job}/state?back={Uri.EscapeDataString(_back)}", $"/api/live/bank/read/{job}", new BankReadBody(view, job, _back))));
    }
}

/// <summary>What a read says while it runs and when it has ended: the step it is on, the account it is at of how many, then how it ended in the person's words and where to go on. One component for the page and for the part that asks again.</summary>
internal sealed class BankReadBody(BankReadView view, Guid job, string back) : IComponent
{
    public void Write(ref Html h)
    {
        if (view.State == "running")
        {
            h.Open(Tag.Div); h.Class("bank-reading"u8); h.Set(Attr.Role, "status");
            h.Open(Tag.P); h.Class("bank-step"u8);
            var (done, total) = ((int)Math.Max(view.Done, 0), (int)Math.Max(view.Total, view.Done));
            if (view.Step == "accounts" && total > 0) h.T("banks.read.account", ("n", done), ("total", total));
            else h.T("banks.read.connecting");
            h.Close(Tag.P);
            new Meter(done, total) { LabelKey = "banks.read.title" }.Write(ref h);
            // the link that asks again is for a page without script: it leaves with the live region when the read ends
            h.Open(Tag.P); h.Class("muted"u8);
            new QuietLink($"/settings/banks/read/{job}?back={Uri.EscapeDataString(back)}", "banks.read.refresh").Write(ref h);
            h.Close(Tag.P);
            h.Close(Tag.Div);
            return;
        }
        var tan = view.Summary?.ErrorCode == "bank.tan_needed" || view.Error?.Code == "bank.tan_pending";
        if (view.Summary is { } summary) Summary(ref h, summary); else new Notice("danger", new ErrorWords(view.Error!.Code)).Write(ref h);
        h.Open(Tag.Div); h.Class("cluster"u8); h.Class("end"u8);
        if (tan && view.ConnectionId is { } id) new LinkButton($"/settings/banks/{id}/tan", "banks.action.tan", ButtonKind.Primary) { IconName = Ic.Lock }.Write(ref h);
        new LinkButton(back, "banks.read.back", tan ? ButtonKind.Quiet : ButtonKind.Primary) { IconName = Ic.Left }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>How a finished read says it went: how many new bookings, or why it failed or was only partial.</summary>
    private static void Summary(ref Html h, SyncSummary s)
    {
        var added = s.Counts.ValueKind == System.Text.Json.JsonValueKind.Object && s.Counts.TryGetProperty("new", out var n) && n.TryGetInt32(out var count) ? count : 0;
        if (s.Result == "failed") { new Notice("danger", new ErrorWords(s.ErrorCode ?? "bank.sync_failed")).Write(ref h); return; }
        if (s.Result == "partial") { new Notice("warn", new Partial(s.Counts)).Write(ref h); return; }
        new Notice("ok", added > 0 ? new Plural("banks.refreshed", added) : new T("banks.refreshed_none")).Write(ref h);
    }

    private sealed class ErrorWords(string code) : IComponent
    {
        public void Write(ref Html h) { if (!h.TryT("err." + code)) h.T("err.bank.sync_failed"); }
    }

    private sealed class Plural(string key, int n) : IComponent
    {
        public void Write(ref Html h) => h.Plural(key, n);
    }

    /// <summary>"Teilweise gelesen" with the first reason a read was only partial (<c>bank.flag.&lt;code&gt;</c>).</summary>
    private sealed class Partial(System.Text.Json.JsonElement counts) : IComponent
    {
        public void Write(ref Html h)
        {
            var why = counts.ValueKind == System.Text.Json.JsonValueKind.Object && counts.TryGetProperty("flags", out var flags) && flags.ValueKind == System.Text.Json.JsonValueKind.Array && flags.GetArrayLength() > 0 && flags[0].GetString() is { } code && h.Texts.Has("bank.flag." + code)
                ? h.Plain("bank.flag." + code) : "";
            h.T("banks.refreshed_partial", "why", why);
        }
    }
}

/// <summary>The page of a read that was started (<see cref="BankRefreshPage"/>, the refresh of an account): live while it runs, its outcome after. Without script it shows where the read stands and a link that asks again; with script the region follows the read by itself, so nothing moves.</summary>
[Page("/settings/banks/read/{job:guid}", FinanzenHost.Perm.Read)]
public sealed class BankReadPage(ReadBankRead read) : Page
{
    private BankReadView _view = null!;
    private Guid _job;
    private string _back = "/settings/banks";

    public override async ValueTask Load(PageContext c)
    {
        _job = c.RouteGuid("job") ?? Guid.Empty;
        _back = BankPageParts.Back(c);
        var result = await c.Run(read, new ById(_job));
        // a read that is not known any more (a restart, ten minutes) has no page: the list says how the last one went
        if (!result.Ok) { c.Redirect(_back); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.read.title").Back(_back).Layout("narrow stack");
        var body = new BankReadBody(_view, _job, _back);
        page.Add(new Card(null, new LiveRegion(BankReads.Region, $"/settings/banks/read/{_job}/state?back={Uri.EscapeDataString(_back)}", $"/api/live/bank/read/{_job}", body)));
    }
}

/// <summary>What the live region of a read asks again: the read as it stands now.</summary>
[Part("/settings/banks/read/{job:guid}/state", FinanzenHost.Perm.Read)]
public sealed class BankReadPart(ReadBankRead read) : Part
{
    private BankReadView _view = null!;
    private Guid _job;
    private string _back = "/settings/banks";

    public override async ValueTask Load(PageContext c)
    {
        _back = BankPageParts.Back(c);
        _job = c.RouteGuid("job") ?? Guid.Empty;
        var result = await c.Run(read, new ById(_job));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define() => new BankReadBody(_view, _job, _back);
}

/// <summary>"Aus gespeicherten Bankdaten neu einlesen" of one bank account of a connection (its id): the kept answers go through the row pipeline again, with no call to the bank; the page that follows is the read's page.</summary>
[Page("/settings/banks/replay/{id:guid}", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class BankReplayPage(StartBankReplay start) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(start, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return started.Ok ? PageResult.Redirect($"/settings/banks/read/{started.Value.Job}") : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) { }
}

/// <summary>"Aus gespeicherten Daten neu einlesen" in the menu of a connection (its id): the kept answers of all its bank accounts go through the row pipeline again; the page that follows is the read's page.</summary>
[Page("/settings/banks/{id:guid}/replay", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class BankConnectionReplayPage(StartBankConnectionReplay start) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(start, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return started.Ok ? PageResult.Redirect($"/settings/banks/read/{started.Value.Job}") : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) { }
}

/// <summary>The per-account "Jetzt aktualisieren" (Konten, the page of an account): the bank account that fills it is read now, and the page that follows shows it live and leads back to the account. An account no bank fills is told so.</summary>
[Page("/accounts/{id:guid}/refresh", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class AccountRefreshPage(StartBankRead start) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var started = await c.Run(start, new BankReadStart(null, id, PsuContext.Of(c.Request.HttpContext)));
        var back = form.Get("back") is { Length: > 0 } given && RequestChecks.IsLocalPath(given) ? given : "/accounts/" + id + "#today";
        if (started.Ok) return PageResult.Redirect($"/settings/banks/read/{started.Value.Job}?back={Uri.EscapeDataString(back)}");
        return started.Error!.Code == "bank.not_linked" ? PageResult.Redirect("/accounts/" + id, "err.bank.not_linked") : PageResult.Fail(started.Error);
    }

    public override void Define(PageBody page) { }
}
