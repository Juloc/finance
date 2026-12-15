using System.Globalization;

namespace Finance.Forecast;

/// <summary>
/// The state of the forecast page as its address says it, in one path segment (<c>/forecast/h=365&amp;acc=…&amp;skip=…&amp;extra=2027-02-03:-800&amp;day=2026-12-31</c>, the way Auswertung does it): the horizon in days, the accounts, the contracts a scenario
/// leaves out, its one-off payments and the day whose moves are listed. A reload, a link and the back button show the same forecast, and the scenario is the address: nothing of it is saved.
/// </summary>
public sealed record ForecastAddress(int Days = ForecastAddress.DefaultDays, Guid[]? Accounts = null, Guid[]? Skip = null, IReadOnlyList<(DateOnly Day, string Amount)>? Extra = null, DateOnly? Day = null)
{
    public const int MaxDays = ForecastSeries.MaxYears * 365;
    /// <summary>The horizon the page opens with: six months (what a person asks first is "how much will I have in half a year").</summary>
    public const int DefaultDays = 183;

    public static ForecastAddress Read(string? segment)
    {
        var a = new ForecastAddress();
        if (string.IsNullOrEmpty(segment)) return a;
        foreach (var part in Uri.UnescapeDataString(segment).Split('&', 8))
        {
            var eq = part.IndexOf('=');
            if (eq < 1) continue;
            var (name, value) = (part[..eq], part[(eq + 1)..]);
            switch (name)
            {
                case "h" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days): a = a with { Days = Math.Clamp(days, 1, MaxDays) }; break;
                case "acc": a = a with { Accounts = Guids(value) }; break;
                case "skip": a = a with { Skip = Guids(value) }; break;
                case "extra": a = a with { Extra = value.Split(',', ForecastService.MaxExtra + 1).Select(x => x.Split(':')).Where(x => x.Length == 2 && DateOnly.TryParseExact(x[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Select(x => (DateOnly.ParseExact(x[0], "yyyy-MM-dd", CultureInfo.InvariantCulture), x[1])).ToList() }; break;
                case "day" when DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day): a = a with { Day = day }; break;
            }
        }
        return a;
    }

    private static Guid[]? Guids(string value) => value.Length == 0 ? null : [.. value.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()];

    /// <summary>The path segment of this state (the default horizon and nothing else is the page's own address).</summary>
    public string Segment()
    {
        var parts = new List<string>();
        if (Days != DefaultDays) parts.Add("h=" + Days.ToString(CultureInfo.InvariantCulture));
        if (Accounts is { Length: > 0 }) parts.Add("acc=" + string.Join(',', Accounts));
        if (Skip is { Length: > 0 }) parts.Add("skip=" + string.Join(',', Skip));
        if (Extra is { Count: > 0 }) parts.Add("extra=" + string.Join(',', Extra.Select(x => x.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ":" + x.Amount)));
        if (Day is { } d) parts.Add("day=" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return string.Join('&', parts);
    }

    public string Href() => Segment() is { Length: > 0 } s ? "/forecast/" + Uri.EscapeDataString(s) : "/forecast";

    /// <summary>The question of the service for this address.</summary>
    public ForecastAsk Ask(DateOnly today) => new(today.AddDays(Days), Accounts is null ? null : string.Join(',', Accounts), Skip is null ? null : string.Join(',', Skip),
        Extra is null ? null : string.Join(',', Extra.Select(x => x.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ":" + x.Amount)), null, null, Day);
}
