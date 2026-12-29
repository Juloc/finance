using Finance.Categories;
using Base.Data;
using Finance.Contracts;
using Finance.Imports;
using Finance.Overview;

namespace Finance.Tips;

/// <summary>Everything the rules need of one person, read once; every statement names the owner (DATA-03).</summary>
public sealed record TipData(IReadOnlyList<TipContract> Contracts, IReadOnlyList<TipPayment> Payments, IReadOnlyList<TipCategory> Categories, IReadOnlyList<TipSpend> Spend, DateOnly? FirstDay, TipsHidden Hidden);

public static class TipReads
{
    /// <summary>The payments of this far back can say what a contract cost a year before its newest one, also when it is paid once a year.</summary>
    private const int PaymentYears = 4;

    /// <param name="spending">False for the page of a contract: its tips need no spending rows.</param>
    public static async Task<TipData> LoadAsync(SqlScope sql, Guid userId, DateOnly today, TimeZoneInfo zone, bool spending, CancellationToken ct)
    {
        var batch = sql.Batch();
        var standing = ContractStore.AddStanding(batch, userId, today, zone);
        var payments = batch.Add(
            $"""
             select b.contract_id, b.day, -b.amount, b.currency from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id and a.in_spending
             where b.user_id = $1 and b.contract_id is not null and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.amount < 0 and b.day between $2 and $3 and {ContractStore.Paid("b")}
             """, r => new TipPayment(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3)), userId, today.AddYears(-PaymentYears), today);
        var categories = batch.Add("select c.id, c.key, c.name, c.parent_id, p.key, c.archived_at is not null, p.name from categories c left join categories p on p.user_id = c.user_id and p.id = c.parent_id where c.user_id = $1",
            r => new TipCategory(r.GetGuid(0), CategoryDefaults.KeyOf(r.GetString(1), r.GetString(2)) ?? r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : CategoryDefaults.KeyOf(r.GetString(4), r.GetString(6)) ?? r.GetString(4), r.GetBoolean(5)), userId);
        var outside = batch.Add("select id from accounts where user_id = $1 and not in_spending", r => r.GetGuid(0), userId);
        var hidden = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), userId, TipsHidden.Key);
        // the counted rows and the words of their bookings are read by themselves and put together here (as the file of the analysis does): joined in one statement a new person's planner pairs every row with every row
        var from = TipRules.FeesFrom(today);
        if (TipRules.SmallWindow(today).From is var window && window < from) from = window;
        var rows = spending
            ? batch.Add("select booking_id, day, amount, currency, category_id, merchant_id from counted_rows where user_id = $1 and status = 'booked' and day between $2 and $3 and (amount < 0 or original_account_id is not null)",
                r => (Id: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1), Amount: r.GetDecimal(2), Currency: r.GetString(3), Category: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4), Merchant: r.IsDBNull(5) ? (Guid?)null : r.GetGuid(5)), userId, from, today)
            : null;
        var words = spending
            ? batch.Add("select id, counterparty, counterparty_norm, contract_id from bookings where user_id = $1 and day between $2 and $3",
                r => (Id: r.GetGuid(0), Who: r.GetString(1), Norm: r.GetString(2), Contract: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3)), userId, from, today)
            : null;
        var merchants = spending ? batch.Add("select id, name from merchants where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId) : null;
        var first = spending ? batch.Add("select min(day) from bookings where user_id = $1 and status = 'booked'", r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), userId) : null;
        await batch.RunAsync(ct);

        var apart = outside.Items.ToHashSet();
        var contracts = standing.Rows().Select(c => new TipContract(c.Id, c.Name, c.CategoryId, ImportNumber.Parse(c.Amount, ImportNumber.ThreeDigitTail.Decimal), c.Currency, c.Cycle, c.Interval,
            c.Direction == "expense" && !c.Ended && !c.Cancelled && c.StoppedSince is null && !(c.UsualAccount is { } account && apart.Contains(account)))).ToList();

        var spend = new List<TipSpend>();
        if (rows is not null && rows.Items.Count > 0)
        {
            var by = words!.Items.ToDictionary(w => w.Id);
            var names = merchants!.Items.ToDictionary(m => m.Id, m => m.Name);
            // a loan payment counts without what it repays, as in the analysis and the overview
            var repaid = await OverviewRepaid.LoadAsync(sql, userId, from, today, ct);
            foreach (var r in rows.Items)
            {
                if (!by.TryGetValue(r.Id, out var w)) continue;
                var name = r.Merchant is { } m && names.TryGetValue(m, out var n) ? n : w.Who;
                var payee = r.Merchant is { } id ? "m:" + id.ToString("N") : w.Norm.Length > 0 ? "c:" + w.Norm : "";
                var amount = r.Amount < 0 && repaid.TryGetValue(r.Id, out var principal) ? Math.Min(0, r.Amount + principal) : r.Amount;
                spend.Add(new TipSpend(r.Id, r.Day, amount, r.Currency, r.Category, payee, name, r.Merchant, w.Contract));
            }
        }
        return new TipData(contracts, payments.Items, categories.Items, spend, first?.Items.FirstOrDefault(), TipsHidden.Read(hidden.Items.FirstOrDefault()));
    }
}
