using System.Text.Json;
using Base.Core;

namespace Finance.Wealth;

public sealed record AssetRequest(string? Name, string? Kind, string? Currency, decimal? SharePercent, bool? InNetWorth, DateOnly? AcquiredOn, decimal? PurchasePrice, JsonElement? Facts, string? Note,
    decimal? Amount, DateOnly? ValuedOn, string? Method);
public sealed record ValuationRequest(decimal? Amount, DateOnly? ValuedOn, string? Method, string? Note);
public sealed record DebtRequest(Guid? LoanId, decimal? AllocationPercent, string? Relation);

/// <summary>
/// What a person may send about assets, and the check of it (ARCHITECTURE 15.4): every wrong field is named (FORM-02). A valuation names the day it is true for: it is required, so Finanzen never stamps today on a value the person did
/// not date, and a day to come or before 2000 is refused (<see cref="PlanDates.CheckPast"/>).
/// </summary>
public static class AssetInput
{
    public const int MaxDebts = 20;

    /// <summary>The asset and, when an amount or a day came with it, its first value.</summary>
    public static (AssetFields? Fields, Valuation? First) Create(AssetRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var fields = Fields(v, b);
        Valuation? first = null;
        if (b.Amount is not null || b.ValuedOn is not null)
        {
            var money = MoneyJson.Read(v, b.Amount, b.Currency);
            var method = v.OneOf("method", b.Method ?? "manual", AssetStore.Methods);
            first = ValuationOf(v, money, b.ValuedOn, method, "", today);
        }
        error = v.Error;
        return v.Ok ? (fields, first) : (null, null);
    }

    public static AssetFields? Update(AssetRequest b, out Error? error)
    {
        var v = new Validator();
        var fields = Fields(v, b);
        error = v.Error;
        return v.Ok ? fields : null;
    }

    /// <summary>A new value of an asset whose currency is known (a value has none of its own).</summary>
    public static Valuation? Value(ValuationRequest b, string currency, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var money = MoneyJson.Read(v, b.Amount, currency);
        var method = v.OneOf("method", b.Method ?? "manual", AssetStore.Methods);
        var note = v.OptionalText("note", b.Note, 500, multiline: true);
        var valuation = ValuationOf(v, money, b.ValuedOn, method, note, today);
        error = v.Error;
        return v.Ok ? valuation : null;
    }

    public static List<(Guid LoanId, decimal Percent, string Relation)>? Debts(DebtRequest[]? debts, out Error? error)
    {
        var v = new Validator();
        var list = new List<(Guid, decimal, string)>();
        if ((debts?.Length ?? 0) > MaxDebts) v.Fail("debts", Validator.OutOfRange);
        foreach (var d in debts ?? [])
        {
            if (d.LoanId is not { } loan || d.AllocationPercent is not (> 0 and <= 100)) { v.Fail("debts", Validator.NotValid); continue; }
            list.Add((loan, d.AllocationPercent!.Value, v.OneOf("debts", d.Relation ?? "mortgage", AssetStore.Relations)));
        }
        if (list.DistinctBy(d => d.Item1).Count() != list.Count) v.Fail("debts", Validator.NotValid);
        error = v.Error;
        return v.Ok ? list : null;
    }

    private static Valuation? ValuationOf(Validator v, Money? money, DateOnly? valuedOn, string method, string note, DateOnly today)
    {
        if (money is not null && money.Amount < 0) v.Fail("amount", Validator.OutOfRange);
        if (valuedOn is not { } day) v.Fail("valuedOn", Validator.Required);
        else PlanDates.CheckPast(v, "valuedOn", day, today);
        return v.Ok ? new Valuation(Guid.Empty, money!.Amount, valuedOn!.Value, default, method, note) : null;
    }

    private static AssetFields? Fields(Validator v, AssetRequest b)
    {
        var name = v.Text("name", b.Name, 100);
        var kind = v.OneOf("kind", b.Kind ?? "other", AssetFacts.Kinds);
        var currency = MoneyJson.Currency(v, b.Currency);
        var share = b.SharePercent ?? 100m;
        if (share is <= 0 or > 100) v.Fail("sharePercent", Validator.OutOfRange);
        var price = b.PurchasePrice is null ? null : MoneyJson.Read(v, b.PurchasePrice, b.Currency)?.Amount;
        if (b.PurchasePrice is < 0) v.Fail("purchasePrice", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 2000, multiline: true);
        var facts = AssetFacts.Check(kind, b.Facts);
        if (!facts.Ok) v.Fail("facts", facts.Error!.Code);
        return v.Ok ? new AssetFields(name, kind, currency, share, b.InNetWorth ?? true, b.AcquiredOn, price, facts.Value, note) : null;
    }
}
