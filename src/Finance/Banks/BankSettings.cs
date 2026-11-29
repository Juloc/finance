using System.Text.Json;
using Base.Web.Settings;

namespace Finance.Banks;

/// <summary>
/// The settings of the bank connections (ARCHITECTURE 6.4, OPS-03). The bounds are the clamps FullWorth hid in its code, moved into the rule: a
/// value the code would ignore cannot be stored. A constant that nobody would reasonably change is not a setting but code.
/// </summary>
public static class BankSettings
{
    public const string AutoSync = "bank.auto_sync";
    public const string MinIntervalMinutes = "bank.min_interval_minutes";
    public const string RateLimitRestMinutes = "bank.rate_limit_rest_minutes";
    public const string OverlapDays = "bank.overlap_days";
    public const string FintsHistoryDays = "bank.fints_history_days";
    public const string FintsProductId = "bank.fints_product_id";
    public const string RedirectUrl = "bank.redirect_url";
    public const string BaseUrl = "bank.base_url";

    /// <summary>The rules; <paramref name="development"/> widens the address of the provider (<see cref="BankUrls.IsAllowedTarget"/>).</summary>
    public static IReadOnlyList<SettingRule> Rules(bool development) =>
    [
        // a person may stop the unattended access to their accounts
        SettingRule.Bool(AutoSync, SettingScope.Person),
        // PSD2 allows four unattended reads a day and account; 6 hours is the floor, a higher value only slows down; a week is the ceiling
        SettingRule.Int(MinIntervalMinutes, SettingScope.Instance, 360, 10080),
        // how long a bank that said 429 is left alone
        SettingRule.Int(RateLimitRestMinutes, SettingScope.Instance, 360, 10080),
        // the window re-read behind the newest booked day (late bookings); 90 days is the longest a bank lets a later read go back
        SettingRule.Int(OverlapDays, SettingScope.Instance, 0, 90),
        // what a FinTS read asks for; the bank gives at most 90 days without a TAN [unconfirmed]
        SettingRule.Int(FintsHistoryDays, SettingScope.Instance, 1, 90),
        // the registered product id; empty means FinTS is off (owner question 4)
        SettingRule.Text(FintsProductId, SettingScope.Instance, 64),
        Address(RedirectUrl, BankUrls.NormalizeRedirect),
        Address(BaseUrl, v => BankUrls.NormalizeBase(v, development)),
    ];

    /// <summary>An address of the installation: stored as <paramref name="normalize"/> writes it (empty means "not set"), refused when it returns null.</summary>
    private static SettingRule Address(string key, Func<string, string?> normalize) => new(key, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && v.GetString() is { } s && normalize(s) is { } plain ? JsonSerializer.Serialize(plain) : null);
}
