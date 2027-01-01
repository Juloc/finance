using Base.Data;
using Npgsql;

namespace Finance.Transfers;

/// <summary>
/// The unpaired booked bookings (<c>$2</c>: from this day on, or null). Which of them can have a partner is <see cref="Possible"/>; the days, the evidence and "exactly one" are the pure
/// <see cref="TransferDetection"/>'s. A window function and not a self-join: right after an import a table has no
/// statistics, a planner then expects one row and nests two loops of a hundred thousand (found by <c>TransferCostTests</c>).
/// </summary>
public static class TransferCandidates
{
    public static readonly string Sql =
        $$"""
        select id, account_id, amount, currency, day, counterparty_norm, counter_iban_token, counter_iban_last4, iban_token, iban_last4, provider, purpose, month_count = 1, is_transfer, split from (
          select b.id, b.account_id, b.amount, b.currency, b.day, b.counterparty_norm, b.counter_iban_token, b.counter_iban_last4, a.iban_token, a.iban_last4, ({{PaymentProviders.AccountSql("a")}}) as provider, b.purpose, b.is_transfer, exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id) as split,
            b.status = 'booked' and b.transfer_id is null and coalesce(b.transfer_source, '') <> 'none' and ($2::date is null or b.day >= $2) as free,
            count(*) over (partition by b.account_id, b.currency, abs(b.amount), date_trunc('month', b.day)) as month_count
          from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
          where b.user_id = $1 and b.status = 'booked' and not b.is_ignored and b.amount <> 0 and b.day is not null
        ) every
        where free
        """;

    /// <summary>The legs that can have a partner at all: currency and amount with both signs on more than one account, and (for a scope) on one of the touched accounts.</summary>
    public static List<TransferCandidate> Possible(IEnumerable<TransferCandidate> all, Guid[]? accounts) =>
        [.. all.GroupBy(c => (c.Currency, Math.Abs(c.Amount)))
            .Where(g => g.Any(c => c.Amount < 0) && g.Any(c => c.Amount > 0) && g.Select(c => c.AccountId).Distinct().Skip(1).Any() && (accounts is null || g.Any(c => accounts.Contains(c.AccountId))))
            .SelectMany(g => g)];

    public static TransferCandidate Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetFieldValue<byte[]>(6),
            r.IsDBNull(8) ? null : r.GetFieldValue<byte[]>(8), r.TextOrNull(7), r.TextOrNull(9), r.GetBoolean(10), Alone: r.GetBoolean(12)) { Purpose = r.GetString(11), Marked = r.GetBoolean(13), Split = r.GetBoolean(14) };
}
