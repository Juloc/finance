using System.Text.Json;
using Base.Ui;
using Finance.Accounts;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>The one thing a person should know about a connection, or none when all is well: how bad it is (<c>warn</c> or <c>danger</c>), the words, and what helps (<c>tan</c>, <c>renew</c>, <c>pin</c>, <c>choose</c>, <c>refresh</c>). The order is the order of ARCHITECTURE 6.9: a TAN is looked at before the consent.</summary>
public readonly record struct BankConcern(string Tone, string Key, string? Action, int Days = -1)
{
    /// <summary>From this many days before the end of the consent the person is told (ARCHITECTURE 6.8).</summary>
    public const int WarnDays = 14;

    /// <summary>
    /// The same in a few words, for the line under each account on Konten: one bank fills several accounts, and the whole sentence under each of them is a wall of red.
    /// The full sentence and the button stay on Bankverbindungen.
    /// </summary>
    public string ShortKey => Days >= 0 ? Key : Key switch
    {
        "err.bank.fints_pin_wrong" => "accounts.bank.pin_wrong",
        "err.bank.fints_access_locked" => "accounts.bank.locked",
        "err.bank.fints_renew_at_bank" => "accounts.bank.renew",
        "err.bank.tan_needed" => "accounts.bank.tan",
        "err.bank.consent_ended" => "accounts.bank.ended",
        "banks.state.unchosen" => Key,
        _ => "accounts.bank.failed",
    };

    /// <summary>The words of the concern as plain text (the plural with its days), for a part that takes text.</summary>
    public string Words(ref Html h, bool brief)
    {
        var key = brief && Days < 0 ? ShortKey : Key;
        var bytes = Days >= 0 ? h.Texts.GetPlural(key, Days) : h.Texts.Get(key);
        return System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(bytes).Replace("{n}", Days.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    /// <summary>The short concern under an account on Konten: a tag with the alert mark, warn or danger.</summary>
    public IComponent Tag() { var me = this; return new Piece((ref Html h) => new StateTag(me.Tone == "warn" ? "warn" : "blocked") { Text = me.Words(ref h, true), Icon = Ic.Alert }.Write(ref h)); }

    /// <summary>The whole sentence on Bankverbindungen: a notice, warn or danger.</summary>
    public IComponent Notice() { var me = this; return new Piece((ref Html h) => (me.Tone == "warn" ? Base.Ui.Notice.Warn(new Text(me.Words(ref h, false))) : Base.Ui.Notice.Danger(new Text(me.Words(ref h, false)))).Write(ref h)); }

    public static BankConcern? Of(BankConnection c, DateTimeOffset now) => Of(c.Provider, c.State, c.ErrorCode, c.ValidUntil, Unchosen(c), now);

    /// <summary>The same for the connection of an account on Konten, which says only what is wrong and has no accounts to choose.</summary>
    public static BankConcern? Of(BankNote n, DateTimeOffset now) => Of(n.Provider, n.State, n.ErrorCode, n.ValidUntil, false, now);

    private static BankConcern? Of(string provider, string state, string? errorCode, DateTimeOffset? validUntil, bool unchosen, DateTimeOffset now)
    {
        if (state == "tan_needed") return new("warn", "err.bank.tan_needed", "tan");
        if (state == "consent_ended") return new("danger", "err.bank.consent_ended", "renew");
        if (state == "failing")
        {
            var pin = errorCode is "bank.fints_pin_wrong" or "bank.fints_access_locked";
            var action = errorCode is "bank.fints_renew_at_bank" or "bank.fints_pin_wrong" or "bank.fints_access_locked" ? "relogin" : pin ? "pin" : provider == "fints" ? "refresh" : "renew";
            return new("danger", errorCode is { } code ? "err." + code : "err.bank.sync_failed", action);
        }
        if (unchosen) return new("warn", "banks.state.unchosen", "choose");
        if (validUntil is { } end && Math.Floor((end - now).TotalDays) is var left and <= WarnDays)
            return left <= 0 ? new("warn", "banks.ends_today", "renew") : new("warn", "banks.ends_in", "renew", (int)left);
        return null;
    }

    /// <summary>Bank accounts that wait for the person's choice: the bank lists them, none is linked, none was declined.</summary>
    public static bool Unchosen(BankConnection c) => c.Accounts.Any(a => a.AccountId is null && a.Sync);

    /// <summary>Any bank account without an account of its own, skipped ones included: the choice page opens for it and can turn it on.</summary>
    public static bool Unlinked(BankConnection c) => c.Accounts.Any(a => a.AccountId is null);

    /// <summary>The state as a badge: its text key and kind.</summary>
    public static (string Key, string Kind) Word(BankConnection c) => ("banks.state." + c.State, c.State switch { "active" => "ok", "tan_needed" => "warn", "consent_ended" or "failing" => "danger", _ => "" });
}

/// <summary>
/// The connected banks of Einstellungen › Bankverbindungen, one row each (PAGES.md): the bank's name and its state, what is known of it (the way it is read, how many accounts, when it was read last, until when the access holds, whether it rests),
/// the one thing that is wrong in one line, the one thing to do about it as a button, and the rest in a menu. Under it the bank's accounts, each with the account it fills, and the last runs folded away (a plain <c>details</c>).
/// </summary>
public sealed class BankRows(IReadOnlyList<BankConnection> connections, IReadOnlyDictionary<Guid, IReadOnlyList<SyncRun>> runs, bool write, DateTimeOffset now) : IComponent
{
    public void Write(ref Html h) => new RowList(connections.Select(Row)).Write(ref h);

    private ListRow Row(BankConnection c)
    {
        var concern = BankConcern.Of(c, now);
        var (word, kind) = BankConcern.Word(c);
        var name = new Piece((ref Html h) => { h.Open(Tag.A); h.Set(Attr.Href, BankLinks.Page(c.Id)); h.Text(c.Institution); h.Close(Tag.A); h.Text(" "); Badge.Write(ref h, word, kind); });
        var facts = new Piece((ref Html h) =>
        {
            h.T("banks.provider." + c.Provider); h.Text(" · "); h.Plural("accounts.count", c.Accounts.Count);
            h.Text(" · ");
            if (c.LastOkAt is { } ok) h.T("banks.last_read", "ago", h.When(ok)); else h.T("banks.never_read");
            if (c.ValidUntil is { } end) { h.Text(" · "); h.T("banks.valid_until", "day", h.When(end)); }
            if (c.RestUntil is { } rest && rest > now) { h.Text(" · "); h.T("banks.rest", "time", h.When(rest)); }
            if (c.Failures > 0) { h.Text(" · "); h.Plural("banks.failures", c.Failures); }
        });
        List<IComponent> extra = [];
        if (concern is { } problem) extra.Add(problem.Notice());
        if (c.Accounts.Count > 0) extra.Add(Accounts(c, write));
        if (runs.TryGetValue(c.Id, out var list) && list.Count > 0) extra.Add(Runs(c, list));
        return new ListRow(new Avatar(c.Institution) { IconName = "bank", Cat = 4 }, name, facts, write ? [new Piece((ref Html h) => Actions(ref h, c, concern))] : []) { Extra = extra };
    }

    /// <summary>The one thing to do about what is wrong, as a button on the row; everything else is in the menu.</summary>
    private static void Actions(ref Html h, BankConnection c, BankConcern? concern)
    {
        h.Open(Tag.Span); h.Class("row-end"u8);
        var id = c.Id.ToString();
        if (concern?.Action is { } action)
        {
            switch (action)
            {
                case "refresh": PostButton.Write(ref h, "/settings/banks/", c.Id, "/refresh", "banks.action.refresh", ButtonKind.Tonal, Ic.Refresh); break;
                case "renew": new LinkButton($"/settings/banks/{id}/renew", "banks.action.renew", ButtonKind.Tonal) { IconName = Ic.Key }.Write(ref h); break;
                case "choose": new LinkButton($"/settings/banks/choose/{id}", "banks.action.choose", ButtonKind.Tonal) { IconName = Ic.List }.Write(ref h); break;
                case "tan": new LinkButton($"/settings/banks/{id}/tan", "banks.action.tan", ButtonKind.Tonal) { IconName = Ic.Lock }.Write(ref h); break;
                case "relogin": new LinkButton($"/settings/banks/{id}/relogin", "banks.action.relogin", ButtonKind.Tonal) { IconName = Ic.Lock }.Write(ref h); break;
                case "pin": new LinkButton($"/settings/banks/{id}/pin", "banks.action.pin", ButtonKind.Tonal) { IconName = Ic.Lock }.Write(ref h); break;
            }
        }
        List<MenuItem> menu = [MenuItem.Post("banks.action.refresh", $"/settings/banks/{id}/refresh", Ic.Refresh)];
        if (BankConcern.Unlinked(c)) menu.Add(MenuItem.Link("banks.action.choose", $"/settings/banks/choose/{id}", Ic.List));
        if (c.State == "tan_needed") menu.Add(MenuItem.Link("banks.action.tan", $"/settings/banks/{id}/tan", Ic.Lock));
        if (c.HasKept) menu.Add(MenuItem.Post("banks.replay", $"/settings/banks/{id}/replay", Ic.Refresh));
        if (c.Provider == "fints" && concern?.Action != "relogin") menu.Add(MenuItem.Link("banks.action.relogin", $"/settings/banks/{id}/relogin", Ic.Lock));
        menu.Add(c.Provider == "fints" ? MenuItem.Link("banks.action.pin", $"/settings/banks/{id}/pin", Ic.Lock) : MenuItem.Link("banks.action.renew", $"/settings/banks/{id}/renew", Ic.Key));
        menu.Add(MenuItem.Separator());
        menu.Add(MenuItem.Link("banks.action.remove", $"/settings/banks/{id}/remove", Ic.Trash, danger: true));
        new Menu("banks.menu", [.. menu]).Write(ref h);
        h.Close(Tag.Span);
    }

    private static IComponent Accounts(BankConnection c, bool write) => new RowList(c.Accounts.Select(a =>
    {
        var title = new Piece((ref Html h) => { h.Text(a.DisplayName); if (a.IbanLast4 is { } last) { h.Text(" …"); h.Text(last); } });
        var sub = new Piece((ref Html h) =>
        {
            if (a.Currency is { } currency) h.Text(currency);
            if (a.AccountId is not null) return;
            if (a.Currency is not null) h.Text(" · ");
            h.T(a.Sync ? "banks.state.unchosen" : "banks.account.skipped");
            if (!a.Sync && write) { h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, "/settings/banks/choose/" + c.Id.ToString()); h.T("banks.account.turn_on"); h.Close(Tag.A); }
        });
        return new ListRow(null, title, a.Currency is not null || a.AccountId is null ? sub : null) { Href = a.AccountId is { } id ? "/accounts/" + id.ToString() + "#today" : null };
    }));

    private static IComponent Runs(BankConnection c, IReadOnlyList<SyncRun> list) =>
        new FoldCard("banks.runs", new RowList(list.Select(Run)), new LinkButton("/settings/banks/" + c.Id.ToString() + "/runs", "banks.runs_all", ButtonKind.Quiet));

    /// <summary>One run: when, how it began, how it ended, what it brought; a partial or failed one says why in the person's words.</summary>
    public static ListRow Run(SyncRun run) => new(null, new Piece((ref Html h) => h.Ago(run.StartedAt)), new Piece((ref Html h) =>
    {
        h.T("banks.run.trigger." + run.Trigger);
        h.Text(" · "); h.T("banks.run.result." + (run.Result ?? "running"));
        if (run.Counts.ValueKind == JsonValueKind.Object && run.Counts.TryGetProperty("new", out var n) && n.TryGetInt32(out var added) && added > 0) { h.Text(" · "); h.Plural("banks.run.new", added); }
        if (run.ErrorCode is { } code) { h.Text(" · "); if (!h.TryT("err." + code)) h.T("err.bank.sync_failed"); }
    }), []);
}
