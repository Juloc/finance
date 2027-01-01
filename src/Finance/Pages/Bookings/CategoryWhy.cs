using Base.Ui;

namespace Finance.Pages;

/// <summary>The one sentence of a booking's window that says why it has its category ("Bäckerei: steht im Namen"), with the day when it is known (ARCHITECTURE 13.2).</summary>
internal static class CategoryWhy
{
    public static Say Say(string source, string category, DateOnly? day)
    {
        var key = source switch
        {
            "rule" => "booking.why.rule",
            "learned" => "booking.why.learned",
            "contract" => "booking.why.contract",
            "chain" => "booking.why.chain",
            "word" => "booking.why.word",
            "mcc" => "booking.why.mcc",
            "ai" => "booking.why.ai",
            _ => "booking.why.catalog",
        };
        return day is { } d
            ? new(key + "_on", ("category", category), ("day", d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)))
            : new(key, ("category", category));
    }
}
