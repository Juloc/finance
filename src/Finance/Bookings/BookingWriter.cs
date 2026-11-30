using Base.Data;
using Finance.Categories;
using Npgsql;

namespace Finance.Bookings;

/// <summary>A booking that is about to exist, whichever way it comes (a file, a bank, a person's hand). <see cref="FileCategoryId"/> is the category a file brought, which counts as the person's.</summary>
public sealed record NewBooking(
    Guid Id, string Key, string Status, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency, string Counterparty, string Purpose, string? Mcc,
    byte[]? CounterIbanToken, string? CounterIbanLast4, byte[]? SealedRaw, Guid? FileCategoryId = null, bool FileTransfer = false);

/// <summary>
/// <b>The one place a booking is inserted</b> (ARCHITECTURE 13.3; a source test fails for any other <c>insert into bookings</c>). Everything a booking
/// is assigned happens here, so it has its merchant, its category, its transfer mark and the contract it pays the moment it exists, whether it came from a file, from the bank
/// sync or from a person's hand: the merchant from its counterparty's spelling, a transfer by a rule, the category by <see cref="Categorizer"/> unless a file
/// brought one (then it is the person's, source <c>import</c>). Pending rows are assigned too, so a row looks right while it waits.
/// </summary>
public sealed class BookingWriter
{
    private const int Batch = 2000;

    /// <summary>Inserts the rows in batches of 2 000 under the lock the caller already holds (<see cref="Accounts.AccountLock"/>), at the moment <paramref name="now"/>.</summary>
    public async Task InsertAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, DateTimeOffset now, IReadOnlyList<NewBooking> rows, AssignmentContext context, CancellationToken ct)
    {
        foreach (var batch in rows.Chunk(Batch))
        {
            var norm = batch.Select(b => Counterparty.Normalise(b.Counterparty)).ToArray();
            var assigned = batch.Select((b, i) => context.Assign(accountId, new Facts(b.Amount, b.Counterparty, norm[i], b.Purpose, b.Mcc, b.CounterIbanToken, null))).ToArray();
            var contracts = batch.Select((b, i) => context.MatchContract(b.Counterparty, b.Amount, b.Currency, b.BookingDay ?? b.ValueDay, b.FileTransfer || assigned[i].Transfer)).ToArray();
            await conn.ExecAsync(tx,
                """
                insert into bookings (id, user_id, account_id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, mcc, counter_iban_token,
                  counter_iban_last4, raw, category_id, category_source, merchant_id, is_transfer, transfer_source, contract_id, contract_source, first_seen_at, updated_at)
                select t.id, $2, $3, t.key, t.status, t.booking_day, t.value_day, t.amount, t.currency, t.counterparty, t.counterparty_norm, t.purpose, t.mcc, t.counter_iban_token,
                  t.counter_iban_last4, t.raw, t.category_id, t.category_source, t.merchant_id, t.is_transfer, t.transfer_source, t.contract_id, case when t.contract_id is null then null else 'auto' end, $4, $4
                from unnest($1::uuid[], $5::text[], $6::text[], $7::date[], $8::date[], $9::numeric[], $10::char(3)[], $11::text[], $12::text[], $13::text[], $14::text[], $15::bytea[],
                            $16::text[], $17::bytea[], $18::uuid[], $19::text[], $20::uuid[], $21::boolean[], $22::text[], $23::uuid[])
                  as t(id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, mcc, counter_iban_token, counter_iban_last4, raw,
                       category_id, category_source, merchant_id, is_transfer, transfer_source, contract_id)
                """, ct, batch.Select(b => b.Id).ToArray(), userId, accountId, now, batch.Select(b => b.Key).ToArray(), batch.Select(b => b.Status).ToArray(),
                batch.Select(b => b.BookingDay).ToArray(), batch.Select(b => b.ValueDay).ToArray(), batch.Select(b => b.Amount).ToArray(), batch.Select(b => b.Currency).ToArray(),
                batch.Select(b => b.Counterparty).ToArray(), norm, batch.Select(b => b.Purpose).ToArray(), batch.Select(b => b.Mcc).ToArray(),
                batch.Select(b => b.CounterIbanToken).ToArray(), batch.Select(b => b.CounterIbanLast4).ToArray(), batch.Select(b => b.SealedRaw).ToArray(),
                batch.Select((b, i) => b.FileCategoryId ?? assigned[i].CategoryId).ToArray(),
                batch.Select((b, i) => b.FileCategoryId is not null ? Categorizer.Import : assigned[i].CategorySource).ToArray(),
                assigned.Select(a => a.MerchantId).ToArray(),
                batch.Select((b, i) => b.FileTransfer || assigned[i].Transfer).ToArray(),
                batch.Select((b, i) => b.FileTransfer ? "import" : assigned[i].Transfer ? "rule" : null).ToArray(), contracts);
        }
    }
}
