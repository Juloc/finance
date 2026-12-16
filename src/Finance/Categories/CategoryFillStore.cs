using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Logic;
using Finance.Transfers;
using Npgsql;

namespace Finance.Categories;

/// <summary>The one open fill of a person for the notice: its id and how many bookings it changed.</summary>
public sealed record FillNotice(Guid RunId, long Count);

/// <summary>One booking of a fill for "Ansehen": what it is, the category the fill gave it (null: only marked as an Umbuchung) and whether it is still as the fill left it.</summary>
public sealed record FillRow(Guid BookingId, DateOnly? Day, string Counterparty, string Amount, string Currency, string? Category, bool Transfer, bool Unchanged);

public sealed record FillList(Guid RunId, long Count, bool Open, IReadOnlyList<FillRow> Rows);

/// <summary>
/// The one-time fill of old bookings without a category (ARCHITECTURE 13.3): for a person's bookings that have no category, <see cref="AssignmentContext.Assign"/> decides again (own rules, contract, learned, history, catalogue) and
/// the own-account transfer mark, and only a decision is written; what is unsure stays as it is. Every change is recorded (<c>category_fill_effects</c>, one open run per person, like <c>import_effects</c>) with what it set, so the person
/// sees the notice "n Buchungen kategorisiert" with the list and a way back: <see cref="UndoAsync"/> takes back exactly those that are still as the fill left them, and a booking taken back is never filled again.
/// Never touches a category a person set or a file brought (the candidates have no category at all), never <c>updated_at</c>. Every statement names the owner (DATA-03).
/// </summary>
public sealed class CategoryFillStore(NpgsqlDataSource db, Assigner assigner, TimeProvider time)
{
    private const int Chunk = 5000, Batch = 2000, ListMax = 500;

    /// <summary>The people who have an account: the job looks at each one.</summary>
    public Task<List<Guid>> PeopleAsync(CancellationToken ct) => db.QueryAsync("select distinct user_id from accounts order by user_id", r => r.GetGuid(0), ct);

    /// <summary>The open run of the person with its count, or null when there is none (or it changed nothing).</summary>
    public async Task<FillNotice?> NoticeAsync(Guid userId, CancellationToken ct)
    {
        var open = await db.QueryAsync("select r.id, (select count(*) from category_fill_effects e where e.user_id = r.user_id and e.run_id = r.id) from category_fills r where r.user_id = $1 and r.closed_at is null",
            r => new FillNotice(r.GetGuid(0), r.GetInt64(1)), ct, userId);
        return open.Count == 1 && open[0].Count > 0 ? open[0] : null;
    }

    /// <summary>Fills what is certain for the person, account by account under that account's lock; returns how many bookings changed. A run of the same person at the same time makes this one do nothing.</summary>
    public async Task<long> RunAsync(Guid userId, CancellationToken ct)
    {
        await using var hold = await PersonLock.TryHoldScanAsync(db, userId, ct, "fill");
        if (hold is null) return 0;
        var context = await db.InTransactionAsync((conn, tx) => assigner.LoadAsync(conn, tx, userId, ct), ct);
        long changed = 0;
        foreach (var account in await db.QueryAsync("select id from accounts where user_id = $1 order by id", r => r.GetGuid(0), ct, userId))
            changed += await db.InTransactionAsync(async (conn, tx) =>
            {
                await PersonLock.LimitStatementsAsync(conn, tx, ct);
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
                return await FillAccountAsync(new ConnDb(conn, tx), userId, account, context, ct);
            }, ct);
        return changed;
    }

    private async Task<long> FillAccountAsync(IWriteDb db, Guid userId, Guid account, AssignmentContext ctx, CancellationToken ct)
    {
        long changed = 0;
        Guid? run = null;
        var after = Guid.Empty;
        while (true)
        {
            var rows = await db.QueryAsync(
                """
                select b.id, b.counterparty, b.counterparty_norm, b.purpose, b.mcc, b.counter_iban_token, b.amount, b.currency, b.day, b.contract_id, b.contract_source, b.category_id,
                  b.is_transfer, b.transfer_source, b.transfer_id is not null
                from bookings b
                where b.user_id = $1 and b.account_id = $2 and b.id > $3 and not b.is_ignored and b.amount <> 0
                  and (b.category_id is null or (not b.is_transfer and b.transfer_source is null and b.counter_iban_token is not null))
                  and not exists (select 1 from category_fill_effects e join category_fills r on r.user_id = e.user_id and r.id = e.run_id where e.user_id = b.user_id and e.booking_id = b.id and r.closed_by = 'undone')
                order by b.id limit $4
                """,
                r => new Row(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetFieldValue<byte[]>(5), r.GetDecimal(6), r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.TextOrNull(10), r.IsDBNull(11) ? null : r.GetGuid(11), r.GetBoolean(12), r.TextOrNull(13), r.GetBoolean(14)),
                ct, userId, account, after, Chunk);
            if (rows.Count == 0) break;
            after = rows[^1].Id;
            var write = new List<(Guid Id, Guid? Category, string? Source, bool Mark)>();
            foreach (var row in rows)
            {
                var a = ctx.Assign(account, new Facts(row.Amount, row.Counterparty, row.CounterpartyNorm, row.Purpose, row.Mcc, row.IbanToken, null), row.Currency, row.Day,
                    row.ContractSource == "manual" ? row.ContractId : null, row.ContractSource == "none");
                var category = row.CategoryId is null && a.CategoryId is { } c ? c : (Guid?)null;
                var mark = !row.IsTransfer && row.TransferSource is null && !row.Linked && a.Transfer;
                if (category is not null || mark) write.Add((row.Id, category, category is null ? null : a.CategorySource, mark));
            }
            foreach (var batch in write.Chunk(Batch))
            {
                // only what is still as it was read: a booking categorised or marked since is left alone
                var done = await db.QueryAsync(
                    """
                    update bookings b set
                      category_id = case when t.c is not null and b.category_id is null then t.c else b.category_id end,
                      category_source = case when t.c is not null and b.category_id is null then t.s else b.category_source end,
                      is_transfer = b.is_transfer or (t.m and b.transfer_source is null and b.transfer_id is null),
                      transfer_source = case when t.m and b.transfer_source is null and b.transfer_id is null then 'rule' else b.transfer_source end
                    from unnest($2::uuid[], $3::uuid[], $4::text[], $5::boolean[]) as t(id, c, s, m)
                    where b.user_id = $1 and b.id = t.id and ((t.c is not null and b.category_id is null) or (t.m and b.transfer_source is null and b.transfer_id is null and not b.is_transfer))
                    returning b.id, (t.c is not null and b.category_id = t.c and b.category_source = t.s), (t.m and b.is_transfer and b.transfer_source = 'rule')
                    """, r => (Id: r.GetGuid(0), Cat: r.GetBoolean(1), Mark: r.GetBoolean(2)), ct, userId, batch.Select(w => w.Id).ToArray(), batch.Select(w => w.Category).ToArray(),
                    batch.Select(w => w.Source).ToArray(), batch.Select(w => w.Mark).ToArray());
                if (done.Count == 0) continue;
                run ??= await OpenRunAsync(db, userId, ct);
                var byId = batch.ToDictionary(w => w.Id);
                await db.ExecAsync(
                    """
                    insert into category_fill_effects (run_id, user_id, booking_id, category_id, category_source, marked_transfer)
                    select $1, $2, t.id, t.c, t.s, t.m from unnest($3::uuid[], $4::uuid[], $5::text[], $6::boolean[]) as t(id, c, s, m) on conflict (run_id, booking_id) do nothing
                    """, ct, run, userId, done.Select(d => d.Id).ToArray(), done.Select(d => d.Cat ? byId[d.Id].Category : null).ToArray(), done.Select(d => d.Cat ? byId[d.Id].Source : null).ToArray(), done.Select(d => d.Mark).ToArray());
                changed += done.Count;
            }
        }
        return changed;
    }

    /// <summary>The person's open run, made when there is none (one open run per person, by the unique index).</summary>
    private async Task<Guid> OpenRunAsync(IWriteDb db, Guid userId, CancellationToken ct)
    {
        await db.ExecAsync("insert into category_fills (id, user_id, created_at) values ($1, $2, $3) on conflict (user_id) where closed_at is null do nothing", ct, Ids.New(), userId, time.GetUtcNow());
        return (await db.QueryAsync("select id from category_fills where user_id = $1 and closed_at is null", r => r.GetGuid(0), ct, userId)).Single();
    }

    /// <summary>The bookings of a run for "Ansehen": the newest first, at most 500, with the total.</summary>
    public async Task<FillList?> ListAsync(Guid userId, Guid runId, CancellationToken ct)
    {
        var run = await db.QueryAsync("select closed_at is null, (select count(*) from category_fill_effects e where e.user_id = r.user_id and e.run_id = r.id) from category_fills r where r.user_id = $1 and r.id = $2", r => (Open: r.GetBoolean(0), Count: r.GetInt64(1)), ct, userId, runId);
        if (run.Count == 0) return null;
        var rows = await db.QueryAsync(
            """
            select b.id, b.day, b.counterparty, b.amount, b.currency, c.name, e.marked_transfer,
              (e.category_id is null or (b.category_id = e.category_id and b.category_source = e.category_source)) and (not e.marked_transfer or (b.is_transfer and b.transfer_source = 'rule'))
            from category_fill_effects e join bookings b on b.user_id = e.user_id and b.id = e.booking_id
            left join categories c on c.user_id = e.user_id and c.id = e.category_id
            where e.user_id = $1 and e.run_id = $2 order by b.day desc nulls last, b.id limit $3
            """, r => new FillRow(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetString(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.TextOrNull(5), r.GetBoolean(6), r.GetBoolean(7)), ct, userId, runId, ListMax);
        return new(runId, run[0].Count, run[0].Open, rows);
    }

    /// <summary>
    /// "Rückgängig": sets exactly the bookings of the open run back to no category (and no Umbuchung mark) where they are still as the fill left them; a booking the person changed since keeps their change. Closes the
    /// run, and a booking taken back is not filled again. The number of bookings taken back.
    /// </summary>
    public async Task<Result<long>> UndoAsync(Guid userId, Guid runId, CancellationToken ct) =>
        await db.InTransactionAsync<Result<long>>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var scope = new ConnDb(conn, tx);
            if ((await scope.QueryAsync("select id from category_fills where user_id = $1 and id = $2 and closed_at is null", r => r.GetGuid(0), ct, userId, runId)).Count == 0) return Error.NotFound();
            var categories = await scope.QueryAsync(
                """
                update bookings b set category_id = null, category_source = null
                from category_fill_effects e where e.user_id = $1 and e.run_id = $2 and b.user_id = $1 and b.id = e.booking_id
                  and e.category_id is not null and b.category_id = e.category_id and b.category_source = e.category_source
                returning b.id
                """, r => r.GetGuid(0), ct, userId, runId);
            var marks = await scope.QueryAsync(
                """
                update bookings b set is_transfer = false, transfer_source = null
                from category_fill_effects e where e.user_id = $1 and e.run_id = $2 and b.user_id = $1 and b.id = e.booking_id
                  and e.marked_transfer and b.is_transfer and b.transfer_source = 'rule' and b.transfer_id is null
                returning b.id
                """, r => r.GetGuid(0), ct, userId, runId);
            await scope.ExecAsync("update category_fills set closed_at = $3, closed_by = 'undone' where user_id = $1 and id = $2", ct, userId, runId, time.GetUtcNow());
            return categories.Concat(marks).Distinct().LongCount();
        }, ct);

    /// <summary>"Ausblenden": the notice goes, the fill stays as it is (and stays listed by its address).</summary>
    public async Task<Result> DismissAsync(Guid userId, Guid runId, CancellationToken ct) =>
        await db.ExecAsync("update category_fills set closed_at = $3, closed_by = 'dismissed' where user_id = $1 and id = $2 and closed_at is null", ct, userId, runId, time.GetUtcNow()) == 1 ? Result.Success : Error.NotFound();

    private sealed record Row(Guid Id, string Counterparty, string CounterpartyNorm, string Purpose, string? Mcc, byte[]? IbanToken, decimal Amount, string Currency, DateOnly? Day,
        Guid? ContractId, string? ContractSource, Guid? CategoryId, bool IsTransfer, string? TransferSource, bool Linked);
}
