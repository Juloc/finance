using System.Text.Json;
using Base.Web.Settings;

namespace Finance.Banks;

/// <summary>
/// The settings of the installation that the connect flow and the client read (ARCHITECTURE 6.4). The values were checked when they were written
/// (<see cref="BankSettings"/>); the places that act on an address check it again (<see cref="BankUrls"/>), so a value that got into the database
/// some other way still sends nothing anywhere it must not.
/// </summary>
public sealed class BankConfig(SettingsStore settings)
{
    /// <summary>Where the bank sends the browser back to; empty when not set.</summary>
    public async Task<string> RedirectUrlAsync(CancellationToken ct) => await TextAsync(BankSettings.RedirectUrl, ct);

    /// <summary>The provider's address: the setting, or the real one when it is empty.</summary>
    public async Task<Uri> BaseUrlAsync(CancellationToken ct) => new(await TextAsync(BankSettings.BaseUrl, ct) is { Length: > 0 } own ? own : BankUrls.DefaultBaseUrl);

    private async Task<string> TextAsync(string key, CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(key, out var json) ? JsonSerializer.Deserialize<string>(json) ?? "" : "";
}
