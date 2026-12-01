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
}

/// <summary>What Konten shows: the groups in the person's order, every account with its balances (hidden ones too, the page sorts them), the accounts shared with the person, and the groups the person folded.</summary>
public sealed record AccountsView(IReadOnlyList<AccountGroup> Groups, IReadOnlyList<AccountDto> Accounts, IReadOnlyList<SharedAccountDto> Shared, IReadOnlyList<string> Folded);

public sealed record DayEndDto(DateOnly Day, string? Amount, bool Complete);
public sealed record DayEndsDto(string Currency, IReadOnlyList<DayEndDto> Days);
