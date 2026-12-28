namespace Finance.Imports;

/// <summary>One instalment as a statement lists it: "RATE merchant (paid/of) amount". <see cref="Interest"/> is the yearly rate (percent) of the block it stands in.</summary>
public sealed record CardRate(string Merchant, decimal Amount, int Paid, int Of, decimal? Interest);

/// <summary>A purchase the bank turned into instalments in this statement: "RATENKAUF, n MONATE - merchant amount".</summary>
public sealed record CardPlanStart(string Merchant, decimal Amount, int Months, DateOnly Day, decimal? Interest);

/// <summary>What the bank says it will collect next: the day, the amount and the account it takes it from (only the token and the last four characters of its IBAN are kept).</summary>
public sealed record CardDebit(DateOnly Day, decimal Amount, string? Token, string? Last4);

/// <summary>
/// What a credit card statement says beside its bookings: its period, what was owed before and what is owed on its last day (a debt is negative), the instalments and the next debit. Pure data; the reader proved that the bookings
/// lead from the one total to the other (<see cref="CardStatementReader"/>).
/// </summary>
public sealed record CardStatement(DateOnly From, DateOnly To, string Currency, decimal Before, decimal After, IReadOnlyList<CardRate> Rates, IReadOnlyList<CardPlanStart> Starts, CardDebit? Debit);

/// <summary>Why nothing of a statement was taken, in the figures or the words of the statement: the total that does not come out, or the row that is not understood. Shown to the person, never logged and never stored.</summary>
public sealed record CardProblem(decimal? Computed = null, decimal? Stated = null, string? Row = null, string Currency = "EUR");

/// <summary>What the reader made of a PDF: the account with its bookings, or why not.</summary>
public sealed record CardRead(SourceRows? Source, Base.Core.Error? Error = null, CardProblem? Problem = null);
