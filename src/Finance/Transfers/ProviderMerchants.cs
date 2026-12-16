using Base.Data;
using Finance.Logic;

namespace Finance.Transfers;

/// <summary>
/// What a bank debit to a payment provider paid for (ARCHITECTURE 13.2, "A payment provider"): after two legs are linked and the other leg is in the person's PayPal account, the bank booking gets the merchant of the payment
/// that funding covered (<see cref="PaymentProviders.MerchantFor"/> decides, this writes). An app-made assignment: it never replaces a merchant the bank booking has, and the <see cref="Finance.Categories.Assigner"/> keeps it while the
/// pair is linked and drops it (decides again from the bank's own text) when it is taken apart. <c>updated_at</c> stays. The caller holds both accounts' locks.
/// </summary>
public static class ProviderMerchants
{
    public static async Task AssignAsync(IWriteDb db, Guid userId, Guid transferId, CancellationToken ct)
    {
        var legs = await db.QueryAsync(
            $"""
             select b.id, b.account_id, b.amount, b.day, b.merchant_id, {PaymentProviders.AccountSql("a")}
             from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id where b.user_id = $1 and b.transfer_id = $2
             """, r => (Id: r.GetGuid(0), Account: r.GetGuid(1), Amount: r.GetDecimal(2), Day: r.IsDBNull(3) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(3), Merchant: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4), Provider: r.GetBoolean(5)), ct, userId, transferId);
        if (legs.Count != 2) return;
        foreach (var (bank, funding) in new[] { (legs[0], legs[1]), (legs[1], legs[0]) })
        {
            if (bank.Provider || !funding.Provider || funding.Day is not { } day) continue;
            var payments = await db.QueryAsync(
                """
                select id, amount, day, merchant_id, is_transfer from bookings
                where user_id = $1 and account_id = $2 and status = 'booked' and amount = $3 and day between $4 and $5
                """, r => new ProviderPayment(r.GetGuid(0), r.GetDecimal(1), r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetBoolean(4)),
                ct, userId, funding.Account, -funding.Amount, day.AddDays(-PaymentProviders.PaymentDaysBefore), day.AddDays(PaymentProviders.PaymentDaysAfter));
            if (PaymentProviders.MerchantFor(bank.Merchant, funding.Amount, day, payments) is { } merchant)
                await db.ExecAsync("update bookings set merchant_id = $3, merchant_source = 'provider' where user_id = $1 and id = $2 and merchant_id is null", ct, userId, bank.Id, merchant);
        }
    }
}
