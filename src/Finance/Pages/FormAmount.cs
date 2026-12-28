using System.Globalization;
using Base.Core;
using Base.Service;

namespace Finance.Pages;

/// <summary>
/// An amount as a person types it into a field, and as a field shows it again. Reading never throws: text that is no number is "wrong" (the field comes back with <see cref="Validator.NotValid"/>), never a 500.
/// A currency with three decimals (KWD) reads "1,500" as one and a half, one with two reads it as fifteen hundred, so what a field shows is read back as what it was.
/// </summary>
internal static class FormAmount
{
    public static decimal? Read(string? text, string currency, out bool wrong)
    {
        wrong = false;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (ImportNumber.TryParse(text, Money.Digits(currency) == 3 ? ImportNumber.ThreeDigitTail.Decimal : ImportNumber.ThreeDigitTail.Grouping, out var amount)) return amount;
        wrong = true;
        return null;
    }

    /// <summary>The amount for a field: the digits of the currency, a comma, no grouping.</summary>
    public static string Show(decimal amount, string currency) =>
        amount.ToString("F" + Money.Digits(currency), Comma);

    /// <summary>The same for an amount that is easier to read than to type: with groups, and without decimals that are none ("8.900.000"). A currency with three decimals has no groups: "8.900" would be read as less than nine.</summary>
    public static string Easy(decimal amount, string currency) => Money.Digits(currency) == 3 ? Show(amount, currency) : amount.ToString(amount == decimal.Truncate(amount) ? "#,##0" : "N" + Money.Digits(currency), Comma);

    private static readonly NumberFormatInfo Comma = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NegativeSign = "-" };

    /// <summary>The error with the field named marked as not valid (the service saw "no amount", the page knows the text was no number).</summary>
    public static Error Refused(string field)
    {
        var v = new Validator();
        v.Fail(field, Validator.NotValid);
        return v.Error!;
    }

    public static Error Wrong(Error error, string field) =>
        error with { Fields = new Dictionary<string, string>(error.Fields ?? new Dictionary<string, string>()) { [field] = Validator.NotValid } };
}
