using Base.Data;
using Finance.Accounts;
using Finance.Logic;

namespace Finance.Transfers;

/// <summary>What the other side of a late payment is: the purchase of a debit (<paramref name="IsPurchase"/>), or the debit that paid a purchase.</summary>
public sealed record PayLaterOther(Guid Id, DateOnly Day, bool IsPurchase);

/// <summary>
/// Writes what <see cref="PayLater"/> says (ARCHITECTURE 13.2, "A payment provider"). A debit paid without a plus row is a transfer without a partner: <c>is_transfer</c> with the source <c>auto</c> and no <c>transfer_id</c>, which
/// nothing else writes. A debit paid through a plus row is an ordinary linked pair of the app. Both are the app's own and are judged again every time: what no longer holds (the purchase is deleted or ignored) is taken back. A debit
/// with the person's "no transfer" (<c>none</c>) is never looked at. <c>updated_at</c> stays. Everything runs in the caller's transaction, under the locks of all the person's accounts.
/// </summary>
public static class PayLaterStore
{
    private const string Names = "(' ' || {0}.counterparty_norm || ' ') like '% PAYPAL %'";

    private sealed record Row(Guid Id, Guid AccountId, decimal Amount, string Currency, DateOnly Day, string Norm, bool IsTransfer, Guid? TransferId, string? Source, Guid? MerchantId, bool Refund);

    private sealed record Loaded(List<PayLater.Purchase> Purchases, List<PayLater.Funding> Fundings, List<PayLater.Debit> Debits, HashSet<(Guid, Guid)> Dismissed,
        Dictionary<Guid, Row> Marks, Dictionary<Guid, Row> Links, Dictionary<Guid, Row> Rows);

    private static string Columns(string a) => $"{a}.id, {a}.account_id, {a}.amount, {a}.currency, {a}.day, {a}.counterparty_norm, {a}.is_transfer, {a}.transfer_id, {a}.transfer_source, {a}.merchant_id, {a}.refund_of_id is not null";

    private static Row Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetString(5), r.GetBoolean(6),
        r.IsDBNull(7) ? null : r.GetGuid(7), r.TextOrNull(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.GetBoolean(10));

    /// <summary>Whether the person has a debit that names PayPal at all: without one there is nothing to do.</summary>
    private static async Task<bool> HasDebitAsync(IWriteDb db, Guid userId, CancellationToken ct) =>
        (await db.QueryAsync($"select exists (select 1 from bookings b where b.user_id = $1 and b.amount < 0 and {string.Format(Names, "b")})", r => r.GetBoolean(0), ct, userId))[0];

    /// <summary>The locks a write that may change the outcome takes first, in the order of the ids, so it never waits for another writer the other way round.</summary>
    public static async Task LockAsync(IWriteDb db, Guid userId, CancellationToken ct)
    {
        if (!await HasDebitAsync(db, userId, ct)) return;
        foreach (var account in await db.QueryAsync("select id from accounts where user_id = $1 order by id", r => r.GetGuid(0), ct, userId))
            await db.ExecAsync(AccountLock.Sql, ct, account);
    }

    private static async Task<Loaded> LoadAsync(IWriteDb db, Guid userId, decimal? amount, CancellationToken ct)
    {
        var debits = await db.QueryAsync(
            $"""
             select {Columns("b")} from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
             where b.user_id = $1 and b.status = 'booked' and b.amount < 0 and not b.is_ignored and b.day is not null and b.made_by is null and coalesce(b.transfer_source, '') <> 'none'
               and {string.Format(Names, "b")} and not {PaymentProviders.AccountSql("a")} and ($2::numeric is null or b.amount = -$2)
             """, Read, ct, userId, amount);
        var loaded = new Loaded([], [], [], [], [], [], []);
        if (debits.Count == 0) return loaded;
        var provider = await db.QueryAsync(
            $"""
             select {Columns("b")} from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
             where b.user_id = $1 and b.status = 'booked' and not b.is_ignored and b.day is not null and b.amount <> 0 and abs(b.amount) = any($2) and {PaymentProviders.AccountSql("a")}
             """, Read, ct, userId, debits.Select(d => -d.Amount).Distinct().ToArray());
        var rules = await TransferRuleStore.LoadMemoryAsync(db, userId, ct);
        foreach (var pair in await db.QueryAsync("select a_booking_id, b_booking_id from transfer_dismissals where user_id = $1", r => (A: r.GetGuid(0), B: r.GetGuid(1)), ct, userId))
        {
            loaded.Dismissed.Add((pair.A, pair.B));
            loaded.Dismissed.Add((pair.B, pair.A));
        }
        var partners = provider.Where(x => x.TransferId is not null).ToLookup(x => x.TransferId!.Value);
        var ourPlus = new HashSet<Guid>();
        foreach (var d in debits)
        {
            loaded.Rows[d.Id] = d;
            var fixedMark = false;
            if (d.TransferId is { } transfer)
            {
                // a linked debit is judged again only when the app itself linked it to a plus row days before: that is this rule's pair
                var plus = partners[transfer].FirstOrDefault();
                if (d.Source != "auto" || plus is null || plus.Source != "auto" || d.Day.DayNumber - plus.Day.DayNumber is < PayLater.PlusFrom or > PayLater.Days
                    || TransferDetection.Confirmed(Leg(d), Leg(plus), rules)) continue;
                loaded.Links[d.Id] = plus;
                ourPlus.Add(plus.Id);
            }
            else if (d.Source == "auto") loaded.Marks[d.Id] = d;
            else fixedMark = d.IsTransfer;
            loaded.Debits.Add(new(d.Id, -d.Amount, d.Currency, d.Day, fixedMark));
        }
        foreach (var x in provider)
        {
            loaded.Rows[x.Id] = x;
            if (x.Amount < 0) { if (!x.IsTransfer) loaded.Purchases.Add(new(x.Id, -x.Amount, x.Currency, x.Day)); }
            else if (!x.Refund && x.Source != "none") loaded.Fundings.Add(new(x.Id, x.Amount, x.Currency, x.Day, x.IsTransfer && !ourPlus.Contains(x.Id)));
        }
        return loaded;

        static TransferCandidate Leg(Row r) => new(r.Id, r.AccountId, r.Amount, r.Currency, r.Day, r.Norm);
    }

    /// <summary>The merchant of the purchase, when every purchase of this amount the debit could have paid has the same one.</summary>
    private static Guid? MerchantOf(Loaded l, PayLater.Paid paid)
    {
        var d = l.Rows[paid.Debit];
        var found = l.Purchases.Where(p => p.Amount == -d.Amount && p.Currency == d.Currency && d.Day.DayNumber - p.Day.DayNumber is >= -PayLater.Before and <= PayLater.Days)
            .Select(p => l.Rows[p.Id].MerchantId).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Brings the person's debits in line with the rule. Safe to run again and again: what already holds is not written.</summary>
    public static async Task ApplyAsync(SqlTx tx, TimeProvider time, Guid userId, CancellationToken ct)
    {
        var db = new TxDb(tx);
        if (!await HasDebitAsync(db, userId, ct)) return;
        await LockAsync(db, userId, ct);
        var l = await LoadAsync(db, userId, null, ct);
        var wanted = PayLater.Plan(l.Purchases, l.Fundings, l.Debits, l.Dismissed).ToDictionary(p => p.Debit);

        foreach (var (debit, plus) in l.Links)
        {
            if (wanted.TryGetValue(debit, out var w) && w.Funding == plus.Id) { wanted.Remove(debit); continue; }
            await db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null, merchant_id = case when merchant_source = 'provider' then null else merchant_id end, merchant_source = case when merchant_source = 'provider' then null else merchant_source end where user_id = $1 and transfer_id = $2 and transfer_source = 'auto'",
                ct, userId, l.Rows[debit].TransferId);
        }
        foreach (var debit in l.Marks.Keys.Where(d => !wanted.ContainsKey(d)))
            await db.ExecAsync("update bookings set is_transfer = false, transfer_source = null, merchant_id = case when merchant_source = 'provider' then null else merchant_id end, merchant_source = case when merchant_source = 'provider' then null else merchant_source end where user_id = $1 and id = $2 and transfer_id is null and transfer_source = 'auto'",
                ct, userId, debit);

        foreach (var paid in wanted.Values)
        {
            if (paid.Funding is { } plus) { await TransfersLogic.LinkAsync(tx, time, userId, paid.Debit, plus, "auto", ct); continue; }
            await db.ExecAsync("update bookings set is_transfer = true, transfer_source = 'auto' where user_id = $1 and id = $2 and transfer_id is null and transfer_source is null", ct, userId, paid.Debit);
            if (MerchantOf(l, paid) is { } merchant)
                await db.ExecAsync("update bookings set merchant_id = $3, merchant_source = 'provider' where user_id = $1 and id = $2 and merchant_id is null and transfer_source = 'auto'", ct, userId, paid.Debit, merchant);
        }
    }

    /// <summary>The debit of the late pair this booking is half of (the app's own link to a plus row days before), or null.</summary>
    public static async Task<Guid?> LatePairDebitAsync(IWriteDb db, Guid userId, Guid bookingId, decimal amount, CancellationToken ct)
    {
        var l = await LoadAsync(db, userId, Math.Abs(amount), ct);
        foreach (var (debit, plus) in l.Links)
            if (debit == bookingId || plus.Id == bookingId) return debit;
        return null;
    }

    /// <summary>For the page of a booking: the purchase a debit paid late, or the late debit of a purchase; null when this booking is neither.</summary>
    public static async Task<PayLaterOther?> OtherAsync(IWriteDb db, Guid userId, Guid bookingId, decimal amount, CancellationToken ct)
    {
        var l = await LoadAsync(db, userId, Math.Abs(amount), ct);
        var paid = PayLater.Plan(l.Purchases, l.Fundings, l.Debits, l.Dismissed)
            .FirstOrDefault(p => (p.Debit == bookingId || p.Purchase == bookingId) && (l.Marks.ContainsKey(p.Debit) || (l.Links.TryGetValue(p.Debit, out var plus) && plus.Id == p.Funding)));
        if (paid is null) return null;
        var other = paid.Debit == bookingId ? paid.Purchase : paid.Debit;
        return new(other, l.Rows[other].Day, paid.Debit == bookingId);
    }
}
