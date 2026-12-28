namespace Finance.Transfers;

/// <summary>
/// "Pay in 30 days" (ARCHITECTURE 13.2, "A payment provider"), pure. A purchase stands in the person's PayPal account on the day it was made; the bank debits PayPal days or weeks later, too far
/// apart for <see cref="TransferDetection"/>. The debit must not count a second time: it is paired with a plus row of the day of the purchase, or marked as a transfer to the PayPal account. Each
/// purchase pays at most one debit.
/// </summary>
public static class PayLater
{
    /// <summary>A debit comes at least this many days after a plus row to be paired with it (nearer is <see cref="TransferDetection"/>'s).</summary>
    public const int PlusFrom = TransferDetection.Window + 1;

    /// <summary>A debit comes at most this many days after its purchase (or plus row) ...</summary>
    public const int Days = 45;

    /// <summary>The days PayPal gives; the debit of a purchase is expected this long after it.</summary>
    public const int UsualDays = 30;

    /// <summary>... and at most this many days before it.</summary>
    public const int Before = 1;

    /// <summary>A purchase in the PayPal account: money that went out, not a transfer. <paramref name="Amount"/> is without its sign, as everywhere here.</summary>
    public sealed record Purchase(Guid Id, decimal Amount, string Currency, DateOnly Day);

    /// <summary>A plus row in the PayPal account. <paramref name="Linked"/>: it is half of a transfer (or marked) already, so the purchase it covers is paid.</summary>
    public sealed record Funding(Guid Id, decimal Amount, string Currency, DateOnly Day, bool Linked = false);

    /// <summary>A debit of the bank that names PayPal. <paramref name="Fixed"/>: the person (or a rule of theirs) marked it: it uses up a purchase and is never written.</summary>
    public sealed record Debit(Guid Id, decimal Amount, string Currency, DateOnly Day, bool Fixed = false);

    /// <summary>A debit that does not count: <paramref name="Funding"/> set, the two are linked; null, the debit is marked. <paramref name="Purchase"/> is what it paid.</summary>
    public sealed record Paid(Guid Debit, Guid Purchase, Guid? Funding);

    /// <param name="dismissed">The pairs (debit, plus row) the person said are no transfer.</param>
    public static IReadOnlyList<Paid> Plan(IEnumerable<Purchase> purchases, IEnumerable<Funding> fundings, IEnumerable<Debit> debits, IReadOnlySet<(Guid, Guid)>? dismissed = null)
    {
        var p = purchases.ToLookup(x => (x.Currency.ToUpperInvariant(), x.Amount));
        var f = fundings.ToLookup(x => (x.Currency.ToUpperInvariant(), x.Amount));
        return [.. debits.GroupBy(x => (x.Currency.ToUpperInvariant(), x.Amount)).SelectMany(g => Group(Ordered(p[g.Key], x => x.Day, x => x.Id), Ordered(f[g.Key], x => x.Day, x => x.Id), Ordered(g, x => x.Day, x => x.Id), dismissed))];
    }

    /// <summary>The purchases no debit has paid: what is left of the same matching as <see cref="Plan"/>.</summary>
    public static IReadOnlyList<Purchase> Open(IEnumerable<Purchase> purchases, IEnumerable<Funding> fundings, IEnumerable<Debit> debits)
    {
        var f = fundings.ToLookup(x => (x.Currency.ToUpperInvariant(), x.Amount));
        var d = debits.ToLookup(x => (x.Currency.ToUpperInvariant(), x.Amount));
        var open = new List<Purchase>();
        foreach (var g in purchases.GroupBy(x => (x.Currency.ToUpperInvariant(), x.Amount)))
            Group(Ordered(g, x => x.Day, x => x.Id), Ordered(f[g.Key], x => x.Day, x => x.Id), Ordered(d[g.Key], x => x.Day, x => x.Id), null, open);
        return open;
    }

    private static List<T> Ordered<T>(IEnumerable<T> rows, Func<T, DateOnly> day, Func<T, Guid> id) => [.. rows.OrderBy(day).ThenBy(id)];

    private static int Gap(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    private static List<Paid> Group(List<Purchase> purchases, List<Funding> fundings, List<Debit> debits, IReadOnlySet<(Guid, Guid)>? dismissed, List<Purchase>? open = null)
    {
        var used = new HashSet<Guid>();

        // a plus row that is linked already paid the purchase it covers
        foreach (var x in fundings.Where(x => x.Linked))
            if (Nearest(purchases, used, x.Day, -PaymentProviders.PaymentDaysBefore, PaymentProviders.PaymentDaysAfter) is { } paid) used.Add(paid.Id);

        // the plus rows of the day of a purchase (a day more or less); one without a purchase (somebody sent money) is never taken
        var plus = new List<(Funding Row, Purchase Of)>();
        foreach (var x in fundings.Where(x => !x.Linked))
            if (Nearest(purchases, used, x.Day, -1, 1) is { } of) { used.Add(of.Id); plus.Add((x, of)); }

        // a debit with a plus row near it is left to the rules of today, and so is the purchase of that plus row
        var near = new HashSet<Guid>();
        foreach (var d in debits.Where(d => !d.Fixed))
        {
            var found = fundings.Where(x => !x.Linked && !near.Contains(x.Id) && Math.Abs(Gap(x.Day, d.Day)) <= TransferDetection.Window && dismissed?.Contains((d.Id, x.Id)) != true)
                .OrderBy(x => Math.Abs(Gap(x.Day, d.Day))).FirstOrDefault();
            if (found is null) continue;
            near.Add(found.Id);
            near.Add(d.Id);
        }

        // what the person marked paid a purchase too
        Match(debits.Where(d => d.Fixed).ToList(), purchases.Where(x => !used.Contains(x.Id)).ToList(), used);

        var result = new List<Paid>();
        var free = debits.Where(d => !d.Fixed && !near.Contains(d.Id)).ToList();
        foreach (var d in free.ToList())
        {
            var found = plus.FirstOrDefault(x => !near.Contains(x.Row.Id) && Gap(x.Row.Day, d.Day) is >= PlusFrom and <= Days && dismissed?.Contains((d.Id, x.Row.Id)) != true);
            if (found.Row is null) continue;
            plus.Remove(found);
            free.Remove(d);
            result.Add(new(d.Id, found.Of.Id, found.Row.Id));
        }
        result.AddRange(Match(free, purchases.Where(x => !used.Contains(x.Id)).ToList(), used).Select(m => new Paid(m.Debit, m.Purchase, null)));
        // not paid: what nothing used, and what a plus row covers that no debit came for (one with a debit near it is paid at once)
        open?.AddRange(purchases.Where(x => !used.Contains(x.Id)).Concat(plus.Where(x => !near.Contains(x.Row.Id)).Select(x => x.Of)));
        return result;
    }

    private static Purchase? Nearest(List<Purchase> purchases, HashSet<Guid> used, DateOnly day, int from, int to) =>
        purchases.Where(x => !used.Contains(x.Id) && Gap(day, x.Day) >= from && Gap(day, x.Day) <= to).OrderBy(x => Math.Abs(Gap(day, x.Day))).FirstOrDefault();

    /// <summary>
    /// The debits without a plus row against the purchases left. First every debit takes the purchase right before it (its own near one, so a debit paid late never takes it away), then the others take the
    /// oldest purchase in reach. Where that would leave more debits unpaid than "oldest first" alone, "oldest first" counts.
    /// </summary>
    private static List<(Guid Debit, Guid Purchase)> Match(List<Debit> debits, List<Purchase> open, HashSet<Guid> used)
    {
        var near = Take(debits, open, PaymentProviders.PaymentDaysBefore);
        var plain = Take(debits, open, null);
        var best = near.Count >= plain.Count ? near : plain;
        foreach (var m in best) used.Add(m.Purchase);
        return best;
    }

    private static List<(Guid Debit, Guid Purchase)> Take(List<Debit> debits, List<Purchase> open, int? nearFirst)
    {
        var (left, result, done) = (open.ToList(), new List<(Guid, Guid)>(), new HashSet<Guid>());
        void Pick(Debit d, Purchase x) { result.Add((d.Id, x.Id)); done.Add(d.Id); left.Remove(x); }
        if (nearFirst is { } days)
            foreach (var d in debits)
                if (left.Where(x => Gap(x.Day, d.Day) >= -Before && Gap(x.Day, d.Day) <= days).OrderBy(x => Math.Abs(Gap(x.Day, d.Day))).FirstOrDefault() is { } own) Pick(d, own);
        foreach (var d in debits)
            if (!done.Contains(d.Id) && left.FirstOrDefault(x => Gap(x.Day, d.Day) >= -Before && Gap(x.Day, d.Day) <= Days) is { } oldest) Pick(d, oldest);
        return result;
    }
}
