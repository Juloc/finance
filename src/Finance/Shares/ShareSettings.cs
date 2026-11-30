using System.Text.Json;
using Base.Web.Settings;

namespace Finance.Shares;

/// <summary>The limits of sharing (ARCHITECTURE 17.2, OPS-03), instance settings with bounds. A value the code would ignore cannot be stored.</summary>
public static class ShareSettings
{
    public const string MaxPeople = "shares.max_people", MaxOpenInvites = "shares.max_open_invites", InvitesPerHour = "shares.invites_per_hour", InviteDays = "shares.invite_days";

    public static IReadOnlyList<SettingRule> Rules { get; } =
    [
        SettingRule.Int(MaxPeople, SettingScope.Instance, 1, 20),
        SettingRule.Int(MaxOpenInvites, SettingScope.Instance, 1, 100),
        SettingRule.Int(InvitesPerHour, SettingScope.Instance, 1, 100),
        SettingRule.Int(InviteDays, SettingScope.Instance, 1, 90),
    ];
}

/// <summary>The limits as the code reads them: the setting, or the default of ARCHITECTURE 17.2 (5 people, 20 open invitations, 10 invitations an hour, 14 days).</summary>
public sealed class ShareConfig(SettingsStore settings)
{
    public async Task<int> MaxPeopleAsync(CancellationToken ct) => await NumberAsync(ShareSettings.MaxPeople, 5, ct);
    public async Task<int> MaxOpenInvitesAsync(CancellationToken ct) => await NumberAsync(ShareSettings.MaxOpenInvites, 20, ct);
    public async Task<int> InvitesPerHourAsync(CancellationToken ct) => await NumberAsync(ShareSettings.InvitesPerHour, 10, ct);
    public async Task<TimeSpan> InviteLifeAsync(CancellationToken ct) => TimeSpan.FromDays(await NumberAsync(ShareSettings.InviteDays, 14, ct));

    private async Task<int> NumberAsync(string key, int fallback, CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(key, out var json) && JsonSerializer.Deserialize<int?>(json) is { } n ? n : fallback;
}
