namespace Finance.Depot;

public sealed record Security(Guid Id, string? Isin, string? Wkn, string Name, string? PriceSymbol, DateOnly? SymbolCheckedOn, string? PriceError);

/// <summary>One line of the ledger: what the person says happened (ARCHITECTURE 15.4). The direction is in the type; amounts are unsigned.</summary>
public sealed record Trade(Guid Id, Guid AccountId, Guid? SecurityId, string Type, DateOnly Day, decimal? Quantity, decimal? Price, decimal? Amount, decimal Fees, decimal Taxes, string Currency,
    decimal? CostPrice, string Source, Guid? BookingId, string Note, DateTimeOffset CreatedAt);

/// <summary>A holding as the bank reported it.</summary>
public sealed record SnapPosition(Guid SecurityId, decimal Quantity, decimal? Price, string? PriceCurrency, DateOnly? PriceDay, decimal? MarketValue, string? ValueCurrency, decimal? CostPrice, string? CostCurrency);

/// <summary>What the bank said a depot held at the end of a day: a measurement, like a balance.</summary>
public sealed record Snapshot(Guid Id, Guid AccountId, DateOnly AsOf, IReadOnlyList<SnapPosition> Positions)
{
    /// <summary>What the report named and no security could be made of: no position and no part of the value, but shown and named by every total.</summary>
    public IReadOnlyList<Unassigned> Unassigned { get; init; } = [];
}

/// <summary>A holding of the bank's report without an ISIN or WKN, or without a quantity that could be read. The name is empty when the bank gave none.</summary>
public sealed record Unassigned(string Name, decimal? Quantity, decimal? MarketValue, string? ValueCurrency)
{
    /// <summary>The key a total names it by (<c>TotalDto.Missing</c>).</summary>
    public string Gap => Name.Length == 0 ? "unnamed:" : "unassigned:" + SecurityName.Readable(Name);

    /// <summary>What the newest report on or before the day could not assign: an older report's leftovers are answered by the newer one.</summary>
    public static IReadOnlyList<Unassigned> On(IReadOnlyList<Snapshot> snapshots, DateOnly day) => snapshots.Where(s => s.AsOf <= day).MaxBy(s => s.AsOf)?.Unassigned ?? [];
}

public sealed record PricePoint(decimal Price, string Currency, DateOnly Day, string Source, bool Stale);

public static class TradeTypes
{
    public static readonly string[] All = ["buy", "sell", "dividend", "interest", "fee", "tax", "deposit", "withdrawal", "transfer_in", "transfer_out", "split"];
    public static readonly string[] WithSecurity = ["buy", "sell", "transfer_in", "transfer_out", "dividend", "split"];
    public static readonly string[] WithQuantity = ["buy", "sell", "transfer_in", "transfer_out", "split"];
    public static bool MovesQuantity(string type) => type is "buy" or "sell" or "transfer_in" or "transfer_out" or "split";
}
