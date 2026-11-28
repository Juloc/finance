namespace Finance.Balances;

/// <summary>One measured figure of an account: append-only, with the day it is true for and the moment it was taken (ARCHITECTURE 4).</summary>
public sealed record Balance(Guid Id, Guid AccountId, decimal Amount, string Currency, string Type, string Source, DateOnly AsOf, DateTimeOffset CapturedAt);

/// <summary>The current balance of an account in each currency it holds, the headline first.</summary>
public sealed record CurrentBalances(Balance? Headline, IReadOnlyList<Balance> PerCurrency);

/// <summary>
/// The one rule that says which balance is current (ARCHITECTURE 4, P1-6). Every place that shows a balance asks this, so two places can never
/// disagree about the figure of the same account. Amount and currency always come from the same row (P0-2).
/// </summary>
public static class CurrentBalance
{
    /// <summary>The type of a figure a person entered; the others are ISO 20022 codes as the bank sends them.</summary>
    public const string Entered = "entered";

    // On the same day and moment, a bank's available figure is the freshest view of the money, an entered one only a person's note of it.
    private static readonly string[] TypeOrder = ["ITAV", "CLAV", "CLBD", "ITBD", "XPCD", Entered];

    /// <summary>
    /// Per currency: the latest <c>as_of</c>, then the latest <c>captured_at</c>, then the type order ITAV &gt; CLAV &gt; CLBD &gt; ITBD &gt; XPCD &gt; entered &gt; others.
    /// The headline is the balance in the declared currency, otherwise the largest holding; every remaining tie is broken by a fixed key, so the
    /// answer is the same on every call.
    /// </summary>
    public static CurrentBalances Choose(IEnumerable<Balance> balances, string declaredCurrency)
    {
        var perCurrency = balances
            .GroupBy(b => b.Currency, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(b => b.AsOf).ThenByDescending(b => b.CapturedAt)
                .ThenBy(b => Rank(b.Type)).ThenBy(b => b.Type, StringComparer.Ordinal).ThenByDescending(b => b.Id).First())
            .OrderBy(b => b.Currency == declaredCurrency ? 0 : 1).ThenByDescending(b => b.Amount).ThenBy(b => b.Currency, StringComparer.Ordinal)
            .ToArray();
        return new(perCurrency.FirstOrDefault(), perCurrency);
    }

    /// <summary>What the figure means, shown beside it: available, booked, expected, entered, or other for a type this rule does not know.</summary>
    public static string Meaning(string type) => type switch
    {
        "ITAV" or "CLAV" => "available",
        "CLBD" or "ITBD" => "booked",
        "XPCD" => "expected",
        Entered => "entered",
        _ => "other",
    };

    private static int Rank(string type) => Array.IndexOf(TypeOrder, type) is var i and >= 0 ? i : TypeOrder.Length;
}
