using System.Globalization;

namespace Finance.Contracts;

/// <summary>What narrows and groups Verträge (all of it in the address of the page). Several values of one filter widen it, two filters narrow each other. <see cref="Cycles"/> are <c>monthly</c> (every interval) or <c>monthly:3</c> (that one).</summary>
public sealed record ContractFilter(string? State = null, string? Text = null, Guid[]? AccountIds = null, Guid[]? CategoryIds = null, string[]? Cycles = null, string? Group = null);

/// <summary>The sum of a group for one currency and direction: one payment of each contract, and what they cost in a month and a year. Never added across currencies.</summary>
public sealed record ContractGroupSum(string Currency, string Direction, string Amount, string PerMonth, string PerYear, long Contracts);

/// <summary>A group of the list: a stable <see cref="Key"/> (a band, a rhythm, the id of a category or an account, <c>none</c>), its <see cref="Name"/> when it has one of its own, its contracts in their order, and its sums.</summary>
public sealed record ContractGroup(string Key, string? Name, IReadOnlyList<Guid> Ids, IReadOnlyList<ContractGroupSum> Sums);

/// <summary>
/// Verträge in groups (ARCHITECTURE 14.12), pure: by when the next payment is due, main category, account, rhythm, size of one payment or cost of a year. A group without a contract is not there; every contract is in exactly one.
/// The sums are exact until the end and rounded once, like the fixed costs, so a group of many small contracts is not off by their roundings.
/// </summary>
public static class ContractGroups
{
    public const string Due = "due", Category = "category", Account = "account", Cycle = "cycle", Amount = "amount", Year = "year", None = "none";

    /// <summary>The key of the group, last in every grouping but <see cref="Due"/>, of the contracts whose payments stopped; by due day they have no payment ahead (<see cref="None"/>). They are in no sum.</summary>
    public const string Stopped = "stopped";
    public static readonly string[] Kinds = [Due, Category, Account, Cycle, Amount, Year];

    /// <summary>The limits of the bands: a value belongs to the band whose upper limit it does not reach (50 is in "50-100").</summary>
    public static readonly decimal[] AmountLimits = [10, 25, 50, 100, 250], YearLimits = [100, 250, 500, 1000];

    /// <summary>The keys of <see cref="Due"/> in their order: within a week, the rest of this month, next month, later, no payment ahead.</summary>
    public static readonly string[] DueKeys = ["week", "month", "next_month", "later", None];

    public sealed record Names(IReadOnlyDictionary<Guid, (string Name, Guid? Parent)> Categories, IReadOnlyDictionary<Guid, string> Accounts);

    public static string DueKey(DateOnly? next, DateOnly today)
    {
        if (next is not { } day) return None;
        if (day.DayNumber - today.DayNumber <= 7) return "week";
        var months = (day.Year - today.Year) * 12 + day.Month - today.Month;
        return months switch { 0 => "month", 1 => "next_month", _ => "later" };
    }

    /// <summary>"0-10", "10-25", … and "250-" for what has no upper limit.</summary>
    public static string Band(decimal value, decimal[] limits)
    {
        static string N(decimal d) => d.ToString("0", CultureInfo.InvariantCulture);
        var i = Array.FindIndex(limits, l => value < l);
        return i switch { 0 => "0-" + N(limits[0]), -1 => N(limits[^1]) + "-", _ => N(limits[i - 1]) + "-" + N(limits[i]) };
    }

    public static string CycleKey(string cycle, int interval) => cycle + ":" + interval.ToString(CultureInfo.InvariantCulture);

    /// <summary>The main category of a category: a contract under "Streaming" is in the group of the category above it.</summary>
    private static Guid MainOf(Guid id, Names names) => names.Categories.TryGetValue(id, out var c) && c.Parent is { } up && names.Categories.ContainsKey(up) ? up : id;

    public static List<ContractGroup> Of(string kind, IReadOnlyList<(ContractRow Row, ContractFields Fields)> items, Names names, DateOnly today)
    {
        decimal PerYear(ContractFields f) => f.Amount * ContractCycle.PeriodsPerYear(f.Cycle, f.Interval);
        string Key((ContractRow Row, ContractFields Fields) c) => c.Row.StoppedSince is not null && kind != Due ? Stopped : kind switch
        {
            Due => DueKey(c.Row.NextDay, today),
            Category => c.Fields.CategoryId is { } id ? MainOf(id, names).ToString("D") : None,
            Account => c.Fields.AccountId is { } id ? id.ToString("D") : None,
            Cycle => CycleKey(c.Fields.Cycle, c.Fields.Interval),
            Amount => Band(c.Fields.Amount, AmountLimits),
            _ => Band(PerYear(c.Fields), YearLimits),
        };
        string? Name(string key) => !Guid.TryParse(key, out var id) ? null : kind == Category ? names.Categories.GetValueOrDefault(id).Name : names.Accounts.GetValueOrDefault(id);
        // the dear ones first where the size is what is asked; otherwise the order of the list
        var ordered = kind switch { Amount => items.OrderByDescending(c => c.Fields.Amount), Year => items.OrderByDescending(c => PerYear(c.Fields)), _ => items.OrderBy(_ => 0) };
        var groups = ordered.GroupBy(Key).Select(g => (Group: new ContractGroup(g.Key, Name(g.Key), [.. g.Select(c => c.Row.Id)], Sums([.. g.Where(c => c.Row.StoppedSince is null).Select(c => c.Fields)], PerYear)), First: g.First().Fields));
        return [.. (kind switch
        {
            Due => groups.OrderBy(g => Array.IndexOf(DueKeys, g.Group.Key)),
            Cycle => groups.OrderByDescending(g => ContractCycle.PeriodsPerYear(g.First.Cycle, g.First.Interval)).ThenBy(g => g.Group.Key, StringComparer.Ordinal),
            Amount => groups.OrderByDescending(g => g.First.Amount),
            Year => groups.OrderByDescending(g => PerYear(g.First)),
            _ => groups.OrderBy(g => g.Group.Key == None).ThenBy(g => g.Group.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Group.Key, StringComparer.Ordinal),
        }).Select(g => g.Group).OrderBy(g => g.Key == Stopped)];
    }

    private static List<ContractGroupSum> Sums(IReadOnlyList<ContractFields> items, Func<ContractFields, decimal> perYear) =>
        [.. items.GroupBy(f => (f.Currency, f.Direction)).OrderBy(g => g.Key.Currency, StringComparer.Ordinal).ThenBy(g => g.Key.Direction, StringComparer.Ordinal).Select(g =>
        {
            var (digits, year) = (Money.Digits(g.Key.Currency), g.Sum(perYear));
            string Text(decimal d) => MoneyJson.Text(Math.Round(d, digits, MidpointRounding.AwayFromZero));
            return new ContractGroupSum(g.Key.Currency, g.Key.Direction, Text(g.Sum(f => f.Amount)), Text(year / 12m), Text(year), g.Count());
        })];
}
