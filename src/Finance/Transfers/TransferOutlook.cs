using System.Globalization;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;

namespace Finance.Transfers;

/// <summary>A transfer that was booked between two of the person's own accounts: both legs, known by the outgoing one.</summary>
public sealed record TransferDone(Guid Booking, Guid From, Guid To, DateOnly Day, decimal Amount, string Currency);

/// <summary>Money that leaves an account and that the bank still reports as pending. Where it goes is not said yet.</summary>
public sealed record TransferPending(Guid Booking, Guid From, DateOnly Day, decimal Amount, string Currency);

/// <summary>A booked income of an account, with the contract it belongs to and whether its category is salary.</summary>
public sealed record SalaryBooked(Guid Account, DateOnly Day, decimal Amount, Guid? Contract, bool Salary);

/// <summary>An active contract of money coming in.</summary>
public sealed record SalarySource(Guid Contract, Guid? Account, bool Salary, decimal PerMonth);

/// <summary>What the planned transfers are worked out from. <see cref="Answers"/>: what the person answered, by the key of a run or of a refused pair.</summary>
public sealed record TransferData(IReadOnlyList<TransferPlan> Plans, IReadOnlyList<TransferDone> Done, IReadOnlyList<SalaryBooked> Booked, IReadOnlyList<SalarySource> Sources, IReadOnlyDictionary<string, string> Answers, IReadOnlyList<TransferPending>? Pending = null,
    IReadOnlyList<TransferPaid>? Paid = null, IReadOnlyDictionary<Guid, Guid>? Moving = null)
{
    public static readonly TransferData None = new([], [], [], [], new Dictionary<string, string>());
}

/// <summary>
/// One target in one run. <see cref="State"/>: <c>open</c>, <c>met</c> (a booked transfer is it: <see cref="Booking"/>, <see cref="Actual"/>), <c>pending</c> (the bank has it as pending, on <see cref="MetOn"/>: closed for as long as that row is there), <c>done</c> (the person says so) or <c>skipped</c> ("this time not").
/// <see cref="Amount"/> is null when it cannot be known, and <see cref="Reason"/> says why.
/// </summary>
public sealed record TransferRunPart(int Sort, Guid To, string Kind, decimal? Amount, string? Reason, string State, Guid? Booking = null, decimal? Actual = null, DateOnly? MetOn = null)
{
    public const string Open = "open", Met = "met", Pending = "pending", Done = "done", Skipped = "skipped";
}

public sealed record TransferRun(TransferPlan Plan, DateOnly Day, decimal? Salary, IReadOnlyList<TransferRunPart> Parts)
{
    /// <summary>What the parts are worked out from: the salary, else the balance expected that day; null when it is not known.</summary>
    public decimal? Whole { get; init; } = Salary;

    /// <summary>The payments this run leaves the money on the account for; null: the plan keeps none.</summary>
    public IReadOnlyList<KeptPayment>? Kept { get; init; }
    public decimal? Contracts => Kept?.Sum(k => k.Amount);
}

/// <summary>
/// The runs of a person's planned transfers around today, with what settled them (ARCHITECTURE 14.17). Pure: the plans, the booked transfers, the salaries, the expected rows and the balances come in. A booked transfer settles one part of one
/// run; a plan moves money only between the person's own accounts, so over all of them it adds up to nothing.
/// </summary>
public sealed class TransferOutlook
{
    public const string Source = "transfer", KeyPrefix = "transfer:", RefusedPrefix = "transfer_no:";

    /// <summary>A booked transfer can lie this many days before and after the day of its run.</summary>
    public const int Before = 3, After = 7;
    /// <summary>After how many days a run without its transfer is asked about, how long it still counts, and how far back runs are looked at.</summary>
    public const int MissingAfter = 3, CountsFor = 14, LookBack = 45;
    /// <summary>How far back the booked rows are read: the runs looked at and the days around them.</summary>
    public const int ReadBack = LookBack + 35;
    /// <summary>A booked salary this near to an expected one is that one.</summary>
    private const int SameSalary = 5;

    public static readonly TransferOutlook Empty = new(TransferData.None, [], static (_, _) => null, []);

    private TransferOutlook(TransferData data, IReadOnlyList<ExpectedItem> expected, Func<Guid, DateOnly, decimal?> balance, IReadOnlyList<TransferRun> runs)
    {
        Data = data; Expected = expected; Balance = balance; Runs = runs;
    }

    public TransferData Data { get; }
    public IReadOnlyList<ExpectedItem> Expected { get; }
    /// <summary>What an account is expected to hold at the end of a day, without the planned transfers; null when it is not known.</summary>
    public Func<Guid, DateOnly, decimal?> Balance { get; }
    /// <summary>The runs by their day.</summary>
    public IReadOnlyList<TransferRun> Runs { get; }

    /// <summary>The run of a plan that is to come: what its card shows as the next one, and what the preview of its window is.</summary>
    public TransferRun? Next(Guid plan, DateOnly today) => Runs.FirstOrDefault(r => r.Plan.Id == plan && r.Day >= today && (r.Parts.Count == 0 || r.Parts.Any(p => p.State == TransferRunPart.Open)));

    public static string Key(Guid plan, DateOnly day, Guid to) => $"{KeyPrefix}{plan:N}:{day:yyyy-MM-dd}:{to:N}";
    public static string RefusedKey(Guid plan, DateOnly day, Guid booking) => $"{RefusedPrefix}{plan:N}:{day:yyyy-MM-dd}:{booking:N}";

    /// <summary>The plan, day and third id of a key of a run or of a refused pair; false for any other text.</summary>
    public static bool TryKey(string key, out Guid plan, out DateOnly day, out Guid last)
    {
        (plan, day, last) = (default, default, default);
        var parts = key.Split(':');
        return parts.Length == 4 && parts[0] + ":" is KeyPrefix or RefusedPrefix && Guid.TryParseExact(parts[1], "N", out plan) && DateOnly.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
            && Guid.TryParseExact(parts[3], "N", out last);
    }

    /// <summary>
    /// The salaries a plan follows: those of the contract it names, else every salary on its account (a contract or a booking of the salary category; with none, the largest income contract of the account). Booked ones are the real days;
    /// expected ones are added when no booked one stands for them. A salary that is late is not counted on.
    /// </summary>
    public static List<SalaryDay> Salaries(TransferPlan p, TransferData data, IReadOnlyList<ExpectedItem> expected, DateOnly today)
    {
        HashSet<Guid> contracts;
        if (p.IncomeContractId is { } named) contracts = [named];
        else
        {
            var here = data.Sources.Where(s => s.Account == p.From).ToList();
            contracts = [.. here.Where(s => s.Salary).Select(s => s.Contract)];
            if (contracts.Count == 0 && here.Count > 0) contracts = [here.MaxBy(s => s.PerMonth)!.Contract];
        }
        var booked = data.Booked.Where(b => b.Account == p.From && (b.Contract is { } c && contracts.Contains(c) || p.IncomeContractId is null && b.Salary)).Select(b => new SalaryDay(b.Day, b.Amount)).ToList();
        var coming = expected.Where(e => e.Source == ExpectedGenerator.ContractSource && e.Amount > 0 && !e.Late && e.Day >= today && e.AccountId == p.From && contracts.Contains(e.RefId) && e.Currency == p.Currency
            && !booked.Any(b => Math.Abs(b.Day.DayNumber - e.Day.DayNumber) <= SameSalary)).Select(e => new SalaryDay(e.Day, e.Amount)).ToList();
        return [.. booked, .. coming];
    }

    public static TransferOutlook Of(TransferData data, IReadOnlyList<ExpectedItem> expected, Func<Guid, DateOnly, decimal?> balance, DateOnly today, DateOnly to)
    {
        if (data.Plans.Count == 0) return new(data, expected, balance, []);
        var runs = new List<TransferRun>();
        foreach (var p in data.Plans)
        {
            var since = today.AddDays(-LookBack);
            if (p.CreatedOn > since) since = p.CreatedOn;
            var salaries = p.Kind == TransferPlan.AfterIncome || p.KeepContracts ? Salaries(p, data, expected, today) : [];
            foreach (var d in TransferPlanMath.Days(p, salaries, since, to))
            {
                // after a salary the amounts are known now; the others are worked out from the balance below
                var salary = p.Kind == TransferPlan.AfterIncome;
                var kept = p.KeepContracts ? Kept(p, data, expected, salaries, salary ? d.Day.AddDays(-p.DelayDays) : d.Day, today) : null;
                var amounts = TransferPlanMath.Amounts(p.Parts, p.Keep, salary ? d.Salary : null, salary, kept?.Sum(k => k.Amount));
                runs.Add(new(p, d.Day, d.Salary, [.. p.Parts.Select((x, i) => new TransferRunPart(x.Sort, x.To, x.Kind, amounts[i], null, TransferRunPart.Open))]) { Kept = kept });
            }
        }
        runs = [.. runs.OrderBy(r => r.Day).ThenBy(r => r.Plan.CreatedOn).ThenBy(r => r.Plan.Id)];
        Settle(runs, data);
        Price(runs, balance, today);
        return new(data, expected, balance, runs);
    }

    /// <summary>
    /// The period of the run of <paramref name="day"/>. After a salary (<paramref name="day"/> is the salary's): from that day to the day before the next one. Else the balance of that day (or of today, for a run that is past) holds what was
    /// paid, and the period begins the day after.
    /// </summary>
    private static (DateOnly From, DateOnly Until) Period(TransferPlan p, IReadOnlyList<SalaryDay> salaries, DateOnly day, DateOnly today)
    {
        var salary = p.Kind == TransferPlan.AfterIncome;
        if (!salary && day < today) day = today;
        return (salary ? day : day.AddDays(1), TransferPlanMath.PeriodEnd(day, salaries));
    }

    /// <summary>What a plan keeps for the contracts in the run of <paramref name="day"/>: after a salary paid or not, else what still comes.</summary>
    public static List<KeptPayment> Kept(TransferPlan p, TransferData data, IReadOnlyList<ExpectedItem> expected, IReadOnlyList<SalaryDay> salaries, DateOnly day, DateOnly today)
    {
        var (from, until) = Period(p, salaries, day, today);
        return TransferPlanMath.Kept(p.From, p.Currency, from, until, today, p.Kind == TransferPlan.AfterIncome, expected, data.Paid ?? [],
            (contract, amount) => data.Moving is { } moving && moving.TryGetValue(contract, out var target) && TransferPlanMath.Sends(p, data.Plans, target, amount));
    }

    /// <summary>What goes off in the same period and is not kept for.</summary>
    public static NotKept Beside(TransferPlan p, IReadOnlyList<ExpectedItem> expected, IReadOnlyList<SalaryDay> salaries, DateOnly day, DateOnly today)
    {
        var (from, until) = Period(p, salaries, day, today);
        return TransferPlanMath.Beside(p.From, p.Currency, from, until, expected);
    }

    /// <summary>
    /// Gives each booked transfer to one part: the nearest pairs of a run and a transfer first (of two equally near the earlier run, fixed amounts before the others), so the transfer of this week settles this week's run and not the one before.
    /// What no transfer settles, the person's answers close.
    /// </summary>
    private static void Settle(List<TransferRun> runs, TransferData data)
    {
        var pairs = from i in Enumerable.Range(0, runs.Count)
                    let run = runs[i]
                    from j in Enumerable.Range(0, run.Parts.Count)
                    let part = run.Parts[j]
                    where part.Amount != 0 && !data.Answers.ContainsKey(Key(run.Plan.Id, run.Day, part.To))
                    from t in data.Done
                    where t.From == run.Plan.From && t.To == part.To && t.Currency == run.Plan.Currency && t.Day >= run.Day.AddDays(-Before) && t.Day <= run.Day.AddDays(After)
                        && Plausible(run.Plan, part, t.Amount) && !data.Answers.ContainsKey(RefusedKey(run.Plan.Id, run.Day, t.Booking))
                    orderby Math.Abs(t.Day.DayNumber - run.Day.DayNumber), run.Day, part.Kind == TransferPart.Fixed ? 0 : 1, Math.Abs(t.Amount - (part.Amount ?? t.Amount)), i, j, t.Booking
                    select (Run: i, Part: j, Transfer: t);
        var taken = new HashSet<Guid>();
        var met = new Dictionary<(int Run, int Part), TransferDone>();
        foreach (var x in pairs.ToList())
            if (!met.ContainsKey((x.Run, x.Part)) && taken.Add(x.Transfer.Booking)) met[(x.Run, x.Part)] = x.Transfer;
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            runs[i] = run with
            {
                Parts = [.. run.Parts.Select((p, j) => met.TryGetValue((i, j), out var t) ? p with { State = TransferRunPart.Met, Booking = t.Booking, Actual = t.Amount, MetOn = t.Day }
                    : data.Answers.TryGetValue(Key(run.Plan.Id, run.Day, p.To), out var answer) ? p with { State = answer == Hints.HintStore.Done ? TransferRunPart.Done : TransferRunPart.Skipped }
                    : p)],
            };
        }
        SettlePending(runs, data);
    }

    /// <summary>
    /// A pending row of the bank out of the account, with the amount of a fixed part to the cent and inside the window, is that part for the time being, so the money does not count twice. The nearest pairs first, one row one part.
    /// It is read anew each time: a row that ends without a booking leaves the part open.
    /// </summary>
    private static void SettlePending(List<TransferRun> runs, TransferData data)
    {
        if (data.Pending is not { Count: > 0 } pending) return;
        var pairs = from i in Enumerable.Range(0, runs.Count)
                    let run = runs[i]
                    from j in Enumerable.Range(0, run.Parts.Count)
                    let part = run.Parts[j]
                    where part.State == TransferRunPart.Open && part.Kind == TransferPart.Fixed
                    from t in pending
                    where t.From == run.Plan.From && t.Currency == run.Plan.Currency && t.Amount == part.Amount && t.Day >= run.Day.AddDays(-Before) && t.Day <= run.Day.AddDays(After)
                        && !data.Answers.ContainsKey(RefusedKey(run.Plan.Id, run.Day, t.Booking))
                    orderby Math.Abs(t.Day.DayNumber - run.Day.DayNumber), run.Day, i, j, t.Booking
                    select (Run: i, Part: j, Row: t);
        var (taken, settled) = (new HashSet<Guid>(), new HashSet<(int, int)>());
        foreach (var x in pairs.ToList())
        {
            if (settled.Contains((x.Run, x.Part)) || !taken.Add(x.Row.Booking)) continue;
            settled.Add((x.Run, x.Part));
            var run = runs[x.Run];
            runs[x.Run] = run with { Parts = [.. run.Parts.Select((p, j) => j == x.Part ? p with { State = TransferRunPart.Pending, MetOn = x.Row.Day } : p)] };
        }
    }

    /// <summary>A fixed amount to the cent; after a salary a percentage or the rest between half and double of what is worked out; else any amount.</summary>
    private static bool Plausible(TransferPlan plan, TransferRunPart part, decimal amount) =>
        part.Kind == TransferPart.Fixed ? amount == part.Amount : plan.Kind != TransferPlan.AfterIncome || part.Amount is not { } expected || amount >= expected / 2 && amount <= expected * 2;

    /// <summary>The amounts that come from a balance (not after a salary), run by run, so that each run sees what the ones before it move.</summary>
    private static void Price(List<TransferRun> runs, Func<Guid, DateOnly, decimal?> balance, DateOnly today)
    {
        var moved = new List<(Guid Account, DateOnly Day, decimal Amount)>();
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var day = run.Day < today ? today : run.Day;
            var counted = run.Day >= today.AddDays(-CountsFor);
            if (run.Plan.Kind != TransferPlan.AfterIncome && counted)
            {
                decimal? whole = balance(run.Plan.From, day) is { } b ? b + moved.Where(m => m.Account == run.Plan.From && m.Day <= day).Sum(m => m.Amount) : null;
                runs[i] = run = run with { Whole = whole };
                if (run.Plan.Parts.Any(p => p.Kind != TransferPart.Fixed))
                {
                    var amounts = TransferPlanMath.Amounts(run.Plan.Parts, run.Plan.Keep, whole, false, run.Contracts);
                    runs[i] = run = run with { Parts = [.. run.Parts.Select((p, j) => p with { Amount = amounts[j], Reason = amounts[j] is null ? TransferPlanMath.NoBalance : null })] };
                }
            }
            foreach (var p in run.Parts)
                if (counted && p.State == TransferRunPart.Open && p.Amount is > 0 and var a) { moved.Add((run.Plan.From, day, -a)); moved.Add((p.To, day, a)); }
        }
    }

    /// <summary>The moves of the open parts for the accounts looked at, up to <paramref name="to"/>: out of one account, into the other. With both looked at they are marked as staying inside.</summary>
    public IEnumerable<Move> Moves(ISet<Guid> chosen, DateOnly today, DateOnly to)
    {
        foreach (var run in Runs)
        {
            var day = run.Day < today ? today : run.Day;
            if (run.Day < today.AddDays(-CountsFor) || day > to) continue;
            foreach (var p in run.Parts.Where(p => p.State == TransferRunPart.Open && p.Amount > 0))
            {
                var (from, into) = (chosen.Contains(run.Plan.From), chosen.Contains(p.To));
                Move At(Guid account, decimal amount) => new(Source, run.Plan.Id, day, run.Plan.Name, amount, run.Plan.Currency, run.Day < today, true, true, null, account) { Internal = from && into };
                if (from) yield return At(run.Plan.From, -p.Amount!.Value);
                if (into) yield return At(p.To, p.Amount!.Value);
            }
        }
    }

    /// <summary>The parts whose transfer should be there and is not: what the hints ask about, whatever the person answered.</summary>
    public IEnumerable<(TransferRun Run, TransferRunPart Part)> Missing(DateOnly today) =>
        from r in Runs
        where r.Day <= today.AddDays(-MissingAfter)
        from p in r.Parts
        where p.State is not (TransferRunPart.Met or TransferRunPart.Pending) && p.Amount != 0
        select (r, p);

    /// <summary>The pairs of accounts a running plan covers: nothing else is guessed for them.</summary>
    public HashSet<(Guid From, Guid To)> Covered() => [.. Data.Plans.Where(p => p.Active).SelectMany(p => p.Parts.Select(x => (p.From, x.To)))];
}
