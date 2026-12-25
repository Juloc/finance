using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Logic;
using Npgsql;

namespace Finance.Wealth;

public sealed record AssetFields(string Name, string Kind, string Currency, decimal SharePercent, bool InNetWorth, DateOnly? AcquiredOn, decimal? PurchasePrice, string FactsJson, string Note);

public sealed record Valuation(Guid Id, decimal Amount, DateOnly ValuedOn, DateTimeOffset RecordedAt, string Method, string Note);

public sealed record AssetDebt(Guid LoanId, decimal AllocationPercent, string Relation);

/// <summary>An asset as stored with its valuations and debt links; what is derived (the value times the share, the equity) is made by <see cref="AssetService"/>.</summary>
public sealed record AssetData(Guid Id, AssetFields Fields, IReadOnlyList<Valuation> Valuations, IReadOnlyList<AssetDebt> Debts)
{
    /// <summary>The valuation that counts: the newest day it is true for, and on the same day the one recorded last.</summary>
    public Valuation? Current => Valuations.OrderByDescending(v => v.ValuedOn).ThenByDescending(v => v.RecordedAt).FirstOrDefault();

    /// <summary>
    /// What it was worth on a day (the whole value, before the share) and whether that was computed. A day before the first value: from the purchase on the purchase price (else the first value), without a purchase date
    /// from <paramref name="loanBegan"/> (the beginning of a loan against it) on the first value, with neither the first value for all the time before. Null before it was there, or without any value.
    /// </summary>
    public (decimal Amount, bool Computed)? At(DateOnly day, DateOnly? loanBegan = null)
    {
        if (Valuations.Where(v => v.ValuedOn <= day).OrderByDescending(v => v.ValuedOn).ThenByDescending(v => v.RecordedAt).FirstOrDefault() is { } known) return (known.Amount, false);
        if (Valuations.OrderBy(v => v.ValuedOn).ThenByDescending(v => v.RecordedAt).FirstOrDefault() is not { } first || day < (Fields.AcquiredOn ?? loanBegan)) return null;
        return (Fields.AcquiredOn is not null && Fields.PurchasePrice is { } price ? price : first.Amount, true);
    }
}

/// <summary>
/// The assets of a person (ARCHITECTURE 15.4): what is owned and is no account. A valuation has no currency of its own, so the asset's is fixed as soon as one exists (it can never relabel), and the day a
/// value is true for is always typed by the person. Every statement names the owner (DATA-03); a loan of somebody else cannot be linked (the composite key).
/// </summary>
public sealed class AssetStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const int MaxAssets = 500, MaxValuations = 2000;
    public static readonly string[] Methods = ["manual", "purchase_price", "estimate", "appraisal"], Relations = ["mortgage", "secured", "other"];

    private const string Columns = "id, name, kind, currency, share_percent, in_net_worth, acquired_on, purchase_price, facts::text, note";

    private static AssetData Read(NpgsqlDataReader r, ILookup<Guid, Valuation> valuations, ILookup<Guid, AssetDebt> debts) => new(r.GetGuid(0),
        new(r.GetString(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), r.GetBoolean(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.IsDBNull(7) ? null : r.GetDecimal(7), r.GetString(8), r.GetString(9)),
        [.. valuations[r.GetGuid(0)]], [.. debts[r.GetGuid(0)]]);

    public async Task<List<AssetData>> ListAsync(Guid userId, CancellationToken ct, Guid? only = null)
    {
        var valuations = (await db.QueryAsync("select asset_id, id, amount, valued_on, recorded_at, method, note from asset_valuations where user_id = $1 and ($2::uuid is null or asset_id = $2) order by valued_on desc, recorded_at desc",
            r => (r.GetGuid(0), new Valuation(r.GetGuid(1), r.GetDecimal(2), r.GetFieldValue<DateOnly>(3), r.Time(4), r.GetString(5), r.GetString(6))), ct, userId, only)).ToLookup(v => v.Item1, v => v.Item2);
        var debts = (await db.QueryAsync("select asset_id, loan_id, allocation_percent, relation from asset_debts where user_id = $1 and ($2::uuid is null or asset_id = $2)",
            r => (r.GetGuid(0), new AssetDebt(r.GetGuid(1), r.GetDecimal(2), r.GetString(3))), ct, userId, only)).ToLookup(d => d.Item1, d => d.Item2);
        return await db.QueryAsync($"select {Columns} from assets where user_id = $1 and ($2::uuid is null or id = $2) order by kind, name, id", r => Read(r, valuations, debts), ct, userId, only);
    }

    /// <summary>The assets of a person as <see cref="ListAsync"/> gives them, as statements of a batch of the caller's (call the answer after the batch ran).</summary>
    public static Func<List<AssetData>> Add(SqlBatch batch, Guid userId)
    {
        var valuations = batch.Add("select asset_id, id, amount, valued_on, recorded_at, method, note from asset_valuations where user_id = $1 order by valued_on desc, recorded_at desc",
            r => (r.GetGuid(0), new Valuation(r.GetGuid(1), r.GetDecimal(2), r.GetFieldValue<DateOnly>(3), r.Time(4), r.GetString(5), r.GetString(6))), userId);
        var debts = batch.Add("select asset_id, loan_id, allocation_percent, relation from asset_debts where user_id = $1", r => (r.GetGuid(0), new AssetDebt(r.GetGuid(1), r.GetDecimal(2), r.GetString(3))), userId);
        ILookup<Guid, Valuation>? v = null;
        ILookup<Guid, AssetDebt>? d = null;
        // the statements are read in their order, so both lists are whole when the first asset row comes
        var rows = batch.Add($"select {Columns} from assets where user_id = $1 order by kind, name, id",
            r => Read(r, v ??= valuations.Items.ToLookup(x => x.Item1, x => x.Item2), d ??= debts.Items.ToLookup(x => x.Item1, x => x.Item2)), userId);
        return () => rows.Items;
    }

    public async Task<AssetData?> GetAsync(Guid userId, Guid id, CancellationToken ct = default) => (await ListAsync(userId, ct, id)).FirstOrDefault();

    /// <summary>Makes the asset (with its first value, when there is one) in the call's transaction; the id of it.</summary>
    public async Task<Result<Guid>> CreateAsync(IWriteDb db, Guid userId, AssetFields f, Valuation? first, CancellationToken ct = default)
    {
        var id = Ids.New();
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select count(*) from assets where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= MaxAssets) return Error.Conflict("asset.too_many", "There are too many assets.");
        await db.ExecAsync(
            """
            insert into assets (id, user_id, kind, name, currency, share_percent, in_net_worth, acquired_on, purchase_price, facts, note, created_at, updated_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::jsonb, $11, $12, $12)
            """, ct, id, userId, f.Kind, f.Name, f.Currency, f.SharePercent, f.InNetWorth, f.AcquiredOn, f.PurchasePrice, f.FactsJson, f.Note, time.GetUtcNow());
        if (first is not null) await InsertValuationAsync(db, userId, id, first, ct);
        return id;
    }

    private ValueTask<int> InsertValuationAsync(IWriteDb db, Guid userId, Guid assetId, Valuation v, CancellationToken ct) =>
        db.ExecAsync("insert into asset_valuations (id, user_id, asset_id, amount, valued_on, recorded_at, method, note) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct,
            Ids.New(), userId, assetId, v.Amount, v.ValuedOn, time.GetUtcNow(), v.Method, v.Note);

    public async Task<Result> UpdateAsync(IWriteDb db, Guid userId, Guid id, AssetFields f, CancellationToken ct = default)
    {
        await PersonLock.TakeAsync(db, userId, ct);      // a valuation is added under the person's lock: the currency check and that insert must not run past each other
        if ((await db.QueryAsync("select currency from assets where user_id = $1 and id = $2 for update", r => r.GetString(0), ct, userId, id)).FirstOrDefault() is not { } currency) return Error.NotFound();
        if (currency != f.Currency && (await db.QueryAsync("select count(*) from asset_valuations where user_id = $1 and asset_id = $2", r => r.GetInt64(0), ct, userId, id))[0] > 0)
            return Error.Conflict("asset.currency_fixed", "The currency of an asset cannot change once it has a value.");
        await db.ExecAsync(
            "update assets set name = $3, kind = $4, currency = $5, share_percent = $6, in_net_worth = $7, acquired_on = $8, purchase_price = $9, facts = $10::jsonb, note = $11, updated_at = $12 where user_id = $1 and id = $2",
            ct, userId, id, f.Name, f.Kind, f.Currency, f.SharePercent, f.InNetWorth, f.AcquiredOn, f.PurchasePrice, f.FactsJson, f.Note, time.GetUtcNow());
        return Result.Success;
    }

    public async Task<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct = default)
    {
        if ((await db.QueryAsync("delete from assets where user_id = $1 and id = $2 returning kind", r => r.GetString(0), ct, userId, id)).FirstOrDefault() is not { } kind) return Error.NotFound();
        await audit.AddAsync(db, userId, "asset.deleted", id, new Dictionary<string, string> { ["kind"] = kind }, ct);
        return Result.Success;
    }

    public async Task<Result> AddValuationAsync(IWriteDb db, Guid userId, Guid id, Valuation v, CancellationToken ct = default)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select count(*) from assets where user_id = $1 and id = $2", r => r.GetInt64(0), ct, userId, id))[0] == 0) return Error.NotFound();
        if ((await db.QueryAsync("select count(*) from asset_valuations where user_id = $1 and asset_id = $2", r => r.GetInt64(0), ct, userId, id))[0] >= MaxValuations) return Error.Conflict("asset.too_many_valuations", "There are too many values.");
        await InsertValuationAsync(db, userId, id, v, ct);
        return Result.Success;
    }

    public async Task<Result> DeleteValuationAsync(IWriteDb db, Guid userId, Guid id, Guid valuationId, CancellationToken ct = default) =>
        await db.ExecAsync("delete from asset_valuations where user_id = $1 and asset_id = $2 and id = $3", ct, userId, id, valuationId) == 0 ? Error.NotFound() : Result.Success;

    /// <summary>Replaces the loans this asset is the security of. A loan that is not the person's is "not found" (it is checked before anything is written; the composite key holds it as well).</summary>
    public async Task<Result> SetDebtsAsync(IWriteDb db, Guid userId, Guid id, IReadOnlyList<(Guid LoanId, decimal Percent, string Relation)> debts, CancellationToken ct = default)
    {
        if ((await db.QueryAsync("select count(*) from assets where user_id = $1 and id = $2", r => r.GetInt64(0), ct, userId, id))[0] == 0) return Error.NotFound();
        var loans = debts.Select(d => d.LoanId).ToArray();
        if (loans.Length > 0 && (await db.QueryAsync("select count(*) from loans where user_id = $1 and id = any($2)", r => r.GetInt64(0), ct, userId, loans))[0] != loans.Length) return Error.NotFound();
        await db.ExecAsync("delete from asset_debts where user_id = $1 and asset_id = $2", ct, userId, id);
        foreach (var (loan, percent, relation) in debts)
            await db.ExecAsync("insert into asset_debts (user_id, asset_id, loan_id, allocation_percent, relation) values ($1, $2, $3, $4, $5)", ct, userId, id, loan, percent, relation);
        return Result.Success;
    }
}
