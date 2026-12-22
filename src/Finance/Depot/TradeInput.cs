using Base.Core;
using Finance.Accounts;

namespace Finance.Depot;

public sealed record TradeRequest(Guid? SecurityId, string? Isin, string? Wkn, string? Name, string? Type, DateOnly? Day, decimal? Quantity, decimal? Price, decimal? Amount, decimal? Fees, decimal? Taxes, string? Currency, decimal? CostPrice, string? Note);
public sealed record TradeDto(Guid Id, Guid AccountId, Guid? SecurityId, string Type, DateOnly Day, string? Quantity, string? Price, string? Amount, string Fees, string Taxes, string Currency, string? CostPrice, string Source, Guid? BookingId, string Note);
public sealed record AcceptItem(Guid? BookingId, decimal? Quantity);
public sealed record AcceptRequest(AcceptItem[]? Items);
public sealed record DismissRequest(Guid[]? BookingIds);
public sealed record SecurityRequest(string? Name, string? PriceSymbol);
public sealed record ManualPriceRequest(DateOnly? Day, decimal? Price, string? Currency);
public sealed record SecurityDto(Guid Id, string? Isin, string? Wkn, string Name, string? PriceSymbol, string? PriceError);
public sealed record PerformanceDto(DateOnly From, DateOnly To, string? Twr, string? Mwr, string? Reason, IReadOnlyList<MissingPieces>? Missing = null);

/// <summary>The depots' words in and out (ARCHITECTURE 15.7): what a trade is made of by the person, and the pieces of it the services look at. A depot is an account of kind <c>depot</c>: any other id of an account is "not found" for every service of the depot.</summary>
public static class TradeInput
{
    public static TradeDto ToDto(Trade t) => new(t.Id, t.AccountId, t.SecurityId, t.Type, t.Day, t.Quantity is { } q ? MoneyJson.Text(q) : null, t.Price is { } p ? MoneyJson.Text(p) : null, t.Amount is { } a ? MoneyJson.Text(a) : null,
        MoneyJson.Text(t.Fees), MoneyJson.Text(t.Taxes), t.Currency, t.CostPrice is { } c ? MoneyJson.Text(c) : null, t.Source, t.BookingId, t.Note);

    public static bool Plain(decimal value, int digits) => decimal.Round(value, digits) == value;

    public static Error? Currency(string? currency) => currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)) ? Error.Invalid("invalid", "Some fields are not valid.") : null;

    /// <summary>The fields of a trade as the person typed them, judged; the security is named by its id or by an ISIN or WKN the caller finds or makes (<see cref="TradeParts.NeedsSecurity"/>). The error says what is wrong.</summary>
    public static TradeParts? Read(TradeRequest b, DateOnly today, out Error? failure)
    {
        var v = new Validator();
        var type = v.OneOf("type", b.Type, TradeTypes.All);
        var currency = MoneyJson.Currency(v, b.Currency);
        if (b.Day is not { } day) v.Fail("day", Validator.Required);
        else PlanDates.CheckPast(v, "day", day, today);
        var needsSecurity = TradeTypes.WithSecurity.Contains(type);
        var isin = string.IsNullOrWhiteSpace(b.Isin) ? null : b.Isin.Trim().ToUpperInvariant();
        var wkn = string.IsNullOrWhiteSpace(b.Wkn) ? null : b.Wkn.Trim().ToUpperInvariant();
        if (isin is not null && !Isin.IsValid(isin)) v.Fail("isin", Validator.NotValid);
        if (wkn is not null && !Isin.IsWkn(wkn)) v.Fail("wkn", Validator.NotValid);
        if (needsSecurity && b.SecurityId is null && isin is null && wkn is null) v.Fail("isin", Validator.Required);
        if (!needsSecurity && (b.SecurityId is not null || isin is not null || wkn is not null)) v.Fail("isin", Validator.NotValid);
        var name = v.OptionalText("name", b.Name, 200);
        decimal? quantity = null;
        if (TradeTypes.WithQuantity.Contains(type))
        {
            if (b.Quantity is not (> 0m and < 1_000_000_000_000m) || !Plain(b.Quantity.Value, 8)) v.Fail("quantity", Validator.OutOfRange); else quantity = b.Quantity;
        }
        else if (b.Quantity is not null) v.Fail("quantity", Validator.NotValid);
        if (b.Price is not null && (b.Price <= 0m || b.Price >= 1_000_000_000m || !Plain(b.Price.Value, 6))) v.Fail("price", Validator.OutOfRange);
        if (b.CostPrice is not null && (b.CostPrice <= 0m || b.CostPrice >= 1_000_000_000m || !Plain(b.CostPrice.Value, 6))) v.Fail("costPrice", Validator.OutOfRange);
        decimal? amount = null;
        if (b.Amount is not null) { amount = MoneyJson.Read(v, b.Amount, b.Currency)?.Amount; if (b.Amount < 0m) v.Fail("amount", Validator.OutOfRange); }
        else if (type is "dividend" or "interest" or "fee" or "tax" or "deposit" or "withdrawal") v.Fail("amount", Validator.Required);
        if (b.Amount == 0m && type is not "buy" and not "sell") v.Fail("amount", Validator.OutOfRange);
        var fees = MoneyJson.Read(v, b.Fees ?? 0m, b.Currency)?.Amount ?? 0m;
        var taxes = MoneyJson.Read(v, b.Taxes ?? 0m, b.Currency)?.Amount ?? 0m;
        if (b.Fees < 0m) v.Fail("fees", Validator.OutOfRange);
        if (b.Taxes < 0m) v.Fail("taxes", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 500, multiline: true);
        if (v.Error is { } error) { failure = error; return null; }
        failure = null;
        return new(new TradeFields(b.SecurityId, type, b.Day!.Value, quantity, b.Price, amount, fees, taxes, currency, b.CostPrice, note), needsSecurity && b.SecurityId is null, isin, wkn, name.Length > 0 ? name : isin ?? wkn ?? "");
    }
}

/// <summary>A trade judged: its fields, and whether a security is still to be found or made by <see cref="Isin"/> or <see cref="Wkn"/> (named <see cref="Name"/> when new).</summary>
public sealed record TradeParts(TradeFields Fields, bool NeedsSecurity, string? Isin, string? Wkn, string Name);
