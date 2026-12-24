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
        return Minus(new string(buffer[..Format.Number(buffer, (double)amount, 2, h.Texts.Format)])) + " " + Sign(currency);
    }

    /// <summary>The minus of a page is the real one (−), as wide as a plus: only for the eye, never in a file, a field or a stored text.</summary>
    public static string Minus(string shown) => shown.Replace('-', '−');

    /// <summary>An amount with its sign as words ("+2.410,00 €", "−9,99 €").</summary>
    public static string Signed(ref Html h, decimal amount, string currency) => (amount > 0 ? "+" : "") + Shown(ref h, amount, currency);

    /// <summary>The sign of a currency a person knows; the code for every other.</summary>
    public static string Sign(string currency) => currency switch { "EUR" => "€", "USD" => "$", "GBP" => "£", "JPY" => "¥", _ => currency };
}

/// <summary>When something was read, as the drafts say it: "Heute, 14:05", "Gestern, 06:00", else the day ("19. Dez."). The time element carries the whole moment.</summary>
public static class Moments
{
    private static readonly Attr DateTimeAttr = Attr.Of("datetime");

    public static void Write(ref Html h, DateTimeOffset at)
    {
        var (then, now) = (TimeZoneInfo.ConvertTime(at, h.Context.Zone), TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone));
        var days = DateOnly.FromDateTime(now.DateTime).DayNumber - DateOnly.FromDateTime(then.DateTime).DayNumber;
        h.Open(Tag.Time); h.Set(DateTimeAttr, at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        if (days is 0 or 1) { h.T(days == 0 ? "fmt.today" : "fmt.yesterday"); h.Text(", " + then.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)); }
        else
        {
            var day = DateOnly.FromDateTime(then.DateTime);
            h.Text(BudgetPieces.Day(h, day) + (then.Year != now.Year ? " " + then.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));
        }
        h.Close(Tag.Time);
    }
}

/// <summary>A calendar day as words in a line of text, in the person's date format ("15.12.2026"): never the ISO form.</summary>
public static class Days
{
    /// <summary>"22.12." this year, "22.12.2025" of another: a list needs no year for what is near.</summary>
    public static string Near(ref Html h, DateOnly day)
    {
        var shown = Shown(ref h, day);
        var year = day.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return day.Year == TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).Year && shown.EndsWith("." + year, StringComparison.Ordinal) ? shown[..^4] : shown;
    }

    /// <summary>"20. März 2027".</summary>
    public static string Long(in Html h, DateOnly day) => ContractWords.Long(h, day);

    public static string Shown(ref Html h, DateOnly day)
    {
        Span<char> buffer = stackalloc char[Format.BufferSize];
        return new string(buffer[..Format.Date(buffer, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), TimeZoneInfo.Utc, h.Texts.Format)]);
    }
}
