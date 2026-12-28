using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Rates;

namespace Finance.Notices;

/// <summary>What stands behind a line of the calendar: money that goes out or comes in, the next salary, or the last day to cancel a contract.</summary>
public enum ComingKind { Debit, Income, Salary, Deadline }

/// <summary>
/// One thing to come and when it is told (ARCHITECTURE 19.5): <see cref="Told"/> are the days a notice comes, the earliest first (empty: none), <see cref="Amount"/> is signed and null for a deadline. <see cref="Large"/>: the bank's
/// debit itself is told on its day.
/// </summary>
public sealed record Coming(DateOnly Day, ComingKind Kind, string Name, decimal? Amount, string Currency, string? Link, IReadOnlyList<DateOnly> Told, bool Large = false);

/// <summary>What is known today of what is to come and of the notices for it, pure: the same days <see cref="NoticeRules"/> goes by. What comes as a surprise (a budget, a bank, a price) has no day and is not in it.</summary>
public static class NoticePlan
{
    /// <summary>How far it looks, and how many lines a page takes.</summary>
    public const int Days = HintRules.ForecastDays, Most = 60;

    public static List<Coming> Of(IEnumerable<ContractRow> contracts, IReadOnlyList<Move> moves, OwedMoney? owed, Guid? salary, DateOnly today, NoticeChoice choice, RateBook book, string currency)
    {
        var last = today.AddDays(Days);
        var list = new List<Coming>();
        // the days of the salary: what is due before the next one is told as soon as this one is there
        var pays = moves.Where(m => m.Source == ExpectedGenerator.ContractSource && m.RefId == salary && m.Day > today).Select(m => m.Day).Order().ToList();
        // the debits of instalments and of purchases paid later are told ahead, and with the salary when they are further away
        IReadOnlyList<DateOnly> Ahead(DateOnly day)
        {
            if (!choice.Wants(NoticeChoice.Owed)) return [];
            var near = day.AddDays(-choice.NearDays);
            var days = new List<DateOnly>();
            if (choice.Early && pays.LastOrDefault(p => p <= day) is var pay && pay > today && pay < near) days.Add(pay);
            if (near > today) days.Add(near);
            return days;
        }
        bool Large(decimal amount, string of, DateOnly day) => amount < 0 && choice.Wants(NoticeChoice.Debit) && choice.IsLarge(-amount, of, book, currency, today);

        var debits = (owed?.Debits ?? []).Where(d => d.Day > today && d.Day <= last).ToList();
        list.AddRange(debits.Select(d => new Coming(d.Day, ComingKind.Debit, d.Label, -Math.Abs(d.Amount), d.Currency, "/owed", Ahead(d.Day), Large(-Math.Abs(d.Amount), d.Currency, d.Day))));
        list.AddRange((owed?.Items ?? []).Where(i => i.Plan is null && i.Next > today && i.Next <= last)
            .Select(i => new Coming(i.Next, ComingKind.Debit, i.Name, -Math.Abs(i.Amount), i.Currency, "/owed", Ahead(i.Next), Large(-Math.Abs(i.Amount), i.Currency, i.Next))));
        foreach (var m in moves.Where(m => m.Day > today && m.Day <= last && m.Source is ExpectedGenerator.ContractSource or ExpectedGenerator.PlannedSource or ExpectedGenerator.PendingSource))
        {
            var pay = m.Source == ExpectedGenerator.ContractSource && m.RefId == salary && m.Amount > 0;
            var link = m.Source switch { ExpectedGenerator.ContractSource => "/contracts/", ExpectedGenerator.PlannedSource => "/planned/", _ => "/bookings/" } + m.RefId.ToString("D");
            list.Add(new(m.Day, pay ? ComingKind.Salary : m.Amount > 0 ? ComingKind.Income : ComingKind.Debit, m.Label, m.Amount, m.Currency, link,
                pay && choice.Early && (choice.Wants(NoticeChoice.Short) || choice.Wants(NoticeChoice.Owed)) ? [m.Day] : [], Large(m.Amount, m.Currency, m.Day)));
        }
        // a deadline stands here as soon as one of its reminders falls into the days that are looked at
        foreach (var c in contracts.Where(c => !c.Ended && c.CancelState is "none" or "planned"))
        {
            if (c.CancelBy is not { } by || by <= today) continue;
            IReadOnlyList<DateOnly> days = choice.Wants(NoticeChoice.Contract) ? [.. choice.Reminded.Select(m => NoticeChoice.From(by, m)).Where(d => d > today).Order()] : [];
            if (by <= last || days.Any(d => d <= last)) list.Add(new(by, ComingKind.Deadline, c.Name, null, "", $"/contracts/{c.Id}", days));
        }
        return [.. list.OrderBy(n => n.Day).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Take(Most)];
    }
}
