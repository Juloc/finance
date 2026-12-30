// Made from the base (templates/app/tests/PageBudgetTests.cs): the budgets of every page of the app, by count (reported, decision 725 of the base).
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finance.Tests;

/// <summary>
/// Every page of the app that has a fixed address is asked once, as an administrator (who holds every permission), with the rows of <c>budget-seed.sql</c> behind it
/// (10 000 per list). Its service calls, its trips to the database and the size of its HTML are read from the answer's headers and compared with the budgets
/// the page declares (<c>[Budget]</c>; the default is 3 calls, 3 trips and 100 kB). A page that asks in a loop, or draws every row, is red here.
/// Milliseconds are measured by the walkthrough of <c>base/tools/check.sh</c>, never asserted here: a count is the same on every machine and every run.
/// Pages with a value in their address (an id) are walked by the walkthrough, with the pages file of <c>scripts/</c>.
/// </summary>
public partial class PageBudgetTests
{
    /// <summary>A page over its budget is reported, not red (decision 725 of the base): check.sh prints these lines as warnings.</summary>
    private static void Over(string line)
    {
        Console.WriteLine("budget over: " + line);
        if (Environment.GetEnvironmentVariable("BASE_BUDGET_REPORT") is { Length: > 0 } report) File.AppendAllLines(report, [line]);
    }

    [GeneratedRegex(@"calls=(\d+), trips=(\d+), statements=(\d+), bytes=(\d+)")]
    private static partial Regex Counts();

    [GeneratedRegex(@"calls=(\d+), trips=(\d+), kb=(\d+)")]
    private static partial Regex Budget();

    [Fact]
    public async Task Every_page_with_a_fixed_address_keeps_its_budgets_with_10000_rows()
    {
        var routes = typeof(FinanzenHost).Assembly.GetTypes()
            .Select(t => t.GetCustomAttribute<PageAttribute>())
            .Where(a => a is not null && !a.Route.Contains('{') && !a.IsPublic)
            .Select(a => a!.Route).Distinct().Order().ToList();
        Assert.NotEmpty(routes);

        // no runner: a minute in, its first tick made and remade tax cases between reading a page's link and asking for it (a group answered 404)
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await kit.SeedAsync("budget-seed.sql", admin.Id);

        // the pages with an id in their address, asked with the ids of the seed: an account, a booked row with its category, and the page of Konten after its first page
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var account = await db.ScalarAsync<Guid>("select id from accounts where user_id = $1 order by name limit 1", CancellationToken.None, admin.Id);
        var booking = await db.ScalarAsync<Guid>("select id from bookings where user_id = $1 and status = 'booked' and category_id is not null limit 1", CancellationToken.None, admin.Id);
        var pending = await db.ScalarAsync<Guid>("select id from bookings where user_id = $1 and status = 'pending' limit 1", CancellationToken.None, admin.Id);
        var run = await db.ScalarAsync<Guid>("select id from import_runs where user_id = $1 and state = 'applied' limit 1", CancellationToken.None, admin.Id);
        var upload = await db.ScalarAsync<Guid>("select upload_id from import_runs where id = $1", CancellationToken.None, run);
        // Ordnen (M4): 300 merchants with a spelling each, 50 own rules, 5 collections the first of which holds 500 bookings; the pages with an id of one of them
        await db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) select gen_random_uuid(), $1, 'Haendler ' || g, 'haendler ' || g, now(), now() from generate_series(1, 300) g", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) select gen_random_uuid(), user_id, id, name_norm, now() from merchants where user_id = $1", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into category_rules (id, user_id, origin, priority, is_enabled, match_field, match_mode, pattern, direction, category_id, stop, created_at, updated_at) select gen_random_uuid(), $1, 'own', g * 10, true, 'counterparty', 'contains', 'regel' || g, 'any', (select id from categories where user_id = $1 limit 1), true, now(), now() from generate_series(1, 50) g", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into collections (id, user_id, name, name_norm, note, status, created_at, updated_at) select gen_random_uuid(), $1, 'Sammlung ' || g, 'sammlung ' || g, '', 'active', now(), now() from generate_series(1, 5) g", CancellationToken.None, admin.Id);
        var collection = await db.ScalarAsync<Guid>("select id from collections where user_id = $1 order by name limit 1", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, $2, id, now() from bookings where user_id = $1 limit 500", CancellationToken.None, admin.Id, collection);
        var merchant = await db.ScalarAsync<Guid>("select id from merchants where user_id = $1 order by name limit 1", CancellationToken.None, admin.Id);
        var rule = await db.ScalarAsync<Guid>("select id from category_rules where user_id = $1 and origin = 'own' limit 1", CancellationToken.None, admin.Id);
        var category = await db.ScalarAsync<Guid>("select id from categories where user_id = $1 limit 1", CancellationToken.None, admin.Id);
        var cursor = Uri.EscapeDataString(Base.Core.Cursor.Encode("0", "0", Guid.Empty.ToString("N"), Guid.Empty.ToString("N")));
        // Vermögen (M6a): an asset with 30 values and a loan with a plan and 30 figures; the pages with an id of them
        await db.ExecAsync("insert into assets (id, user_id, kind, name, currency, created_at, updated_at) values ('00000000-0000-7000-8000-00000000a001', $1, 'real_estate', 'Wohnung', 'EUR', now(), now())", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into asset_valuations (id, user_id, asset_id, amount, valued_on, recorded_at, method) select gen_random_uuid(), $1, '00000000-0000-7000-8000-00000000a001', 200000 + g * 100, current_date - g, now(), 'manual' from generate_series(1, 30) g", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into loans (id, user_id, name, kind, currency, interest_rate, payment, cycle, first_payment_on, created_at, updated_at) values ('00000000-0000-7000-8000-00000000b001', $1, 'Baudarlehen', 'mortgage', 'EUR', 3.5, 900, 'monthly', current_date - 400, now(), now())", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into loan_balances (id, user_id, loan_id, as_of, amount, captured_at) select gen_random_uuid(), $1, '00000000-0000-7000-8000-00000000b001', current_date - g * 10, 150000 - g * 100, now() from generate_series(1, 30) g", CancellationToken.None, admin.Id);
        await db.ExecAsync("update assets set facts = '{\"usage\": \"let\", \"areaM2\": 80, \"purchaseCosts\": 20000}', purchase_price = 180000 where id = '00000000-0000-7000-8000-00000000a001'", CancellationToken.None);
        await db.ExecAsync("insert into asset_debts (user_id, asset_id, loan_id) values ($1, '00000000-0000-7000-8000-00000000a001', '00000000-0000-7000-8000-00000000b001')", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into asset_contracts (user_id, asset_id, contract_id) values ($1, '00000000-0000-7000-8000-00000000a001', '00000000-0000-7000-8000-00000000c001'), ($1, '00000000-0000-7000-8000-00000000a001', '00000000-0000-7000-8000-00000000c002')", CancellationToken.None, admin.Id);
        var valuation = await db.ScalarAsync<Guid>("select id from asset_valuations where user_id = $1 limit 1", CancellationToken.None, admin.Id);
        // ordered, so every run seeds the same cases
        // Steuern (M6c): 600 cases of the year with most outgoing bookings, a third of each status, and what the pages with an id of one of them ask for
        var taxYear = await db.ScalarAsync<int>("select extract(year from day)::int from bookings where user_id = $1 and status = 'booked' and amount < 0 and day is not null group by 1 order by count(*) desc, 1 desc limit 1", CancellationToken.None, admin.Id);
        await db.ExecAsync("insert into tax_candidates (id, user_id, tax_year, booking_id, tax_code, status, eligible_percent, source, confidence, reason, rule_version, created_at, updated_at) select gen_random_uuid(), $1, $2, id, 'spenden', case n % 3 when 0 then 'confirmed' when 1 then 'suggested' else 'rejected' end, 100, 'keyword', 0.6, 'donation_keyword', $3, now(), now() from (select id, row_number() over (order by day, id) n from bookings where user_id = $1 and status = 'booked' and amount < 0 and extract(year from day) = $2 order by day, id limit 600) b", CancellationToken.None, admin.Id, taxYear, Finance.Tax.GermanyTax.RuleVersion(taxYear));
        var taxCase = await db.ScalarAsync<Guid>("select id from tax_candidates where user_id = $1 and status = 'suggested' limit 1", CancellationToken.None, admin.Id);
        var taxBooking = await db.ScalarAsync<Guid>("select booking_id from tax_candidates where user_id = $1 and status = 'rejected' limit 1", CancellationToken.None, admin.Id);
        var taxGroup = System.Text.RegularExpressions.Regex.Match(await (await kit.Client.SendAsync(kit.Get("/tax/" + taxYear, admin.Token))).Content.ReadAsStringAsync(CancellationToken.None), "/tax/[0-9]+/group/[0-9a-f]+").Value;
        Assert.NotEmpty(taxGroup);
        string[] withIds =
        [
            "/analysis", "/analysis/flow", "/analysis/flow/p%3Dyear", "/analysis/flow/p%3Dyear?in=rest", "/analysis/flow/p%3Dyear?in=none", "/analysis/p%3Dquarter", "/analysis/p%3Dyear", "/analysis/p%3Dlast12", "/analysis/p%3Dcustom%26from%3D2026-01-01%26to%3D2026-06-30", "/analysis/p%3Dmonth%26col%3D" + collection.ToString("N"),
            "/tax", $"/tax/{taxYear}", $"/tax/{taxYear}?code=spenden", $"/tax/{taxYear}?status=rejected", $"/tax/{taxYear}/print", taxGroup, $"/tax/{taxYear}/add?q=Einkauf", $"/tax/{taxYear}/add/{taxBooking}", $"/tax/{taxYear}/check", $"/tax/{taxYear}/export",
            $"/tax/case/{taxCase}", $"/tax/{taxYear}/check/{Guid.NewGuid()}", $"/tax/{taxYear}/export/{Guid.NewGuid()}",
            $"/accounts/{account}", $"/accounts/{account}/edit", $"/accounts/{account}/details", $"/accounts/{account}/details?part=fetch", $"/accounts/{account}/balance", $"/accounts/{account}/delete", $"/accounts?after={cursor}",
            $"/bookings/{booking}", $"/bookings/{booking}?all=1", $"/bookings/{booking}/edit", $"/bookings/{booking}/category", $"/bookings/{booking}/split", $"/bookings/{booking}/collections", $"/bookings/{booking}/transfer", $"/bookings/{booking}/refund", $"/bookings/{pending}/delete",
            // the import (M2): its runs, the page of an upload that is no longer open (a plan that is gone), the question before a rollback, a job that is gone (its panel as a part and as the page of an export)
            "/settings/import", $"/settings/import/{upload}", $"/settings/import/runs/{run}/rollback", $"/jobs/panel?job={Guid.NewGuid()}", $"/settings/data/export/{Guid.NewGuid()}",
            $"/collections/{collection}", $"/collections/{collection}/edit", $"/collections/{collection}/delete", $"/collections/{collection}/add", $"/collections/{collection}/add?q=Einkauf",
            $"/merchants/{merchant}", $"/merchants/{merchant}/edit", $"/merchants/{merchant}/spelling", $"/merchants/{merchant}/proposals", $"/merchants/{merchant}/picture", $"/merchants/{merchant}/logo", $"/merchants/{merchant}/merge", $"/merchants/{merchant}/delete", "/merchants/common", "/merchants?q=Haendler",
            $"/rules/{rule}", $"/rules/{rule}/delete", $"/categories/{category}", $"/categories/{category}/edit", $"/categories/{category}/merge", $"/categories/{category}/delete", $"/rules/reapply/{Guid.NewGuid()}",
            "/contracts/00000000-0000-7000-8000-00000000c001", "/contracts/00000000-0000-7000-8000-00000000c001/delete", "/contracts/00000000-0000-7000-8000-00000000c001/cancel", "/budgets/00000000-0000-7000-8000-00000000d001", "/budgets/00000000-0000-7000-8000-00000000d001/scope/categories",
            "/budgets/00000000-0000-7000-8000-00000000d001/suggest", "/budgets/00000000-0000-7000-8000-00000000d001/delete", "/forecast", "/forecast?q=h%3D365", "/forecast?q=h%3D730", $"/bookings/{booking}/contract",
            "/wealth", "/wealth?range=all", "/wealth?range=3m", "/wealth/rates", "/wealth/assets/new", "/wealth/assets/new?kind=real_estate", "/wealth/assets/00000000-0000-7000-8000-00000000a001", "/wealth/assets/00000000-0000-7000-8000-00000000a001/value", "/wealth/assets/00000000-0000-7000-8000-00000000a001/edit",
            "/wealth/assets/00000000-0000-7000-8000-00000000a001/debts", "/wealth/assets/00000000-0000-7000-8000-00000000a001/contracts", "/wealth/assets/00000000-0000-7000-8000-00000000a001/delete", $"/wealth/assets/00000000-0000-7000-8000-00000000a001/valuations/{valuation}/delete",
            "/wealth/loans/new", "/wealth/loans/00000000-0000-7000-8000-00000000b001", "/wealth/loans/00000000-0000-7000-8000-00000000b001/figure",
            "/wealth/loans/00000000-0000-7000-8000-00000000b001/contract", "/wealth/loans/00000000-0000-7000-8000-00000000b001/delete",
            "/wealth/depots/00000000-0000-7000-8000-00000000e001", "/wealth/depots/00000000-0000-7000-8000-00000000e001?pw=all", "/wealth/depots/00000000-0000-7000-8000-00000000e001/index", "/wealth/prices", "/wealth/depots/00000000-0000-7000-8000-00000000e001/trades/new", $"/wealth/depots/00000000-0000-7000-8000-00000000e001/trades/00000000-0000-7000-8000-00000000e201", $"/wealth/depots/00000000-0000-7000-8000-00000000e001/trades/00000000-0000-7000-8000-00000000e201/delete",
            "/bookings?direction=out&from=2026-01-01&counted=1", "/overview?direction=out&from=2026-01-01&counted=1", "/overview?contractId=00000000-0000-7000-8000-00000000c001", "/overview?budget=00000000-0000-7000-8000-00000000d001", $"/bookings?accountId={account}&q=Einkauf&direction=out", $"/bookings/filter?accountId={account}&q=Einkauf&at=%2Faccounts%2F{account}",
        ];
        // the planner's figures for the rows just written, as autovacuum makes them on a running app: without them it takes the tables for nearly empty and
        // picks plans that pair every row with every row (the overview of a year's counted spending: 26 s on CI), a fault of the test, not of the page
        await db.ExecAsync("analyze", CancellationToken.None);
        var asked = 0;
        // the depot is seeded after the fixed addresses were asked; the start page is asked again at the end, with the full mix
        var depotSeeded = false;
        foreach (var route in routes.Concat(withIds))
        {
            if (!depotSeeded && withIds.Contains(route)) {
                depotSeeded = true;
            await db.ExecAsync("insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at) select '00000000-0000-7000-8000-00000000e001', $1, group_id, 'depot', 'Depot Test', 'Musterbank', 'EUR', 'manual', now(), now() from accounts where user_id = $1 limit 1", CancellationToken.None, admin.Id);
            await db.ExecAsync("insert into securities (id, user_id, isin, name, created_at) values ('00000000-0000-7000-8000-00000000e101', $1, 'DE000EXMPL01', 'Beispiel-ETF Eins', now()), ('00000000-0000-7000-8000-00000000e102', $1, 'DE000EXMPL02', 'Beispiel-ETF Zwei', now())", CancellationToken.None, admin.Id);
            await db.ExecAsync("insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, source, note, created_at) select gen_random_uuid(), $1, '00000000-0000-7000-8000-00000000e001', case when g % 2 = 0 then '00000000-0000-7000-8000-00000000e101'::uuid else '00000000-0000-7000-8000-00000000e102'::uuid end, 'buy', current_date - g, 1, 100, 100, 0, 0, 'EUR', 'manual', '', now() from generate_series(1, 300) g", CancellationToken.None, admin.Id);
            await db.ExecAsync("insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, source, note, created_at) values ('00000000-0000-7000-8000-00000000e201', $1, '00000000-0000-7000-8000-00000000e001', '00000000-0000-7000-8000-00000000e101', 'buy', current_date - 400, 1, 100, 100, 0, 0, 'EUR', 'manual', '', now())", CancellationToken.None, admin.Id);
            }
            var response = await kit.Client.SendAsync(kit.Get(route, admin.Token));
            if (response.StatusCode != HttpStatusCode.OK) { Assert.False(withIds.Contains(route), $"{route} answered {(int)response.StatusCode}"); continue; }       // an address that only takes a form (a post) or leads on: the walkthrough sees it
            asked++;
            var counts = Counts().Match(response.Headers.GetValues("X-Base-Counts").Single());
            var budget = Budget().Match(response.Headers.GetValues("X-Base-Budget").Single());
            Assert.True(counts.Success && budget.Success, $"{route}: X-Base-Counts or X-Base-Budget is missing");
            if (int.Parse(counts.Groups[1].Value) > int.Parse(budget.Groups[1].Value)) Over($"{route}: {counts.Groups[1]} service calls, budget {budget.Groups[1]}");
            if (int.Parse(counts.Groups[2].Value) > int.Parse(budget.Groups[2].Value)) Over($"{route}: {counts.Groups[2]} trips to the database, budget {budget.Groups[2]}");
            if (int.Parse(counts.Groups[4].Value) > int.Parse(budget.Groups[3].Value) * 1000) Over($"{route}: {counts.Groups[4]} bytes of HTML, budget {budget.Groups[3]} kB");
        }
        Assert.True(asked > 0, "no page answered 200: the test asked nothing");

        // the start page with a person's mix: three depots with trades and the bank's report, a loan account and a second name. What it reads must not grow with every depot
        var group = await db.ScalarAsync<Guid>("select group_id from accounts where user_id = $1 limit 1", CancellationToken.None, admin.Id);
        for (var n = 1; n <= 3; n++)
        {
            var (depot, snapshot) = (Guid.Parse($"00000000-0000-7000-8000-00000000e00{n}"), Guid.CreateVersion7());
            if (n > 1)
            {
                await db.ExecAsync("insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at) values ($2, $1, $3, 'depot', 'Depot Test', 'Musterbank', 'EUR', 'manual', now(), now())", CancellationToken.None, admin.Id, depot, group);
                await db.ExecAsync("insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, source, note, created_at) select gen_random_uuid(), $1, $2, '00000000-0000-7000-8000-00000000e101', 'buy', current_date - g, 1, 100, 100, 0, 0, 'EUR', 'manual', '', now() from generate_series(1, 100) g", CancellationToken.None, admin.Id, depot);
            }
            await db.ExecAsync("insert into depot_snapshots (id, user_id, account_id, as_of, captured_at) values ($3, $1, $2, current_date - 1, now())", CancellationToken.None, admin.Id, depot, snapshot);
            await db.ExecAsync("insert into depot_snapshot_positions (snapshot_id, user_id, security_id, quantity) select $2, $1, id, 60 from securities where user_id = $1", CancellationToken.None, admin.Id, snapshot);
        }
        await db.ExecAsync("insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, created_at, updated_at) values (gen_random_uuid(), $1, $2, 'loan', 'Darlehenskonto', 'Musterbank', 'EUR', 'manual', now(), now()), (gen_random_uuid(), $1, $2, 'savings', 'Konto 1', 'Musterbank', 'EUR', 'manual', now(), now())", CancellationToken.None, admin.Id, group);
        await db.ExecAsync("analyze", CancellationToken.None);
        var start = await kit.Client.SendAsync(kit.Get("/", admin.Token));
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var (made, allowed) = (Counts().Match(start.Headers.GetValues("X-Base-Counts").Single()), Budget().Match(start.Headers.GetValues("X-Base-Budget").Single()));
        if (int.Parse(made.Groups[2].Value) > int.Parse(allowed.Groups[2].Value)) Over($"/ with several depots: {made.Groups[2]} trips to the database, budget {allowed.Groups[2]}");
    }

    /// <summary>The trips to the database a page says it made (<c>X-Base-Counts</c>).</summary>
    internal static int TripsOf(string counts) => int.Parse(Counts().Match(counts).Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
}
