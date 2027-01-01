using Base.Data;
using Finance.Categories;
using Npgsql;

namespace Finance.Bookings;

/// <summary>
/// What a booking of a person's own export carries as it was (ARCHITECTURE 18.4): the owner's fields, its assignments and its two times are written as they stand, never decided again. The links to other
/// bookings (a refund, the one that replaced a pending row) are set afterwards, because the booking they name may come later in the file.
/// </summary>
public sealed record RestoredBooking(
    string Note, bool IsIgnored, Guid? TransferId, Guid? CategoryId, string? CategorySource, Guid? MerchantId, bool IsTransfer, string? TransferSource, Guid? ContractId, string? ContractSource,
    DateTimeOffset FirstSeenAt, DateTimeOffset UpdatedAt, DateTimeOffset? EndedAt, string? MerchantSource = null, DateOnly? ShownDay = null, string? ShownPurpose = null, bool? CategoryByGuest = null, DateOnly? CategoryDecidedOn = null);

/// <summary>
/// A booking that is about to exist, whichever way it comes (a file, a bank, a person's hand, a restore). <see cref="FileCategoryId"/> is the category a file brought, which counts as the person's;
/// <see cref="Restored"/>, when given, says everything else and nothing is assigned.
/// </summary>
public sealed record NewBooking(
    Guid Id, string Key, string Status, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency, string Counterparty, string Purpose, string? Mcc,
    byte[]? CounterIbanToken, string? CounterIbanLast4, byte[]? SealedRaw, Guid? FileCategoryId = null, bool FileTransfer = false, RestoredBooking? Restored = null);

/// <summary>
/// <b>The one place a booking is inserted</b> (ARCHITECTURE 13.3; a source test fails for any other <c>insert into bookings</c>). Everything a booking
/// is assigned happens here, so it has its merchant, its category, its transfer mark and the contract it pays the moment it exists, whether it came from a file, from the bank
/// sync or from a person's hand: the merchant from its counterparty's spelling, a transfer by a rule, the category by <see cref="Categorizer"/> unless a file
/// brought one (then it is the person's, source <c>import</c>). Pending rows are assigned too, so a row looks right while it waits.
/// </summary>
public sealed class BookingWriter
{
    private const int Batch = 2000;

    /// <summary>
    /// Puts a booking back exactly as it was (<paramref name="row"/>: the row as <c>to_jsonb(bookings) - 'day'</c> kept it), for an undo: nothing is assigned anew. A category, merchant or contract deleted since then is left out.
    /// False when its id or its key is there again.
    /// </summary>
    public static Task<bool> PutBackAsync(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, Guid userId, string row, CancellationToken ct) =>
        PutBackAsync(new Finance.Logic.ConnDb(conn, tx), userId, row, ct);

    /// <summary>The same, in the transaction of a service call.</summary>
    public static async Task<bool> PutBackAsync(Finance.Logic.IWriteDb db, Guid userId, string row, CancellationToken ct)
    {
        var columns = (await db.QueryAsync("select string_agg(quote_ident(column_name), ', ' order by ordinal_position) from information_schema.columns where table_schema = current_schema() and table_name = 'bookings' and is_generated = 'NEVER'",
            r => r.GetString(0), ct))[0];
        return await db.ExecAsync(
            $"""
             insert into bookings ({columns})
             select {"p." + columns.Replace(", ", ", p.")} from (select $2::jsonb as row) d cross join lateral jsonb_populate_record(null::bookings, d.row || jsonb_build_object(
               'category_id', (select c.id from categories c where c.user_id = $1 and c.id = (d.row ->> 'category_id')::uuid),
               'category_source', case when exists (select 1 from categories c where c.user_id = $1 and c.id = (d.row ->> 'category_id')::uuid) then d.row ->> 'category_source' end,
               'merchant_id', (select m.id from merchants m where m.user_id = $1 and m.id = (d.row ->> 'merchant_id')::uuid),
               'contract_id', (select k.id from contracts k where k.user_id = $1 and k.id = (d.row ->> 'contract_id')::uuid))) p
             where p.user_id = $1
             on conflict do nothing
             """, ct, userId, row) > 0;
    }

    /// <summary>
    /// Inserts the rows in batches of 2 000 under the lock the caller already holds (<see cref="Accounts.AccountLock"/>), at the moment <paramref name="now"/>. The <paramref name="context"/> is
    /// needed for every row that is not <see cref="NewBooking.Restored"/>.
    /// </summary>
    public async Task InsertAsync(Finance.Logic.IWriteDb db, Guid userId, Guid accountId, DateTimeOffset now, IReadOnlyList<NewBooking> rows, AssignmentContext? context, CancellationToken ct, Finance.Sources.OriginStamp? origin = null)
    {
        foreach (var batch in rows.Chunk(Batch))
        {
            var norm = batch.Select(b => Counterparty.Normalise(b.Counterparty)).ToArray();
            if (context is not null) await context.EnsureBrandsAsync(db, userId, norm, now, ct);
            // row by row: contracts that share an amount are filled one after the other, and a row's category follows the contract it gets
            var assigned = new Assigned[batch.Length];
            var contracts = new Guid?[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var b = batch[i];
                if (b.Restored is { } r) { contracts[i] = r.ContractId; continue; }
                assigned[i] = context!.Assign(accountId, new Facts(b.Amount, b.Counterparty, norm[i], b.Purpose, b.Mcc, b.CounterIbanToken, null), b.Currency, b.BookingDay ?? b.ValueDay);
                contracts[i] = context.MatchContract(accountId, b.Counterparty, b.Amount, b.Currency, b.BookingDay ?? b.ValueDay, b.FileTransfer || assigned[i].Transfer);
            }
            await db.ExecAsync(
                """
                insert into bookings (id, user_id, account_id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, mcc, counter_iban_token,
                  counter_iban_last4, raw, category_id, category_source, merchant_id, is_transfer, transfer_source, contract_id, contract_source, note, is_ignored, transfer_id, ended_at,
                  first_seen_at, updated_at, merchant_source, shown_day, shown_purpose, category_by_guest, category_decided_on)
                select t.id, $2, $3, t.key, t.status, t.booking_day, t.value_day, t.amount, t.currency, t.counterparty, t.counterparty_norm, t.purpose, t.mcc, t.counter_iban_token,
                  t.counter_iban_last4, t.raw, t.category_id, t.category_source, t.merchant_id, t.is_transfer, t.transfer_source, t.contract_id,
                  case when t.contract_id is null then t.contract_source else coalesce(t.contract_source, 'auto') end, t.note, t.is_ignored, t.transfer_id, t.ended_at, coalesce(t.first_seen_at, $4), coalesce(t.updated_at, $4), t.merchant_source, t.shown_day, t.shown_purpose, t.category_by_guest, t.category_decided_on
                from unnest($1::uuid[], $5::text[], $6::text[], $7::date[], $8::date[], $9::numeric[], $10::char(3)[], $11::text[], $12::text[], $13::text[], $14::text[], $15::bytea[],
                            $16::text[], $17::bytea[], $18::uuid[], $19::text[], $20::uuid[], $21::boolean[], $22::text[], $23::uuid[], $24::text[], $25::text[], $26::boolean[], $27::uuid[],
                            $28::timestamptz[], $29::timestamptz[], $30::timestamptz[], $31::text[], $32::date[], $33::text[], $34::boolean[], $35::date[])
                  as t(id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, mcc, counter_iban_token, counter_iban_last4, raw,
                       category_id, category_source, merchant_id, is_transfer, transfer_source, contract_id, contract_source, note, is_ignored, transfer_id, first_seen_at, updated_at, ended_at, merchant_source, shown_day, shown_purpose, category_by_guest, category_decided_on)
                """, ct, batch.Select(b => b.Id).ToArray(), userId, accountId, now, batch.Select(b => b.Key).ToArray(), batch.Select(b => b.Status).ToArray(),
                batch.Select(b => b.BookingDay).ToArray(), batch.Select(b => b.ValueDay).ToArray(), batch.Select(b => b.Amount).ToArray(), batch.Select(b => b.Currency).ToArray(),
                batch.Select(b => b.Counterparty).ToArray(), norm, batch.Select(b => b.Purpose).ToArray(), batch.Select(b => b.Mcc).ToArray(),
                batch.Select(b => b.CounterIbanToken).ToArray(), batch.Select(b => b.CounterIbanLast4).ToArray(), batch.Select(b => b.SealedRaw).ToArray(),
                batch.Select((b, i) => b.Restored is { } r ? r.CategoryId : b.FileCategoryId ?? assigned[i].CategoryId).ToArray(),
                batch.Select((b, i) => b.Restored is { } r ? r.CategorySource : b.FileCategoryId is not null ? Categorizer.Import : assigned[i].CategorySource).ToArray(),
                batch.Select((b, i) => b.Restored is { } r ? r.MerchantId : assigned[i].MerchantId).ToArray(),
                batch.Select((b, i) => b.Restored is { } r ? r.IsTransfer : b.FileTransfer || assigned[i].Transfer).ToArray(),
                batch.Select((b, i) => b.Restored is { } r ? r.TransferSource : b.FileTransfer ? "import" : assigned[i].Transfer ? "rule" : null).ToArray(), contracts,
                batch.Select(b => b.Restored?.ContractSource).ToArray(), batch.Select(b => b.Restored?.Note ?? "").ToArray(), batch.Select(b => b.Restored?.IsIgnored ?? false).ToArray(),
                batch.Select(b => b.Restored?.TransferId).ToArray(), batch.Select(b => b.Restored?.FirstSeenAt).ToArray(), batch.Select(b => b.Restored?.UpdatedAt).ToArray(),
                batch.Select(b => b.Restored?.EndedAt).ToArray(), batch.Select((b, i) => b.Restored is { } r ? r.MerchantSource : assigned[i].MerchantSource).ToArray(), batch.Select(b => b.Restored?.ShownDay).ToArray(), batch.Select(b => b.Restored?.ShownPurpose).ToArray(), batch.Select(b => b.Restored?.CategoryByGuest).ToArray(), batch.Select(b => b.Restored?.CategoryDecidedOn).ToArray());
            if (origin is not null) await Finance.Sources.BookingOrigins.AddAsync(db, userId, batch.Select(b => b.Id).ToArray(), origin, Finance.Sources.BookingOrigins.Created, now, ct);
        }
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public Task InsertAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, DateTimeOffset now, IReadOnlyList<NewBooking> rows, AssignmentContext? context, CancellationToken ct, Finance.Sources.OriginStamp? origin = null) =>
        InsertAsync(new Finance.Logic.ConnDb(conn, tx), userId, accountId, now, rows, context, ct, origin);
}
