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
public sealed record AccountRequest(string? Name, string? Kind, string? Institution, string? Currency, Guid? GroupId, bool? InNetWorth, Guid? CountsAsId, string? Iban, string? OwnKind = null, bool? KeepIban = null, string? Bic = null)
{
    public const int MaxName = 100, MaxInstitution = 100;

    /// <summary>The owner fields of the request, or null with the error that names every wrong field. Without a group named, the account lands in the default group (<paramref name="defaultGroup"/>).</summary>
    public AccountFields? Fields(Validator v, Guid defaultGroup)
    {
        var name = v.Text("name", Name, MaxName);
        var kind = v.OneOf("kind", Kind, AccountStore.Kinds);
        if (OwnKind is not null && !AccountStore.OwnKinds.Contains(OwnKind)) v.Fail("ownKind", Validator.NotValid);
        var institution = v.OptionalText("institution", Institution, MaxInstitution);
        // a reference is an IBAN or an account number: letters and digits, spaces ignored; it is turned into a token at once and never stored
        var iban = Iban is null ? null : IbanToken.Normalise(Iban);
        if (iban is { Length: > 0 } && (iban.Length is < 8 or > 34 || !iban.All(char.IsAsciiLetterOrDigit))) v.Fail("iban", Validator.NotValid);
        // the whole number is kept to be copied into a payment, so a slip of the pen is said at once
        else if (KeepIban == true && iban is { Length: > 0 } && !AccountIds.IsIban(iban)) v.Fail("iban", AccountNumbers.WrongIban);
        var bic = string.IsNullOrWhiteSpace(Bic) ? Bic is null ? null : "" : AccountNumbers.Bic(Bic);
        if (bic is null && !string.IsNullOrWhiteSpace(Bic)) v.Fail("bic", AccountNumbers.WrongBic);
        return v.Ok ? new AccountFields(name, kind, institution, GroupId ?? defaultGroup, InNetWorth, CountsAsId, iban, OwnKind, KeepIban, bic) : null;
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
        current.Headline is { } headline ? BalanceDto.Of(headline) : null, [.. current.PerCurrency.Select(BalanceDto.Of)]) { InSum = a.InSum };

    /// <summary>Whether the account counts in the sum on top of Konten (the check mark of its card); it says nothing about the net worth.</summary>
    public bool InSum { get; init; }

    /// <summary>Booked, noted and free per currency, the headline currency first; what the card of the account shows. Not part of the JSON.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Standing> Standings { get; init; } = [];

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

/// <summary>Which accounts of Konten: the page after a cursor, <paramref name="Limit"/> of them (null: the page of the list, 50; more than 200 is cut to 200, LIST-01).</summary>
public sealed record AccountsQuery(string? After = null, int? Limit = null);

/// <summary>
/// What Konten shows, one page of it (LIST-01): the groups in the person's order (all of them, a person has a handful), the page of accounts with their balances (the shown ones in the order of their groups, then the hidden ones),
/// <see cref="Next"/> to continue, and the accounts shared with the person (on the last page).
/// </summary>
public sealed record AccountsView(IReadOnlyList<AccountGroup> Groups, IReadOnlyList<AccountDto> Accounts, IReadOnlyList<SharedAccountDto> Shared, string? Next = null)
{
    /// <summary>What all the shown accounts that count (<see cref="AccountDto.InSum"/>) hold together per currency, whatever the page: the figure on top of Konten. Depots are not in it, their value is worked out elsewhere (<see cref="DepotsInSum"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Standing> Sum { get; init; } = [];

    /// <summary>The shown depots that count: the page adds their values to <see cref="Sum"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Guid> DepotsInSum { get; init; } = [];

    /// <summary>Whether the person reads Konten as a list grouped by bank (<see cref="AccountsLayout"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AsList { get; init; }
}

/// <summary>An account for its form (edit, balance, delete) with the groups to choose from; for a new account only the groups.</summary>
/// <param name="KeepsIban">Whether the whole IBAN of the account is kept; <paramref name="Bic"/> its BIC.</param>
public sealed record AccountFormView(AccountDto? Account, IReadOnlyList<AccountGroup> Groups, bool KeepsIban = false, string? Bic = null);

/// <summary>Which account a form is about: none for a new one.</summary>
public sealed record AccountLookup(Guid? Id);

public sealed record DayEndDto(DateOnly Day, string? Amount, bool Complete);
public sealed record DayEndsDto(string Currency, IReadOnlyList<DayEndDto> Days);

/// <summary>How the person reads Konten: cards (the default) or a list grouped by bank.</summary>
public static class AccountsLayout
{
    public const string Key = "accounts.view", Cards = "cards", List = "list";

    public static readonly Base.Web.Settings.SettingRule Rule = Base.Web.Settings.SettingRule.OneOf(Key, Base.Web.Settings.SettingScope.Person, Cards, List);
}
