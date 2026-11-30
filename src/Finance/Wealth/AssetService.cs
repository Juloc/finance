using System.Text.Json;
using Base.Core;
using Finance.Loans;

namespace Finance.Wealth;

public sealed record AssetValue(string Amount, string Counted, DateOnly ValuedOn, string Method, bool Stale);
public sealed record AssetDebtRow(Guid LoanId, string Name, decimal AllocationPercent, string Relation, string? Debt);
public sealed record ValuationRow(Guid Id, string Amount, DateOnly ValuedOn, DateTimeOffset RecordedAt, string Method, string Note);
public sealed record AssetRow(Guid Id, string Name, string Kind, string Currency, string SharePercent, bool InNetWorth, DateOnly? AcquiredOn, string? PurchasePrice, JsonElement Facts, string Note,
    AssetValue? Value, string? Equity, IReadOnlyList<AssetDebtRow> Debts, IReadOnlyList<ValuationRow>? Valuations);

/// <summary>
/// The asset as the page shows it (ARCHITECTURE 15.3, 15.4): the value times the share, a mark when the newest value is older than 12 months, and the <b>equity</b> of an asset with loans against it
/// (<c>value × share − Σ allocation % × debt</c>): shown, never a second subtraction in the net worth, where the loan counts as a debt once. The equity is only made when the debts are in the asset's currency.
/// </summary>
public sealed class AssetService(AssetStore assets, LoanStore loans, TimeProvider time)
{
    public const int StaleMonths = 12;

    public async Task<List<AssetRow>> ListAsync(Guid userId, CancellationToken ct, Guid? only = null, bool withValuations = false)
    {
        var data = await assets.ListAsync(userId, ct, only);
        var debts = data.Any(a => a.Debts.Count > 0) ? (await loans.ListAsync(userId, ct)).ToDictionary(l => l.Id) : [];
        return [.. data.Select(a => ToRow(a, debts, withValuations))];
    }

    public async Task<AssetRow?> GetAsync(Guid userId, Guid id, CancellationToken ct) => (await ListAsync(userId, ct, id, true)).FirstOrDefault();

    private AssetRow ToRow(AssetData a, Dictionary<Guid, LoanRow> loanRows, bool withValuations)
    {
        var (f, today) = (a.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        var current = a.Current;
        var counted = current is null ? (decimal?)null : Math.Round(current.Amount * f.SharePercent / 100m, Money.Digits(f.Currency), MidpointRounding.AwayFromZero);
        var debtRows = a.Debts.Select(d => loanRows.TryGetValue(d.LoanId, out var l) ? new AssetDebtRow(d.LoanId, l.Name, d.AllocationPercent, d.Relation, l.Debt?.Amount) : null).OfType<AssetDebtRow>().ToList();
        string? equity = null;
        if (counted is { } c && a.Debts.Count > 0 && a.Debts.All(d => loanRows.TryGetValue(d.LoanId, out var l) && l.Currency == f.Currency && l.DebtValue is not null))
            equity = MoneyJson.Text(c - Math.Round(a.Debts.Sum(d => d.AllocationPercent / 100m * loanRows[d.LoanId].DebtValue!.Value), Money.Digits(f.Currency), MidpointRounding.AwayFromZero));
        return new(a.Id, f.Name, f.Kind, f.Currency, MoneyJson.Text(f.SharePercent), f.InNetWorth, f.AcquiredOn, f.PurchasePrice is { } p ? MoneyJson.Text(p) : null, JsonDocument.Parse(f.FactsJson).RootElement.Clone(), f.Note,
            current is null ? null : new(MoneyJson.Text(current.Amount), MoneyJson.Text(counted!.Value), current.ValuedOn, current.Method, current.ValuedOn < today.AddMonths(-StaleMonths)), equity, debtRows,
            withValuations ? [.. a.Valuations.Select(v => new ValuationRow(v.Id, MoneyJson.Text(v.Amount), v.ValuedOn, v.RecordedAt, v.Method, v.Note))] : null);
    }
}
