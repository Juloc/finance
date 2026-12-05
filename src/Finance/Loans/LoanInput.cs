using Base.Core;

namespace Finance.Loans;

public sealed record LoanRequest(string? Name, string? Kind, string? Currency, Guid? AccountId, Guid? ContractId, bool? InNetWorth, decimal? InterestRate, decimal? Payment, string? Cycle, int? Interval,
    DateOnly? FirstPaymentOn, DateOnly? EndsOn, decimal? Fees, bool? IsActive, string? Note, decimal? Amount, DateOnly? AsOf);
public sealed record LoanFigureRequest(decimal? Amount, DateOnly? AsOf, string? Note);
public sealed record ScheduleYear(int Year, string Interest, string Principal);
public sealed record ScheduleRowDto(int Number, DateOnly Day, string Payment, string Interest, string Principal, string Remaining);
public sealed record ScheduleAnswer(IReadOnlyList<ScheduleRowDto> Rows, DateOnly? PayoffOn, string TotalInterest, IReadOnlyList<ScheduleYear> Years)
{
    public static ScheduleAnswer Of(Schedule s) => new([.. s.Rows.Select(r => new ScheduleRowDto(r.Number, r.Day, MoneyJson.Text(r.Payment), MoneyJson.Text(r.Interest), MoneyJson.Text(r.Principal), MoneyJson.Text(r.Remaining)))], s.PayoffOn, MoneyJson.Text(s.TotalInterest),
        [.. s.Rows.GroupBy(r => r.Day.Year).Select(g => new ScheduleYear(g.Key, MoneyJson.Text(g.Sum(r => r.Interest)), MoneyJson.Text(g.Sum(r => r.Principal))))]);
}

/// <summary>What a person may send about loans, and the check of it (ARCHITECTURE 15.5): every wrong field is named (FORM-02). The remaining debt is a figure on a day that is not in the future.</summary>
public static class LoanInput
{
    /// <summary>The loan and, when an amount or a day came with it (or the loan has no account of its own to take its debt from), its first figure.</summary>
    public static (LoanFields? Fields, LoanFigure? First) Create(LoanRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var fields = Fields(v, b);
        LoanFigure? first = null;
        if (b.Amount is not null || b.AsOf is not null || fields?.AccountId is null)
        {
            var money = MoneyJson.Read(v, b.Amount, b.Currency);
            if (b.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
            if (b.AsOf is not { } day) v.Fail("asOf", Validator.Required);
            else if (day > today) v.Fail("asOf", "balance.future");
            if (v.Ok) first = new(b.AsOf!.Value, money!.Amount);
        }
        error = v.Error;
        return v.Ok ? (fields, first) : (null, null);
    }

    public static LoanFields? Update(LoanRequest b, out Error? error)
    {
        var v = new Validator();
        var fields = Fields(v, b);
        error = v.Error;
        return v.Ok ? fields : null;
    }

    /// <summary>A new remaining debt (after a special repayment, a rate change): it re-bases the plan.</summary>
    public static (LoanFigure? Figure, string Note) Figure(LoanFigureRequest b, string currency, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var money = MoneyJson.Read(v, b.Amount, currency);
        if (b.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
        if (b.AsOf is not { } asOf) v.Fail("asOf", Validator.Required);
        else if (asOf > today) v.Fail("asOf", "balance.future");
        var note = v.OptionalText("note", b.Note, 500, multiline: true);
        error = v.Error;
        return v.Ok ? (new LoanFigure(b.AsOf!.Value, money!.Amount), note) : (null, "");
    }

    private static LoanFields? Fields(Validator v, LoanRequest b)
    {
        var name = v.Text("name", b.Name, 100);
        var kind = v.OneOf("kind", b.Kind ?? "installment", LoanStore.Kinds);
        var currency = MoneyJson.Currency(v, b.Currency);
        var planParts = new[] { b.InterestRate is not null, b.Payment is not null, b.Cycle is not null, b.FirstPaymentOn is not null };
        if (planParts.Any(x => x) && !planParts.All(x => x)) v.Fail("payment", "loan.plan_incomplete");
        if (b.InterestRate is < 0 or > 100) v.Fail("interestRate", Validator.OutOfRange);
        decimal? payment = null;
        if (b.Payment is not null)
        {
            payment = MoneyJson.Read(v, b.Payment, b.Currency)?.Amount;
            if (b.Payment <= 0) v.Fail("payment", Validator.OutOfRange);
        }
        var cycle = b.Cycle is null ? null : v.OneOf("cycle", b.Cycle, LoanStore.Cycles);
        var interval = v.Int("interval", b.Interval ?? 1, 1, 52);
        var fees = MoneyJson.Read(v, b.Fees ?? 0m, b.Currency)?.Amount ?? 0m;
        if (b.Fees is < 0) v.Fail("fees", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 2000, multiline: true);
        return v.Ok ? new LoanFields(name, kind, currency, b.AccountId, b.ContractId, b.InNetWorth ?? true, b.InterestRate, payment, cycle, interval, b.FirstPaymentOn, b.EndsOn, fees, b.IsActive ?? true, note) : null;
    }
}
