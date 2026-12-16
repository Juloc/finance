using System.Text.Json;
using Base.Web.Settings;

namespace Finance.Loans;

/// <summary>
/// The person's switch "Kreditraten aufteilen" (ARCHITECTURE 15.12, OPS-03): on (the default), a loan payment counts as its interest (spending, in the booking's category) and its principal (the debt lowered: saving, not spending) in the
/// analysis and on Start; off, it counts as one spending as before. The details of a booking show the split whatever the switch says.
/// </summary>
public static class LoanSettings
{
    public const string Split = "loans.split";

    public static readonly SettingRule Rule = SettingRule.Bool(Split, SettingScope.Person);

    /// <summary>The switch from the person's stored settings: on unless the person turned it off.</summary>
    public static bool On(IReadOnlyDictionary<string, string> stored) => !stored.TryGetValue(Split, out var json) || JsonSerializer.Deserialize<bool?>(json) != false;

    public static async Task<bool> OnAsync(SettingsStore settings, Guid userId, CancellationToken ct) => On(await settings.GetAllAsync(userId, ct));
}
