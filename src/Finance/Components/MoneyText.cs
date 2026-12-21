using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// An amount as a person reads it: the number in the language of the page, two decimals, the currency's sign after it, and a class that says whether it came in (a stronger green) or went out. Money is a decimal everywhere
/// below; the number is formatted for the eye only (docs/ARCHITECTURE.md 1), never added up here.
/// </summary>
public static class MoneyText
{
    public static void Write(ref Html h, decimal amount, string currency, bool plusSign = false)
    {
        var shown = (plusSign && amount > 0 ? "+" : "") + Shown(ref h, amount, currency);
        Base.Ui.Money.Write(ref h, shown, Tone(amount));
    }

    /// <summary>How an amount reads: in for money that came in, out for money that went out, zero for none.</summary>
    public static Base.Ui.MoneyTone Tone(decimal amount) => amount > 0 ? Base.Ui.MoneyTone.In : amount < 0 ? Base.Ui.MoneyTone.Out : Base.Ui.MoneyTone.Zero;

    /// <summary>An amount as words in a line of text ("1.234,50 €"): the person's number format, never the invariant "1234.50".</summary>
    public static string Shown(ref Html h, decimal amount, string currency)
    {
        Span<char> buffer = stackalloc char[Format.BufferSize];
        return new string(buffer[..Format.Number(buffer, (double)amount, 2, h.Texts.Format)]) + " " + Sign(currency);
    }

    /// <summary>An amount with its sign as words ("+2.410,00 €", "-9,99 €").</summary>
    public static string Signed(ref Html h, decimal amount, string currency) => (amount > 0 ? "+" : "") + Shown(ref h, amount, currency);

    /// <summary>The sign of a currency a person knows; the code for every other.</summary>
    public static string Sign(string currency) => currency switch { "EUR" => "€", "USD" => "$", "GBP" => "£", "JPY" => "¥", _ => currency };
}

/// <summary>A calendar day as words in a line of text, in the person's date format ("15.12.2026"): never the ISO form.</summary>
public static class Days
{
    public static string Shown(ref Html h, DateOnly day)
    {
        Span<char> buffer = stackalloc char[Format.BufferSize];
        return new string(buffer[..Format.Date(buffer, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), TimeZoneInfo.Utc, h.Texts.Format)]);
    }
}
