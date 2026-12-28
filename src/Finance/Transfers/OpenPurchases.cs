using Base.Data;
using Finance.Bookings;

namespace Finance.Transfers;

/// <summary>A purchase made with "pay in 30 days" that no debit has paid yet. <see cref="DueOn"/> is the day it is expected on, not one that was told.</summary>
public sealed record OpenPurchase(Guid Id, string Name, decimal Amount, string Currency, DateOnly Day)
{
    public DateOnly DueOn => Day.AddDays(PayLater.UsualDays);
}

/// <summary>
/// What a person still owes for purchases of <see cref="PayLater"/>: the purchases of the PayPal account in reach of a debit that none has paid. PayPal does not say how a purchase is paid, so this speaks only for a person who has
/// paid this way before, and only once the usual days in which a bank pays at once have passed.
/// </summary>
public static class OpenPurchases
{
    /// <summary>A bank that pays at once has done so by then.</summary>
    public const int Settled = PaymentProviders.PaymentDaysBefore + 1;

    private const string PayPal = "(' ' || b.counterparty_norm || ' ') like '% PAYPAL %'";

    /// <summary>
    /// A purchase of a file that the bank brought too, under another name of the shop: the app asks "Ist das dieselbe Zahlung?" (16.4), and until that is answered the debit would pay one of the two and leave the other owed.
    /// A row that names PayPal itself is no purchase but PayPal settling an earlier one.
    /// </summary>
    private static readonly string Twice =
        $"""
        (b.key like 'file:%' or b.key like 'finanzguru:%') and exists (select 1 from bookings o where o.user_id = b.user_id and o.account_id = b.account_id and o.amount = b.amount and o.currency = b.currency
          and o.status = 'booked' and not o.is_ignored and o.day between b.day - {Finance.Hints.SamePayment.MaxDays} and b.day + {Finance.Hints.SamePayment.MaxDays} and (o.key like 'er:%' or o.key like 'fp:%' or o.key like 'fints:%'))
        """;

    private static readonly string Sql =
        $"""
        select b.id, b.amount, b.currency, b.day, {PaymentProviders.AccountSql("a")}, b.is_transfer, b.transfer_id is not null, coalesce(b.transfer_source, ''), b.refund_of_id is not null, b.counterparty, m.name
        from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id left join merchants m on m.user_id = b.user_id and m.id = b.merchant_id
        where b.user_id = $1 and b.status = 'booked' and not b.is_ignored and b.amount <> 0 and b.day between $2 and $3
          and ({PaymentProviders.AccountSql("a")} and not (b.amount < 0 and ({PayPal} or {Twice})) or not {PaymentProviders.AccountSql("a")} and b.amount < 0 and b.made_by is null and {PayPal})
        order by b.day, b.id
        """;

    // a debit that PayLater marked or paired itself: the person has paid this way
    private static readonly string UsedSql =
        $"""
        select exists (select 1 from bookings b where b.user_id = $1 and b.amount < 0 and b.is_transfer and b.transfer_source = 'auto' and {PayPal}
          and (b.transfer_id is null or exists (select 1 from bookings p where p.user_id = b.user_id and p.transfer_id = b.transfer_id and p.id <> b.id and b.day - p.day >= {PayLater.PlusFrom})))
        """;

    private sealed record Row(Guid Id, decimal Amount, string Currency, DateOnly Day, bool Provider, bool IsTransfer, bool Linked, string Source, bool Refund, string Name);

    public sealed class Read
    {
        private readonly SqlBatch.Rows<bool> _used;
        private readonly SqlBatch.Rows<Row> _rows;

        internal Read(SqlBatch batch, Guid userId, DateOnly today)
        {
            _used = batch.Add(UsedSql, r => r.GetBoolean(0), userId);
            _rows = batch.Add(Sql, r => new Row(r.GetGuid(0), r.GetDecimal(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetBoolean(4), r.GetBoolean(5), r.GetBoolean(6), r.GetString(7), r.GetBoolean(8),
                CounterpartyName.Shown(r.TextOrNull(10), r.GetString(9))), userId, today.AddDays(-PayLater.Days - PaymentProviders.PaymentDaysBefore), today);
        }

        public IReadOnlyList<OpenPurchase> Items(DateOnly today)
        {
            if (_used.Items is not [true]) return [];
            var rows = _rows.Items;
            var names = rows.ToDictionary(r => r.Id, r => r.Name);
            var open = PayLater.Open(
                rows.Where(r => r.Provider && r.Amount < 0 && !r.IsTransfer).Select(r => new PayLater.Purchase(r.Id, -r.Amount, r.Currency, r.Day)),
                rows.Where(r => r.Provider && r.Amount > 0 && !r.Refund && r.Source != "none").Select(r => new PayLater.Funding(r.Id, r.Amount, r.Currency, r.Day, r.IsTransfer)),
                // a debit that is linked has paid the purchase of its plus row
                rows.Where(r => !r.Provider && !r.Linked).Select(r => new PayLater.Debit(r.Id, -r.Amount, r.Currency, r.Day, r.IsTransfer)));
            return [.. open.Where(p => p.Day <= today.AddDays(-Settled) && p.Day >= today.AddDays(-PayLater.Days)).Select(p => new OpenPurchase(p.Id, names[p.Id], p.Amount, p.Currency, p.Day)).OrderBy(p => p.Day).ThenBy(p => p.Id)];
        }
    }

    public static Read Add(SqlBatch batch, Guid userId, DateOnly today) => new(batch, userId, today);
}
