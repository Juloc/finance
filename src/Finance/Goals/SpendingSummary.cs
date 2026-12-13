using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Goals;

/// <summary>What the summary is asked for: a period (at most three years, by default the last 90 days), what to group by (<c>category</c>, <c>weekday</c>, <c>month</c>) and which way the money went (<c>out</c>, <c>in</c>, <c>both</c>).</summary>
public sealed record SpendingQuery(DateOnly? From, DateOnly? To, string? Group, string? Direction);

/// <summary>One group of one currency: its key, its label in the person's language, the signed sum (money out is negative; a refund counts against what was spent) and how many counted rows are in it.</summary>
public sealed record SpendingGroup(string Key, string Label, string Sum, string Currency, int Count);

public sealed record SpendingSummary(DateOnly From, DateOnly To, string Group, string Direction, IReadOnlyList<SpendingGroup> Groups, bool Truncated = false);

/// <summary>
/// The spending summary of a tool (docs/plans/AI-TOOLS-GOALS.md): ONE statement over <c>counted_rows</c> (no transfers, no ignored rows, no pending), of the person's own rows only. Sums are per currency and never added across currencies.
/// The most that is returned is <see cref="MaxGroups"/> groups of EACH currency, the largest by sum first (a currency with small numbers never loses its groups to one with large ones); <c>Truncated</c> says that groups were left out (AI-8).
/// </summary>
public static class SpendingSummaries
{
    public const int MaxGroups = 60, DefaultDays = 90, MaxYears = 3;
    public static readonly string[] Groups = ["category", "weekday", "month"], Directions = ["out", "in", "both"];

    private static readonly string[] DayDe = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"], DayEn = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    // out: money that went out (and a refund, which comes in on a row that points at what it refunds); in: money that came in and is no refund
    private const string Statement =
        """
        with g as (
        select case $4 when 'category' then coalesce(cr.category_id::text, '') when 'weekday' then extract(isodow from cr.day)::int::text else to_char(cr.day, 'YYYY-MM') end as k,
               max(c.name) as name, cr.currency, sum(cr.amount) as total, count(*)::int as n
        from counted_rows cr left join categories c on c.user_id = cr.user_id and c.id = cr.category_id
        where cr.user_id = $1 and cr.status = 'booked' and cr.day >= $2 and cr.day <= $3
          and ($5 = 'both' or ($5 = 'out' and (cr.amount < 0 or cr.original_account_id is not null)) or ($5 = 'in' and cr.amount > 0 and cr.original_account_id is null))
        group by 1, cr.currency
        )
        select k, name, currency, total, n from (
            select k, name, currency, total, n, row_number() over (partition by currency order by abs(total) desc, k) as rn from g) ranked
        where rn <= $6 + 1
        order by abs(total) desc, k, currency
        """;

    public static Error? Check(SpendingQuery q, DateOnly today)
    {
        var v = new Validator();
        if (q.Group is not null) v.OneOf("group", q.Group, Groups);
        if (q.Direction is not null) v.OneOf("direction", q.Direction, Directions);
        var (from, to) = Period(q, today);
        if (to < from || (from.Year + MaxYears <= 9999 && from.AddYears(MaxYears) < to)) v.Fail(q.From is null ? "to" : "from", Validator.OutOfRange);
        return v.Error;
    }

    private static (DateOnly From, DateOnly To) Period(SpendingQuery q, DateOnly today)
    {
        var to = q.To ?? today;
        return (q.From ?? (to.DayNumber < DefaultDays ? DateOnly.MinValue : to.AddDays(-DefaultDays)), to);       // never past the edge of the calendar (AI-9)
    }

    public static async ValueTask<SpendingSummary> ReadAsync(SqlScope sql, Guid userId, string language, SpendingQuery q, DateOnly today, CancellationToken ct, int max = MaxGroups)
    {
        var (from, to) = Period(q, today);
        var group = q.Group ?? "category";
        var direction = q.Direction ?? "out";
        var de = language != "en";
        var rows = await sql.QueryAsync(Statement, Map, ct, userId, from, to, group, direction, max);
        // the statement hands back one more than the most of each currency: that one is the proof that something was cut, and is not shown
        var kept = new List<SpendingGroup>();
        var perCurrency = new Dictionary<string, int>();
        var truncated = false;
        foreach (var r in rows)
        {
            var n = perCurrency[r.Currency] = perCurrency.GetValueOrDefault(r.Currency) + 1;
            if (n > max) { truncated = true; continue; }
            kept.Add(new SpendingGroup(r.Key, Label(group, r.Key, r.Name, de), MoneyJson.Text(r.Sum), r.Currency, r.Count));
        }
        return new(from, to, group, direction, kept, truncated);
    }

    private sealed record Raw(string Key, string? Name, string Currency, decimal Sum, int Count);

    private static Raw Map(NpgsqlDataReader r) => new(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetInt32(4));

    private static string Label(string group, string key, string? name, bool de) => group switch
    {
        "category" => name ?? (de ? "Ohne Kategorie" : "Uncategorised"),
        "weekday" => int.TryParse(key, out var d) && d is >= 1 and <= 7 ? (de ? DayDe : DayEn)[d - 1] : key,
        _ => key,
    };
}
