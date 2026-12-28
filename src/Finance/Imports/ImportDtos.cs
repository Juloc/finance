using Base.Core;

namespace Finance.Imports;

/// <summary>The account a file's account goes to; <c>Skip</c>: "Nicht übernehmen", none of its rows are taken in (and then <c>AccountId</c> is ignored).</summary>
public sealed record SourceMapping(string? SourceKey, Guid? AccountId, bool Skip = false);

/// <summary>The figure of the file for an account and whether it recomputes (ARCHITECTURE 4): <c>new</c> or <c>same</c> anchors, <c>refused</c> says why not.</summary>
public sealed record BalanceCheckDto(string Outcome, string? Reason, string Amount, string Currency, DateOnly AsOf);

/// <summary>An account of the file in the dry run (<c>MatchedBy</c>: why it was chosen without the person, see <see cref="SourceRows"/>; <c>From</c> and <c>To</c> the first and last day of its rows): how the file names it, the account it goes to (null: made on apply from the name and currency here, as <c>NewKind</c> at <c>NewInstitution</c>, or by turning on the bank account <c>BankAccountId</c>), its run and counts.</summary>
public sealed record DryAccountDto(
    Guid RunId, string Digest, string SourceKey, string Name, string? Currency, string? IbanLast4, Guid? AccountId, ImportCounts Counts, BalanceCheckDto? Balance, string? MatchedBy = null,
    string? NewKind = null, string? NewInstitution = null, Guid? BankAccountId = null, DateOnly? From = null, DateOnly? To = null, bool Skipped = false, Finance.Services.DryCardDto? Card = null, bool HasIban = false);

/// <summary>
/// The dry run of a file (PAGES, Import): the counts, per account the mapping and the balance check, and the first page of each list the page shows
/// in its tabs (the coming bookings, the probably-same rows, the refused rows); further pages come from <see cref="Finance.Services.ReadImportRows"/>.
/// </summary>
public sealed record DryRunDto(
    string Step, Guid Id, string Format, ImportCounts Counts, IReadOnlyList<DryAccountDto> Accounts, Page<ImportRowDto> Coming, Page<ImportRowDto> ProbablySame,
    Page<ImportRowDto> Refused);

/// <summary>The column step of a CSV (PAGES, Import): what was recognised, the proposed (or remembered) roles, the first rows, the remembered account.</summary>
public sealed record ColumnsDto(
    string Step, string Format, string Encoding, string Separator, IReadOnlyList<string> Headers, IReadOnlyList<string> Roles, IReadOnlyList<IReadOnlyList<string>> Rows,
    Guid? AccountId);

/// <summary>
/// What an apply did, over all the accounts of the upload: the counts of the runs added up (bookings written new, bookings enriched, probably-same rows taken in anyway), how many accounts were applied, and which runs were not
/// (each account is its own transaction, so a run that failed or changed leaves the ones before it written and the ones after it open); <see cref="Stopped"/> is why, when it was an error.
/// </summary>
public sealed record ApplyResult(ImportCounts Counts, int Accounts, IReadOnlyList<Guid> NotApplied, Error? Stopped = null);

/// <summary>The run of an account to apply: its id, the digest the person saw, the probably-same rows (by row number) taken in anyway, and the probably-same rows the person called "Dieselbe" with the file's name as who (<see cref="SamePick"/>).</summary>
public sealed record ApplyRun(Guid RunId, string Digest, int[] Keep, SamePick[]? Same = null);

/// <summary>A row of the file that is the same as a booking already there, and what Finanzen shows of it: the file's name as its merchant (<paramref name="Wer"/>), the file's day (<paramref name="Datum"/>) or purpose (<paramref name="Zweck"/>, auto: the file's when the booking has none). The booking's own bank data stay. <paramref name="Alias"/>: the bank's text also becomes another spelling of that merchant.</summary>
public sealed record SamePick(int Row, bool Alias, bool Wer = true, bool Datum = false, PurposePick Zweck = PurposePick.Bank);

/// <summary>The stored booking a row of the file is probably the same as, as the step Doppelte shows it next to the row (<c>Amount</c> as the API writes it).</summary>
public sealed record ExistingBooking(Guid Id, DateOnly? Day, string Amount, string Currency, string Counterparty, string Purpose, string Account, Guid? AccountId = null);

/// <summary>One row that is probably there already: its place in the list (<c>Index</c>, what the decisions are kept by), the row of the file, the booking it matches (the first of <c>Matches</c>; null when only the keys were asked for) and how many more bookings come into question.</summary>
public sealed record ImportPair(int Index, ImportRowDto File, ExistingBooking? Existing, int More);

/// <summary>A piece of the list of probably-same rows with the length of the whole list.</summary>
public sealed record ImportPairs(int Total, IReadOnlyList<ImportPair> Items);
