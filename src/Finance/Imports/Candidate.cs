using System.Text.Json.Serialization;

namespace Finance.Imports;

/// <summary>One split line of a candidate: a part of its amount, in its currency (inv. data 2.7). The lines of a candidate add up to its amount.</summary>
public sealed record CandidateLine(decimal Amount, string Note, string? MainCategory = null, string? SubCategory = null);

/// <summary>A balance the source reports right after its row, true for <see cref="AsOf"/> (Finanzguru's <c>Kontostand</c>).</summary>
public sealed record ReportedBalance(Money Money, DateOnly AsOf);

/// <summary>
/// One row of a source as every reader hands it to the ingest (ARCHITECTURE 3.1). A reader gives the rows of a file oldest first, so a reported
/// balance is the balance after its row and the rows after it add to it. Nothing here is written as it comes: <see cref="Ingest.Plan"/> decides.
/// </summary>
/// <param name="SourceAccount">The key of the account the row belongs to in its file (<see cref="SourceRows.Key"/>).</param>
/// <param name="SourceId">The source's own id of the row, Finanzguru's <c>Buchungs-ID</c>; null for files that have none and are keyed by their content.</param>
/// <param name="Status"><see cref="Booked"/> or <see cref="Pending"/>.</param>
/// <param name="MainCategory">The category a file names (Finanzguru's main and sub category), which the apply matches to the person's own: it counts as set by the person (source <c>import</c>).</param>
/// <param name="IsTransfer">The file says this row is a transfer between own accounts (Finanzguru's <c>Analyse-Umbuchung</c>).</param>
/// <param name="Raw">The row as it stood in the file, kept encrypted for later repair (ARCHITECTURE 1.3) and never sent to a browser. Only a reader's candidates carry it: a stored plan keeps it in pieces of its own (ARCHITECTURE 3.1) and opens candidates with an empty one.</param>
public sealed record Candidate(
    string SourceAccount, string? SourceId, DateOnly? BookingDay, DateOnly? ValueDay, Money Money, string Counterparty, string Purpose, string Status,
    IReadOnlyList<CandidateLine>? Lines, ReportedBalance? Balance, byte[] Raw, string? MainCategory = null, string? SubCategory = null, bool IsTransfer = false)
{
    public const string Booked = "booked", Pending = "pending";

    /// <summary>The day of the row as the timeline has it: the booking day, else the value day, else none (O-1: never the day of the import).</summary>
    [JsonIgnore]
    public DateOnly? Day => BookingDay ?? ValueDay;

    /// <summary>The token (hex) and the last four characters of the account the file names as the other side of the row, where it names one (<see cref="Finance.Transfers.TransferDetection"/> finds the other half by it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterToken { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterLast4 { get; init; }
}

/// <summary>A row a reader could not turn into a candidate: where it stood (the record or line of the file, the header is 1), why, and its text as the page shows it.</summary>
public sealed record RefusedRow(int Line, string Reason, string Text);

/// <summary>
/// What a reader read for one account of a file: the account as the file names it, its rows as candidates (oldest first), the balance before the
/// first of them when the file states one (a statement's opening balance, ARCHITECTURE 4), and the rows it refused with their reasons.
/// </summary>
/// <param name="Key">Who the account is in this format, remembered in <c>import_sources</c>: a SHA-256 of the file's reference (an IBAN never stands there in clear), or a CSV's header fingerprint.</param>
/// <param name="Name">The name an account made from this source gets.</param>
/// <param name="Matches">The tokens the file's reference can be found by among the person's account ids (<see cref="Finance.Accounts.AccountIds.Candidates"/>), when the format names accounts by a reference.</param>
/// <param name="MatchedBy">Why the account was chosen without the person: <c>iban</c>, <c>email</c>, <c>acct</c>, <c>depot</c>, <c>account</c>, <c>other</c>, or <c>name</c> (a suggestion the person confirms). Cleared when the person chooses.</param>
/// <param name="BankCode">The German bank code (8 digits, public) the file's reference holds, to find the bank of an account made from it.</param>
/// <param name="MadeKind">The kind an account made from this source gets (from its name); <paramref name="MadeInstitution"/> its bank, when one account of the person with the same bank code says it.</param>
/// <param name="ReferenceToken">The token (hex) of the IBAN the reference is or stands for (an 18-digit reference is turned into its IBAN), which an account made from the source carries.</param>
/// <param name="Skipped">The person chose "Nicht übernehmen" for this account: its rows are left out of the plan (they stay in the file's source, so the choice can be undone) and nothing is written or remembered for it.</param>
/// <param name="FileAccountNames">The names of all accounts of the file (Finanzguru's "Name Referenzkonto"): a row naming one of them is a transfer between own accounts.</param>
/// <param name="TurnOn">The bank account (not turned on yet) the person chose for this source: the apply turns it on as the account of the run, with the file's currency.</param>
/// <param name="Iban">The whole IBAN the reference is or stands for. It lives only in the sealed plan of the run, and is kept for the account when the person asks for it (<see cref="Finance.Accounts.AccountNumbers"/>).</param>
/// <param name="Card">What a credit card statement says beside its rows: its totals, the instalments and the next debit.</param>
public sealed record SourceRows(string Key, string Name, string? Currency, string? IbanLast4, IReadOnlyList<Candidate> Candidates, ReportedBalance? Opening, IReadOnlyList<RefusedRow> Refused,
    IReadOnlyList<Finance.Accounts.MatchKey>? Matches = null, string? MatchedBy = null, string? BankCode = null, string? MadeKind = null, string? MadeInstitution = null, Guid? TurnOn = null, string? ReferenceToken = null, bool Skipped = false,
    IReadOnlyList<string>? FileAccountNames = null, CardStatement? Card = null, string? Iban = null);
