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
    /// The full sentence and the button stay on the page of the bank.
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

    /// <summary>The whole sentence on the page of the bank: a notice, warn or danger.</summary>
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
}
