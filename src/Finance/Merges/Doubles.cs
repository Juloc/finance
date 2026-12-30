using Finance.Banks;
using Finance.Bookings;
using Finance.Hints;
using Finance.Imports;

namespace Finance.Merges;

/// <summary>
/// A booked booking as the question "is it here twice?" reads it: what the pairing compares (ARCHITECTURE 3.2) and what a person has added to it themselves. <see cref="Origin"/> is the one its key says.
/// </summary>
public sealed record DoubleRow(Guid Id, Guid AccountId, string Key, DateOnly Day, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency, string Counterparty, string CounterpartyNorm, string PurposeNorm,
    DateTimeOffset UpdatedAt, string Note, Guid? CategoryId, string? CategorySource, Guid? ContractId, string? ContractSource, Guid? MerchantId, string? MerchantSource, Guid? TransferId, string? TransferSource,
    Guid? RefundOfId, DateOnly? ShownDay, string? ShownPurpose, bool Lines, string? Rating, bool Planned, bool Traded, bool Taxed, int Collections)
{
    public PaymentOrigin Origin => SamePayment.OriginOf(Key);
}

/// <summary>An account as the question "are these two one?" reads it.</summary>
public sealed record DoubleAccount(Guid Id, string Name, string Kind, string Currency, byte[]? IbanToken, string Source, bool Linked, bool FromBank, int Bookings, DateOnly? First, DateOnly? Last);

/// <summary>A payment that is stored twice: the file's booking and the bank's, one-to-one by the pairing rule.</summary>
public sealed record DoublePair(DoubleRow File, DoubleRow Bank)
{
    /// <summary>Both carry something by hand that says another thing: it cannot be put together without losing one of the two, so it stays a single question.</summary>
    public bool Contradicts => Doubles.Contradicts(File, Bank);

    /// <summary>Clearly one payment: nothing contradicts and the two stand at most <see cref="Doubles.ClearDays"/> days apart. Only such a pair is put together with the others; any other stays a single question.</summary>
    public bool Clear => !Contradicts && Math.Abs(File.Day.DayNumber - Bank.Day.DayNumber) <= Doubles.ClearDays;

    /// <summary>The row that stays: the one the person worked on more, else the file's.</summary>
    public DoubleRow Keep => Doubles.Worked(Bank) > Doubles.Worked(File) ? Bank : File;
    public DoubleRow Gone => ReferenceEquals(Keep, File) ? Bank : File;
}

/// <summary>Two accounts that are probably one, with their pairs (also those that are not clear: they stay two bookings, on the one account).</summary>
public sealed record DoubleAccounts(DoubleAccount File, DoubleAccount Bank, IReadOnlyList<DoublePair> Pairs)
{
    public string Key => Doubles.TwoKey(File.Id, Bank.Id);
}

/// <summary>
/// What is in the app twice (ARCHITECTURE 16.16), pure: the one pairing rule of file and bank (<see cref="Ingest.Possibles"/>, as <see cref="BankIngest.TakeOver"/> uses it), strong pairs only, one-to-one.
/// </summary>
public static class Doubles
{
    public const string TwoPrefix = "accounts:";

    /// <summary>At least this many days' pairs make two accounts without a known number one.</summary>
    public const int LeastPairs = 3;

    public const int ClearDays = 2;

    public static string TwoKey(Guid file, Guid bank) => $"{TwoPrefix}{file:N}:{bank:N}";

    private static bool ByHand(string? source) => source is "manual" or "none" or "provider";

    public static int Worked(DoubleRow r) =>
        (r.Note.Length > 0 ? 1 : 0) + (r.CategorySource == "manual" ? 1 : 0) + (ByHand(r.ContractSource) ? 1 : 0) + (ByHand(r.MerchantSource) ? 1 : 0) + (ByHand(r.TransferSource) ? 1 : 0) + (r.RefundOfId is not null ? 1 : 0)
        + (r.ShownDay is not null || r.ShownPurpose is not null ? 1 : 0) + (r.Lines ? 1 : 0) + (r.Rating is not null ? 1 : 0) + (r.Planned ? 1 : 0) + (r.Traded ? 1 : 0) + (r.Taxed ? 1 : 0) + (r.Collections > 0 ? 1 : 0);

    public static bool Contradicts(DoubleRow a, DoubleRow b) =>
        a.Note.Length > 0 && b.Note.Length > 0 && a.Note != b.Note
        || a.CategorySource == "manual" && b.CategorySource == "manual" && a.CategoryId != b.CategoryId
        || ByHand(a.ContractSource) && ByHand(b.ContractSource) && (a.ContractId != b.ContractId || a.ContractSource != b.ContractSource)
        || ByHand(a.MerchantSource) && ByHand(b.MerchantSource) && a.MerchantId != b.MerchantId
        || ByHand(a.TransferSource) && ByHand(b.TransferSource) && a.TransferId != b.TransferId
        || a.RefundOfId is { } x && b.RefundOfId is { } y && x != y
        || a.ShownDay is { } d && b.ShownDay is { } e && d != e
        || a.ShownPurpose is { } p && b.ShownPurpose is { } q && p != q
        || a.Lines && b.Lines
        || a.Rating is not null && b.Rating is not null && a.Rating != b.Rating
        || a.Planned && b.Planned || a.Traded && b.Traded || a.Taxed && b.Taxed
        || a.RefundOfId == b.Id || b.RefundOfId == a.Id;

    private static bool SaysNothing(string name) => name.Trim().Length == 0 || CounterpartyName.IsCode(CounterpartyName.Display(name.Trim()));

    private static Ingest.Meant Of(DoubleRow r) => new(r.BookingDay ?? r.Day, r.BookingDay ?? r.Day, r.ValueDay, r.Amount, r.Currency, r.CounterpartyNorm, r.PurposeNorm);

    /// <summary>The pairs of the bank's rows with the file's, each row once. <paramref name="answered"/> are the pairs the person said are two (<see cref="SamePayment.Key"/>, either way round).</summary>
    public static IReadOnlyList<DoublePair> Match(IReadOnlyList<DoubleRow> files, IReadOnlyList<DoubleRow> bank, IReadOnlySet<string> own, IReadOnlySet<string> answered)
    {
        if (files.Count == 0 || bank.Count == 0) return [];
        var byId = files.ToDictionary(f => f.Id);
        var possible = Ingest.Possibles(bank.Select((b, i) => (i, Of(b))), files.Select(f => (f.Id, Of(f))), true, own, i => SaysNothing(bank[i].Counterparty))
            .Where(p => !answered.Contains(SamePayment.Key(p.Id, bank[p.Row].Id)) && !answered.Contains(SamePayment.Key(bank[p.Row].Id, p.Id)));
        return [.. Ingest.OneToOne(possible).Select(p => new DoublePair(byId[p.Id], bank[p.Row]))];
    }

    /// <summary>The clear pairs inside one account: from a file and from the bank, nothing by hand that contradicts, at most two days apart; the newest first.</summary>
    public static IReadOnlyList<DoublePair> Clear(IEnumerable<DoubleRow> rows, IReadOnlySet<string> own, IReadOnlySet<string> answered) =>
        [.. rows.GroupBy(r => r.AccountId).SelectMany(g => Match([.. g.Where(r => r.Origin == PaymentOrigin.File)], [.. g.Where(r => r.Origin == PaymentOrigin.Bank)], own, answered))
            .Where(p => p.Clear).OrderByDescending(p => p.Bank.Day).ThenBy(p => p.Bank.Id)];

    /// <summary>Whether an account of files and one of a bank may be the same by what is known of them; null when the account numbers say no, true when they say yes.</summary>
    public static bool? SameNumber(DoubleAccount a, DoubleAccount b) =>
        a.IbanToken is { } x && b.IbanToken is { } y ? x.AsSpan().SequenceEqual(y) : null;

    public static bool MayBeOne(DoubleAccount file, DoubleAccount bank) =>
        file.Id != bank.Id && file.Source is "file" or "manual" && !file.Linked && !file.FromBank && file.Bookings > 0 && bank.Linked && file.Currency == bank.Currency
        && (file.Kind == bank.Kind || file.Kind == "other" || bank.Kind == "other") && SameNumber(file, bank) != false;

    /// <summary>
    /// Whether most of the days both accounts have pair up: of the bookings inside the span both cover, more than half of the smaller side has its pair, and at least <see cref="LeastPairs"/>.
    /// <paramref name="inSpan"/> counts the bookings of an account between two days.
    /// </summary>
    public static bool MostPair(int pairs, int fileInSpan, int bankInSpan) => pairs >= LeastPairs && pairs * 2 > Math.Min(fileInSpan, bankInSpan);
}
