using Base.Core;
using Base.Service;
using Finance.Depot;
using Finance.Rates;
using Finance.Tax;

namespace Finance.Services;

public sealed record CapitalQuery(int Year);

/// <summary>The capital income of a year with the names its rows say. <see cref="HasDepot"/>: the person has a depot account.</summary>
public sealed record CapitalView(int Year, IReadOnlyList<int> Years, bool HasDepot, CapitalReport Report, IReadOnlyDictionary<Guid, string> Accounts, IReadOnlyDictionary<Guid, string> Securities)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;

    /// <summary>Whether the year's page has anything to say about capital.</summary>
    public bool Shown => HasDepot || Report.Interest.Count > 0;
}

/// <summary>What the person's capital earned in a year as it is recorded (dividends, interest, sales, taxes kept), from their own depots and accounts only. Part of Steuern: "not found, tax.disabled" while the assistant is off.</summary>
[NoTool("figures for the pages of a tax year; the tools read the trades and the bookings they are made of")]
public sealed class ReadCapitalIncome(RateStore rates, TimeProvider time) : Service<CapitalQuery, CapitalView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(CapitalQuery input) => TaxInput.Year(input.Year);

    protected override async ValueTask<Result<CapitalView>> Run(Call<CapitalQuery> c)
    {
        var (year, user) = (c.In.Year, c.UserId);
        var batch = c.Sql.Batch();
        var off = batch.Add("select 1 from tax_settings where user_id = $1 and not enabled", r => r.GetInt32(0), user);
        var trades = DepotStore.AddAllOfPerson(batch, user);
        var accounts = batch.Add("select id, name, kind from accounts where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1), Kind: r.GetString(2)), user);
        var securities = batch.Add("select id, coalesce(nullif(name, ''), isin, wkn, '') from securities where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), user);
        var bookings = batch.Add(
            """
            with recursive interest(id) as (
              select id from categories where user_id = $1 and key = 'income.interest'
              union select x.id from categories x join interest i on x.parent_id = i.id where x.user_id = $1)
            select r.booking_id, r.account_id, r.day, r.amount, r.currency from counted_rows r
            where r.user_id = $1 and r.status = 'booked' and r.day between $2 and $3 and r.category_id in (select id from interest)
            """, r => new InterestBooking(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4)), user, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        // what the bank showed of the securities that left a depot: pieces nobody entered a purchase for make a sale unknown
        var shown = batch.Add(
            """
            select s.account_id, p.security_id, s.as_of, p.quantity from depot_snapshot_positions p join depot_snapshots s on s.user_id = p.user_id and s.id = p.snapshot_id
            where s.user_id = $1 and s.as_of <= $2
              and exists (select 1 from depot_trades t where t.user_id = $1 and t.account_id = s.account_id and t.security_id = p.security_id and t.type in ('sell', 'transfer_out'))
            """, r => new BankPieces(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), user, new DateOnly(year, 12, 31));
        var faces = Finance.Accounts.AccountFaces.Add(batch, user);
        await batch.RunAsync(c.Ct);
        if (off.Items.Count > 0) return Error.NotFound(TaxInput.Disabled, "The tax assistant is switched off.");

        var last = new DateOnly(year, 12, 31);
        var currencies = trades.Items.Select(t => t.Currency).Concat(bookings.Items.Select(b => b.Currency));
        var oldest = trades.Items.Select(t => t.Day).Append(new DateOnly(year, 1, 1)).Min();
        var book = await rates.LoadAsync(c.Sql, currencies, oldest < last ? oldest : last, last, c.Ct);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        return new CapitalView(year, TaxInput.Settings(TaxSettings.Default, today).Years, accounts.Items.Any(a => a.Kind == "depot"), CapitalIncome.Of(year, trades.Items, bookings.Items, book, shown.Items),
            accounts.Items.ToDictionary(a => a.Id, a => a.Name), securities.Items.ToDictionary(s => s.Id, s => SecurityName.Readable(s.Name))) { Faces = faces.Faces };
    }
}
