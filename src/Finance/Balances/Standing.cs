using Finance.Accounts;

namespace Finance.Balances;

/// <summary>What the noted (pending) bookings of an account add up to in one currency.</summary>
public sealed record NotedSum(Guid AccountId, string Currency, decimal Amount, int Count);

/// <summary>
/// Where an account stands in one currency: the balance the bank has booked, what is noted on top of it (the pending bookings, mostly negative) and what is left when they are through. Konten, the page of an account and the page of a bank
/// all show these three figures, so they are worked out in this one place.
/// </summary>
public sealed record Standing(string Currency, decimal Booked, decimal Noted, int NotedCount)
{
    public decimal Free => Booked + Noted;

    /// <summary>
    /// The current balance per currency (<see cref="CurrentBalance"/>), split into booked and noted. A bank that names only what is available has taken the noted rows off already: the booked figure is then the available one without them, so
    /// they never count twice. When the bank names a booked figure for the same day, that one is taken (an available figure may hold a credit line).
    /// </summary>
    public static IReadOnlyList<Standing> Of(IEnumerable<Balance> latest, string declaredCurrency, IEnumerable<NotedSum> noted)
    {
        var rows = latest as IReadOnlyCollection<Balance> ?? [.. latest];
        var pending = noted.ToDictionary(n => n.Currency, StringComparer.Ordinal);
        return [.. CurrentBalance.Choose(rows, declaredCurrency).PerCurrency.Select(b =>
        {
            var wait = pending.GetValueOrDefault(b.Currency);
            var sum = wait?.Amount ?? 0m;
            var booked = CurrentBalance.Meaning(b.Type) is not ("available" or "expected") ? b.Amount
                : rows.Where(x => x.Currency == b.Currency && x.AsOf == b.AsOf && CurrentBalance.Meaning(x.Type) == "booked").OrderByDescending(x => x.CapturedAt).ThenBy(x => x.Type, StringComparer.Ordinal).ThenByDescending(x => x.Id).FirstOrDefault()?.Amount ?? b.Amount - sum;
            return new Standing(b.Currency, booked, sum, wait?.Count ?? 0);
        })];
    }

    /// <summary>The sums of several accounts, one per currency and never added across currencies (a missing rate is no 1:1).</summary>
    public static IReadOnlyList<Standing> Sum(IEnumerable<Standing> all) =>
        [.. all.GroupBy(s => s.Currency, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new Standing(g.Key, g.Sum(s => s.Booked), g.Sum(s => s.Noted), g.Sum(s => s.NotedCount)))];

    /// <summary>The noted bookings of a person by account and currency: pending, still reported by the bank, not set aside. <c>$1</c> is the owner.</summary>
    internal const string NotedSql = "select account_id, currency, sum(amount), count(*)::int from bookings where user_id = $1 and status = 'pending' and not is_ignored and ended_at is null group by account_id, currency";

    internal static NotedSum ReadNoted(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1).Trim(), r.GetDecimal(2), r.GetInt32(3));
}
