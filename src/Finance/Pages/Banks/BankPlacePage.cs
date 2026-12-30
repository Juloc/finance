using System.Globalization;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One bank (PAGES.md): a card with what lies there and how it is spread, the key that fetches it, its accounts, the latest bookings, what the fetches of the last 14 days brought (<c>?runs=errors</c>: only the ones that went wrong) and
/// the access. Every amount is a balance, so the accounts add up to the figure of the card. Fetching, signing in, renewing and removing are the ways the app has; this page only leads to them.
/// </summary>
[Page("/accounts/banks/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 14, Kb = 110, Ms = 200)]    // a depot's value is read by the depot service, as on Konten; only the page of a bank with a depot pays for it
public sealed class BankPlacePage(ReadBankPlace read, ReadBookings bookings, SaveSettings save, ReadDepots depots, BankPictures pictures, TimeProvider clock) : Page
{
    private BankPlace _view = null!;
    private BookingsQuery _query = new();
    private BookingsView? _list;
    private IReadOnlyList<AccountDto> _accounts = [];
    private BankPictures Pictures => pictures;
    private bool _write, _errors;

    private BankConnection Bank => _view.Connection;
    private string Here => BankLinks.Page(Bank.Id);
    private bool Apart => Bank.State == "consent_ended";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _errors = c.Query("runs") == "errors";
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _accounts = [.. _view.Accounts.Where(a => a.IsActive)];
        if (_accounts.Any(a => a.Kind == "depot") && await c.Run(depots, new DepotsQuery()) is { Ok: true } d) _accounts = [.. _accounts.Select(a => DepotValues.On(a, d.Value))];
        if (_view.Accounts.Count == 0) return;
        _query = new BookingsQuery(AccountIds: [.. _view.Accounts.Select(a => a.Id)]);
        var list = await c.Run(bookings, _query);
        if (!list.Ok) { c.Fail(list.Error!); return; }
        _list = list.Value;
    }

    /// <summary>The switch "Von selbst abrufen": the person's own setting, the one of Einstellungen › Bankzugang.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(BankSettings.AutoSync, form.Get(BankSettings.AutoSync) == "1")]));
        return saved.Ok ? PageResult.Redirect(BankLinks.Page(id)) : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page) => page.TitleOf(Bank.Institution).Back("/accounts").Layout("stack bank-place").Add(new Body(this));

    private sealed class Body(BankPlacePage p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use(AccountCards.Css);
            PlaceBack.Write(ref h);
            h.Open(Tag.Div); h.Class("ak-place"u8); h.Class("ak-bank"u8); h.Class(BankLook.Class(p.Bank.Institution));
            h.Open(Tag.Div); h.Class("ak-side"u8);
            // the key that fetches stands in the card on a phone and under it on a computer
            var key = p._write ? PlaceKeys.Fetch(p.Bank, h.Context.Now, p.Here, "place.fetch_now") : null;
            new BankCard(p.Bank, p._accounts, p.Pictures) { Key = key }.Write(ref h);
            if (key is not null) { h.Open(Tag.Div); h.Class("ak-tools"u8); h.Class("ak-out"u8); key.Write(ref h); h.Close(Tag.Div); }
            // what is wrong in a whole sentence; the key beside it is what helps
            if (BankConcern.Of(p.Bank, h.Context.Now) is { } concern) concern.Notice().Write(ref h);
            h.Close(Tag.Div);
            new PlacePart("place.accounts", null, p.Accounts()) { Name = "accounts" }.Write(ref h);
            h.Open(Tag.Div); h.Class("ak-wide"u8);
            h.Open(Tag.Div); h.Class("ak-col"u8); h.Class("part-latest"u8);
            p.Bookings(ref h);
            h.Close(Tag.Div);
            p.Runs().Write(ref h);
            h.Close(Tag.Div);
            p.Access(h.Context.Now).Write(ref h);
            if (p._write) { h.Open(Tag.Div); h.Class("ak-end"u8); new LinkButton(BankLinks.Remove(p.Bank.Id), "place.remove_bank", ButtonKind.Confirm) { IconName = Ic.Trash, Dialog = true }.Write(ref h); h.Close(Tag.Div); }
            h.Close(Tag.Div);
        }
    }

    /// <summary>The list of Buchungen of this bank's accounts: the first page of it, the rest on Buchungen with these accounts chosen (the runs stand beside it or before it).</summary>
    private void Bookings(ref Html h)
    {
        var all = _list is null ? null : new LinkButton(BookingsAddress.Href("/bookings", _query), "place.all", ButtonKind.Quiet) { IconName = Ic.List };
        new PlacePart("place.part.bookings", all, new Piece((ref Html w) =>
        {
            var empty = new Card(null, new Muted(new T("place.none")));
            if (_list is null) { empty.Write(ref w); return; }
            var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
            BookingTimeline.Unassigned(ref w, _list, _query);
            BookingTimeline.List(_list with { Older = null }, _query, today, pictures, "/bookings", empty, null, false, slim: true).Write(ref w);
        })) { Name = "booked" }.Write(ref h);
        h.Use(BookingRows.Css);
    }

    /// <summary>The accounts of the bank: the balance with its share as a bar, what is noted, and the gear to the account's page. The row leads to the bookings.</summary>
    private Card Accounts()
    {
        if (_accounts.Count == 0) return new Card(null, new Muted(new T("place.no_account")));
        var shares = BankShares.Of(_accounts);
        return new Card(null, new RowList(_accounts.Select((a, i) =>
        {
            var share = shares?[i];
            var stand = a.Standings.Count > 0 ? a.Standings[0] : null;
            return new ListRow(new Avatar(a.Name) { IconName = AccountRows.KindIcon(a.Kind), Cat = AccountRows.Colour(a.Id) },
                new Piece((ref Html h) => { h.Open(Tag.A); h.Class("ak-over"u8); h.Set(Attr.Href, a.Kind == "depot" ? DepotPage.Address(a.Id) : "/accounts/" + a.Id.ToString() + "#today"); h.Text(a.Name); h.Close(Tag.A); }),
                new Piece((ref Html h) =>
                {
                    if (stand is { NotedCount: > 0 }) h.T("place.noted_sum", "sum", AccountCards.Noted(ref h, stand)); else if (a.IbanLast4 is { } last) h.Text("…" + last); else h.T("kind." + a.Kind);
                }),
                new Piece((ref Html h) =>
                {
                    h.Open(Tag.Span); h.Class("ak-last"u8); h.Open(Tag.Span); h.Class("ak-figure"u8);
                    h.Open(Tag.B); if (BankShares.Balance(a) is { } m) h.Text(AccountCards.Sum(ref h, m.Amount, m.Currency)); else h.T("accounts.no_balance"); h.Close(Tag.B);
                    if (share is { } n) { h.Open(Tag.Span); if (n > 0) h.Percent(n / 100d); else if (BankShares.Balance(a) is { Amount: < 0 }) h.T("place.owed"); h.Close(Tag.Span); }
                    h.Close(Tag.Span);
                    h.Open(Tag.Span); h.Class("ak-key"u8); new LinkButton(AccountLinks.Page(a.Id), "accounts.settings", ButtonKind.Quiet) { IconName = Ic.Settings, IconOnly = true }.Write(ref h); h.Close(Tag.Span); h.Close(Tag.Span);
                }))
            { Extra = share is { } width ? [new Meter(width, 100) { Bare = true, LabelText = a.Name }] : null };
        }))) { Flush = true };
    }

    /// <summary>"Verlauf, 14 Tage": one row per fetch, newest first. On a phone every day has its line above its rows; where the list stands beside the card the day is in the row.</summary>
    private PlacePart Runs()
    {
        var choice = new Capsule("place.runs_filter", new NavLink(Here, "place.runs_all", !_errors), new NavLink(Here + "?runs=errors", "place.runs_errors", _errors));
        var runs = _view.Runs.Where(r => !_errors || RunWords.Bad(r.Run)).ToList();
        return new PlacePart("place.runs", choice, runs.Count == 0 ? new Card(null, new Muted(new T(_errors ? "place.runs_no_errors" : "banks.runs_none"))) : new Card(null, new RunRows(runs, Here)) { Flush = true }) { Name = "runs" };
    }

    private sealed class RunRows(IReadOnlyList<BankRun> runs, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list"u8);
            var day = -1;
            foreach (var r in runs)
            {
                var run = r.Run;
                var own = Format.DayNumber(run.StartedAt, h.Context.Zone);
                if (own != day) { day = own; h.Open(Tag.Li); h.Class("ak-day"u8); Day(ref h, run.StartedAt); h.Close(Tag.Li); }
                var bad = RunWords.Bad(run);
                new ListRow(new Lead(bad ? Ic.Alert : Ic.CheckCircle, bad ? "cat-1 cat-soft" : "cat-2 cat-soft"), new Piece((ref Html w) =>
                {
                    // the name is the link and covers the row; with script its dialog opens over the page
                    w.Use("c/DialogHost.js"); w.Open(Tag.A); w.Class("ak-over"u8); w.Set(Attr.Href, here + "/runs/" + run.Id.ToString()); w.Flag(Attr.DataDialog); RunWords.Result(ref w, r); w.Close(Tag.A);
                }), new Piece((ref Html w) =>
                {
                    w.Open(Tag.Span); w.Class("ak-at"u8); Day(ref w, run.StartedAt); w.Text(", "); w.Close(Tag.Span);
                    Span<char> clock = stackalloc char[Format.BufferSize];
                    w.T("place.run.time", "time", new string(clock[..Format.Clock(clock, run.StartedAt, w.Context.Zone)])); w.Text(" · "); w.T("banks.run.trigger." + run.Trigger);
                }), new Piece((ref Html w) => Icon.WriteSmall(ref w, Ic.Right))).Write(ref h);
            }
            h.Close(Tag.Ul);
        }

        /// <summary>The day in words: today, yesterday, else the short weekday and the date with its month in full ("So., 20. Dezember").</summary>
        private static void Day(ref Html h, DateTimeOffset at)
        {
            if (Format.DayDiff(at, h.Context.Now, h.Context.Zone) >= -1) { h.DayName(at); return; }
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, h.Context.Zone).DateTime);
            Span<char> b = stackalloc char[Format.BufferSize];
            var shortDate = new string(b[..Format.ShortDate(b, at, h.Context.Now, h.Context.Zone, h.Texts.Format)]);
            var full = Days.Long(h, day);
            if (day.Year == TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).Year) full = full[..full.LastIndexOf(' ')];
            h.Text(shortDate[..(shortDate.IndexOf(' ') + 1)] + full);
        }
    }

    /// <summary>The access: over what the bank is read, until when it may be, since when there are bookings, whether it is read by itself, the key that renews it, a new PIN, the accounts the bank names and the app does not read, and reading what is kept once more.</summary>
    private PlacePart Access(DateTimeOffset now)
    {
        List<PlaceFact> facts =
        [
            new("place.by_way", new T("banks.provider." + Bank.Provider)),
            new("place.valid_until", new Piece((ref Html h) => { if (Apart) h.T("place.access_apart"); else if (Bank.ValidUntil is { } end) h.Text(Days.Long(h, DateOnly.FromDateTime(end.UtcDateTime))); else h.T("place.access_open"); })),
        ];
        if (Bank.RestUntil is { } rest && rest > now) facts.Add(new("place.rest", new Piece((ref Html h) => h.Text(h.When(rest)))));
        if (_view.Since is { } since) facts.Add(new("place.since", new Piece((ref Html h) => h.Text(Days.Long(h, since)))));
        if (_write)
        {
            var tan = Bank.State == "tan_needed";
            facts.Add(new PlaceFact(new Form(Here, new FormSwitch(BankSettings.AutoSync, "place.auto_fetch", Form, _view.AutoSync, tan ? "place.auto_waits" : Apart ? "place.auto_apart" : "place.auto_hint")) { Id = "auto", Autosave = true }));
            facts.Add(new PlaceFact("place.renew_title", new T("place.renew_sub"), new LinkButton(Bank.Provider == "fints" ? BankLinks.Relogin(Bank.Id) : BankLinks.Renew(Bank.Id), "place.renew", ButtonKind.Neutral) { IconName = Ic.Key }) { NameFirst = true });
            if (Bank.Provider == "fints") facts.Add(new PlaceFact("banks.action.pin", new T("place.pin_sub"), new LinkButton(BankLinks.Pin(Bank.Id), "place.pin", ButtonKind.Neutral) { IconName = Ic.Lock }) { NameFirst = true });
            // the accounts the bank names and the app does not read: the choice takes them in later, too
            if (Bank.Accounts.Where(a => a.AccountId is null).ToList() is { Count: > 0 } left)
                facts.Add(new PlaceFact("place.unread", new Text(string.Join(", ", left.Select(a => a.IbanLast4 is { } last ? $"{a.DisplayName} …{last}" : a.DisplayName))), new LinkButton(BankLinks.Choose(Bank.Id), "place.choose", ButtonKind.Neutral) { IconName = Ic.List }) { NameFirst = true });
            if (Bank.HasKept) facts.Add(new PlaceFact("place.replay_title", new T("place.replay_sub"), new PostButton(BankLinks.Replay(Bank.Id), "place.replay") { Kind = ButtonKind.Neutral, Mini = false, IconName = Ic.Refresh }) { NameFirst = true });
        }
        return new PlacePart("place.access", null, new Card(null, new FactRows(facts)) { Flush = true }) { Name = "access" };
    }
}

/// <summary>The card of a bank, of the size and at the place of the card of an account: the bank, how the last fetch went, the balances together, what is available and noted, and a bar with the share of each account.</summary>
internal sealed class BankCard(BankConnection bank, IReadOnlyList<AccountDto> accounts, BankPictures pictures) : IComponent
{
    /// <summary>The key of the bank, inside the card where the screen is narrow.</summary>
    public IComponent? Key { get; init; }

    public void Write(ref Html h)
    {
        var sums = Standing.Sum(accounts.SelectMany(a => a.Depot is { } d ? [new Standing(d.Currency, d.Amount, 0m, 0)] : a.Standings));
        new ColorCard(bank.Institution)
        {
            Class = "ak-card", Size = ColorCardSize.Compact, Color = BankLook.Class(bank.Institution), NameWraps = true,
            Plate = new BankPlate(bank.Institution, false, pictures.AddressOf(bank.Institution)), State = BankState.OnCard(bank),
            Label = new T(accounts.Any(a => a.Kind == "depot") && accounts.Count > 1 ? "place.together_depot" : accounts.Count > 1 ? "place.together" : "place.balance"),
            Figure = new Piece((ref Html w) => { if (sums.Count == 0) w.T("accounts.no_balance"); else w.Text(AccountCards.Sum(ref w, sums[0].Booked, sums[0].Currency)); }),
            Line = new Piece((ref Html w) =>
            {
                if (sums.Count > 0 && sums[0].NotedCount > 0) w.T("place.free_noted", ("free", AccountCards.Sum(ref w, sums[0].Free, sums[0].Currency)), ("sum", AccountCards.Noted(ref w, sums[0])));
                else w.Plural("accounts.count", accounts.Count);
                foreach (var more in sums.Skip(1)) { w.Text(" · "); w.Text(AccountCards.Sum(ref w, more.Booked, more.Currency)); }    // another currency stands beside it, never added
            }),
            Extra = [new Piece(Below)],
        }.Write(ref h);
    }

    /// <summary>The key, where the card holds it, and the share of each account.</summary>
    private void Below(ref Html h)
    {
        if (Key is not null) { h.Open(Tag.Div); h.Class("ak-in"u8); Key.Write(ref h); h.Close(Tag.Div); }
        if (accounts.Count > 1 && BankShares.Of(accounts) is { } shares)
        {
            h.Open(Tag.Div); h.Class("ak-shares"u8);
            new ShareBar(shares).Write(ref h);
            h.Open(Tag.Ul);
            for (var i = 0; i < accounts.Count; i++)
            {
                h.Open(Tag.Li); if (shares[i] > 0) h.Class(ShareBar.Tone(i));
                h.Text(accounts[i].Name); h.Text(" ");
                if (shares[i] > 0 || BankShares.Balance(accounts[i]) is not { } m) h.Percent(shares[i] / 100d); else h.Text(AccountCards.Sum(ref h, m.Amount, m.Currency));
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul); h.Close(Tag.Div);
        }
    }
}

/// <summary>The share of each account in what lies at a bank, in whole percent that add up to 100. An account that is overdrawn (or a card's debt) has none.</summary>
public static class BankShares
{
    /// <summary>The balance of an account as this page shows it: the booked one, a depot's value.</summary>
    public static (decimal Amount, string Currency)? Balance(AccountDto a) => a.Depot is { } d ? (d.Amount, d.Currency) : a.Standings.Count > 0 ? (a.Standings[0].Booked, a.Standings[0].Currency) : null;

    /// <summary>The shares in the order of the accounts, or null where they mean nothing: more than one currency, or nothing there.</summary>
    public static int[]? Of(IReadOnlyList<AccountDto> accounts)
    {
        var known = accounts.Select(Balance).ToList();
        return known.Where(b => b is not null).Select(b => b!.Value.Currency).Distinct(StringComparer.Ordinal).Count() == 1 && accounts.All(a => a.Standings.Count < 2) ? Percent([.. known.Select(b => b?.Amount ?? 0m)]) : null;
    }

    public static int[]? Percent(IReadOnlyList<decimal> amounts)
    {
        var total = amounts.Sum(a => Math.Max(0m, a));
        if (total <= 0m) return null;
        var exact = amounts.Select(a => Math.Max(0m, a) / total * 100m).ToArray();
        var whole = exact.Select(x => (int)Math.Floor(x)).ToArray();
        foreach (var i in Enumerable.Range(0, exact.Length).OrderByDescending(i => exact[i] - whole[i]).ThenBy(i => i).Take(100 - whole.Sum())) whole[i]++;    // what rounding left goes to the largest remainders
        return whole;
    }
}

/// <summary>Shares as one bar on the bank's card, one tone per part; drawn, because the page writes no styles.</summary>
internal sealed class ShareBar(IReadOnlyList<int> shares) : IComponent
{
    private static readonly string[] Tones = ["ak-t0", "ak-t1", "ak-t2", "ak-t3"];
    public static string Tone(int i) => Tones[i % Tones.Length];

    public void Write(ref Html h)
    {
        h.Open(Tag.Svg); h.Class("ak-bar"u8); h.Set(Attr.Viewbox, "0 0 100 1"); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        var x = 0;
        for (var i = 0; i < shares.Count; i++)
        {
            if (shares[i] <= 0) continue;
            h.Open(Tag.Rect); h.Class(Tone(i)); h.Set(Attr.Of("x"), Num(x)); h.Set(Attr.Of("width"), Num(shares[i])); h.Set(Attr.Of("height"), "1"); h.Close(Tag.Rect);
            x += shares[i];
        }
        h.Close(Tag.Svg);
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How a fetch went, in a few words, and what a person does about it.</summary>
internal static class RunWords
{
    public static bool Bad(SyncRun run) => run.Result is "failed" or "partial";

    /// <summary>How many bookings a fetch brought: what the import noted at the bookings themselves, else the figure the run kept.</summary>
    public static int New(BankRun r) =>
        r.New.Count > 0 ? r.New.Sum(n => n.New) : r.Run.Counts.ValueKind == JsonValueKind.Object && r.Run.Counts.TryGetProperty("new", out var n) && n.TryGetInt32(out var added) ? added : 0;

    public static void Result(ref Html h, BankRun r)
    {
        if (r.Run.Result is null) h.T("place.run.running");
        else if (Bad(r.Run)) h.T(ErrorKey(r.Run.ErrorCode, r.Run.Result));
        else if (New(r) is > 0 and var n) h.Plural("place.run.new", n);
        else h.T("place.run.nothing");
    }

    private static string ErrorKey(string? code, string? result) => code switch
    {
        "bank.tan_needed" or "bank.tan_pending" => "banks.state.tan_needed",
        "bank.consent_ended" => "banks.state.consent_ended",
        "bank.fints_pin_wrong" => "accounts.bank.pin_wrong",
        "bank.fints_access_locked" => "accounts.bank.locked",
        "bank.fints_renew_at_bank" => "place.run.website",
        "bank.rate_limited" or "bank.resting" => "place.run.rest",
        "bank.provider_unavailable" => "place.run.away",
        _ => result == "partial" ? "place.run.partial" : "place.run.failed",
    };

    /// <summary>What to do, where the words of the error do not say it already.</summary>
    public static string? Help(string? code) => code switch
    {
        "bank.tan_needed" or "bank.tan_pending" => "place.help.tan",
        "bank.rate_limited" or "bank.resting" or "bank.provider_unavailable" or "bank.provider_unreadable" or "bank.request_rejected" or "bank.fints_bank_error" => "place.help.wait",
        "bank.consent_ended" or "bank.app_auth_failed" or "bank.key_unreadable" or "bank.psu_context" or "bank.session_unreadable" or "bank.fints_pin_wrong" or "bank.fints_access_locked" or "bank.fints_renew_at_bank" or "bank.fints_secret_missing" or "bank.tan_refused" => null,
        _ => "place.help.again",
    };
}

/// <summary>One fetch of a bank, over its page: when, how it was started, what was new in each account, and after an error what happened and what to do.</summary>
[Page("/accounts/banks/{id:guid}/runs/{run:guid}", FinanzenHost.Perm.Read)]
public sealed class BankRunPage(ReadBankRun read) : Page
{
    private BankRunView _view = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new BankRunKey(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("run") ?? Guid.Empty));
        if (!result.Ok) c.Fail(result.Error!); else _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        var run = _view.Run.Run;
        var bank = _view.Connection;
        var bad = RunWords.Bad(run);
        List<(string, IComponent)> facts = [("place.run.at", new Piece((ref Html h) => h.Stamp(run.StartedAt))), ("place.run.how", new T("banks.run.trigger." + run.Trigger))];
        if (run.FinishedAt is { } end && end > run.StartedAt) facts.Add(("place.run.took", new Piece((ref Html h) => h.Duration(end - run.StartedAt))));
        List<IComponent> body = [new BlockTitle(new Piece((ref Html h) => RunWords.Result(ref h, _view.Run))), new Facts([.. facts])];
        if (bad)
        {
            body.Add(Notice.Warn(new Piece((ref Html h) => { if (run.ErrorCode is not { } code || !h.TryT("err." + code)) h.T("err.bank.sync_failed"); if (RunWords.Help(run.ErrorCode) is { } help) { h.Text(" "); h.T(help); } })));
            if (run.ProviderCode is { Length: > 0 } foreign) body.Add(new Facts(("place.run.code", new Text(foreign))));
        }
        // what was new per account: only where the bookings themselves say it, so the rows and the figure above never tell two things
        if (run.Result is "success" or "partial" && _view.Accounts.Count > 0 && (_view.Run.New.Count > 0 || RunWords.New(_view.Run) == 0))
            body.Add(new RowList(_view.Accounts.Select(a => new ListRow(null, new Text(a.Name), null, new Piece((ref Html h) =>
            {
                var n = _view.Run.New.FirstOrDefault(x => x.AccountId == a.Id).New;
                if (n > 0) h.Plural("place.run.new", n); else h.T("place.run.nothing");
            })))) { Variant = ListVariant.Tray });
        if (_view.Bookings.Count > 0) body.Add(PlaceBookings.Rows(_view.Bookings, true));
        List<IComponent> end_ = [new LinkButton(BankLinks.Page(bank.Id), "common.close", ButtonKind.Quiet) { IconName = Ic.X }];
        if (_write && bad && bank.State != "active") end_.Add(new Piece((ref Html h) => PlaceKeys.Fetch(bank, h.Context.Now, BankLinks.Page(bank.Id), "place.fetch_now").Write(ref h)));
        page.Title("place.run.title").AddDialog(new DialogCard("place.run.title", BankLinks.Page(bank.Id), [new El(Tag.Div, [.. body]).Class("stack")], [], [.. end_]));
    }
}
