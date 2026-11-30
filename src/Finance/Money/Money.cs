using System.Collections.Frozen;
using System.Text.Json.Serialization;
using Base.Core;

// The money types live in the root namespace: a namespace Finance.Money would hide the type Money everywhere inside Finance.
namespace Finance;

/// <summary>
/// An amount in its currency (ARCHITECTURE 2). It is made only through <see cref="Of"/>, which refuses an amount with more digits than the
/// currency has: a refused amount shows the person a wrong row, a rounded one would hide it. Amount and currency never change once made, so an
/// original amount cannot be overwritten by a conversion (SCOPE, money rules).
/// </summary>
[JsonConverter(typeof(MoneyJson.Converter))]
public sealed record Money
{
    public decimal Amount { get; }
    public string Currency { get; }

    private Money(decimal amount, string currency) { Amount = amount; Currency = currency; }

    /// <summary>No amount of money here reaches a quadrillion: a larger one is a typing error or an attack on sums, never a booking.</summary>
    public const decimal Limit = 1_000_000_000_000_000m;

    public static Result<Money> Of(decimal amount, string? currency)
    {
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
            return Error.Invalid("money.currency_invalid", $"'{currency}' is not a currency code of three capital letters.");
        // An unknown code is refused, never read as EUR or given two digits: inventing a currency is how amounts end up in the wrong one.
        if (!MinorUnits.TryGetValue(currency, out var digits))
            return Error.Invalid("money.currency_unknown", $"'{currency}' is not an ISO 4217 currency with a minor unit.");
        if (Math.Abs(amount) >= Limit) return Error.Invalid("money.too_large", $"An amount must be below {Limit:N0}.");
        // Trailing zeros are not digits: 1.500 EUR is 1.50 EUR, 1.505 EUR is refused.
        if (decimal.Round(amount, digits) != amount)
            return Error.Invalid("money.too_many_digits", $"{currency} has {digits} digits after the decimal mark; '{amount}' has more.");
        return new Money(amount, currency);
    }

    /// <summary>
    /// A share of an amount (ARCHITECTURE 20.1): <c>amount × percent / 100</c>, <b>rounded once</b> to the currency's minor unit, a half away from zero. It is the one place that rounds a share of money, and the
    /// only rounding of a tax candidate's eligible amount: a sum of such amounts is a sum of rounded parts and is never rounded again.
    /// </summary>
    public static Money Percent(Money amount, decimal percent)
    {
        if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent), "A share is between 0 and 100 percent.");
        return new Money(decimal.Round(amount.Amount * percent / 100m, Digits(amount.Currency), MidpointRounding.AwayFromZero), amount.Currency);
    }

    /// <summary>The digits after the decimal mark of a currency (two for a code this table does not know: only a sum that is only shown uses this, an amount is checked by <see cref="Of"/>).</summary>
    public static int Digits(string currency) => MinorUnits.GetValueOrDefault(currency, 2);

    /// <summary>Two currencies never add up to one sum; trying it is a bug in the caller, which converts first and says so (milestone 5).</summary>
    public static Money operator +(Money left, Money right) =>
        left.Currency == right.Currency
            ? new Money(left.Amount + right.Amount, left.Currency)
            : throw new InvalidOperationException($"{left.Currency} and {right.Currency} do not add up to one sum.");

    /// <summary>
    /// The digits after the decimal mark of the ISO 4217 currencies in use. Codes without a minor unit (gold XAU, the drawing right XDR, "no currency" XXX)
    /// and the fund codes (BOV, CHE, …) are not money here and are refused.
    /// </summary>
    private static readonly FrozenDictionary<string, int> MinorUnits = new (int Digits, string Codes)[]
    {
        (0, "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX VND VUV XAF XOF XPF"),
        (2, "AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BGN BMD BND BOB BRL BSD BTN BWP BYN BZD CAD CDF CHF CNY COP CRC CUP CVE CZK DKK DOP " +
            "DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL HTG HUF IDR ILS INR IRR JMD KES KGS KHR KPW KYD KZT LAK LBP LKR LRD LSL " +
            "MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MYR MZN NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP PKR PLN QAR RON RSD RUB SAR SBD SCR SDG " +
            "SEK SGD SHP SLE SOS SRD SSP STN SVC SYP SZL THB TJS TMT TOP TRY TTD TWD TZS UAH USD UYU UZS VED VES WST XCD XCG YER ZAR ZMW ZWG"),
        (3, "BHD IQD JOD KWD LYD OMR TND"),
        (4, "CLF UYW"),
    }.SelectMany(unit => unit.Codes.Split(' ').Select(code => KeyValuePair.Create(code, unit.Digits))).ToFrozenDictionary(StringComparer.Ordinal);
}
