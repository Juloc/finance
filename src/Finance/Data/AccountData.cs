using Base.Core;
using Finance.Balances;
using Finance.Shares;

namespace Finance.Accounts;

/// <summary>What a person types for a group of accounts.</summary>
public sealed record GroupRequest(string? Name)
{
    public const int MaxName = 60;

    /// <summary>The checked name, or the error that names the field (FORM-02).</summary>
    public Error? Check(out string name)
    {
        var v = new Validator();
        name = v.Text("name", Name, MaxName);
        return v.Error;
    }
}

/// <summary>What a person types for an account; every field is checked by <see cref="Check"/> before anything is read or written.</summary>
public sealed record AccountRequest(string? Name, string? Kind, string? Institution, string? Currency, Guid? GroupId, bool? InNetWorth, Guid? CountsAsId, string? Iban)
{
    public const int MaxName = 100, MaxInstitution = 100;

    /// <summary>The owner fields of the request, or null with the error that names every wrong field. Without a group named, the account lands in the default group (<paramref name="defaultGroup"/>).</summary>
    public AccountFields? Fields(Validator v, Guid defaultGroup)
    {
        var name = v.Text("name", Name, MaxName);
        var kind = v.OneOf("kind", Kind, AccountStore.Kinds);
        var institution = v.OptionalText("institution", Institution, MaxInstitution);
        // a reference is an IBAN or an account number: letters and digits, spaces ignored; it is turned into a token at once and never stored
        var iban = Iban is null ? null : IbanToken.Normalise(Iban);
        if (iban is { Length: > 0 } && (iban.Length is < 8 or > 34 || !iban.All(char.IsAsciiLetterOrDigit))) v.Fail("iban", Validator.NotValid);
        return v.Ok ? new AccountFields(name, kind, institution, GroupId ?? defaultGroup, InNetWorth ?? true, CountsAsId, iban) : null;
    }
}

public sealed record BalanceRequest(decimal? Amount, string? Currency, DateOnly? AsOf, string? Note);

public sealed record BalanceDto(Guid Id, string Amount, string Currency, string Type, string Meaning, DateOnly AsOf, DateTimeOffset CapturedAt)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal Value { get; init; }

    public static BalanceDto Of(Balance b) => new(b.Id, MoneyJson.Text(b.Amount), b.Currency, b.Type, CurrentBalance.Meaning(b.Type), b.AsOf, b.CapturedAt) { Value = b.Amount };
}

/// <summary>An account in the list: its fields, the headline balance with what it means, and the current balance in every currency it holds.</summary>
public sealed record AccountDto(
    Guid Id, Guid? GroupId, string Kind, string Name, string Institution, string Currency, string? IbanLast4, string Source,
    bool IsActive, bool InNetWorth, Guid? CountsAsId, BalanceDto? Balance, IReadOnlyList<BalanceDto> Balances)
{
    public static AccountDto Of(Account a, CurrentBalances current) => new(
        a.Id, a.GroupId, a.Kind, a.Name, a.Institution, a.Currency, a.IbanLast4, a.Source, a.IsActive, a.InNetWorth, a.CountsAsId,
        current.Headline is { } headline ? BalanceDto.Of(headline) : null, [.. current.PerCurrency.Select(BalanceDto.Of)]);

    /// <summary>What the bank that fills the account says of it (Konten shows when it was read and what is wrong); none for an account no bank fills. Not part of the JSON.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public BankNote? Bank { get; init; }

    /// <summary>The value of a depot's positions and the day it is from (the bank's report, else today), which Konten shows where a cash account shows its balance; none for any other account. Never part of a sum of cash, and not part of the JSON.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DepotNote? Depot { get; init; }
}

public sealed record DepotNote(decimal Amount, string Currency, DateOnly? Day, bool Complete);

/// <summary>The bank connection that fills an account, as far as a row of Konten says it: where it stands, when it was read last, until when the access holds, why it fails.</summary>
public sealed record BankNote(string Provider, string State, DateTimeOffset? LastOkAt, DateTimeOffset? ValidUntil, string? ErrorCode, Guid ConnectionId = default);

/// <summary>What the accounts of a group hold and how many there are: of ALL the group's shown accounts, not only of the page (the head of a group card says it on the page the group starts).</summary>
public sealed record GroupInfo(Guid? GroupId, int Count, IReadOnlyList<(string Currency, decimal Amount)> Sums);

/// <summary>Which accounts of Konten: the page after a cursor, <paramref name="Limit"/> of them (null: the page of the list, 20; more than 200 is cut to 200, LIST-01).</summary>
public sealed record AccountsQuery(string? After = null, int? Limit = null);

/// <summary>
/// What Konten shows, one page of it (LIST-01): the groups in the person's order (all of them, a person has a handful), the page of accounts with their balances (the shown ones in the order of their groups, then the hidden ones, which are a
/// group of their own at the end), <see cref="Next"/> to continue, what each group holds as a whole, the accounts shared with the person (on the last page) and the groups the person folded.
/// </summary>
public sealed record AccountsView(IReadOnlyList<AccountGroup> Groups, IReadOnlyList<AccountDto> Accounts, IReadOnlyList<SharedAccountDto> Shared, IReadOnlyList<string> Folded, string? Next = null, IReadOnlyList<GroupInfo>? Infos = null, AccountsPlace? Place = null);

/// <summary>Where the page is in the list: the group of the last row of the page before (null on the first page), whether the first group of this page is the rest of that one, and how many accounts are hidden in all.</summary>
public sealed record AccountsPlace(Guid? AfterGroup, bool Continues, int Hidden);

/// <summary>An account for its form (edit, balance, delete) with the groups to choose from; for a new account only the groups.</summary>
public sealed record AccountFormView(AccountDto? Account, IReadOnlyList<AccountGroup> Groups);

/// <summary>Which account a form is about: none for a new one.</summary>
public sealed record AccountLookup(Guid? Id);

public sealed record DayEndDto(DateOnly Day, string? Amount, bool Complete);
public sealed record DayEndsDto(string Currency, IReadOnlyList<DayEndDto> Days);
