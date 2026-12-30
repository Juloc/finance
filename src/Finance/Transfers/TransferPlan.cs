using Base.Core;

namespace Finance.Transfers;

/// <summary>One target of a planned transfer: a fixed <see cref="Amount"/>, a <see cref="Percent"/>, or the rest.</summary>
public sealed record TransferPart(int Sort, Guid To, string Kind, decimal? Amount, decimal? Percent)
{
    public const string Fixed = "fixed", Share = "percent", Rest = "rest";
    public static readonly string[] Kinds = [Fixed, Share, Rest];
}

/// <summary>
/// A planned transfer (ARCHITECTURE 14.17): from which account, when, and where the money goes. <see cref="IncomeContractId"/>: the salary it follows (null: any salary on the account). <see cref="Keep"/> is what stays on the account; with <see cref="KeepContracts"/> also what the contracts of that account take until the next salary.
/// </summary>
public sealed record TransferPlan(Guid Id, string Name, Guid From, string Currency, string Kind, Guid? IncomeContractId, int DelayDays, int? DayOfMonth, int? Weekday, DateOnly? OnceOn, DateOnly StartsOn, DateOnly? EndsOn,
    decimal Keep, bool Active, DateOnly CreatedOn, IReadOnlyList<TransferPart> Parts, bool KeepContracts = false)
{
    public const string AfterIncome = "after_income", Monthly = "day", Weekly = "weekly", Once = "once";
    public static readonly string[] Kinds = [AfterIncome, Monthly, Weekly, Once];
}

/// <summary>One target as a person or a page sends it.</summary>
public sealed record TransferPartRequest(Guid? To, string? Kind, decimal? Amount = null, decimal? Percent = null);

public sealed record TransferPlanRequest(string? Name, Guid? FromId, string? Kind, Guid? IncomeContractId = null, int? DelayDays = null, int? DayOfMonth = null, int? Weekday = null, DateOnly? OnceOn = null, DateOnly? StartsOn = null,
    DateOnly? EndsOn = null, decimal? Keep = null, IReadOnlyList<TransferPartRequest>? Parts = null, bool? KeepContracts = null,
    Guid? PlanId = null);

/// <summary>The check of what was sent; every wrong field is named (FORM-02). Whether the accounts are the person's own and of one currency is checked where it is stored.</summary>
public static class TransferPlanInput
{
    public const int MaxName = 80, MaxParts = 6, MaxPlans = 50, MaxDelay = 31;

    /// <param name="stored">The plan that is changed: its day of a single transfer may lie in the past.</param>
    /// <param name="needsTarget">Whether a target is needed: not where only the account and its contracts are looked at.</param>
    public static TransferPlan? Read(TransferPlanRequest b, DateOnly today, TransferPlan? stored, out Error? error, bool needsTarget = true)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, MaxName);
        var kind = v.OneOf("kind", b.Kind ?? TransferPlan.AfterIncome, TransferPlan.Kinds);
        if (b.FromId is null) v.Fail("fromId", Validator.Required);
        var delay = b.DelayDays ?? 0;
        if (kind == TransferPlan.AfterIncome && delay is < 0 or > MaxDelay) v.Fail("delay", Validator.OutOfRange);
        if (kind == TransferPlan.Monthly && b.DayOfMonth is not (>= 1 and <= 31)) v.Fail("day", b.DayOfMonth is null ? Validator.Required : Validator.OutOfRange);
        if (kind == TransferPlan.Weekly && b.Weekday is not (>= 1 and <= 7)) v.Fail("weekday", b.Weekday is null ? Validator.Required : Validator.OutOfRange);
        if (kind == TransferPlan.Once)
        {
            if (b.OnceOn is not { } on) v.Fail("onceOn", Validator.Required);
            else if (on < today && on != stored?.OnceOn || on > today.AddYears(10)) v.Fail("onceOn", Validator.OutOfRange);
        }
        var starts = b.StartsOn ?? stored?.StartsOn ?? today;
        if (b.EndsOn is { } ends && ends < starts) v.Fail("endsOn", Validator.OutOfRange);
        var keep = b.Keep ?? 0;
        if (keep < 0 || keep > Money.Limit) v.Fail("keep", Validator.OutOfRange);

        var parts = new List<TransferPart>();
        var sent = b.Parts ?? [];
        if (sent.Count == 0 && needsTarget) v.Fail("to0", Validator.Required);
        if (sent.Count > MaxParts) v.Fail("to0", Validator.OutOfRange);
        var (targets, rest, percent) = (new HashSet<Guid>(), false, 0m);
        for (var i = 0; i < Math.Min(sent.Count, MaxParts); i++)
        {
            var p = sent[i];
            var what = p.Kind ?? TransferPart.Fixed;
            if (!TransferPart.Kinds.Contains(what)) { v.Fail("kind" + i, Validator.NotValid); continue; }
            if (p.To is not { } to) v.Fail("to" + i, Validator.Required);
            else if (to == b.FromId) v.Fail("to" + i, "transfer.same_account");
            else if (!targets.Add(to)) v.Fail("to" + i, "transfer.twice");
            if (what == TransferPart.Fixed && p.Amount is not > 0) v.Fail("value" + i, p.Amount is null ? Validator.Required : Validator.OutOfRange);
            if (what == TransferPart.Fixed && p.Amount is { } a && (a > Money.Limit || decimal.Round(a, 2) != a)) v.Fail("value" + i, Validator.NotValid);
            if (what == TransferPart.Share && p.Percent is not (> 0 and <= 100)) v.Fail("value" + i, p.Percent is null ? Validator.Required : Validator.OutOfRange);
            if (what == TransferPart.Rest && rest) v.Fail("kind" + i, "transfer.one_rest");
            rest |= what == TransferPart.Rest;
            percent += what == TransferPart.Share ? p.Percent ?? 0 : 0;
            if (what == TransferPart.Share && percent > 100) v.Fail("value" + i, "transfer.percent_over");
            parts.Add(new(i, p.To ?? Guid.Empty, what, what == TransferPart.Fixed ? p.Amount : null, what == TransferPart.Share ? p.Percent : null));
        }
        error = v.Error;
        if (!v.Ok) return null;
        var salary = kind == TransferPlan.AfterIncome;
        return new(Guid.Empty, name, b.FromId!.Value, "EUR", kind, salary ? b.IncomeContractId : null, salary ? delay : 0, kind == TransferPlan.Monthly ? b.DayOfMonth : null, kind == TransferPlan.Weekly ? b.Weekday : null,
            kind == TransferPlan.Once ? b.OnceOn : null, kind == TransferPlan.Once ? b.OnceOn!.Value : starts, kind == TransferPlan.Once ? null : b.EndsOn, keep, true, today, parts, b.KeepContracts ?? false);
    }
}
