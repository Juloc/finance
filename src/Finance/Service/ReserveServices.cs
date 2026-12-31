using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Analysis;
using Finance.Balances;
using Finance.Bookings;
using Finance.Categories;
using Finance.Contracts;
using Finance.Goals;
using Finance.Logic;
using Finance.Rates;

namespace Finance.Services;

/// <summary>The "Notgroschen" with the names of the categories its month is made of.</summary>
public sealed record ReserveView(Reserve Reserve, IReadOnlyDictionary<Guid, ReserveCategory> Categories);

/// <summary>The name of a category with its sign and colour, its parent's where it has none of its own.</summary>
public sealed record ReserveCategory(string Name, string? Icon, int Colour);

/// <summary>How long the savings would last: the savings accounts less what the goals hold, over what a month costs. Own rows only (DATA-03).</summary>
[NoTool("the calculation as a page draws it; the tools read the accounts, the goals, the analysis and the contracts it is made of")]
public sealed class ReadReserve(AnalysisService analysis, AnalysisStore bookings, ContractStore contracts, CategoryStore categories, RateStore rates, SettingRules rules, PersonDay days) : Service<None, ReserveView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<ReserveView>> Run(Call<None> c)
    {
        var today = days.Today;
        var batch = c.Sql.Batch();
        var goals = SavingsGoals.Add(batch, c.UserId, days.Zone);
        var saved = SavingsAccounts.Add(batch, c.UserId, today);
        const string savings = "select id from accounts where user_id = $1 and kind = 'savings' and is_active";
        var balances = batch.Add(PlacesRead.LatestBalances(savings), BalanceStore.Read, c.UserId);
        var noted = batch.Add(PlacesRead.NotedOf(savings), Standing.ReadNoted, c.UserId);
        // accounts of one name carry their last digits, as in every picker
        var accounts = batch.Add(
            "select id, name || case when iban_last4 is not null and count(*) over (partition by lower(name)) > 1 then ' …' || iban_last4 else '' end, currency, institution from accounts where user_id = $1 and kind = 'savings' and is_active order by lower(name), id",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Currency: r.GetString(2).Trim(), Bank: r.IsDBNull(3) ? "" : r.GetString(3).Trim()), c.UserId);
        var person = batch.AddPerson(c.UserId);
        var reportIn = ReportCurrency.Add(batch, c.UserId, person);
        await batch.RunAsync(c.Ct);

        var choice = ReserveChoice.Read(SettingsRead.Declared(person, rules, SettingScope.Person).GetValueOrDefault(ReserveChoice.Key));
        var currency = reportIn();
        List<ReserveAccount> own = [.. accounts.Items.Select(a => new ReserveAccount(a.Id, a.Name,
            [.. Standing.Of(balances.Items.Where(b => b.AccountId == a.Id), a.Currency, noted.Items.Where(n => n.AccountId == a.Id)).Select(s => (s.Currency, s.Free))]) { Bank = a.Bank })];
        List<ReserveGoal> held = [.. goals.Items.Select(g => new ReserveGoal(g.Id, g.Name, g.Target, g.Saved, g.Currency))];
        var put = SavingsAccounts.Of(saved.Items, today);

        var listed = await categories.ListAsync(c.UserId, c.Ct);
        var names = listed.ToDictionary(x => x.Id);
        ReserveCategory Look(Category x)
        {
            var parent = x.ParentId is { } p ? names.GetValueOrDefault(p) : null;
            return new(x.Name, x.Icon ?? parent?.Icon, (x.Color ?? parent?.Color ?? 9) % 10);
        }
        IReadOnlyList<CategoryShare> shares = [];
        if (choice.Basis == ReserveChoice.Fixed)
        {
            var rows = await contracts.ListAsync(c.Sql, c.UserId, null, c.Ct);
            shares = ContractFigures.Shares(rows, names.Values.ToDictionary(x => x.Id, x => new ContractCategory(x.Name, x.ParentId, x.Color, x.Icon)));
        }
        var book = await rates.LoadAsync(own.SelectMany(a => a.Balances.Select(b => b.Currency)).Concat(held.Select(g => g.Currency)).Concat(put.Select(s => s.Currency)).Concat(shares.Select(s => s.Currency)).Append(currency), today, today, c.Ct);
        var need = choice.Basis == ReserveChoice.Fixed ? Reserve.Contracts(currency, shares, book, today) : await SpendingAsync(c.UserId, currency, today, listed, c.Ct);
        return new ReserveView(Reserve.Of(choice, currency, own, held, need, put, book, today), names.ToDictionary(x => x.Key, x => Look(x.Value)));
    }

    /// <summary>The spending of the closed months, asked of the one place that says what spending is (Auswertung).</summary>
    private async Task<ReserveNeed> SpendingAsync(Guid userId, string currency, DateOnly today, IReadOnlyList<Category> known, CancellationToken ct)
    {
        if (Reserve.Window(today, await bookings.FirstDayAsync(userId, ct)) is not { } window) return ReserveNeed.NoMonth;
        var answer = await analysis.AnalyzeAsync(userId, new AnalysisQuery("custom", null, window.From, window.To, null, null, false, currency), ct, known);
        if (answer is null) return ReserveNeed.NoMonth;
        static decimal Read(string amount) => ImportNumber.Parse(amount, ImportNumber.ThreeDigitTail.Decimal);
        return Reserve.Spending(currency, window.Months, Read(answer.Figures.Spending.Amount),
            [.. answer.Categories.Select(n => (n.Id, Read(n.Total.Amount)))], [.. answer.Figures.Spending.Missing.Keys.Union(answer.Figures.Debt?.Missing.Keys ?? [])], answer.Figures.Debt is { } debt ? Read(debt.Amount) : 0);
    }
}

/// <summary>Keeps how the "Notgroschen" is worked out: a setting of the person's own.</summary>
[NoTool("the person sets on the page what their own figure counts")]
public sealed class SaveReserve : Service<ReserveChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ReserveChoice input)
    {
        var v = new Validator();
        if (input.Months is < ReserveChoice.LeastMonths or > ReserveChoice.MostMonths) v.Fail("months", Validator.OutOfRange);
        v.OneOf("basis", input.Basis, ReserveChoice.Bases);
        if (input.Off is { Count: > ReserveChoice.MostOff }) v.Fail("account", Validator.OutOfRange);
        if (input.Goals is { Count: > ReserveChoice.MostOff }) v.Fail("goal", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ReserveChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, ReserveChoice.Key, c.In.Write());
        return new None();
    }
}
