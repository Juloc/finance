using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Cards;
using Finance.Imports;

namespace Finance.Services;

/// <summary>What the page of a card shows beside its bookings: the instalment purchases, the next debit and the statements that are missing.</summary>
public sealed record CardPlace(IReadOnlyList<CardPlan> Plans, string Currency, CardNext? Next, IReadOnlyList<CardGap> Gaps)
{
    /// <summary>What the instalments take in a month as long as all of them run.</summary>
    public decimal PerMonth => Plans.Where(p => p.Open).Sum(p => p.Rate);
}

/// <summary>The next debit: its day and amount and the account it is taken from. <see cref="About"/>: no statement names it yet, so only the instalments in it are known.</summary>
public sealed record CardNext(DateOnly Day, decimal Amount, bool About, bool Late, string? From);

/// <summary>What the dry run says of a credit card statement. <see cref="Known"/>: this statement was read before, so nothing of it is new.</summary>
public sealed record DryCardDto(DateOnly From, DateOnly To, string Currency, string Before, string After, IReadOnlyList<DryRateDto> Rates, DateOnly? DebitOn, string? Debit)
{
    public bool Known { get; init; }
    public IReadOnlyList<CardGap> Gaps { get; init; } = [];
    public IReadOnlyList<DryDoubleDto> Doubles { get; init; } = [];

    internal static DryCardDto Of(CardStatement s) => new(s.From, s.To, s.Currency, MoneyJson.Text(s.Before), MoneyJson.Text(s.After), [.. CardPlans.Of([new(s.From, s.To, s.Before, s.After, s.Rates, s.Starts)], [])
        .Select(p => new DryRateDto(p.Merchant, p.Paid, p.Months, MoneyJson.Text(p.Rate), MoneyJson.Text(p.Rest), p.About))], s.Debit?.Day, s.Debit is { } d ? MoneyJson.Text(d.Amount) : null);

    /// <summary>What only the person's own data says: whether the statement was read before, which one is missing beside it, and what they already keep by hand for the same bank.</summary>
    internal static async Task<DryRunDto> WithOwnAsync(SqlScope sql, Guid userId, DryRunDto dry, CancellationToken ct)
    {
        if (dry.Accounts.All(a => a.Card is null)) return dry;
        var batch = sql.Batch();
        var stored = batch.Add("select account_id, starts_on, ends_on, owed_before, owed_after from card_statements where user_id = $1",
            r => (Account: r.GetGuid(0), From: r.GetFieldValue<DateOnly>(1), To: r.GetFieldValue<DateOnly>(2), Before: r.GetDecimal(3), After: r.GetDecimal(4)), userId);
        var own = batch.Add("select 'loan', id, name, account_id from loans where user_id = $1 and is_active union all select 'contract', id, name, null from contracts where user_id = $1 and is_active and direction = 'expense' order by 1 desc, 3, 2",
            r => (Kind: r.GetString(0), Id: r.GetGuid(1), Name: r.GetString(2), Account: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3)), userId);
        await batch.RunAsync(ct);
        return dry with { Accounts = [.. dry.Accounts.Select(a => a.Card is not { } card ? a : a with { Card = card with
        {
            Known = stored.Items.Any(s => s.Account == a.AccountId && s.To == card.To),
            Gaps = [.. CardPlans.Gaps(stored.Items.Where(s => s.Account == a.AccountId && s.To != card.To).Select(s => (s.From, s.To, s.Before, s.After))
                .Append((card.From, card.To, Num(card.Before), Num(card.After)))).Where(g => g.After == card.To || g.Before == card.From)],
            Doubles = [.. own.Items.Where(o => (o.Account is null || o.Account != a.AccountId) && CardDebits.FromBank(o.Name, CardStatementReader.Bank)).Select(o => new DryDoubleDto(o.Kind, o.Id, o.Name))],
        } })] };
    }

    private static decimal Num(string s) => ImportNumber.Parse(s, ImportNumber.ThreeDigitTail.Decimal);
}

/// <summary>One instalment purchase as the statement lists it, with what is left after it.</summary>
public sealed record DryRateDto(string Merchant, int Paid, int Months, string Rate, string Left, bool About);

/// <summary>A loan or a contract the person keeps already that names the same bank: the debt could count twice.</summary>
public sealed record DryDoubleDto(string Kind, Guid Id, string Name);
