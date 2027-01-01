using Base.Core;

namespace Finance.Bookings;

public sealed record BookingRequest(Guid? AccountId, DateOnly? Day, decimal? Amount, string? Currency, string? Counterparty, string? Purpose, string? Note, Guid? CategoryId = null)
{
    /// <summary>The checked manual booking, or the error that names every wrong field. What is still to come is expected by contracts and budgets, not booked by hand; a booking of nothing moves no money.</summary>
    public Error? Check(DateOnly today, out Money? money, out string counterparty, out string purpose, out string note)
    {
        var v = new Validator();
        if (AccountId is null) v.Fail("accountId", Validator.Required);
        if (Day is not { } day) v.Fail("day", Validator.Required);
        else if (day > today) v.Fail("day", "booking.future");
        if (Amount == 0) v.Fail("amount", "booking.zero");
        money = MoneyJson.Read(v, Amount, Currency);
        counterparty = v.OptionalText("counterparty", Counterparty, BookingLimits.Counterparty);
        purpose = v.OptionalText("purpose", Purpose, BookingLimits.Purpose, multiline: true);
        note = v.OptionalText("note", Note, BookingLimits.Note, multiline: true);
        return v.Error;
    }
}

/// <summary>A transfer by hand between two accounts of the person's own: the amount is what moves, always positive.</summary>
public sealed record TransferRequest(Guid? FromId, Guid? ToId, DateOnly? Day, decimal? Amount, string? Currency, string? Purpose = null, string? Note = null, decimal? Arrived = null)
{
    public Error? Check(DateOnly today, out Money? money, out string purpose, out string note)
    {
        var v = new Validator();
        if (FromId is null) v.Fail("fromId", Validator.Required);
        if (ToId is null) v.Fail("toId", Validator.Required);
        else if (ToId == FromId) v.Fail("toId", "booking.same_account");
        if (Day is not { } day) v.Fail("day", Validator.Required);
        else if (day > today) v.Fail("day", "booking.future");
        if (Amount == 0) v.Fail("amount", "booking.zero");
        else if (Amount < 0) v.Fail("amount", Validator.NotValid);
        if (Arrived <= 0) v.Fail("arrived", Arrived == 0 ? "booking.zero" : Validator.NotValid);
        money = MoneyJson.Read(v, Amount, Currency);
        purpose = v.OptionalText("purpose", Purpose, BookingLimits.Purpose, multiline: true);
        note = v.OptionalText("note", Note, BookingLimits.Note, multiline: true);
        return v.Error;
    }
}

public sealed record BookingUpdateRequest(string? Note, bool? IsIgnored);
public sealed record LineRequest(decimal? Amount, Guid? CategoryId, string? Note);
public sealed record LinesRequest(LineRequest[]? Lines, DateTimeOffset? UpdatedAt = null);
public sealed record NoteRequest(string? Note, DateTimeOffset? UpdatedAt = null);
public sealed record CollectionsRequest(Guid[]? Ids);
public sealed record TransferMarkRequest(bool? Mark, Guid? TargetAccountId);
public sealed record RefundOfRequest(Guid? Id);
public sealed record DismissRequest(Guid? OriginalId);

/// <summary>
/// A booking as the browser sees it (the shape of 0.x's JSON, which the tests and the shared views keep) with what a row of a list needs to draw: the names of its account, category, merchant and contract, written
/// by the list's own read and null everywhere else. The source row (<c>raw</c>) and the IBAN token never leave the server.
/// </summary>
public sealed record BookingDto(
    Guid Id, Guid AccountId, string Status, DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, string Amount, string Currency,
    string Counterparty, string Purpose, string Note, bool IsIgnored, Guid? TransferId, Guid? RefundOfId, bool IsManual, DateTimeOffset? EndedAt,
    Guid? CategoryId, string? CategorySource, Guid? MerchantId, bool IsTransfer, string? TransferSource, IReadOnlyList<Guid> CollectionIds, bool HasLines, Guid? ContractId, string? ContractSource, DateTimeOffset? UpdatedAt = null, bool MadeByMe = false,
    BookingNames? Names = null)
{
    /// <summary>The amount as the decimal it is (the text <see cref="Amount"/> is what the JSON says): for what draws it, so no page parses a number back.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal Value { get; init; }

    /// <summary>Of a loan payment among counted rows: the principal that <see cref="Value"/> leaves out, because it is saving and no spending (ARCHITECTURE 15.12); else null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? Repaid { get; init; }

    /// <summary>What the person chose to show instead of the bank's day and purpose (Doppelte of an import): null when nothing; the bank's own values stay in <see cref="Day"/> and <see cref="Purpose"/>, and every sum and sort uses the bank's day.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateOnly? ShownDay { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ShownPurpose { get; init; }

    /// <summary>The purpose a page shows: the person's own when set, else the bank's.</summary>
    public string PurposeShown => ShownPurpose ?? Finance.Banks.EnableBanking.TransactionPurpose.Readable(Purpose);

    /// <summary>The day the category's source was decided.</summary>
    public DateOnly? CategoryDecidedOn { get; init; }

    public static BookingDto Of(Booking b) => new(
        b.Id, b.AccountId, b.Status, b.Day, b.BookingDay, b.ValueDay, MoneyJson.Text(b.Amount), b.Currency,
        b.Counterparty, b.Purpose, b.Note, b.IsIgnored, b.TransferId, b.RefundOfId, b.IsManual, b.EndedAt,
        b.CategoryId, b.CategorySource, b.MerchantId, b.IsTransfer, b.TransferSource, b.CollectionIds, b.HasLines, b.ContractId, b.ContractSource, b.UpdatedAt) { Value = b.Amount };
}

/// <summary>The words and marks of a row: the account's name, the category with its colour and symbol, the merchant with its mark and picture, the contract's name; <c>ViaProvider</c>: a bank debit whose merchant is the one of the PayPal payment it funded ("über PayPal"); <c>ProviderPayment</c>: the counterparty of the PayPal payment it covered when the booking has no merchant, shown as its name.</summary>
public sealed record BookingNames(string? Account, string? Category, int? CategoryColor, string? CategoryIcon, string? Merchant, int? MerchantColor, string? MerchantIcon, string? Picture, string? Contract, bool Income, bool ViaProvider = false, string? ProviderPayment = null)
{
    /// <summary>The account of the other leg of a linked transfer, and its day.</summary>
    public string? Partner { get; init; }
    public DateOnly? PartnerDay { get; init; }
    public Guid? PartnerId { get; init; }
}

/// <summary>What narrows Buchungen, as the address says it (the page reads it from its query, a link of the analysis builds it), and the place in the list.</summary>
public sealed record BookingsQuery(
    Guid? AccountId = null, string? Q = null, string? Direction = null, DateOnly? From = null, DateOnly? To = null, Guid[]? CategoryIds = null, Guid? MerchantId = null, Guid? CollectionId = null, Guid? ContractId = null,
    bool Unconfirmed = false, bool Transfers = false, bool NoFuture = false, bool Counted = false, bool Uncategorised = false, Guid[]? AccountIds = null, bool NotSavings = false,
    string? After = null, string? Before = null, int Limit = BookingsQuery.PageRows, bool WholeDays = true, decimal? Min = null, decimal? Max = null, bool WithContract = false, bool NoTransfers = false)
{
    /// <summary>Rows to a page: a row of the day list is about 700 bytes, so forty rows, each alone on its day (the worst case: a day card with its head and balance is about 1.5 kB), with the frame and the future above stay below the 100 kB of the page budget.</summary>
    public const int PageRows = 40;

    /// <summary>The future (pending rows and rows dated after today) stands on top of the first page, unless a filter only bookings can answer, or the person, leaves it out (the first page: <see cref="After"/> and <see cref="Before"/> empty).</summary>
    public bool ShowsFuture => !NoFuture && MerchantId is null && CollectionId is null && !Unconfirmed && !Transfers && !Counted;

    /// <summary>With the future shown apart the list is the past alone (everything up to today's booked rows); without it, every booking.</summary>
    public BookingFilter Filter(DateOnly today) => new(
        string.IsNullOrWhiteSpace(Q) ? null : Q.Trim(), Direction, From, To, CategoryIds, MerchantId, Unconfirmed, Transfers, CollectionId, ContractId, null, ShowsFuture ? "past" : null, ShowsFuture ? today : null, Counted, Uncategorised, AccountIds, NotSavings, Min: Min, Max: Max, WithContract: WithContract, NoTransfers: NoTransfers);

    public Error? Check()
    {
        var v = new Validator();
        if (Q is not null) v.OptionalText("q", Q.Trim(), BookingLimits.Counterparty);
        if (Direction is not null) v.OneOf("direction", Direction, BookingFilter.Directions);
        if (Min is < 0 or > Money.Limit) v.Fail("min", Validator.OutOfRange);
        if (Max is < 0 or > Money.Limit) v.Fail("max", Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>One balance at the end of a day, and whether every account in the scope had a figure to give it.</summary>
public sealed record DayBalance(DateOnly Day, decimal? Amount, bool Complete);

/// <summary>
/// The answer of Buchungen: the rows of this page of the past, newest day first, the future rows above them (only on the first page), the cursors of the way on in both directions (<c>Older</c>: <c>After</c>; <c>Newer</c>: <c>Before</c>, null on the first page and when nothing newer is left), and the balance at the end of each
/// day of the page in <see cref="Currency"/>. <see cref="SharedMode"/> is the person's mode on the account when the list is of one that was shared with them.
/// </summary>
public sealed record BookingsView(
    IReadOnlyList<BookingDto> Ahead, IReadOnlyList<BookingDto> Rows, string? Older, string? Newer, IReadOnlyList<DayBalance> DayEnds, string Currency, string? SharedMode, BookingsAccount? Account = null, BookingsNames? Named = null,
    IReadOnlyList<Finance.Expected.ExpectedItem>? Plan = null, IReadOnlyList<DayBalance>? ExpectedEnds = null)
{
    /// <summary>With accounts chosen: what is to come and names no account, one row each (its next day). Not among <see cref="Plan"/>; a list says how many there are.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Finance.Expected.ExpectedItem> Unassigned { get; init; } = [];

    /// <summary>The names, colour and symbol the rows of <see cref="Plan"/> are drawn with (category and account): for a page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PlanLook? Look { get; init; }

    /// <summary>The faces of the person's accounts, for a list over more than one of them: for a page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;
}

public sealed record CategoryLook(string Name, int? Color, string? Icon);
public sealed record PlanLook(IReadOnlyDictionary<Guid, CategoryLook> Categories, IReadOnlyDictionary<Guid, string> Accounts)
{
    /// <summary>The names of an expected payment as the names of a booking's row.</summary>
    public BookingNames Names(Guid? accountId, Guid? categoryId)
    {
        var category = categoryId is { } c ? Categories.GetValueOrDefault(c) : null;
        var account = accountId is { } a ? Accounts.GetValueOrDefault(a) : null;
        return new BookingNames(account, category?.Name, category?.Color, category?.Icon, null, null, null, null, null, false);
    }
}

/// <summary>The account the list is of (its page names it, offers its actions): its name, whether it is shown, whether it is made by hand. Read in the list's own first trip.</summary>
public sealed record BookingsAccount(string Name, bool Active, bool Manual, bool Bank = false, bool Depot = false, bool ByHand = false);

/// <summary>The names of what the address filters by, so a chip says "Lebensmittel" and not an id: read in the list's own first trip, together with the check that each one is the person's own.</summary>
public sealed record BookingsNames(IReadOnlyDictionary<Guid, string> Categories, string? Collection, string? Contract, string? Account = null);
