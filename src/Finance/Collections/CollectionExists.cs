using Base.Data;
using Npgsql;

namespace Finance.Collections;

/// <summary>Whether a collection of the person's exists, for the analysis of one (M6 reads it inside its own read and this goes).</summary>
// stopgap (move to base 1.0): M6 (Analyse) makes the analysis an Op.Read that asks this in its own trip
public sealed class CollectionExists(NpgsqlDataSource db)
{
    public async Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select exists (select 1 from collections where user_id = $1 and id = $2)", ct, userId, id);
}
