namespace Finance.Transfers;

/// <summary>A salary as a plan follows it: the day it comes (really booked, else expected) and what comes.</summary>
public sealed record SalaryDay(DateOnly Day, decimal Amount);

/// <summary>A payment a plan leaves on its account for (14.17): of a contract or a planned one, the amount positive.</summary>
public sealed record KeptPayment(Guid Ref, string Name, DateOnly Day, decimal Amount);

/// <summary>A booked (or still pending) payment of a contract or of a planned payment, out of an account: <see cref="Ref"/> is the contract or the planned payment.</summary>
public sealed record TransferPaid(Guid Account, DateOnly Day, decimal Amount, string Currency, Guid Ref, string Name);

/// <summary>The debit of a credit card out of the account a plan takes from: named, not kept.</summary>
public sealed record CardDue(Guid Card, DateOnly Day, decimal Amount, bool About);

/// <summary>What goes off in the period of a run and is not kept for: the debits of cards on this account, and the contracts and planned payments that name no account.</summary>
public sealed record NotKept(IReadOnlyList<CardDue> Cards, int Loose, decimal LooseSum)
{
    public static readonly NotKept Nothing = new([], 0, 0);
}

/// <summary>One run of a plan: its day, and for a run after a salary the salary it follows.</summary>
public sealed record TransferDay(DateOnly Day, decimal? Salary = null);

/// <summary>When a planned transfer runs and how much each target gets (ARCHITECTURE 14.17). Pure: no clock, no database.</summary>
public static class TransferPlanMath
{
    /// <summary>Why a part has no amount: nothing is known of the account the money comes from.</summary>
    public const string NoBalance = "no_balance";

    /// <summary>A next salary that is further away than this is no next one (one was not booked): a month is counted then.</summary>
    public const int LongestPeriod = 45;

    /// <summary>The day after the last one the contracts of a run are counted for: the next salary after <paramref name="day"/>, else a month later.</summary>
    public static DateOnly PeriodEnd(DateOnly day, IEnumerable<SalaryDay> salaries) =>
        salaries.Where(s => s.Day > day).Select(s => (DateOnly?)s.Day).Min() is { } next && next <= day.AddDays(LongestPeriod) ? next : day.AddMonths(1);

    /// <summary>
    /// What leaves <paramref name="account"/> for contracts (loans are among them) and planned payments from <paramref name="from"/> to the day before <paramref name="until"/>: what is expected, and with <paramref name="booked"/> also what was
    /// paid already, each once (a booked payment is no expected row any more). Without <paramref name="booked"/> the balance holds what was paid and what is late. <paramref name="leftOut"/> says of a contract and an amount that a plan sends it anyway
    /// (<see cref="Sends"/>): it would count twice.
    /// </summary>
    public static List<KeptPayment> Kept(Guid account, string currency, DateOnly from, DateOnly until, DateOnly today, bool booked, IEnumerable<Finance.Expected.ExpectedItem> expected, IEnumerable<TransferPaid> paid, Func<Guid, decimal, bool> leftOut)
    {
        bool In(DateOnly day) => day >= from && day < until;
        var coming = expected.Where(e => e.Source is Finance.Expected.ExpectedGenerator.ContractSource or Finance.Expected.ExpectedGenerator.PlannedSource && e.Amount < 0 && e.AccountId == account && e.Currency == currency
            // a late one still goes off in the period that holds today
            && !leftOut(e.RefId, -e.Amount) && (In(e.Day) || booked && e.Late && In(today))).Select(e => new KeptPayment(e.RefId, e.Label, e.Day, -e.Amount));
        var done = booked ? paid.Where(p => p.Account == account && p.Currency == currency && In(p.Day) && !leftOut(p.Ref, p.Amount)).Select(p => new KeptPayment(p.Ref, p.Name, p.Day, p.Amount)) : [];
        return [.. done.Concat(coming).OrderBy(k => k.Day).ThenBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(k => k.Ref)];
    }

    /// <summary>
    /// Whether a payment of <paramref name="amount"/> into <paramref name="target"/> is sent by a plan: the target is one of <paramref name="plan"/>'s own, or another running plan from the same account has it as a target that this payment fulfils
    /// (a fixed amount to the cent, a percentage or the rest of any amount). A payment into an own account that no plan covers leaves the account as any other does.
    /// </summary>
    public static bool Sends(TransferPlan plan, IEnumerable<TransferPlan> others, Guid target, decimal amount) =>
        plan.Parts.Any(x => x.To == target) || others.Any(o => o.Id != plan.Id && o.Active && o.From == plan.From && o.Parts.Any(x => x.To == target && (x.Kind != TransferPart.Fixed || x.Amount == amount)));

    /// <summary>What goes off <paramref name="account"/> or names none, from <paramref name="from"/> to the day before <paramref name="until"/>, and is not among what is kept.</summary>
    public static NotKept Beside(Guid account, string currency, DateOnly from, DateOnly until, IEnumerable<Finance.Expected.ExpectedItem> expected)
    {
        var there = expected.Where(e => e.Amount < 0 && e.Currency == currency && e.Day >= from && e.Day < until).ToList();
        var loose = there.Where(e => e.AccountId is null && e.Source is Finance.Expected.ExpectedGenerator.ContractSource or Finance.Expected.ExpectedGenerator.PlannedSource).ToList();
        return new([.. there.Where(e => e.Source == Finance.Expected.ExpectedGenerator.CardSource && e.AccountId == account).OrderBy(e => e.Day).Select(e => new CardDue(e.RefId, e.Day, -e.Amount, e.About))],
            loose.Select(e => e.RefId).Distinct().Count(), -loose.Sum(e => e.Amount));
    }

    /// <summary>What is missing when what stays and what is sent are more than there is. <paramref name="contracts"/> null: none are kept, and what stays does not count as missing.</summary>
    public static decimal Short(decimal whole, decimal keep, decimal? contracts, IEnumerable<decimal?> amounts) => Math.Max(0, (contracts is { } c ? c + keep : 0) + amounts.Sum(a => a ?? 0) - whole);

    /// <summary>The runs from <paramref name="from"/> to <paramref name="to"/> (both counted), by their day. A paused plan has none.</summary>
    public static List<TransferDay> Days(TransferPlan p, IEnumerable<SalaryDay> salaries, DateOnly from, DateOnly to)
    {
        var days = new List<TransferDay>();
        if (!p.Active) return days;
        if (p.StartsOn > from) from = p.StartsOn;
        if (p.EndsOn is { } end && end < to) to = end;
        if (from > to) return days;
        switch (p.Kind)
        {
            case TransferPlan.AfterIncome:
                // two salaries of one day are one run
                days.AddRange(salaries.GroupBy(s => s.Day).Select(g => new TransferDay(g.Key.AddDays(p.DelayDays), g.Sum(s => s.Amount))).Where(d => d.Day >= from && d.Day <= to).OrderBy(d => d.Day));
                break;
            case TransferPlan.Once:
                if (p.OnceOn is { } once && once >= from && once <= to) days.Add(new(once));
                break;
            case TransferPlan.Weekly:
                // 1 is Monday, 7 is Sunday
                var first = from.AddDays((p.Weekday!.Value % 7 - (int)from.DayOfWeek + 7) % 7);
                for (var d = first; d <= to; d = d.AddDays(7)) days.Add(new(d));
                break;
            default:
                // the 31st of a shorter month is its last day
                for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
                {
                    var d = month.AddDays(Math.Min(p.DayOfMonth!.Value, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
                    if (d >= from && d <= to) days.Add(new(d));
                }
                break;
        }
        return days;
    }

    /// <summary>
    /// The amount of each part, in the order of the parts. <paramref name="whole"/> is the salary (<paramref name="salary"/>), else the expected balance of the account that day; null when it is not known.
    /// After a salary a percentage is of the salary; else it is of the balance less what stays. The rest is what is left after what stays and the other parts, never below 0, and takes the rounding.
    /// <paramref name="contracts"/> (null: the plan keeps none) stay on the account as <paramref name="keep"/> does; when both are all there is or more, a percentage and the rest get nothing, and fixed amounts stay as the person set them.
    /// </summary>
    public static decimal?[] Amounts(IReadOnlyList<TransferPart> parts, decimal keep, decimal? whole, bool salary, decimal? contracts = null)
    {
        var held = keep + (contracts ?? 0);
        var nothing = contracts is not null && whole is { } there && held >= there;
        var result = new decimal?[parts.Count];
        var taken = 0m;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Kind == TransferPart.Fixed) result[i] = p.Amount;
            else continue;
            taken += result[i]!.Value;
        }
        if (whole is { } of) taken += Shares(parts, nothing ? 0 : Math.Max(0, salary ? of : of - held), result);
        for (var i = 0; i < parts.Count; i++)
            if (parts[i].Kind == TransferPart.Rest && whole is { } w) result[i] = Math.Max(0, Cent(w - held - taken));
        return result;
    }

    // the percentages are together their exact share of the whole, to the cent (100.01 at 50 and 50 is 100.01): each is cut, and what is left goes cent by cent to those that lost the most, as BudgetShares.Split does it
    private static decimal Shares(IReadOnlyList<TransferPart> parts, decimal of, decimal?[] result)
    {
        var at = Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == TransferPart.Share).ToArray();
        if (at.Length == 0) return 0;
        var exact = at.Select(i => of * parts[i].Percent!.Value / 100).ToArray();
        var cut = exact.Select(x => decimal.Floor(x * 100) / 100).ToArray();
        var whole = Cent(of * at.Sum(i => parts[i].Percent!.Value) / 100);
        var order = Enumerable.Range(0, at.Length).OrderByDescending(n => exact[n] - cut[n]).ThenBy(n => n).ToArray();
        var rest = whole - cut.Sum();
        for (var n = 0; rest >= 0.01m; n++, rest -= 0.01m) cut[order[n % order.Length]] += 0.01m;
        for (var n = 0; n < at.Length; n++) result[at[n]] = cut[n];
        return cut.Sum();
    }

    private static decimal Cent(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);
}
