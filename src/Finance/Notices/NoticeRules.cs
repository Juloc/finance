using System.Globalization;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Rates;

namespace Finance.Notices;

/// <summary>One thing to tell: <see cref="Kind"/> has the switch, <see cref="Group"/> the words (<c>notice.&lt;group&gt;</c>), <see cref="Key"/> names the occurrence, <see cref="Link"/> where it is.</summary>
public sealed record Notice(string Kind, string Group, string Key, string Link);

/// <summary>A booked debit that a bank brought in the last days.</summary>
public sealed record BankDebit(Guid Id, decimal Amount, string Currency);

/// <summary>The payments of contracts that come less often than once a month: a quarter's or a year's fee is easily forgotten.</summary>
public static class RarePayments
{
    public static IEnumerable<Move> Of(ForecastPlan plan)
    {
        var rare = plan.Contracts.Where(c => ContractCycle.Rare(c.Cycle, c.Interval)).Select(c => c.Id).ToHashSet();
        return plan.Moves.Where(m => m.Source == ExpectedGenerator.ContractSource && m.Amount < 0 && !m.Late && rare.Contains(m.RefId));
    }
}

/// <summary>What was told before: when it was last still so.</summary>
public sealed record Told(string Key, DateTimeOffset SeenAt);

/// <summary>What to do after a look: what is new, and what is no longer so.</summary>
public sealed record NoticeTurn(IReadOnlyList<Notice> New, IReadOnlyList<string> Over);

/// <summary>
/// The rules of the notices (ARCHITECTURE 19.5), pure. What there is to tell comes from the hints (16.4), which are already worked out without what the person answered; some are added that are events and no hints: a large debit,
/// and a debit of instalments or of a contract paid less often than monthly that is near.
/// </summary>
public static class NoticeRules
{
    /// <summary>The row that says when the person was last looked at as a whole.</summary>
    public const string Run = "run";

    /// <summary>How many days back a booking of a bank is new.</summary>
    public const int DebitDays = 7;

    /// <summary>What was gone for this long and is so again is told again; a balance that goes up and down within a day is not.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromDays(3);

    /// <param name="rare">What contracts take less often than once a month (<see cref="RarePayments"/>).</param>
    /// <param name="until">The last day the money that is there must reach for (<see cref="ShortAccounts.End"/>).</param>
    public static List<Notice> Of(IEnumerable<Hint> hints, OwedMoney? owed, IEnumerable<BankDebit> debits, RateBook book, string currency, DateOnly today, DateOnly until, NoticeChoice choice, IEnumerable<Move>? rare = null)
    {
        var list = new List<Notice>();
        var near = today.AddDays(choice.NearDays);
        // twice, and never both at once: when the money it must reach for has come in, and again shortly before
        void Ahead(string kind, string key, DateOnly day, string link)
        {
            if (day <= near) list.Add(new(kind, kind, key, link));
            else if (choice.Early && day <= until) list.Add(new(kind, kind + "_early", key + ":early", link));
        }
        foreach (var h in hints)
        {
            if (h.Code is "hint.short" or "hint.contract.deadline")
            {
                if (!DateOnly.TryParseExact(h.Args.GetValueOrDefault("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
                if (h.Code == "hint.short") Ahead(NoticeChoice.Short, h.Key, day, h.Link);
                // the newest reminder that is due; each is an occurrence of its own, so it is said again until the contract is cancelled or the hint answered
                else if (choice.Reminded.Where(m => NoticeChoice.From(day, m) <= today).OrderBy(m => m).Select(m => (int?)m).FirstOrDefault() is { } left)
                    list.Add(new(NoticeChoice.Contract, "deadline" + left.ToString(CultureInfo.InvariantCulture), h.Key + ":" + left.ToString(CultureInfo.InvariantCulture), h.Link));
                continue;
            }
            var (kind, group) = h.Code switch
            {
                "hint.budget.near" => (NoticeChoice.Budget, "near"),
                "hint.budget.over" => (NoticeChoice.Budget, "over"),
                "hint.contract.missing" or "hint.contract.stopped" => (NoticeChoice.Contract, "missing"),
                "hint.contract.price" => (NoticeChoice.Price, "price"),
                _ when h.Code.StartsWith("hint.bank.", StringComparison.Ordinal) => (NoticeChoice.Bank, "bank"),
                _ => ("", ""),
            };
            if (kind.Length > 0) list.Add(new(kind, group, h.Key, h.Link));
        }
        foreach (var d in owed?.Debits ?? []) if (d.Day >= today) Ahead(NoticeChoice.Owed, $"owed:{d.RefId:N}:{d.Day:yyyy-MM-dd}", d.Day, "/owed");
        // the day of a purchase that is paid later is only the usual one, so once its day is near it is told once and not again
        foreach (var i in owed?.Items ?? []) if (i.Plan is null) Ahead(NoticeChoice.Owed, $"owed:{i.RefId:N}", i.Next, "/owed");
        foreach (var m in rare ?? []) if (m.Day >= today) Ahead(NoticeChoice.Rare, $"rare:{m.RefId:N}:{m.Day:yyyy-MM-dd}", m.Day, $"/contracts/{m.RefId}");
        foreach (var d in debits)
            if (d.Amount < 0 && choice.IsLarge(-d.Amount, d.Currency, book, currency, today)) list.Add(new(NoticeChoice.Debit, "debit", DebitKey(d.Id), $"/bookings/{d.Id}"));
        return list;
    }

    public static string DebitKey(Guid booking) => $"debit:{booking:N}";

    /// <summary>
    /// What is new since the last look. The first look at a person only remembers (what has been so for weeks is no news), but for an account that will not hold. A thing that is over is given back once, so its notification can be settled.
    /// </summary>
    public static NoticeTurn Turn(IReadOnlyList<Notice> now, IReadOnlyList<Told> told)
    {
        var before = told.ToDictionary(t => t.Key, t => t.SeenAt, StringComparer.Ordinal);
        var keys = now.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        if (!before.TryGetValue(Run, out var last)) return new([.. now.Where(n => n.Kind == NoticeChoice.Short)], []);
        return new([.. now.DistinctBy(n => n.Key).Where(n => !before.TryGetValue(n.Key, out var seen) || seen < last - Again)],
            [.. told.Where(t => t.Key != Run && t.SeenAt >= last && !keys.Contains(t.Key)).Select(t => t.Key)]);
    }
}
