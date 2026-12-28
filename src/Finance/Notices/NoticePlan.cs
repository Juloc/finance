using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Rates;

namespace Finance.Notices;

/// <summary>Why a line stands in the calendar: a contract, the salary, the last day to cancel, an instalment, a purchase paid later, a planned payment, or a booking the bank has announced.</summary>
public enum ComingWhy { Contract, Salary, Deadline, Instalment, Later, Planned, Pending }

/// <summary>
/// One thing to come and when it is told (ARCHITECTURE 19.5): <see cref="Told"/> are the days a notice comes, the earliest first (empty: none), <see cref="Amount"/> is signed and null for a deadline. <see cref="Large"/>: the bank's
/// debit itself is told on its day. <see cref="Notice"/>: the kind of warning (<see cref="NoticeChoice.Kinds"/>) it belongs to, null when it belongs to none (the salary is the day the others are told); <see cref="Cycle"/> and <see cref="Interval"/> are the contract's.
/// </summary>
public sealed record Coming(DateOnly Day, ComingWhy Why, string Name, decimal? Amount, string Currency, string? Link, IReadOnlyList<DateOnly> Told, bool Large = false, string? Notice = null, string? Cycle = null, int Interval = 1);

/// <summary>What is known today of what is to come and of the notices for it, pure: the same days <see cref="NoticeRules"/> goes by. What comes as a surprise (a budget, a bank, a price) has no day and is not in it.</summary>
public static class NoticePlan
{
    /// <summary>How far it looks, and how many lines a page takes.</summary>
    public const int Days = HintRules.ForecastDays, Most = 60;

    public static List<Coming> Of(IReadOnlyList<ContractRow> contracts, IReadOnlyList<Move> moves, OwedMoney? owed, Guid? salary, DateOnly today, NoticeChoice choice, RateBook book, string currency)
    {
        var last = today.AddDays(Days);
        var list = new List<Coming>();
        // the days of the salary: what is due before the next one is told as soon as this one is there
        var pays = moves.Where(m => m.Source == ExpectedGenerator.ContractSource && m.RefId == salary && m.Day > today).Select(m => m.Day).Order().ToList();
        // the debits of instalments, of purchases paid later and of contracts paid less often than monthly are told ahead, and with the salary when they are further away
        IReadOnlyList<DateOnly> Ahead(string kind, DateOnly day)
        {
            if (!choice.Wants(kind)) return [];
            var near = day.AddDays(-choice.NearDays);
            var days = new List<DateOnly>();
            if (choice.Early && pays.LastOrDefault(p => p <= day) is var pay && pay > today && pay < near) days.Add(pay);
            if (near > today) days.Add(near);
            return days;
        }
        string? When(string kind, bool told = true) => told && choice.Wants(kind) ? kind : null;
        bool Large(decimal amount, string of, DateOnly day) => amount < 0 && choice.Wants(NoticeChoice.Debit) && choice.IsLarge(-amount, of, book, currency, today);

        var debits = (owed?.Debits ?? []).Where(d => d.Day > today && d.Day <= last).ToList();
        list.AddRange(debits.Select(d => new Coming(d.Day, ComingWhy.Instalment, d.Label, -Math.Abs(d.Amount), d.Currency, "/owed", Ahead(NoticeChoice.Owed, d.Day), Large(-Math.Abs(d.Amount), d.Currency, d.Day), When(NoticeChoice.Owed))));
        list.AddRange((owed?.Items ?? []).Where(i => i.Plan is null && i.Next > today && i.Next <= last)
            .Select(i => new Coming(i.Next, ComingWhy.Later, i.Name, -Math.Abs(i.Amount), i.Currency, "/owed", Ahead(NoticeChoice.Owed, i.Next), Large(-Math.Abs(i.Amount), i.Currency, i.Next), When(NoticeChoice.Owed))));
        var byId = contracts.ToDictionary(c => c.Id);
        foreach (var m in moves.Where(m => m.Day > today && m.Day <= last && m.Source is ExpectedGenerator.ContractSource or ExpectedGenerator.PlannedSource or ExpectedGenerator.PendingSource))
        {
            var pay = m.Source == ExpectedGenerator.ContractSource && m.RefId == salary && m.Amount > 0;
            var link = m.Source switch { ExpectedGenerator.ContractSource => "/contracts/", ExpectedGenerator.PlannedSource => "/planned/", _ => "/bookings/" } + m.RefId.ToString("D");
            var contract = m.Source == ExpectedGenerator.ContractSource ? byId.GetValueOrDefault(m.RefId) : null;
            var rare = m.Amount < 0 && contract is not null && ContractCycle.Rare(contract.Cycle, contract.Interval) && choice.Wants(NoticeChoice.Rare);
            var large = Large(m.Amount, m.Currency, m.Day);
            var why = pay ? ComingWhy.Salary : m.Source switch { ExpectedGenerator.ContractSource => ComingWhy.Contract, ExpectedGenerator.PlannedSource => ComingWhy.Planned, _ => ComingWhy.Pending };
            // the day the salary comes one is told of what it must reach for
            IReadOnlyList<DateOnly> told = rare ? Ahead(NoticeChoice.Rare, m.Day) : pay && choice.Early && (choice.Wants(NoticeChoice.Short) || choice.Wants(NoticeChoice.Owed) || choice.Wants(NoticeChoice.Rare)) ? [m.Day] : [];
            list.Add(new(m.Day, why, m.Label, m.Amount, m.Currency, link, told, large, rare ? NoticeChoice.Rare : When(NoticeChoice.Debit, large), contract?.Cycle, contract?.Interval ?? 1));
        }
        // a deadline stands here as soon as one of its reminders falls into the days that are looked at
        foreach (var c in contracts.Where(c => !c.Ended && c.CancelState is "none" or "planned"))
        {
            if (c.CancelBy is not { } by || by <= today) continue;
            IReadOnlyList<DateOnly> days = choice.Wants(NoticeChoice.Contract) ? [.. choice.Reminded.Select(m => NoticeChoice.From(by, m)).Where(d => d > today).Order()] : [];
            if (by <= last || days.Any(d => d <= last)) list.Add(new(by, ComingWhy.Deadline, c.Name, null, "", $"/contracts/{c.Id}", days, Notice: When(NoticeChoice.Contract)));
        }
        return [.. list.OrderBy(n => n.Day).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Take(Most)];
    }
}
