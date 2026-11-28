using System.Text.Json.Serialization;

namespace Finance.Imports;

/// <summary>One split line of a candidate: a part of its amount, in its currency (inv. data 2.7). The lines of a candidate add up to its amount.</summary>
public sealed record CandidateLine(decimal Amount, string Note);

/// <summary>A balance the source reports right after its row, true for <see cref="AsOf"/> (Finanzguru's <c>Kontostand</c>).</summary>
public sealed record ReportedBalance(Money Money, DateOnly AsOf);

/// <summary>
/// One row of a source as every reader hands it to the ingest (ARCHITECTURE 3.1). A reader gives the rows of a file oldest first, so a reported
/// balance is the balance after its row and the rows after it add to it. Nothing here is written as it comes: <see cref="Ingest.Plan"/> decides.
/// </summary>
/// <param name="SourceAccount">The account as the source names it (Finanzguru's <c>Referenzkonto</c>, the account of a statement): the reader of slice 1d finds the account here through <c>import_sources</c>.</param>
/// <param name="SourceId">The source's own id of the row, Finanzguru's <c>Buchungs-ID</c>; null for files that have none and are keyed by their content.</param>
/// <param name="Status"><see cref="Booked"/> or <see cref="Pending"/>.</param>
/// <param name="Raw">The row as it stood in the file, kept encrypted for later repair (ARCHITECTURE 1.3) and never sent to a browser.</param>
public sealed record Candidate(
    string SourceAccount, string? SourceId, DateOnly? BookingDay, DateOnly? ValueDay, Money Money, string Counterparty, string Purpose, string Status,
    IReadOnlyList<CandidateLine>? Lines, ReportedBalance? Balance, byte[] Raw)
{
    public const string Booked = "booked", Pending = "pending";

    /// <summary>The day of the row as the timeline has it: the booking day, else the value day, else none (O-1: never the day of the import).</summary>
    [JsonIgnore]
    public DateOnly? Day => BookingDay ?? ValueDay;
}
