using Finance.Accounts;
using Finance.Expected;

namespace Finance.Forecast;

/// <summary>The part of a budget's rest that goes off one account: <see cref="Share"/> of 1.</summary>
public sealed record BudgetShare(Guid Account, decimal Share);

/// <summary>
/// What is left of a budget goes off its accounts (ARCHITECTURE 16.3), pure: one account takes all of it; several take it by what each had in what the budget counted in its last three closed periods, evenly while there is nothing;
/// a budget without accounts goes the same way over all the accounts a person spends from. The parts of an amount add up to it to the cent, so the accounts together hold what the budget holds.
/// </summary>
public static class BudgetShares
{
    /// <summary>An account a person spends from: one in use that is no depot and no loan.</summary>
    public static bool Spends(Account a) => a.IsActive && a.Kind is not ("depot" or "loan");

    /// <param name="scope">The accounts the budget names; none: all of them.</param>
    /// <param name="counted">What each account had in the closed periods (spending above 0; refunds take off).</param>
    public static IReadOnlyList<BudgetShare> Of(IReadOnlyCollection<Guid> scope, IReadOnlyList<Account> all, IReadOnlyDictionary<Guid, decimal> counted)
    {
        var spending = all.Where(Spends).Select(a => a.Id).ToHashSet();
        // of the accounts it names those in use; a budget that names only others keeps them
        List<Guid> of = scope.Count == 0 ? [.. spending] : [.. scope.Where(spending.Contains)];
        if (of.Count == 0) of = [.. scope];
        of.Sort();
        var total = of.Sum(a => Had(a));
        return [.. of.Select(a => new BudgetShare(a, total > 0 ? Had(a) / total : 1m / of.Count))];

        decimal Had(Guid account) => Math.Max(0, counted.GetValueOrDefault(account));
    }

    /// <summary>The share of these accounts together, 1 when they hold all of it.</summary>
    public static decimal Together(IReadOnlyList<BudgetShare> shares, IReadOnlyCollection<Guid> accounts) => shares.Where(s => accounts.Contains(s.Account)).Sum(s => s.Share);

    /// <summary>The amount in whole cents (of the currency), account by account: each is rounded down and what is left goes unit by unit to those that lost the most.</summary>
    public static Dictionary<Guid, decimal> Split(decimal amount, IReadOnlyList<BudgetShare> shares, int digits)
    {
        var parts = new Dictionary<Guid, decimal>();
        if (shares.Count == 0) return parts;
        var unit = 1m;
        for (var i = 0; i < digits; i++) unit /= 10;
        var (sign, total) = (Math.Sign(amount), Math.Abs(amount));
        var exact = shares.Select(s => total * s.Share).ToArray();
        var cut = exact.Select(x => decimal.Floor(x / unit) * unit).ToArray();
        var order = Enumerable.Range(0, shares.Count).Where(i => shares[i].Share > 0).OrderByDescending(i => exact[i] - cut[i]).ThenBy(i => i).ToArray();
        var rest = total - cut.Sum();
        for (var n = 0; rest >= unit && order.Length > 0; n++, rest -= unit) cut[order[n % order.Length]] += unit;
        if (rest != 0 && order.Length > 0) cut[order[0]] += rest;
        for (var i = 0; i < shares.Count; i++) parts[shares[i].Account] = sign * cut[i];
        return parts;
    }

    /// <summary>The part of a budget's row that goes off these accounts, with its share; null when nothing does.</summary>
    public static Move? Part(Move budget, IReadOnlyList<BudgetShare> shares, IReadOnlyCollection<Guid> accounts)
    {
        var parts = Split(budget.Amount, shares, Money.Digits(budget.Currency));
        var amount = parts.Where(p => accounts.Contains(p.Key)).Sum(p => p.Value);
        return amount == 0 ? null : budget with { Amount = amount, Share = Together(shares, accounts), AccountId = accounts.Count == 1 ? accounts.First() : null };
    }
}
