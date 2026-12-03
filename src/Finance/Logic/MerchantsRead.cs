using Base.Core;
using Base.Data;
using Finance.Bookings;
using Finance.Merchants;
using Npgsql;

namespace Finance.Merchants;

public sealed record MerchantsQuery(string? Q = null, string? After = null, int? Limit = null);

/// <summary>One page of merchants by name, and the cursor of the next (null on the last).</summary>
public sealed record MerchantsView(IReadOnlyList<MerchantRow> Rows, string? Next);

/// <summary>What the merchants of a person show: the list (by cursor, with a search over the names), one merchant with its spellings, and the counterparties that are no merchant yet. One trip each.</summary>
public static class MerchantsRead
{
    public const int PageRows = 50;

    public static async Task<MerchantsView> ListAsync(SqlScope sql, Guid userId, MerchantsQuery q, CancellationToken ct)
    {
        var page = PageRequest.From(q.Limit ?? PageRows, q.After);
        string? lower = null;
        Guid after = Guid.Empty;
        var hasCursor = Cursor.TryDecode(page.Cursor, 2, out var p) && Guid.TryParseExact(p[1], "N", out after) && (lower = p[0]) is not null;
        var rows = await sql.QueryAsync(
            MerchantStore.RowsSql + " and (not $2 or (lower(m.name), m.id) > ($3, $4)) and ($5::text is null or strpos(lower(m.name), lower($5)) > 0) order by lower(m.name), m.id limit $6",
            MerchantStore.ReadRow, ct, userId, hasCursor, lower ?? "", after, string.IsNullOrWhiteSpace(q.Q) ? null : q.Q.Trim(), page.Limit + 1);
        var more = rows.Count > page.Limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        return new(rows, more ? Cursor.Encode(rows[^1].Name.ToLowerInvariant(), rows[^1].Id.ToString("N")) : null);
    }

    public static async Task<Result<MerchantDetail>> OneAsync(SqlScope sql, Guid userId, Guid id, CancellationToken ct)
    {
        var batch = sql.Batch();
        var row = batch.Add(MerchantStore.RowsSql + " and m.id = $2", MerchantStore.ReadRow, userId, id);
        var spellings = batch.Add("select spelling_norm from merchant_spellings where user_id = $1 and merchant_id = $2 order by created_at, spelling_norm", r => r.GetString(0), userId, id);
        await batch.RunAsync(ct);
        return row.Items.Count == 0 ? Error.NotFound() : new MerchantDetail(row.Items[0], spellings.Items, []);
    }

    /// <summary>
    /// "Gehört vielleicht dazu": counterparties without a merchant that are the same provider as one of the merchant's spellings (<see cref="Counterparty.SameProvider"/>, one function with the contracts), minus the ones the
    /// person already said no to, the most frequent first.
    /// </summary>
    public static async Task<Result<IReadOnlyList<Proposal>>> ProposalsAsync(SqlScope sql, Guid userId, Guid id, CancellationToken ct)
    {
        var batch = sql.Batch();
        var spellings = batch.Add("select spelling_norm from merchant_spellings where user_id = $1 and merchant_id = $2", r => r.GetString(0), userId, id);
        var dismissed = batch.Add("select spelling_norm from merchant_dismissals where user_id = $1 and merchant_id = $2", r => r.GetString(0), userId, id);
        var loose = batch.Add("select counterparty_norm, min(counterparty), count(*) from bookings where user_id = $1 and merchant_id is null and counterparty_norm <> '' group by counterparty_norm order by 3 desc, 1 limit 2000",
            r => new Proposal(r.GetString(0), r.GetString(1), r.GetInt64(2)), userId);
        await batch.RunAsync(ct);
        if (spellings.Items.Count == 0) return Error.NotFound();
        var no = dismissed.Items.ToHashSet(StringComparer.Ordinal);
        return loose.Items.Where(x => !no.Contains(x.Spelling) && !spellings.Items.Contains(x.Spelling) && spellings.Items.Any(s => Counterparty.SameProvider(s, x.Spelling))).Take(MerchantStore.MaxProposals).ToList();
    }

    /// <summary>The counterparties that occur most often without a merchant, so a first visit has a start: a text, how often (at least twice), the most frequent first.</summary>
    public static Task<List<Proposal>> CommonAsync(SqlScope sql, Guid userId, CancellationToken ct) =>
        sql.QueryAsync("select counterparty_norm, min(counterparty), count(*) from bookings where user_id = $1 and merchant_id is null and counterparty_norm <> '' group by counterparty_norm having count(*) >= 2 order by 3 desc, 1 limit $2",
            r => new Proposal(r.GetString(0), r.GetString(1), r.GetInt64(2)), ct, userId, MerchantStore.CommonLimit).AsTask();
}
