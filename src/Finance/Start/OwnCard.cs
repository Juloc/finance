using System.Globalization;
using System.Text.RegularExpressions;
using Finance.Logic;

namespace Finance.Start;

/// <summary>
/// The choice behind a card of the kind <see cref="Kind"/> (ARCHITECTURE 16.11): what it shows, how, together or each part by itself, which parts, how long, compared with what, a target line and a colour. Its name is the card's title.
/// It is kept in the card's settings as text; <see cref="Why"/> is the one place that checks them (<see cref="BoardLayout.Why"/> calls it for the page, the service, the tool and a restore).
/// An id of a part that is gone stays stored and is ignored when the card is drawn.
/// </summary>
public sealed partial record OwnCard(string What, string How, bool Apart, IReadOnlyList<string> Ids, int Months, string Compare, decimal? Target, int? Colour)
{
    public const string Kind = "own";
    public const int MaxName = 40, MaxIds = 30;

    // a target as it is stored: at most nine digits, a dot and two
    [GeneratedRegex("^[0-9]{1,9}(\\.[0-9]{1,2})?$")]
    private static partial Regex Amount();

    public const string Accounts = "accounts", Worth = "worth", InOut = "inout", Spending = "spending", Income = "income", Budgets = "budgets", Contracts = "contracts", Goals = "goals", Depot = "depot";
    public const string Number = "number", Line = "line", Bars = "bars", Pie = "pie", Meters = "meters";

    private static readonly string[] All = [Number, Line, Bars, Pie, Meters], Course = [Number, Line, Bars];

    /// <summary>The names of the settings.</summary>
    public static readonly string[] Fields = ["what", "how", "split", "ids", "months", "compare", "target", "colour"];

    /// <summary>What goes with what (the draft's GEHT), in the order a window offers them.</summary>
    public static readonly IReadOnlyList<(string What, string[] How)> Goes =
    [
        (Accounts, All), (Worth, All), (InOut, Course), (Spending, All), (Income, Course),
        (Budgets, [Number, Bars, Pie, Meters]), (Contracts, All), (Goals, All), (Depot, All),
    ];

    public static readonly int[] Spans = [3, 6, 12];
    /// <summary>Nothing, the month before, or January.</summary>
    public static readonly string[] Comparisons = ["none", "month", "year"];

    // the parts of these have no row of their own: they are named
    private static readonly Dictionary<string, string[]> Named = new() { [Worth] = ["accounts", "depots", "assets", "debts"], [InOut] = ["income", "spending"] };

    /// <summary>More of it is good news (money one has or gets); more of the others is bad (money one spends).</summary>
    public static bool MoreIsGood(string what) => what is Accounts or Worth or InOut or Income or Goals or Depot;

    /// <summary>The first thing wrong with the settings of an own card, or null.</summary>
    public static string? Why(IReadOnlyDictionary<string, string> s) => Parse(s, out var bad) is null ? bad : null;

    public static OwnCard? Parse(IReadOnlyDictionary<string, string> s) => Parse(s, out _);

    private static OwnCard? Parse(IReadOnlyDictionary<string, string> s, out string bad)
    {
        bad = "";
        foreach (var key in s.Keys)
            if (!Fields.Contains(key)) { bad = key; return null; }
        var what = s.GetValueOrDefault("what") ?? "";
        var goes = Goes.FirstOrDefault(g => g.What == what).How;
        if (goes is null) { bad = "what"; return null; }
        var how = s.GetValueOrDefault("how") ?? Number;
        if (!goes.Contains(how)) { bad = "how"; return null; }
        var split = s.GetValueOrDefault("split") ?? "together";
        if (split is not ("together" or "apart")) { bad = "split"; return null; }
        var ids = (s.GetValueOrDefault("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (ids.Length > MaxIds || ids.Distinct().Count() != ids.Length || !ids.All(id => IsId(what, id))) { bad = "ids"; return null; }
        var months = 12;
        if (s.TryGetValue("months", out var m) && (!int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out months) || !Spans.Contains(months))) { bad = "months"; return null; }
        var compare = s.GetValueOrDefault("compare") ?? "none";
        if (!Comparisons.Contains(compare)) { bad = "compare"; return null; }
        decimal? target = null;
        if (s.TryGetValue("target", out var t) && t.Length > 0)
        {
            if (!Amount().IsMatch(t)) { bad = "target"; return null; }
            target = ImportNumber.Parse(t, ImportNumber.ThreeDigitTail.Decimal);
        }
        int? colour = null;
        if (s.TryGetValue("colour", out var c) && c.Length > 0)
        {
            if (c.Length != 1 || !char.IsAsciiDigit(c[0])) { bad = "colour"; return null; }
            colour = c[0] - '0';
        }
        return new(what, how, split == "apart", ids, months, compare, target, colour);
    }

    private static bool IsId(string what, string id) =>
        Named.TryGetValue(what, out var names) ? names.Contains(id) || what == Worth && Guid.TryParseExact(id, "D", out _)      // net worth: a group, or one thing by itself
        : (id == "none" && what is Spending or Income or Contracts) || Guid.TryParseExact(id, "D", out _);

    /// <summary>The settings as they are stored: what is the usual is left out.</summary>
    public Dictionary<string, string> Settings()
    {
        var s = new Dictionary<string, string> { ["what"] = What, ["how"] = How };
        if (Apart) s["split"] = "apart";
        if (Ids.Count > 0) s["ids"] = string.Join(',', Ids);
        if (Months != 12) s["months"] = Months.ToString(CultureInfo.InvariantCulture);
        if (Compare != "none") s["compare"] = Compare;
        if (Target is { } t) s["target"] = t.ToString(CultureInfo.InvariantCulture);
        if (Colour is { } c) s["colour"] = c.ToString(CultureInfo.InvariantCulture);
        return s;
    }
}
