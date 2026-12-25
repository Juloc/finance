using Base.Core;

namespace Finance.Loans;

public sealed record LoanRequest(string? Name, string? Kind, string? Currency, Guid? AccountId, Guid? ContractId, bool? InNetWorth, decimal? InterestRate, decimal? Payment, string? Cycle, int? Interval,
    DateOnly? FirstPaymentOn, DateOnly? EndsOn, decimal? Fees, bool? IsActive, string? Note, decimal? Amount, DateOnly? AsOf,
    decimal? OriginalAmount = null, DateOnly? StartOn = null);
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
        var fields = Fields(v, b, today);
        LoanFigure? first = null;
        // the debt is stated in one of two ways: what is owed on a day, or the original amount and the day the loan started (the plan then rolls from the start)
        var byDebt = b.Amount is not null || b.AsOf is not null;
        var byStart = b.OriginalAmount is not null || b.StartOn is not null;
        if (!byDebt && !byStart && fields?.AccountId is null) v.Fail("amount", "loan.figure_required");
        else if (byDebt || (!byStart && fields?.AccountId is null))
        {
            var money = MoneyJson.Read(v, b.Amount, b.Currency);
            if (b.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
            if (b.AsOf is not { } day) v.Fail("asOf", Validator.Required);
            else if (day > today) v.Fail("asOf", "balance.future");
            if (v.Ok) first = new(b.AsOf!.Value, money!.Amount);
        }
        else if (byStart)
        {
            var money = MoneyJson.Read(v, b.OriginalAmount, b.Currency);
            if (b.OriginalAmount is <= 0) v.Fail("originalAmount", Validator.OutOfRange);
            if (b.StartOn is not { } start) v.Fail("startOn", Validator.Required);
            else if (start > today) v.Fail("startOn", "balance.future");
            if (v.Ok) first = new(b.StartOn!.Value, money!.Amount);
        }
        error = v.Error;
        return v.Ok ? (fields, first) : (null, null);
    }

    public static LoanFields? Update(LoanRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var fields = Fields(v, b, today);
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

    private static LoanFields? Fields(Validator v, LoanRequest b, DateOnly today)
    {
        var name = v.Text("name", b.Name, 100);
        var kind = v.OneOf("kind", b.Kind ?? "installment", LoanStore.Kinds);
        var currency = MoneyJson.Currency(v, b.Currency);
        // a 0 % financing has no rate to enter: it is 0; an overdraft has a rate and no plan; every other plan needs all four parts
        var rate = kind == "zero" ? 0m : b.InterestRate;
        var planParts = new[] { b.Payment is not null, b.Cycle is not null, b.FirstPaymentOn is not null };
        if (planParts.Any(x => x) && !planParts.All(x => x)) v.Fail("payment", "loan.plan_incomplete");
        if (b.Payment is not null && rate is null) v.Fail("interestRate", "loan.plan_incomplete");
        if (rate is not null && b.Payment is null && kind is not ("overdraft" or "zero")) v.Fail("payment", "loan.plan_incomplete");
        if (rate is < 0 or > 100) v.Fail("interestRate", Validator.OutOfRange);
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
        var original = b.OriginalAmount is null ? null : MoneyJson.Read(v, b.OriginalAmount, b.Currency)?.Amount;
        if (b.OriginalAmount is <= 0) v.Fail("originalAmount", Validator.OutOfRange);
        if (b.StartOn > today) v.Fail("startOn", "balance.future");
        return v.Ok ? new LoanFields(name, kind, currency, b.AccountId, b.ContractId, b.InNetWorth ?? true, rate, payment, cycle, interval, b.FirstPaymentOn, b.EndsOn, fees, b.IsActive ?? true, note, b.StartOn, original) : null;
    }
}
