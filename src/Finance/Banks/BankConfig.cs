using System.Text.Json;
using Base.Web.Settings;

namespace Finance.Banks;

/// <summary>
/// The settings of the installation that the connect flow and the client read (ARCHITECTURE 6.4). The values were checked when they were written
/// (<see cref="BankSettings"/>); the places that act on an address check it again (<see cref="BankUrls"/>), so a value that got into the database
/// some other way still sends nothing anywhere it must not.
/// </summary>
public sealed class BankConfig(SettingsStore settings, bool development)
{
    /// <summary>Where the bank sends the browser back to; empty when not set.</summary>
    public async Task<string> RedirectUrlAsync(CancellationToken ct) => await TextAsync(BankSettings.RedirectUrl, ct);

    /// <summary>Whether the installation runs in development, which widens the provider's address (<see cref="BankUrls.IsAllowedTarget"/>).</summary>
    public bool Development => development;

    /// <summary>The provider's address: the setting, or the real one when it is empty.</summary>
    public async Task<Uri> BaseUrlAsync(CancellationToken ct) => new(await TextAsync(BankSettings.BaseUrl, ct) is { Length: > 0 } own ? own : BankUrls.DefaultBaseUrl);

    /// <summary>The time between two reads of a connection (<c>bank.min_interval_minutes</c>), and the back-off's first step.</summary>
    public async Task<TimeSpan> MinIntervalAsync(CancellationToken ct) => TimeSpan.FromMinutes(await NumberAsync(BankSettings.MinIntervalMinutes, 360, ct));

    /// <summary>How long a bank that answered 429 is left alone (<c>bank.rate_limit_rest_minutes</c>).</summary>
    public async Task<TimeSpan> RateLimitRestAsync(CancellationToken ct) => TimeSpan.FromMinutes(await NumberAsync(BankSettings.RateLimitRestMinutes, 360, ct));

    /// <summary>The days re-read behind the newest booked day (<c>bank.overlap_days</c>).</summary>
    public async Task<int> OverlapDaysAsync(CancellationToken ct) => await NumberAsync(BankSettings.OverlapDays, 7, ct);

    /// <summary>The registered product id FinTS identifies the installation with (<c>bank.fints_product_id</c>); empty means FinTS is off.</summary>
    public async Task<string> FintsProductIdAsync(CancellationToken ct) => (await TextAsync(BankSettings.FintsProductId, ct)).Trim();

    /// <summary>The days a FinTS read asks for, re-read on every sync (<c>bank.fints_history_days</c>).</summary>
    public async Task<int> FintsHistoryDaysAsync(CancellationToken ct) => await NumberAsync(BankSettings.FintsHistoryDays, 90, ct);

    private async Task<int> NumberAsync(string key, int fallback, CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(key, out var json) && JsonSerializer.Deserialize<int?>(json) is { } n ? n : fallback;

    private async Task<string> TextAsync(string key, CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(key, out var json) ? JsonSerializer.Deserialize<string>(json) ?? "" : "";
}
