namespace Finance.Tax;

/// <summary>
/// Whether a receipt exists in Belege for a booking (ARCHITECTURE 20.4, 19.3: <c>receipts.documents</c> by-bookings). <b>Belege's capability does not exist yet</b>, so the one implementation, <see cref="NoReceipts"/>, always says "no answer": the
/// tax page shows no mark, the checklist no "Beleg fehlt", the exports "unbekannt", and the score gets no bonus (CODE-01, no data made up). Phase I's capability client replaces it; nothing else changes.
/// </summary>
public interface IReceiptLookup
{
    /// <summary>For each booking asked: true when Belege has a confirmed receipt for it, false when it answered none. Null when there is no answer at all (no Belege, not bound, silent, wrong): nothing is then known and nothing is guessed.</summary>
    Task<IReadOnlyDictionary<Guid, bool>?> HaveAsync(Guid userId, IReadOnlyCollection<Guid> bookingIds, CancellationToken ct);
}

/// <summary>STOPGAP (CODE-01): the lookup until the capabilities of phase I exist. Belege is told by the project chat, nothing is asked of anybody.</summary>
public sealed class NoReceipts : IReceiptLookup
{
    public Task<IReadOnlyDictionary<Guid, bool>?> HaveAsync(Guid userId, IReadOnlyCollection<Guid> bookingIds, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<Guid, bool>?>(null);
}
