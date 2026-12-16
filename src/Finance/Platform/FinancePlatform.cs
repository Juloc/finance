using Base.Core;
using Base.Web;
using Finance.Banks;
using Finance.Rates;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finance.Platform;

/// <summary>
/// What Finanzen tells a hosting platform (CONTRACT-05, base decision 782): numbers of the whole installation only (how many accounts, bookings and bank
/// connections that need the person), never an amount, a name or anything of one person; two links into the app; and the installation settings of the
/// bank connections and the rates, each checked by the same rule as the app's own page (OPS-03). No action runs a service: every service of Finanzen
/// works for one person, and an action's caller is the system.
/// </summary>
public static class FinancePlatform
{
    public static PlatformOptions Options => new()
    {
        State =
        [
            new("accounts", new Localized("Accounts", "Konten"), c => CountAsync(c, "select count(*) from accounts")) { Icon = "bank" },
            new("bookings", new Localized("Bookings", "Buchungen"), c => CountAsync(c, "select count(*) from bookings")) { Icon = "list" },
            // a connection whose approval ended, that waits for a TAN or keeps failing: somebody has to act
            new("connections_attention", new Localized("Bank connections to renew", "Bankverbindungen zu erneuern"),
                c => CountAsync(c, "select count(*) from bank_connections where state in ('tan_needed','consent_ended','failing')")) { Icon = "bell", WarnAbove = 0 },
            new("last_bank_read", new Localized("Last bank read", "Letzter Bankabruf"),
                c => LastAsync(c, "select max(last_attempt_at) from bank_connections where state = 'active'")) { Widget = "time", Icon = "clock" },
        ],
        Actions =
        [
            PlatformAction.Link("setup", new Localized("Set up", "Einrichten"), "/setup/steps", "check-circle"),
            PlatformAction.Link("banks", new Localized("Bank connections", "Bankverbindungen"), "/settings/banks", "bank"),
        ],
        Configure =
        [
            new(BankSettings.RedirectUrl, new Localized("Bank return address", "Rücksprungadresse der Bank"), "url")
                { Hint = new Localized("The https address of this installation that the bank sends people back to, ending in /bank/callback.", "Die https-Adresse dieser Installation, zu der die Bank zurückschickt, endet auf /bank/callback.") },
            new(BankSettings.BaseUrl, new Localized("Address of the bank interface", "Adresse der Bankschnittstelle"), "url"),
            new(BankSettings.FintsProductId, new Localized("FinTS product id", "FinTS-Produkt-ID"))
                { Hint = new Localized("The id this installation registered for FinTS; empty turns FinTS off.", "Die für diese Installation registrierte ID; leer schaltet FinTS ab.") },
            new(BankSettings.MinIntervalMinutes, new Localized("Minutes between bank reads", "Minuten zwischen Bankabrufen"), "number") { Min = 360, Max = 10080 },
            new(RateSettings.Enabled, new Localized("Load exchange rates", "Wechselkurse laden"), "bool"),
        ],
    };

    private static async ValueTask<PlatformValue> CountAsync(PlatformCall c, string sql)
    {
        await using var cmd = c.Service<NpgsqlDataSource>().CreateCommand(sql);
        return new PlatformValue(Convert.ToInt64(await cmd.ExecuteScalarAsync(c.Ct) ?? 0L));
    }

    private static async ValueTask<PlatformValue> LastAsync(PlatformCall c, string sql)
    {
        await using var cmd = c.Service<NpgsqlDataSource>().CreateCommand(sql);
        return new PlatformValue(await cmd.ExecuteScalarAsync(c.Ct) is DateTime t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null);
    }
}
