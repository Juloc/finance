using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Core;

namespace Finance;

/// <summary>
/// Money in the JSON of the API. In, the amount is a JSON number beside its currency: System.Text.Json reads it into a decimal digit by digit,
/// never through a double, and <see cref="Money.Of"/> checks it like every other amount (ARCHITECTURE 2). Out, the amount is a string ("-54.23"):
/// a JSON number is a double in the browser, which cannot hold every decimal exactly, and an amount must reach the page as it is stored.
/// </summary>
public static class MoneyJson
{
    /// <summary>The amount and its currency of a request. A refusal lands at its field (FORM-02): too many digits at <paramref name="field"/> (<c>amount</c>, or the name the form gives it, AI-6), a bad code at <c>currency</c>.</summary>
    public static Money? Read(Validator v, decimal? amount, string? currency, string field = "amount")
    {
        if (amount is null) v.Fail(field, Validator.Required);
        var money = Money.Of(amount ?? 0, currency);
        if (!money.Ok) v.Fail(money.Error!.Code is "money.too_many_digits" or "money.too_large" ? field : "currency", money.Error.Code);
        return amount is not null && money.Ok ? money.Value : null;
    }

    /// <summary>A currency code alone, for an account's declared currency: refused by the same rule as the currency of an amount.</summary>
    public static string Currency(Validator v, string? currency) => Read(v, 0m, currency)?.Currency ?? "";

    public static string Text(decimal amount) => amount.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// <see cref="Money"/> as JSON, wherever it is written whole (the candidates of a stored plan): the amount as a JSON number, which
    /// System.Text.Json writes and reads as a decimal with its digits, beside its currency; read back through <see cref="Money.Of"/>, so a stored
    /// amount is checked like a new one.
    /// </summary>
    public sealed class Converter : JsonConverter<Money>
    {
        private sealed record Pair(decimal Amount, string Currency);

        public override Money Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<Pair>(ref reader, options) is { } pair && Money.Of(pair.Amount, pair.Currency) is { Ok: true } money
                ? money.Value
                : throw new JsonException("Not an amount with its currency.");

        public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new Pair(value.Amount, value.Currency), options);
    }
}
