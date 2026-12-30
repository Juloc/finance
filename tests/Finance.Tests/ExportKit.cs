using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>What the export tests share: a person with one of every kind of row, the export as bytes, the restore calls, a ZIP made by hand, and the erasing of a person's rows (as the base's deletion would).</summary>
internal static class ExportKit
{
    public const string Canary = "CANARY-SECRET-4711";

    /// <summary>An export as a person gets it: the service starts the job, the job ends, and the file is fetched from the one address that answers it (ExportFilePage), once.</summary>
    public static async Task<byte[]> ExportAsync(this FinanceApp app, Person p, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var (status, body) = await p.Post("/api/export");
        if (status != HttpStatusCode.OK) { Assert.Equal(expect, status); return []; }
        var id = body.GetProperty("id").GetGuid();
        await app.JobEndedAsync(p, id);
        var res = await p.SendRawAsync(Person.Request(HttpMethod.Get, $"/settings/data/export/{id}/file", null, p.Cookie));
        Assert.Equal(expect, res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync();
    }

    /// <summary>The job of the person has ended (the page shows its progress until then).</summary>
    public static async Task<JsonElement> JobEndedAsync(this FinanceApp app, Person p, Guid id)
    {
        var until = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < until)
        {
            var job = await p.OkAsync(p.Get($"/api/jobs/{id}"));
            if (job.GetProperty("state").GetString() != "running") return job;
            await Task.Delay(20);
        }
        throw new TimeoutException("A job did not end in five minutes.");
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> RestoreAsync(this FinanceApp app, Person p, byte[] zip, string route)
    {
        return await p.Post("/api/export/import/" + route, new RestoreBody(zip));
    }

    public static async Task<JsonElement> PlanAsync(this FinanceApp app, Person p, byte[] zip) => await p.OkAsync(Task.FromResult(await app.RestoreAsync(p, zip, "plan")));

    public static async Task<JsonElement> ApplyAsync(this FinanceApp app, Person p, byte[] zip)
    {
        var plan = await app.PlanAsync(p, zip);
        return await p.OkAsync(Task.FromResult(await app.RestoreAsync(p, zip, "apply?digest=" + plan.GetProperty("digest").GetString())));
    }

    public static JsonElement Kind(this JsonElement plan, string kind) => plan.GetProperty("kinds").EnumerateArray().Single(k => k.GetProperty("kind").GetString() == kind);

    public static Dictionary<string, byte[]> Unzip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); });
    }

    public static string[] Lines(this Dictionary<string, byte[]> zip, string name) => Encoding.UTF8.GetString(zip[name]).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A ZIP of the given parts with a manifest that lists them with their true hashes (or the given manifest text).</summary>
    public static byte[] Zip(Dictionary<string, byte[]> parts, int version = 1, string format = "finanzen-export", string? manifest = null, bool noManifest = false)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in parts) { using var s = zip.CreateEntry(name).Open(); s.Write(bytes); }
            if (!noManifest)
            {
                var files = parts.Select(p => new { name = p.Key, kind = "x", rows = 1, sha256 = Convert.ToHexStringLower(SHA256.HashData(p.Value)) });
                using var s = zip.CreateEntry("manifest.json").Open();
                s.Write(Encoding.UTF8.GetBytes(manifest ?? JsonSerializer.Serialize(new { format, version, app = "finance", appVersion = "x", createdAt = "2026-11-30T00:00:00Z", files })));
            }
        }
        return ms.ToArray();
    }

    /// <summary>The export of a person as a ZIP whose one data file was replaced, with the manifest made again (so only the content differs).</summary>
    public static byte[] With(Dictionary<string, byte[]> parts, string name, string text)
    {
        var copy = parts.Where(p => p.Key != "manifest.json").ToDictionary(p => p.Key, p => p.Value);
        copy[name] = Encoding.UTF8.GetBytes(text);
        var files = copy.Select(p => new { name = p.Key, kind = "x", rows = 1, sha256 = Convert.ToHexStringLower(SHA256.HashData(p.Value)) });
        return Zip(copy, manifest: JsonSerializer.Serialize(new { format = "finanzen-export", version = 1, app = "finance", appVersion = "x", createdAt = "2026-11-30T00:00:00Z", files }));
    }

    /// <summary>Everything of a person is gone, as the base's deletion of the data of one person would do it (the pointers that restrict go first).</summary>
    public static async Task EraseAsync(this FinanceApp app, Guid id)
    {
        foreach (var table in new[] { "budgets", "accounts", "securities", "contracts", "loans", "assets", "category_rules", "categories", "merchants", "collections", "account_groups", "category_seeds", "transfer_rules",
                                      "net_worth_parts", "import_runs", "contract_dismissals", "hint_answers", "user_settings", "app_audit", "tax_mappings", "tax_settings", "savings_goals", "planned_payments", "contract_changes_ahead", "card_statements", "card_statement_rows", "asset_contracts", "transfer_plans", "transfer_plan_parts" })
            await app.Db.ExecAsync($"delete from {table} where user_id = $1", CancellationToken.None, id);
    }

    /// <summary>One of everything, invented: accounts in two groups and currencies, bookings with notes, categories, a split, a transfer pair, a refund, a collection, a contract, a budget, a rule, a merchant with a picture, a loan, an asset, a depot.</summary>
    public static async Task<Guid> WorldAsync(this FinanceApp app, Person p, string tag = "")
    {
        var db = app.Db;
        var ct = CancellationToken.None;
        var group = (await p.OkAsync(p.Post("/api/groups", new { name = "Gruppe Beispiel" + tag }))).GetProperty("id").GetGuid();
        var a1 = await p.AccountAsync("Giro Beispiel" + tag, groupId: group);
        var a2 = await p.AccountAsync("Spar Beispiel" + tag);
        var usd = await p.AccountAsync("Dollar Beispiel" + tag, "USD");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Kiosk Beispiel" + tag }))).GetProperty("merchant").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await p.PutBytesAsync($"/api/merchants/{merchant}/picture", Images.RealPng(64))).StatusCode);
        var b1 = await p.BookingAsync(a1, "2026-11-01", -12.30m, "Kiosk Beispiel" + tag);
        await p.OkAsync(p.Put($"/api/bookings/{b1}", new { note = "Notiz mit Umlaut äöü", isIgnored = false }));
        await p.OkAsync(p.Put($"/api/bookings/{b1}/category", new { categoryId = tree["food"] }));
        var b2 = await p.BookingAsync(a1, "2026-10-05", -10m, "Einkauf Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{b2}/lines", new { lines = new object[] { new { amount = -4m, categoryId = tree["leisure"], note = "Spiel" }, new { amount = -6m, note = "" } } }));
        var out1 = await p.BookingAsync(a1, "2026-10-10", -100m, "Umbuchung Beispiel");
        var in1 = await p.BookingAsync(a2, "2026-10-10", 100m, "Umbuchung Beispiel");
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = out1, secondId = in1 }));
        var spend = await p.BookingAsync(a1, "2026-09-01", -30m, "Laden Beispiel");
        var back = await p.BookingAsync(a1, "2026-09-05", 30m, "Laden Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{back}/refund-of", new { id = spend }));
        var plus = await p.BookingAsync(usd, "2026-11-02", 5.5m, "Dollar Beispiel");
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streaming Beispiel" + tag, amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = "2026-09-09", autoRenews = true, renewMonths = 12 }))).GetProperty("id").GetGuid();
        var paid = await p.BookingAsync(a1, "2026-09-09", -9.99m, "Streaming Beispiel" + tag);
        await p.DoneAsync(p.Put($"/api/bookings/{paid}/contract", new { contractId = contract }));
        var collection = (await p.OkAsync(p.Post("/api/collections", new { name = "Reise Beispiel" + tag }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids = new[] { b1 } }));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen Beispiel" + tag, amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = tree["food"], includeChildren = true } }, accounts = new[] { a1 } }));
        await p.OkAsync(p.Post($"/api/accounts/{a1}/balances", new { amount = 500.5m, currency = "EUR", asOf = "2026-11-01" }));
        // a tax case, made by hand, with a share and a note, and what it taught: the kinds tax_candidates and tax_mappings travel with the rest
        var taxCase = (await p.OkAsync(p.Post("/api/tax/candidates", new { bookingId = b1, taxCode = "werbungskosten.fachliteratur", eligiblePercent = 100 }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Put($"/api/tax/candidates/{taxCase}", new { status = "confirmed", eligiblePercent = 60.5m, note = "Notiz Steuer", learn = true }));
        await p.OkAsync(p.Put("/api/tax/settings", new { autoSuggest = false }));        // the switch travels too (tax_settings is a kind)
        await db.ExecAsync("update bookings set raw = convert_to($2, 'UTF8'), counter_iban_token = convert_to($2, 'UTF8') where id = $1", ct, b1, Canary);
        await db.ExecAsync("update accounts set iban_token = convert_to($2, 'UTF8'), iban_last4 = '3000' where id = $1", ct, a1, Canary);
        await db.ExecAsync("insert into category_rules (id, user_id, origin, match_field, match_mode, pattern, iban_token, iban_last4, category_id, created_at, updated_at) values (gen_random_uuid(), $1, 'own', 'iban', 'equals', '', convert_to($2, 'UTF8'), '3000', $3, now(), now())", ct, p.Id, Canary, tree["food"]);
        await db.ExecAsync("insert into bank_profiles (user_id, app_id, private_key, environment, active, verified_at, created_at, updated_at) values ($1, 'app', convert_to($2, 'UTF8'), 'sandbox', true, now(), now(), now())", ct, p.Id, Canary);
        var loan = Guid.NewGuid();
        await db.ExecAsync("insert into loans (id, user_id, name, kind, currency, interest_rate, payment, cycle, first_payment_on, created_at, updated_at) values ($1, $2, 'Kredit Beispiel', 'installment', 'EUR', 3.5, 200, 'monthly', '2026-01-01', now(), now())", ct, loan, p.Id);
        await db.ExecAsync("insert into loan_balances (id, user_id, loan_id, as_of, amount, captured_at) values (gen_random_uuid(), $1, $2, '2026-10-01', 4000.00, now())", ct, p.Id, loan);
        var asset = Guid.NewGuid();
        await db.ExecAsync("insert into assets (id, user_id, kind, name, currency, facts, created_at, updated_at) values ($1, $2, 'vehicle', 'Auto Beispiel', 'EUR', '{\"plate\": \"X 1\"}', now(), now())", ct, asset, p.Id);
        await db.ExecAsync("insert into asset_valuations (id, user_id, asset_id, amount, valued_on, recorded_at, method) values (gen_random_uuid(), $1, $2, 9000, '2026-10-01', now(), 'manual')", ct, p.Id, asset);
        await db.ExecAsync("insert into asset_debts (user_id, asset_id, loan_id) values ($1, $2, $3)", ct, p.Id, asset, loan);
        await db.ExecAsync("insert into asset_contracts (user_id, asset_id, contract_id) values ($1, $2, $3)", ct, p.Id, asset, contract);
        var depot = await db.ScalarAsync<Guid>("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values (gen_random_uuid(), $1, 'depot', 'Depot Beispiel', 'EUR', 'manual', now(), now()) returning id", ct, p.Id);
        var security = Guid.NewGuid();
        await db.ExecAsync("insert into securities (id, user_id, isin, name, created_at) values ($1, $2, 'DE0000000001', 'Wert Beispiel', now())", ct, security, p.Id);
        await db.ExecAsync("insert into security_prices (user_id, security_id, day, source, price, currency) values ($1, $2, '2026-11-01', 'manual', 12.5, 'EUR')", ct, p.Id, security);
        await db.ExecAsync("insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, currency, source, created_at) values (gen_random_uuid(), $1, $2, $3, 'buy', '2026-10-02', 4, 10, 40, 'EUR', 'manual', now())", ct, p.Id, depot, security);
        var goal = Guid.NewGuid();
        await db.ExecAsync("insert into savings_goals (id, user_id, name, target, currency, saved, due, created_at, updated_at) values ($1, $2, 'Ziel Beispiel', 1500.00, 'EUR', 250.50, '2027-06-01', now(), now())", ct, goal, p.Id);
        await db.ExecAsync("insert into savings_goal_steps (id, user_id, goal_id, at, saved) values (gen_random_uuid(), $1, $2, now() - interval '40 days', 100.00), (gen_random_uuid(), $1, $2, now(), 250.50)", ct, p.Id, goal);
        await db.ExecAsync("update budgets set rest_goal_id = $2, rest_since = '2026-10-01' where user_id = $1", ct, p.Id, goal);
        await db.ExecAsync("insert into budget_rests (user_id, budget_id, period_start, goal_id, amount, at) select $1, id, '2026-10-01', $2, 20.50, now() from budgets where user_id = $1", ct, p.Id, goal);
        await db.ExecAsync("insert into planned_payments (id, user_id, direction, amount, currency, is_about, planned_month, name, account_id, category_id, contract_id, note, created_at, updated_at) values (gen_random_uuid(), $1, 'income', 300, 'EUR', true, '2027-03-01', 'Rückzahlung Beispiel', $2, $3, $4, 'Notiz', now(), now())", ct, p.Id, a1, tree["food"], contract);
        await db.ExecAsync("insert into contract_changes_ahead (id, user_id, contract_id, day, amount, created_at, updated_at) values (gen_random_uuid(), $1, $2, '2027-04-09', 12.99, now(), now())", ct, p.Id, contract);
        var statement = Guid.NewGuid();
        await db.ExecAsync("insert into card_statements (id, user_id, account_id, starts_on, ends_on, currency, owed_before, owed_after, debit_on, debit_amount, debit_last4, read_at) values ($1, $2, $3, '2026-09-24', '2026-10-23', 'EUR', -300, -240.50, '2026-11-02', 60.50, '2051', now())", ct, statement, p.Id, a1);
        await db.ExecAsync("insert into card_statement_rows (user_id, statement_id, sort, kind, merchant, amount, paid, months, day, interest) values ($1, $2, 0, 'rate', 'MOEBELHAUS BEISPIEL', 40.25, 3, 12, null, 0), ($1, $2, 1, 'start', 'LAMPENLADEN BEISPIEL', 90, null, 3, '2026-10-20', 0)", ct, p.Id, statement);
        var moving = Guid.NewGuid();
        await db.ExecAsync("insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, income_contract_id, delay_days, starts_on, keep_amount, keep_contracts, created_at, updated_at) values ($1, $2, 'Verteilen Beispiel', $3, 'EUR', 'after_income', null, 2, '2026-10-01', 50, true, now(), now())", ct, moving, p.Id, a1);
        await db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount) values ($1, $2, 0, $3, 'EUR', 'fixed', 25)", ct, p.Id, moving, depot);
        await db.ExecAsync("insert into net_worth_parts (user_id, day, kind, account_id, currency, amount, captured_at) values ($1, '2026-11-01', 'account', $2, 'EUR', 500.50, now())", ct, p.Id, a1);
        return a1;
    }
}

internal static class ExportKit2
{
    /// <summary>The first person's rows are gone, then the work runs (a restore into somebody else).</summary>
    public static async Task<T> EraseThenAsync<T>(this FinanceApp app, Guid id, Func<Task<T>> work)
    {
        await app.EraseAsync(id);
        return await work();
    }
}
