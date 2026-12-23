using System.Globalization;

namespace Finance.Forecast;

/// <summary>One one-off payment that is played through: its day, the signed amount, what it is, and whether it is counted at the moment.</summary>
public sealed record OncePayment(DateOnly Day, string Amount, string Name = "", bool Off = false);

/// <summary>
/// The state of the forecast page as its address says it (<c>/forecast?q=h=365&amp;off=…&amp;extra=2027-02-03:-800:Urlaub</c>, one escaped value): the span, the accounts, what is left out, the figures that are changed, the one-off payments and how the
/// picture looks. A reload, a link and the back button show the same forecast. Nothing of it is saved: what a person plays through is the address.
/// </summary>
/// <param name="Days">The days to come; <see cref="UntilSalary"/> and <see cref="To"/> say the end in another way.</param>
/// <param name="Off">What is not counted: a kind (<see cref="ForecastPlay"/>), the id of a contract, a budget, a goal or a noted booking, "spend" or "income" of the habits.</param>
/// <param name="Saving">What is put aside for goals is counted: it is not unless asked for, because it stays the person's money.</param>
/// <param name="Amounts">Other figures to count with, by the same ids, without a sign.</param>
/// <param name="Signs">Which payments have a sign: "" the special ones, "largest" of each month, "none".</param>
/// <param name="Hide">Parts of the picture that are not shown: "past", "band".</param>
/// <param name="Open">The kind that is open when the page comes.</param>
public sealed record ForecastAddress(int Days = ForecastAddress.DefaultDays, bool UntilSalary = false, DateOnly? From = null, DateOnly? To = null, Guid[]? Accounts = null, IReadOnlyList<string>? Off = null, bool Saving = false,
    IReadOnlyList<KeyValuePair<string, string>>? Amounts = null, IReadOnlyList<OncePayment>? Extra = null, string Signs = "", IReadOnlyList<string>? Hide = null, string Open = "")
{
    public const int MaxDays = ForecastSeries.MaxYears * 365;
    /// <summary>The span the page opens with: six months (what a person asks first is "how much will I have in half a year").</summary>
    public const int DefaultDays = 183;
    private const int MaxItems = 60, MaxName = 40;

    public static ForecastAddress Read(string? text)
    {
        var a = new ForecastAddress();
        if (string.IsNullOrEmpty(text)) return a;
        foreach (var part in text.Split('&', 16))
        {
            var eq = part.IndexOf('=');
            if (eq < 1) continue;
            var (name, value) = (part[..eq], part[(eq + 1)..]);
            switch (name)
            {
                case "h" when value == "salary": a = a with { UntilSalary = true }; break;
                case "h" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days): a = a with { Days = Math.Clamp(days, 1, MaxDays) }; break;
                case "from" when Day(value) is { } from: a = a with { From = from }; break;
                case "to" when Day(value) is { } to: a = a with { To = to }; break;
                case "acc": a = a with { Accounts = value.Length == 0 ? null : [.. value.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()] }; break;
                case "off" or "skip": a = a with { Off = Merge(a.Off, value.Split(',', MaxItems).Where(ForecastPlay.IsId)) }; break;      // "skip" is the name an older address used for contracts
                case "with": a = a with { Saving = value == ForecastPlay.Saving }; break;
                case "sum": a = a with { Amounts = Figures(value) }; break;
                case "extra": a = a with { Extra = Payments(value) }; break;
                case "signs" when value is "largest" or "none": a = a with { Signs = value }; break;
                case "hide": a = a with { Hide = Merge(null, value.Split(',', 3).Where(x => x is "past" or "band")) }; break;
                case "open" when ForecastPlay.Kinds.Contains(value): a = a with { Open = value }; break;
            }
        }
        return a;
    }

    private static DateOnly? Day(string value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static IReadOnlyList<string>? Merge(IReadOnlyList<string>? had, IEnumerable<string> more) => (had ?? []).Concat(more).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } all ? all : null;

    private static List<KeyValuePair<string, string>>? Figures(string value)
    {
        var read = new List<KeyValuePair<string, string>>();
        foreach (var x in value.Split(',', MaxItems).Select(x => x.Split(':')))
            if (x.Length == 2 && ForecastPlay.IsId(x[0]) && ForecastPlay.Figure(x[1]) is >= 0 && read.TrueForAll(r => r.Key != x[0])) read.Add(new(x[0], x[1]));
        return read.Count > 0 ? read : null;
    }

    private static List<OncePayment>? Payments(string value)
    {
        var read = new List<OncePayment>();
        foreach (var x in value.Split(',', ForecastService.MaxExtra).Select(x => x.Split(':')))
            if (x.Length is >= 2 and <= 4 && Day(x[0]) is { } day && ForecastPlay.Figure(x[1]) is not (null or 0)) read.Add(new(day, x[1], x.Length > 2 ? Name(Uri.UnescapeDataString(x[2])) : "", x.Length > 3 && x[3] == "off"));
        return read.Count > 0 ? read : null;
    }

    /// <summary>The name of a one-off payment: one line, not longer than a row shows.</summary>
    public static string Name(string? text)
    {
        var line = new string([.. (text ?? "").Where(c => !char.IsControl(c))]).Trim();
        return line.Length <= MaxName ? line : line[..(char.IsHighSurrogate(line[MaxName - 1]) ? MaxName - 1 : MaxName)];
    }

    private static string Text(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>This state as one text (empty: the page as it opens).</summary>
    public string Segment()
    {
        var parts = new List<string>();
        if (UntilSalary) parts.Add("h=salary"); else if (Days != DefaultDays && To is null) parts.Add("h=" + Days.ToString(CultureInfo.InvariantCulture));
        if (From is { } from) parts.Add("from=" + Text(from));
        if (To is { } to) parts.Add("to=" + Text(to));
        if (Accounts is { Length: > 0 }) parts.Add("acc=" + string.Join(',', Accounts));
        if (Off is { Count: > 0 }) parts.Add("off=" + string.Join(',', Off));
        if (Saving) parts.Add("with=" + ForecastPlay.Saving);
        if (Amounts is { Count: > 0 }) parts.Add("sum=" + string.Join(',', Amounts.Select(x => x.Key + ":" + x.Value)));
        if (Extra is { Count: > 0 }) parts.Add("extra=" + string.Join(',', Extra.Select(x => Text(x.Day) + ":" + x.Amount + (x.Name.Length > 0 || x.Off ? ":" + Uri.EscapeDataString(x.Name) : "") + (x.Off ? ":off" : ""))));
        if (Signs.Length > 0) parts.Add("signs=" + Signs);
        if (Hide is { Count: > 0 }) parts.Add("hide=" + string.Join(',', Hide));
        if (Open.Length > 0) parts.Add("open=" + Open);
        return string.Join('&', parts);
    }

    public string Href() => Segment() is { Length: > 0 } s ? "/forecast?q=" + Uri.EscapeDataString(s) : "/forecast";

    /// <summary>Whether something is played through: the picture then shows the line without it, too, and one key puts all back.</summary>
    public bool Changed => Off is not null || Saving || Amounts is not null || Extra is not null;

    /// <summary>The same span and picture with nothing played through.</summary>
    public ForecastAddress Back() => this with { Off = null, Saving = false, Amounts = null, Extra = null, Open = "" };

    public bool Hides(string part) => Hide?.Contains(part) == true;
    public bool IsOff(string id) => Off?.Contains(id) == true;

    /// <summary>The first day of the picture: as far back as fits the span (a month before the next salary, three months before three or six, half a year before one year, a year before two), or the day asked for; never after today, never more than two years back.</summary>
    public DateOnly Start(DateOnly today)
    {
        if (From is { } f) return f > today ? today : f < today.AddYears(-2) ? today.AddYears(-2) : f;
        return today.AddMonths(UntilSalary ? -1 : To is not null || Days <= 200 ? -3 : Days <= 400 ? -6 : -12);
    }

    /// <summary>The last day of the picture, when it does not depend on the salary: at least tomorrow, at most ten years ahead.</summary>
    public DateOnly End(DateOnly today) => To is not { } to ? today.AddDays(Days) : to <= today ? today.AddDays(1) : to > today.AddDays(MaxDays) ? today.AddDays(MaxDays) : to;
}
