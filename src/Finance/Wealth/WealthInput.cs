using Base.Core;

namespace Finance.Wealth;

/// <summary>What a person may ask of the net worth and its history, and the check of it. The history never reaches before 2000 (the floor of every fact) and no further than today.</summary>
public static class WealthInput
{
    public static Error? Currency(string? currency)
    {
        var v = new Validator();
        CurrencyOf(v, currency);
        return v.Error;
    }

    public static Error? History(DateOnly? from, DateOnly? to, string? step, string? currency, DateOnly today)
    {
        var v = new Validator();
        CurrencyOf(v, currency);
        if (step is not null && !WealthService.Steps.Contains(step)) v.Fail("step", Validator.NotValid);
        // a window from the year 1 would be centuries of days: the floor of every fact (2000-01-01), and a day to come is no history (a `to` after today is read as today, as before)
        PlanDates.CheckPast(v, "from", from, today);
        if (to is { } end && end < PlanDates.Earliest) v.Fail("to", PlanDates.DateRange);
        if (from is { } f && to is { } t && t < f) v.Fail("to", Validator.OutOfRange);
        return v.Error;
    }

    private static void CurrencyOf(Validator v, string? currency)
    {
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
    }
}
