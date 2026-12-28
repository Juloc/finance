using System.Globalization;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The state of Auswertung as its address says it, in one path segment (<c>/analysis/p=quarter&amp;at=2026-11-15&amp;acc=…&amp;col=…</c>, the way the forecast does it, PAGES.md): the kind of period, the day that holds it (or a custom range),
/// the accounts and the collection it is narrowed to. A reload, a link and the back button show the same figures. The first kind is the month, the address of it is the page's own.
/// </summary>
public sealed record AnalysisAddress(string Period = "month", DateOnly? At = null, DateOnly? From = null, DateOnly? To = null, Guid[]? Accounts = null, Guid? Collection = null)
{
    public const string FlowPage = "/analysis/flow";

    /// <summary>The page the address is for: Auswertung, or "Geldfluss" (<see cref="FlowPage"/>), which shows the same period and accounts.</summary>
    public string Page { get; init; } = "/analysis";

    /// <summary>On "Geldfluss" the category that is looked into (<see cref="Into"/>).</summary>
    public string? In { get; init; }

    /// <summary>The kinds the page offers, in the order of its chips: month first (the owner's first option of the draft).</summary>
    public static readonly string[] Kinds = ["month", "quarter", "year", "last12", "pay_cycle", "custom"];

    public static AnalysisAddress Read(string? segment)
    {
        var a = new AnalysisAddress();
        if (string.IsNullOrEmpty(segment)) return a;
        foreach (var part in Uri.UnescapeDataString(segment).Split('&', 8))
        {
            var eq = part.IndexOf('=');
            if (eq < 1) continue;
            var (name, value) = (part[..eq], part[(eq + 1)..]);
            switch (name)
            {
                case "p" when Kinds.Contains(value): a = a with { Period = value }; break;
                case "at": a = a with { At = Day(value) }; break;
                case "from": a = a with { From = Day(value) }; break;
                case "to": a = a with { To = Day(value) }; break;
                case "acc": a = a with { Accounts = value.Length == 0 ? null : [.. value.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()] }; break;
                case "col" when Guid.TryParse(value, out var col): a = a with { Collection = col }; break;
            }
        }
        return a;
    }

    private static DateOnly? Day(string value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string Text(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string Segment()
    {
        var parts = new List<string>();
        if (Period != "month") parts.Add("p=" + Period);
        if (At is { } at) parts.Add("at=" + Text(at));
        if (Period == "custom" && From is { } from) parts.Add("from=" + Text(from));
        if (Period == "custom" && To is { } to) parts.Add("to=" + Text(to));
        if (Accounts is { Length: > 0 }) parts.Add("acc=" + string.Join(',', Accounts));
        if (Collection is { } col) parts.Add("col=" + col);
        return string.Join('&', parts);
    }

    public string Href() => (Segment() is { Length: > 0 } s ? Page + "/" + Uri.EscapeDataString(s) : Page) + (In is null ? "" : "?in=" + In);

    /// <summary>The window "Zeitraum" for this page.</summary>
    public string Choose() => "/analysis/choose/period?q=" + Uri.EscapeDataString(Segment()) + (Page == FlowPage ? "&page=flow" : "") + (In is null ? "" : "&in=" + In);

    /// <summary>The address a window was opened for: its own field says the page.</summary>
    public static AnalysisAddress For(string? segment, string? page, string? into) => Read(segment) with { Page = page == "flow" ? FlowPage : "/analysis", In = page == "flow" ? Into(into) : null };

    public const string None = "none", Rest = "rest";

    /// <summary>What "Geldfluss" can look into: a category by its id, spending without one (<see cref="None"/>) or the small ones together (<see cref="Rest"/>); null for anything else.</summary>
    public static string? Into(string? value) => value is None or Rest || Guid.TryParseExact(value, "D", out _) ? value : null;

    public AnalysisAsk Ask() => new(Period, Period is "month" or "quarter" or "year" or "pay_cycle" ? At : null, Period == "custom" ? From : null, Period == "custom" ? To : null, Accounts, Collection, true, null);
}
