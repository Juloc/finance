using Base.Data;
using Npgsql;

namespace Finance.Transfers;

/// <summary>
/// The unpaired booked bookings that could be a leg: those whose currency and amount occur with both signs on more than one account, and (for a scope) on one of the touched accounts. The rest (the days, the evidence, "exactly one")
/// is the pure <see cref="TransferDetection"/>'s, which sees every counterpart of an amount, so what it judges unique is unique in the whole history. A window function and not a self-join: right after an import a table has no
/// statistics, a planner then expects one row and nests two loops of a hundred thousand (found by <c>TransferCostTests</c>).
/// </summary>
public static class TransferCandidates
{
    public static readonly string Sql =
        $$"""
        select id, account_id, amount, currency, day, counterparty_norm, counter_iban_token, counter_iban_last4, iban_token, iban_last4, provider from (
          select b.id, b.account_id, b.amount, b.currency, b.day, b.counterparty_norm, b.counter_iban_token, b.counter_iban_last4, a.iban_token, a.iban_last4, ({{PaymentProviders.AccountSql("a")}}) as provider,
            bool_or(b.amount < 0) over w as outgoing, bool_or(b.amount > 0) over w as incoming,
            min(b.account_id::text) over w <> max(b.account_id::text) over w as several,
            ($2::uuid[] is null or bool_or(b.account_id = any($2)) over w) as touched
          from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
          where b.user_id = $1 and b.status = 'booked' and b.transfer_id is null and not b.is_ignored and b.amount <> 0 and b.day is not null and coalesce(b.transfer_source, '') not in ('rule', 'none') and ($3::date is null or b.day >= $3)
          window w as (partition by b.currency, abs(b.amount))
        ) legs where outgoing and incoming and several and touched
        """;

    public static TransferCandidate Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetFieldValue<byte[]>(6),
            r.IsDBNull(8) ? null : r.GetFieldValue<byte[]>(8), r.TextOrNull(7), r.TextOrNull(9), r.GetBoolean(10));
}
