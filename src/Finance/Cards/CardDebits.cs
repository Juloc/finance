using Finance.Bookings;
using Finance.Expected;

namespace Finance.Cards;

/// <summary>
/// The next debit a card's newest statement names, with the plans of the card: what is needed to say what the bank collects in the months to come. <see cref="PaidFrom"/> is the account it is taken from, when it is one of the
/// person's; <see cref="Name"/> and <see cref="Institution"/> are the card account's.
/// </summary>
public sealed record CardOutlook(Guid CardId, string Name, string Institution, string Currency, DateOnly StatementOn, DateOnly DebitOn, decimal Amount, Guid? PaidFrom, IReadOnlyList<CardPlan> Plans);

/// <summary>A booking of an account that could be the bank's debit for a card. <see cref="CardId"/> is the card at the other end when it is linked as a transfer.</summary>
public sealed record DebitCandidate(Guid AccountId, DateOnly Day, decimal Amount, string Currency, string Counterparty, Guid? CardId);

/// <summary>
/// What the bank will collect for a card (ARCHITECTURE 14.15), as rows of the one list of what is coming (14.4). Pure. The first is the debit the statement names; in the months after it only the rates that are then still due are
/// known. The real debit takes the place of its row. It pays the card and is no spending, so no budget covers it.
/// </summary>
public static class CardDebits
{
    /// <summary>How many days a debit can come before its day, and for how many days one that did not come still counts.</summary>
    public const int EarlyDays = 6, LateDays = 14;

    public static IEnumerable<ExpectedItem> Rows(IEnumerable<CardOutlook> cards, IReadOnlyCollection<DebitCandidate> bookings, DateOnly today, DateOnly to)
    {
        foreach (var c in cards)
            for (var ahead = 0; c.DebitOn.AddMonths(ahead) is var day && day <= to; ahead++)
            {
                var amount = ahead == 0 ? c.Amount : c.Plans.Sum(p => p.Due(ahead));
                if (amount <= 0) break;                                              // no rate is left, so nothing after it is known
                if (day < today && (c.PaidFrom is null || day.AddDays(LateDays) < today)) continue;   // without the account nothing can say whether it came
                if (bookings.Any(b => Is(c, b, day, amount, ahead == 0))) continue;
                yield return new ExpectedItem(ExpectedGenerator.CardSource, c.CardId, day, -amount, c.Currency, c.PaidFrom, null, c.Name, day < today, About: ahead > 0);
            }
    }

    /// <summary>
    /// The booking is the debit of that day: on the account it is taken from, near the day, and either linked with the card, or of the amount the statement names, or from the card's bank (a later debit holds the new purchases too).
    /// </summary>
    private static bool Is(CardOutlook c, DebitCandidate b, DateOnly day, decimal amount, bool named) =>
        b.AccountId == c.PaidFrom && b.Amount < 0 && b.Currency == c.Currency && b.Day >= day.AddDays(-EarlyDays) && b.Day <= day.AddDays(LateDays)
        && (b.CardId == c.CardId || named && -b.Amount == amount || -b.Amount >= amount && FromBank(b.Counterparty, c.Institution));

    /// <summary>The first word of the bank's name that is no common one stands in the counterparty ("IKANO BANK AB" for "Ikano Bank").</summary>
    public static bool FromBank(string counterparty, string institution) =>
        Counterparty.ProviderKey(institution).Split(' ').FirstOrDefault(w => w.Length >= 4 && w is not ("BANK" or "SPARKASSE" or "VOLKSBANK")) is { } word
        && Counterparty.ProviderKey(counterparty).Split(' ').Contains(word, StringComparer.Ordinal);
}
