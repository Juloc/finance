using Finance.Contracts;
using Finance.Owed;

namespace Finance.Notices;

/// <summary>One thing that will be told on a day to come: the salary's day (<see cref="Name"/> empty), a contract with the last day to cancel it and which reminder it is, or a debit with its day.</summary>
public sealed record NoticeComing(DateOnly Day, string Kind, string Name, DateOnly? About, int? Reminder, string Link);

/// <summary>What is known today of the notices to come (ARCHITECTURE 19.5), pure: the same days <see cref="NoticeRules"/> goes by. What comes as a surprise (a large debit, a budget, a bank) has no day and is not in it.</summary>
public static class NoticePlan
{
    public const int Most = 8;

    public static List<NoticeComing> Of(IEnumerable<ContractRow> contracts, OwedMoney? owed, DateOnly? salary, DateOnly today, NoticeChoice choice)
    {
        var list = new List<NoticeComing>();
        if (salary is { } pay && choice.Early && (choice.Wants(NoticeChoice.Short) || choice.Wants(NoticeChoice.Owed)))
            list.Add(new(pay, choice.Wants(NoticeChoice.Short) ? NoticeChoice.Short : NoticeChoice.Owed, "", null, null, "/free"));
        if (choice.Wants(NoticeChoice.Contract))
            foreach (var c in contracts.Where(c => !c.Ended && c.CancelState is "none" or "planned"))
                if (c.CancelBy is { } by)
                    list.AddRange(choice.Reminded.Select(m => new NoticeComing(NoticeChoice.From(by, m), NoticeChoice.Contract, c.Name, by, m, $"/contracts/{c.Id}")));
        if (choice.Wants(NoticeChoice.Owed))
        {
            list.AddRange((owed?.Debits ?? []).Select(d => new NoticeComing(d.Day.AddDays(-choice.NearDays), NoticeChoice.Owed, d.Label, d.Day, null, "/owed")));
            list.AddRange((owed?.Items ?? []).Where(i => i.Plan is null).Select(i => new NoticeComing(i.Next.AddDays(-choice.NearDays), NoticeChoice.Owed, i.Name, i.Next, null, "/owed")));
        }
        return [.. list.Where(n => n.Day > today).OrderBy(n => n.Day).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Take(Most)];
    }
}
