using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Cards;
using Finance.Imports;

namespace Finance.Services;

/// <summary>Which version of the part "Ratenkäufe" the person sees (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class CardPlansVersion
{
    public const string Key = "cards.plans";

    /// <summary>1 or 2, for a form, the service and a restore; anything else is no value.</summary>
    public static string? Normalize(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n is 1 or 2 ? value.GetRawText() : null;
}

public sealed record CardPlansChoice(int Version);

[NoTool("how a part of a page looks, chosen by an administrator")]
public sealed class ChooseCardPlans : Service<CardPlansChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<CardPlansChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, CardPlansVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
    }
}

/// <summary>What the page of a card shows beside its bookings: the instalment purchases, the next debit, the statements that are missing and the version of the part.</summary>
public sealed record CardPlace(IReadOnlyList<CardPlan> Plans, string Currency, CardNext? Next, IReadOnlyList<CardGap> Gaps, int Version)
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
