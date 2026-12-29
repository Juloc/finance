using Base.Web.Settings;

namespace Finance.Depot;

/// <summary>A broad index fund a depot can be compared with: the key that is stored, the text key of its name, the ISIN its prices are asked by and the name its security carries.</summary>
public sealed record IndexFund(string Key, string Isin, string Product)
{
    public string NameKey => "index.fund." + Key;
}

/// <summary>
/// The person's choice of the index fund (<c>depot.index</c>): one of a fixed list, or none (the default). The funds accumulate, so no distribution of theirs has to be counted. One rule for the page, the service and a restore.
/// </summary>
public static class IndexFunds
{
    public const string Setting = "depot.index", None = "none";

    public static readonly IReadOnlyList<IndexFund> All =
    [
        new("world", "IE00B4L5Y983", "iShares Core MSCI World"),
        new("all_world", "IE00BK5BQT80", "Vanguard FTSE All-World"),
        new("usa", "IE00B5BMR087", "iShares Core S&P 500"),
        new("germany", "DE0005933931", "iShares Core DAX"),
    ];

    public static readonly SettingRule Rule = SettingRule.OneOf(Setting, SettingScope.Person, [None, .. All.Select(f => f.Key)]);

    public static IndexFund? Find(string? key) => All.FirstOrDefault(f => f.Key == key);

    /// <summary>A security nobody holds or ever traded that is one of the funds: it is there only to be compared with, so no booking is read as its purchase.</summary>
    public static bool OnlyCompared(Security security, IReadOnlySet<Guid> traded) => !traded.Contains(security.Id) && All.Any(f => f.Isin == security.Isin);
}
