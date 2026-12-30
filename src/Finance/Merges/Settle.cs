namespace Finance.Merges;

/// <summary>A booking as far as its transfer goes.</summary>
public sealed record TransferRow(Guid Id, Guid? TransferId, string? Source, bool IsTransfer);

/// <summary>What a booking says of a transfer after a merge.</summary>
public sealed record TransferState(Guid? TransferId, string? Source, bool IsTransfer);

/// <summary>
/// Which transfers are left when doubled bookings become one (ARCHITECTURE 16.16), pure, so the question and the merge say the same. Every link and every word about one ("a transfer", "none") claims its bookings; the stronger
/// claim wins (by hand over a file over the app), on a tie the one of the row that stays. A booking is in one claim at most, so no link is left with one side only; who loses is an ordinary booking again.
/// </summary>
public static class Settle
{
    public static int Rank(string? source) => source switch { "manual" or "none" or "provider" => 4, "import" => 3, "auto" => 1, null => 0, _ => 2 };

    /// <param name="rows">The bookings of the pairs and every booking that shares a transfer with one of them.</param>
    /// <param name="stays">For every booking that goes the one that stays.</param>
    /// <returns>The state of every booking that stays.</returns>
    public static Dictionary<Guid, TransferState> Transfers(IReadOnlyList<TransferRow> rows, IReadOnlyDictionary<Guid, Guid> stays)
    {
        Guid Node(Guid id) => stays.TryGetValue(id, out var keep) ? keep : id;
        var keeps = stays.Values.ToHashSet();
        var claims = rows.Where(r => r.TransferId is not null || r.Source is not null)
            .GroupBy(r => (Link: r.TransferId is not null, Id: r.TransferId ?? r.Id))
            .Select(g => (g.Key.Id, Rows: g.ToArray(), Rank: g.Max(r => Rank(r.Source)), Own: g.Any(r => keeps.Contains(r.Id))))
            .OrderByDescending(c => c.Rank).ThenByDescending(c => c.Own).ThenByDescending(c => c.Rows.Length).ThenBy(c => c.Id);
        var said = new Dictionary<Guid, TransferState>();
        foreach (var claim in claims)
        {
            var nodes = claim.Rows.Select(r => Node(r.Id)).Distinct().ToArray();
            if (nodes.Any(said.ContainsKey)) continue;
            foreach (var row in claim.Rows) said[Node(row.Id)] = new(row.TransferId, row.Source, row.IsTransfer);
        }
        foreach (var row in rows.Where(r => !stays.ContainsKey(r.Id) && !said.ContainsKey(r.Id)))
            said[row.Id] = row.Source is null or "auto" ? new(null, null, false) : new(null, row.Source, row.Source != "none");
        foreach (var node in stays.Values.Where(n => !said.ContainsKey(n))) said[node] = new(null, null, false);
        return said;
    }
}
