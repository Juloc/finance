namespace Finance.Wealth;

/// <summary>What the page of one asset shows of its past: the person's share of its value over the days, and how it stands against the price that was paid. Both are of the share, as the value that counts is.</summary>
public static class AssetCourse
{
    /// <summary>More points than this would be finer than the picture is wide.</summary>
    public const int MostPoints = 120;

    /// <summary>The value from the purchase (else the first value) to today, in even steps with today last; <c>Computed</c> marks a day before the first value (<see cref="AssetData.At"/>). Empty without a value.</summary>
    public static IReadOnlyList<(DateOnly Day, decimal Amount, bool Computed)> Of(AssetRow a, DateOnly today)
    {
        if (a.Valuations is not { Count: > 0 } values) return [];
        var data = new AssetData(a.Id, new(a.Name, a.Kind, a.Currency, Share(a), a.InNetWorth, a.AcquiredOn, a.PurchasePrice is { } p ? Num(p) : null, "{}", ""),
            [.. values.Select(v => new Valuation(v.Id, Num(v.Amount), v.ValuedOn, v.RecordedAt, v.Method, v.Note))], []);
        var first = values.Min(v => v.ValuedOn);
        var from = a.AcquiredOn is { } bought && bought < first ? bought : first;
        if (from > today) return [];
        var days = today.DayNumber - from.DayNumber;
        var step = Math.Max(1, (days + MostPoints - 1) / MostPoints);
        List<(DateOnly, decimal, bool)> points = [];
        for (var day = from; day < today; day = day.AddDays(step)) Add(day);
        Add(today);
        return points;

        void Add(DateOnly day) { if (data.At(day) is { } at) points.Add((day, Counted(at.Amount, a), at.Computed)); }
    }

    /// <summary>The person's share of an amount of the whole thing, rounded as its currency is.</summary>
    public static decimal Counted(decimal whole, AssetRow a) => Math.Round(whole * Share(a) / 100m, Money.Digits(a.Currency), MidpointRounding.AwayFromZero);

    /// <summary>What it is worth more (or less) than it was bought for, and that in percent of the price; null without a value or a price above zero.</summary>
    public static (decimal Amount, decimal Percent)? SinceBought(AssetRow a)
    {
        if (a.Value is not { } value || a.PurchasePrice is not { } text || Num(text) <= 0) return null;
        var (now, then) = (Num(value.Amount), Num(text));
        return (Counted(now, a) - Counted(then, a), Math.Round((now - then) * 100m / then, 1, MidpointRounding.AwayFromZero));
    }

    private static decimal Num(string text) => ImportNumber.Parse(text, ImportNumber.ThreeDigitTail.Decimal);

    private static decimal Share(AssetRow a) => Num(a.SharePercent);
}
