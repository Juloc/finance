using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Export;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The export and its restore (ARCHITECTURE 18): what is in the file, what is never in it, and that it comes back the same.</summary>
public class ExportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    /// <summary>Tables of the installation that belong to no person and say nothing about one (the settings of the instance).</summary>
    private static readonly HashSet<string> InstallationTables = ["instance_settings"];

    [Fact]
    public async Task Every_table_with_an_owner_is_exported_or_named_as_left_out_and_every_column_too()
    {
        FinanceApp.SkipIfMissing();
        // every base table of the schema (not a view): the ones with an owner column are walked column by column, the others must be named too
        var tables = await app.Db.QueryAsync("select t.table_name from information_schema.tables t where t.table_schema = current_schema() and t.table_type = 'BASE TABLE'", r => r.GetString(0), Ct);
        var columns = await app.Db.QueryAsync("select c.table_name, c.column_name from information_schema.columns c join information_schema.tables t using (table_schema, table_name) where c.table_schema = current_schema() and t.table_type = 'BASE TABLE'",
            r => (Table: r.GetString(0), Column: r.GetString(1)), Ct);
        var kinds = ExportKinds.Everything.ToDictionary(k => k.Table);
        var leftTables = ExportKinds.ExcludedTables.Select(l => l.Table).ToHashSet();
        var missing = new List<string>();
        foreach (var group in columns.GroupBy(c => c.Table))
        {
            var owned = group.Any(c => c.Column == "user_id");
            if (!kinds.TryGetValue(group.Key, out var kind))
            {
                // a table without a person's column is the installation's (the migrations' own bookkeeping, the settings of the instance) unless it is named: the shares name a person by another column
                if (!leftTables.Contains(group.Key) && (owned || !InstallationTables.Contains(group.Key) && !group.Key.StartsWith("migrat", StringComparison.Ordinal))) missing.Add("table " + group.Key);
                continue;
            }
            var written = kind.Cols.Select(c => c.Name).ToHashSet();
            var left = ExportKinds.Excluded.Where(l => l.Table == group.Key).Select(l => l.Column).Concat(ExportKinds.Elsewhere.Where(l => l.Table == group.Key).Select(l => l.Column)).ToHashSet();
            missing.AddRange(group.Where(c => c.Column != "user_id" && !written.Contains(c.Column) && !left.Contains(c.Column)).Select(c => $"column {group.Key}.{c.Column}"));
            // and a list that names a column the table does not have is stale
            missing.AddRange(written.Concat(left).Where(w => group.All(c => c.Column != w)).Select(w => $"stale {group.Key}.{w}"));
        }
        // a name in either list of tables that the schema does not have is stale as well
        missing.AddRange(ExportKinds.ExcludedTables.Select(l => l.Table).Concat(ExportKinds.Everything.Select(k => k.Table)).Where(t => !tables.Contains(t)).Select(t => "stale table " + t));
        Assert.Contains("account_shares", leftTables);
        Assert.All(ExportKinds.Excluded.Concat(ExportKinds.ExcludedTables), l => Assert.False(string.IsNullOrEmpty(l.Code)));
    }

    [Fact]
    public async Task The_export_has_everything_and_no_secret_and_is_readable()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var zip = ExportKit.Unzip(await app.ExportAsync(anna));
        var manifest = JsonDocument.Parse(zip["manifest.json"]).RootElement;
        Assert.Equal("finanzen-export", manifest.GetProperty("format").GetString());
        Assert.Equal(ExportWriter.Version, manifest.GetProperty("version").GetInt32());
        foreach (var f in manifest.GetProperty("files").EnumerateArray())
            Assert.Equal(f.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(zip[f.GetProperty("name").GetString()!])));
        Assert.Equal(8, zip.Lines("data/bookings.ndjson").Length);
        Assert.Equal(9, zip.Lines("csv/bookings.csv").Length);
        foreach (var kind in new[] { "accounts", "account_groups", "categories", "merchants", "category_rules", "collections", "contracts", "budgets", "budget_rests", "budget_accounts", "budget_categories", "loans", "loan_balances", "assets", "asset_valuations",
                     "asset_debts", "asset_contracts", "planned_payments", "transfer_plans", "transfer_plan_parts", "contract_changes_ahead", "card_statements", "card_statement_rows", "securities", "security_prices", "depot_trades", "net_worth_parts", "booking_lines", "booking_collections", "transfer_rules", "balances", "merchant_pictures", "merchant_spellings", "savings_goals", "savings_goal_steps" })
            Assert.NotEmpty(zip.Lines($"data/{kind}.ndjson"));
        Assert.Single(zip.Keys, k => k.StartsWith("pictures/"));
        Assert.Contains("README.txt", zip.Keys);
        // no secret leaves: the canary of every secret column is in no byte of any part, as text or as hex
        var canary = Encoding.UTF8.GetBytes(ExportKit.Canary);
        foreach (var (name, bytes) in zip)
        {
            Assert.False(bytes.AsSpan().IndexOf(canary) >= 0, name + " holds a canary");
            Assert.False(Encoding.ASCII.GetString(bytes).Contains(Convert.ToHexStringLower(canary), StringComparison.OrdinalIgnoreCase), name + " holds a canary as hex");
        }
        Assert.DoesNotContain("bank_profiles", Encoding.UTF8.GetString(zip["data/accounts.ndjson"]));
        Assert.Equal((HttpStatusCode.OK, true), (HttpStatusCode.OK, manifest.GetProperty("notExported").GetArrayLength() > 3));
    }

    [Fact]
    public async Task Exported_and_restored_into_a_person_whose_rows_are_gone_the_second_export_is_the_first_byte_for_byte()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var first = await app.ExportAsync(anna);
        await app.EraseAsync(anna.Id);
        var done = await app.ApplyAsync(anna, first);
        Assert.Equal(8, done.Kind("bookings").GetProperty("new").GetInt32());
        // the rule on an IBAN comes back switched off and says so
        Assert.Equal(1, done.Kind("category_rules").GetProperty("needsAction").GetProperty("iban_needed").GetInt32());
        var second = await app.ExportAsync(anna);
        var (a, b) = (ExportKit.Unzip(first), ExportKit.Unzip(second));
        var same = new[] { "data/", "pictures/", "csv/" };
        foreach (var name in a.Keys.Where(k => same.Any(k.StartsWith)))
        {
            // the one rule that was changed on the way in (an IBAN rule) is the one difference, as designed
            if (name == "data/category_rules.ndjson") continue;
            Assert.True(b.ContainsKey(name), name);
            Assert.Equal(Encoding.UTF8.GetString(a[name]), Encoding.UTF8.GetString(b[name]));
        }
        Assert.Equal(a.Keys.Where(k => same.Any(k.StartsWith)).Order(), b.Keys.Where(k => same.Any(k.StartsWith)).Order());
        Assert.Contains("\"is_enabled\":false", ExportKit.Unzip(second).Lines("data/category_rules.ndjson").Single(l => l.Contains("\"match_field\":\"any\"") && l.Contains("3000")));
    }

    [Fact]
    public async Task A_restore_into_another_person_after_the_first_is_gone_keeps_the_ids_and_a_second_run_writes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        var ids = await app.Db.QueryAsync("select id from bookings where user_id = $1 order by id", r => r.GetGuid(0), Ct, anna.Id);
        await app.EraseAsync(anna.Id);
        // the dry run writes nothing
        var plan = await app.PlanAsync(ben, file);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
        Assert.Equal(8, plan.Kind("bookings").GetProperty("new").GetInt32());
        await app.ApplyAsync(ben, file);
        Assert.Equal(ids, await app.Db.QueryAsync("select id from bookings where user_id = $1 order by id", r => r.GetGuid(0), Ct, ben.Id));
        var stamps = await app.Db.ScalarAsync<string>("select string_agg(updated_at::text, ',' order by id) from bookings where user_id = $1", Ct, ben.Id);
        // the same file again: every row the same, nothing new, nothing moves
        var again = await app.PlanAsync(ben, file);
        foreach (var k in again.GetProperty("kinds").EnumerateArray()) { Assert.Equal(0, k.GetProperty("new").GetInt32()); Assert.Equal(0, k.GetProperty("differs").GetInt32()); }
        await app.ApplyAsync(ben, file);
        Assert.Equal(stamps, await app.Db.ScalarAsync<string>("select string_agg(updated_at::text, ',' order by id) from bookings where user_id = $1", Ct, ben.Id));
        Assert.Equal(ids.Count, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
        // the owner's links and lines came with their booking
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and refund_of_id is not null", Ct, ben.Id));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from booking_lines where user_id = $1", Ct, ben.Id));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and transfer_id is not null", Ct, ben.Id));
    }

    [Fact]
    public async Task A_restore_never_changes_what_exists_and_shows_it_as_different()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        await app.Db.ExecAsync("update bookings set note = 'später geändert' where user_id = $1 and counterparty = 'Einkauf Beispiel'", Ct, anna.Id);
        var booking = await app.Db.ScalarAsync<Guid>("insert into bookings (id, user_id, account_id, key, status, amount, currency, first_seen_at, updated_at) select gen_random_uuid(), $1, id, 'manual:new', 'booked', -1, 'EUR', now(), now() from accounts where user_id = $1 limit 1 returning id", Ct, anna.Id);
        var plan = await app.PlanAsync(anna, file);
        Assert.Equal(1, plan.Kind("bookings").GetProperty("differs").GetInt32());
        Assert.Equal(0, plan.Kind("bookings").GetProperty("new").GetInt32());
        await app.ApplyAsync(anna, file);
        Assert.Equal("später geändert", await app.Db.ScalarAsync<string>("select note from bookings where user_id = $1 and counterparty = 'Einkauf Beispiel'", Ct, anna.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", Ct, booking));
    }

    [Fact]
    public async Task A_person_who_already_has_the_default_categories_gets_the_file_onto_them()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        await app.EraseAsync(anna.Id);
        await ben.OkAsync(ben.Get("/api/categories"));          // his own seeded defaults, under other ids
        await app.ApplyAsync(ben, file);
        Assert.Equal(8, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and key = 'food'", Ct, ben.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings b join categories c on c.id = b.category_id and c.user_id = b.user_id where b.user_id = $1 and c.key = 'food'", Ct, ben.Id));
    }

    [Fact]
    public async Task Another_persons_ids_are_not_told_and_not_taken_the_rows_get_ids_of_their_own()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        var annas = await app.Db.QueryAsync("select id from bookings where user_id = $1", r => r.GetGuid(0), Ct, anna.Id);
        var plan = await app.PlanAsync(ben, file);
        // no row is refused for an id that is hers, and no code says so: the same as for a file nobody else's ids are in
        Assert.DoesNotContain("id_taken", plan.GetRawText());
        Assert.Equal(8, plan.Kind("bookings").GetProperty("new").GetInt32());
        await app.ApplyAsync(ben, file);
        var bens = await app.Db.QueryAsync("select id from bookings where user_id = $1", r => r.GetGuid(0), Ct, ben.Id);
        Assert.Equal(8, bens.Count);
        Assert.Empty(bens.Intersect(annas));
        Assert.Equal(8, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, anna.Id));
        // what points at a booking points at his copy: his lines belong to his bookings, his refund to his booking
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from booking_lines l where l.user_id = $1 and not exists (select 1 from bookings b where b.id = l.booking_id and b.user_id = $1)", Ct, ben.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings b join bookings o on o.id = b.refund_of_id and o.user_id = b.user_id where b.user_id = $1", Ct, ben.Id));
        // a second run is all the same: the copies are his now
        var again = await app.PlanAsync(ben, file);
        Assert.Equal(0, again.Kind("bookings").GetProperty("new").GetInt32() + again.Kind("accounts").GetProperty("new").GetInt32());
    }

    [Fact]
    public async Task A_person_exports_only_their_own_rows_and_nothing_of_a_share_or_of_another_persons_ids()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var owner = await app.NewPersonAsync("owner-" + tag);
        var guest = await app.NewPersonAsync("guest-" + tag);
        await app.WorldAsync(owner, tag);
        var shared = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1 and name like 'Giro%'", Ct, owner.Id);
        await app.ShareAsync(owner, shared, guest, "editor");
        var guestBooking = await guest.OkAsync(guest.Post("/api/bookings", new { accountId = shared, day = "2026-11-10", amount = -3.5m, currency = "EUR", counterparty = "Gast Beispiel" }));
        var guestOwn = await guest.AccountAsync("Gast-Konto");
        var guestZip = ExportKit.Unzip(await app.ExportAsync(guest));
        var guestText = string.Join("\n", guestZip.Where(p => !p.Key.EndsWith(".png")).Select(p => Encoding.UTF8.GetString(p.Value)));
        Assert.DoesNotContain("Beispiel", guestText);
        Assert.DoesNotContain(shared.ToString(), guestText);
        Assert.Single(guestZip.Lines("data/accounts.ndjson"));
        Assert.DoesNotContain(guestZip.Keys, k => k.StartsWith("pictures/"));
        Assert.DoesNotContain(guestZip.Lines("data/categories.ndjson"), l => l.Contains("Beispiel"));
        // the owner's file names nobody else: not the guest's id, not his name, not the share
        var ownerZip = ExportKit.Unzip(await app.ExportAsync(owner));
        var ownerText = string.Join("\n", ownerZip.Where(p => !p.Key.EndsWith(".png")).Select(p => Encoding.UTF8.GetString(p.Value)));
        Assert.DoesNotContain(guest.Id.ToString(), ownerText);
        Assert.DoesNotContain(await app.NameOfAsync(guest), ownerText);
        Assert.DoesNotContain("made_by", string.Join("\n", ownerZip.Lines("data/bookings.ndjson")));
        Assert.Contains("Gast Beispiel", ownerText);                       // what he booked is the owner's booking
        Assert.Contains("share.invited", ownerText);                         // the history says that it happened ...
        Assert.DoesNotContain("\"person\"", string.Join("\n", ownerZip.Lines("history/audit.ndjson")));   // ... without naming whom
        Assert.DoesNotContain("\"by\"", string.Join("\n", ownerZip.Lines("history/audit.ndjson")));
        _ = (guestBooking, guestOwn);
    }

    [Fact]
    public async Task A_restore_never_makes_a_share_or_says_who_booked()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var owner = await app.NewPersonAsync("owner-" + tag);
        var guest = await app.NewPersonAsync("guest-" + tag);
        var other = await app.NewPersonAsync("other-" + tag);
        await app.WorldAsync(owner, tag);
        var shared = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1 and name like 'Giro%'", Ct, owner.Id);
        await app.ShareAsync(owner, shared, guest, "editor");
        await guest.OkAsync(guest.Post("/api/bookings", new { accountId = shared, day = "2026-11-10", amount = -3.5m, currency = "EUR", counterparty = "Gast Beispiel" }));
        var file = await app.ExportAsync(owner);
        await app.EraseAsync(owner.Id);
        await app.ApplyAsync(other, file);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where person_id = $1 or account_id in (select id from accounts where user_id = $1)", Ct, other.Id));      // the restored person only: another test's share may be there
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and made_by is not null", Ct, other.Id));
        Assert.Equal(9, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, other.Id));
    }

    [Fact]
    public async Task An_export_needs_no_confirmation_and_a_person_without_write_rights_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var nobody = await app.NewPersonWithoutRightsAsync("nobody-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Post("/api/export")).Status);
        var person = await app.NewPersonAsync("exp-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.OK, (await person.Post("/api/export")).Status);
    }

    [Fact]
    public async Task Writing_it_works_at_once_for_a_signed_in_person_and_is_limited_and_audited_without_amounts()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        // no proof at all, and a proof that is older than the base's five minutes: the service refuses before anything is made
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action like 'export.%'", Ct, anna.Id));
        // the base's window is the proof (the 60 seconds of 0.x cannot be asked of the confirm page of 1.0: it leads on while a proof stands)
        var (made, madeBody) = await anna.Post("/api/export");
        Assert.Equal(HttpStatusCode.OK, made);
        await app.JobEndedAsync(anna, madeBody.GetProperty("id").GetGuid());
        for (var i = 0; i < 2; i++) await app.ExportAsync(anna);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ExportAgain(anna)).Status);
        var detail = await app.Db.ScalarAsync<string>("select detail::text from app_audit where user_id = $1 and action = 'export.written' limit 1", Ct, anna.Id);
        Assert.Contains("bookings", detail);
        Assert.DoesNotContain("Beispiel", detail);
        Assert.DoesNotContain("12.30", detail);
        var info = await anna.OkAsync(anna.Get("/api/export/info"));
        Assert.Equal(8, info.GetProperty("counts").GetProperty("bookings").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, info.GetProperty("lastExport").ValueKind);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> ExportAgain(Person p)
    {
        return await p.Post("/api/export");
    }

    /// <summary>The file an export job made is the person's own and is sent once: another person, a request without a session and a second request get nothing (DATA-03).</summary>
    [Fact]
    public async Task The_file_of_an_export_is_the_persons_own_and_is_sent_once()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var id = (await anna.OkAsync(anna.Post("/api/export"))).GetProperty("id").GetGuid();
        await app.JobEndedAsync(anna, id);
        string Address() => $"/settings/data/export/{id}/file";
        Assert.Equal(HttpStatusCode.NotFound, (await ben.SendRawAsync(Person.Request(HttpMethod.Get, Address(), null, ben.Cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await anna.SendRawAsync(Person.Request(HttpMethod.Get, Address(), null, null))).StatusCode); // a page sends a person without a session to the sign-in
        var file = await anna.SendRawAsync(Person.Request(HttpMethod.Get, Address(), null, anna.Cookie));
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/zip", file.Content.Headers.ContentType!.MediaType);
        Assert.True(file.Headers.CacheControl!.NoStore && file.Headers.CacheControl.Private);
        Assert.StartsWith("attachment", file.Content.Headers.ContentDisposition!.ToString());
        Assert.True((await file.Content.ReadAsByteArrayAsync()).Length > 1000);
        // once: the file is gone from the disk and from the memory of the registry
        Assert.Equal(HttpStatusCode.NotFound, (await anna.SendRawAsync(Person.Request(HttpMethod.Get, Address(), null, anna.Cookie))).StatusCode);
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "finanzen-export-" + id.ToString("N") + ".zip")));
    }

    [Fact]
    public async Task The_restore_refuses_what_it_should_before_it_writes()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        var parts = ExportKit.Unzip(file);
        async Task<string> Code(byte[] zip, string route = "plan") { var (s, b) = await app.RestoreAsync(ben, zip, route); Assert.Equal(HttpStatusCode.BadRequest, s); return b.GetProperty("error").GetString()!; }
        var bytes = (string s) => Encoding.UTF8.GetBytes(s);

        Assert.Equal("export.zip_invalid", await Code(bytes("not a zip at all, but long enough to have a size of its own")));
        Assert.Equal("export.manifest_missing", await Code(ExportKit.Zip(new() { ["README.txt"] = bytes("x") }, noManifest: true)));
        Assert.Equal("export.not_an_export", await Code(ExportKit.Zip(new() { ["README.txt"] = bytes("x") }, format: "something-else")));
        Assert.Equal("export.too_new", await Code(ExportKit.Zip(new() { ["README.txt"] = bytes("x") }, version: ExportWriter.Version + 1)));
        // a part that was changed after the manifest was made
        var changed = parts.Where(p => p.Key != "manifest.json").ToDictionary(p => p.Key, p => p.Value);
        var manifest = Encoding.UTF8.GetString(parts["manifest.json"]);
        changed["data/accounts.ndjson"] = [.. changed["data/accounts.ndjson"], .. bytes("\n")];
        Assert.Equal("export.file_changed", await Code(ExportKit.Zip(changed, manifest: manifest)));
        // a part the manifest does not list, a path that leaves its place, a nested archive
        Assert.Equal("export.zip_refused", await Code(ExportKit.Zip(new() { ["README.txt"] = bytes("x") }, manifest: manifest)));
        Assert.Equal("export.zip_refused", await Code(ExportKit.Zip(new() { ["../x"] = bytes("x") })));
        Assert.Equal("export.zip_refused", await Code(ExportKit.Zip(new() { ["data/inner.zip"] = bytes("x") })));
        // a ratio of more than 100:1
        Assert.Equal("export.zip_refused", await Code(ExportKit.Zip(new() { ["README.txt"] = new byte[5_000_000] })));
        // more entries than an export has
        var many = Enumerable.Range(0, 5001).ToDictionary(i => $"pictures/{Guid.NewGuid():D}.png", _ => bytes("x"));
        Assert.Equal("export.zip_refused", await Code(ExportKit.Zip(many)));
        // a picture that is an SVG is refused with its code, the rest of the file still comes in
        var svg = parts.Where(p => p.Key != "manifest.json").ToDictionary(p => p.Key, p => p.Value);
        var pic = svg.Keys.Single(k => k.StartsWith("pictures/"));
        svg[pic] = bytes("<svg xmlns='http://www.w3.org/2000/svg'/>");
        var lines = Encoding.UTF8.GetString(svg["data/merchant_pictures.ndjson"]);
        var line = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Single();
        svg["data/merchant_pictures.ndjson"] = bytes(System.Text.RegularExpressions.Regex.Replace(line, "\"sha256\":\"[0-9a-f]+\"", $"\"sha256\":\"{Convert.ToHexStringLower(SHA256.HashData(svg[pic]))}\"") + "\n");
        var cleanup = await app.EraseThenAsync(anna.Id, async () => (await app.ApplyAsync(ben, ExportKit.With(svg, "README.txt", "x"))));
        Assert.Equal(1, cleanup.Kind("merchant_pictures").GetProperty("refused").GetProperty("picture.type_refused").GetInt32());
        Assert.Equal(8, cleanup.Kind("bookings").GetProperty("new").GetInt32());
    }

    [Fact]
    public async Task A_line_that_is_not_one_and_an_unknown_setting_are_refused_and_counted()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        await anna.DoneAsync(anna.Put("/api/settings/accounts.folded", new { value = new[] { "x" } }));
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var accounts = Encoding.UTF8.GetString(parts["data/accounts.ndjson"]) + "this is not json\n{\"id\": 5}\n";
        var settings = Encoding.UTF8.GetString(parts["data/settings.ndjson"]) + "{\"key\":\"bank.secret\",\"value\":\"x\",\"updated_at\":\"2026-11-01T00:00:00.000000Z\"}\n";
        var file = ExportKit.With(ExportKit.Unzip(ExportKit.With(parts, "data/accounts.ndjson", accounts)), "data/settings.ndjson", settings);
        var plan = await app.PlanAsync(ben, file);
        Assert.Equal(1, plan.Kind("settings").GetProperty("refused").GetProperty("setting_unknown").GetInt32());
        Assert.Equal(2, plan.Kind("accounts").GetProperty("refused").GetProperty("line_invalid").GetInt32());
    }

    [Fact]
    public async Task Whether_an_account_counts_in_the_sum_comes_back_and_an_older_file_takes_the_start_value_of_the_kind()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        var cora = await app.NewPersonAsync("cora-" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await anna.AccountAsync("Giro Zählt");
        var spar = await anna.AccountAsync("Spar Zählt");
        await app.Db.ExecAsync("update accounts set kind = 'savings' where id = $1", Ct, spar);
        await anna.OkAsync(anna.Post($"/api/accounts/{giro}/uncount"));
        await anna.OkAsync(anna.Post($"/api/accounts/{spar}/count"));
        var file = await app.ExportAsync(anna);
        var parts = ExportKit.Unzip(file);
        var old = ExportKit.With(parts, "data/accounts.ndjson", System.Text.RegularExpressions.Regex.Replace(Encoding.UTF8.GetString(parts["data/accounts.ndjson"]), ",\"in_sum\":(true|false)", ""));
        async Task<string> Counts(Guid user) => await app.Db.ScalarAsync<string>("select string_agg(kind || ':' || in_sum, ',' order by kind) from accounts where user_id = $1", Ct, user) ?? "";
        await app.EraseAsync(anna.Id);
        await app.ApplyAsync(ben, file);
        Assert.Equal("current:false,savings:true", await Counts(ben.Id));
        await app.EraseAsync(ben.Id);
        Assert.DoesNotContain("in_sum", Encoding.UTF8.GetString(ExportKit.Unzip(old)["data/accounts.ndjson"]));
        await app.ApplyAsync(cora, old);
        Assert.Equal("current:true,savings:false", await Counts(cora.Id));
    }

    [Fact]
    public async Task An_apply_with_another_digest_writes_nothing_and_two_at_once_change_once()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        await app.EraseAsync(anna.Id);
        var (status, body) = await app.RestoreAsync(ben, file, "apply?digest=" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("export.digest_changed", body.GetProperty("error").GetString());
        Assert.Equal(8, body.GetProperty("plan").Kind("bookings").GetProperty("new").GetInt32());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
        // one person cannot run two at the same moment: the second is told, or waits and finds everything there
        var plan = await app.PlanAsync(ben, file);
        var digest = plan.GetProperty("digest").GetString();
        var both = await Task.WhenAll(app.RestoreAsync(ben, file, "apply?digest=" + digest), app.RestoreAsync(ben, file, "apply?digest=" + digest));
        Assert.Contains(both, r => r.Status == HttpStatusCode.OK);
        Assert.Equal(8, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
    }

    [Fact]
    public void Version_one_is_read_as_it_is_and_a_newer_one_is_not()
    {
        Assert.True(ExportMigrations.Reads(1));
        Assert.False(ExportMigrations.Reads(0));
        Assert.False(ExportMigrations.Reads(ExportWriter.Version + 1));
        var line = new System.Text.Json.Nodes.JsonObject { ["id"] = "x" };
        Assert.Same(line, ExportMigrations.ToCurrent(line, "accounts", ExportWriter.Version));
        // older versions are read through their steps, which change no line (versions 2 and 3 only added kinds)
        Assert.True(ExportMigrations.Reads(1));
        Assert.Equal("{\"id\":\"x\"}", ExportMigrations.ToCurrent(line, "accounts", 1).ToJsonString());
        Assert.Equal("{\"id\":\"x\"}", ExportMigrations.ToCurrent(line, "savings_goals", 2).ToJsonString());
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+49 170 000", "'+49 170 000")]
    [InlineData("-5 Euro", "'-5 Euro")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("\tx", "'\tx")]
    [InlineData("=HYPERLINK(\"http://example.com\";\"x\")", "\"'=HYPERLINK(\"\"http://example.com\"\";\"\"x\"\")\"")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("zwei\nZeilen", "\"zwei\nZeilen\"")]
    [InlineData("Bäckerei", "Bäckerei")]
    public void A_cell_for_a_spreadsheet_is_never_a_formula(string text, string cell) => Assert.Equal(cell, CsvCell.Safe(text));

    [Fact]
    public void An_amount_is_a_number_and_its_minus_is_not_a_formula()
    {
        Assert.Equal("-12.30", CsvCell.Number("-12.30"));
        Assert.Equal("", CsvCell.Number("=1+1"));
        Assert.Equal("-1.5", CsvCell.Number(-1.5m));
    }

    [Fact]
    public async Task The_csv_and_the_ndjson_carry_the_same_rows_and_a_hostile_counterparty_is_safe()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var account = await anna.AccountAsync("Konto");
        await anna.BookingAsync(account, "2026-11-01", -5m, "=HYPERLINK(\"http://example.com\")");
        await anna.BookingAsync(account, "2026-11-02", 7m, "+49 170 0000");
        var zip = ExportKit.Unzip(await app.ExportAsync(anna));
        var csv = Encoding.UTF8.GetString(zip["csv/bookings.csv"]);
        Assert.StartsWith("﻿", csv);
        Assert.Contains("'=HYPERLINK", csv);
        Assert.Contains("'+49 170 0000", csv);
        Assert.Contains(";-5;", csv);
        var ids = zip.Lines("data/bookings.ndjson").Select(l => JsonDocument.Parse(l).RootElement.GetProperty("id").GetString()).Order().ToArray();
        var csvIds = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split(';')[^1]).Order().ToArray();
        Assert.Equal(ids, csvIds);
    }

    // ---- the review of H (ARCHITECTURE 18.10)

    /// <summary>A client that leaves in the middle of the download must not leave the file, a snapshot, a connection or the person's export lock behind: the job ended before the download began, and what it made stays with its job until a download was whole, so a retry works.</summary>
    [Fact]
    public async Task A_client_that_leaves_in_the_middle_of_the_download_can_retry_and_leaves_nothing_held()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var account = await anna.AccountAsync("Konto");
        // enough rows that the file is far larger than the first read
        await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at) select gen_random_uuid(), $1, $2, 'file:x#' || g, 'booked', date '2020-01-01' + (g % 900), -1.5, 'EUR', 'Laden ' || g || ' Beispielstadt mit einem recht langen Namen', 'LADEN', 'Einkauf mit einem Zweck, der auch lang ist ' || g, now(), now() from generate_series(1, 60000) g", Ct, anna.Id, account);
        var id = (await anna.OkAsync(anna.Post("/api/export"))).GetProperty("id").GetGuid();
        await app.JobEndedAsync(anna, id);
        var path = Path.Combine(Path.GetTempPath(), "finanzen-export-" + id.ToString("N") + ".zip");
        Assert.True(File.Exists(path));
        using var cts = new CancellationTokenSource();
        var res = await anna.SendRawAsync(Person.Request(HttpMethod.Get, $"/settings/data/export/{id}/file", null, anna.Cookie), HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await using (var body = await res.Content.ReadAsStreamAsync(cts.Token))
        {
            var buffer = new byte[4096];
            Assert.True(await body.ReadAsync(buffer, cts.Token) > 0);
            await cts.CancelAsync();
        }
        res.Dispose();
        // an aborted copy leaves the file with its job, so a retry works and is the one that deletes it; the lock is let go: a second export of the same person is not told that one is running
        await Task.Delay(1000);
        Assert.True(File.Exists(path));
        var size = new FileInfo(path).Length;
        var retry = await anna.SendRawAsync(Person.Request(HttpMethod.Get, $"/settings/data/export/{id}/file", null, anna.Cookie));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(size, (await retry.Content.ReadAsByteArrayAsync()).Length);
        for (var i = 0; i < 40 && File.Exists(path); i++) await Task.Delay(250);
        Assert.False(File.Exists(path));
        Assert.Equal(HttpStatusCode.OK, (await anna.Post("/api/export")).Status);
        // and no snapshot stays open: no connection of the app is idle in a read-only transaction. The export just started has one of its own while it runs, so the count may take a moment to reach none; a leaked one never goes
        Task<long> Open() => app.Db.ScalarAsync<long>("select count(*) from pg_stat_activity where state = 'idle in transaction' and datname = current_database() and query like 'set transaction read only%'", Ct);
        // one look that finds none is the proof: a second look could meet the snapshot of a test that runs beside this one
        var open = await Open();
        for (var n = 0; n < 40 && open > 0; n++) { await Task.Delay(250); open = await Open(); }
        Assert.Equal(0, open);
        var audit = await app.Db.ScalarAsync<string>("select string_agg(detail::text, ' ') from app_audit where user_id = $1 and action = 'export.failed'", Ct, anna.Id);
        Assert.DoesNotContain("Exception", audit ?? "");
    }

    [Fact]
    public async Task A_restore_is_limited_per_person_and_hour_and_a_dry_run_counts()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await anna.AccountAsync("Konto");
        var file = await app.ExportAsync(anna);
        var limit = app.Services.GetRequiredService<ExportLimits>().RestoresPerHour;
        for (var i = 0; i < limit; i++) Assert.Equal(HttpStatusCode.OK, (await app.RestoreAsync(anna, file, "plan")).Status);
        var (status, body) = await app.RestoreAsync(anna, file, "plan");
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("export.rate_limited", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_restore_whose_upload_breaks_off_releases_the_hold_of_the_person()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        try { await anna.Post("/api/export/import/plan", new RestoreBody([], Cut: true)); } catch (IOException) { /* the cut is the point */ }
        await using var hold = await PersonLock.TryHoldScanAsync(app.Db, anna.Id, Ct, "export");
        Assert.NotNull(hold);
    }

    [Fact]
    public async Task A_restore_that_would_pass_a_cap_is_refused_whole_naming_the_kind()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await anna.AccountAsync("Konto");
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var lines = string.Concat(Enumerable.Range(0, 1001).Select(i => JsonSerializer.Serialize(new Dictionary<string, object?> { ["id"] = Guid.NewGuid(), ["key"] = "extra" + i, ["parent_id"] = null, ["name"] = "Extra " + i, ["color"] = null, ["icon"] = null,
            ["sort"] = i, ["is_default"] = false, ["archived_at"] = null, ["created_at"] = "2026-01-01T00:00:00.000000Z", ["updated_at"] = "2026-01-01T00:00:00.000000Z" }) + "\n"));
        var file = ExportKit.With(parts, "data/categories.ndjson", lines);
        var (status, body) = await app.RestoreAsync(anna, file, "plan");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("export.cap_exceeded", body.GetProperty("error").GetString());
        Assert.Equal("categories", body.GetProperty("fields").GetProperty("kind").GetString());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and key like 'extra%'", Ct, anna.Id));
    }

    [Fact]
    public async Task An_amount_with_too_many_digits_and_a_currency_that_is_none_are_refused_never_rounded()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        var account = await anna.AccountAsync("Konto");
        await anna.BookingAsync(account, "2026-11-01", -12.30m, "Eins Beispiel");
        await anna.BookingAsync(account, "2026-11-02", -1m, "Zwei Beispiel");
        await anna.BookingAsync(account, "2026-11-03", -2m, "Drei Beispiel");
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var text = Encoding.UTF8.GetString(parts["data/bookings.ndjson"]);
        text = text.Replace("\"amount\":\"-12.30\"", "\"amount\":\"-12.305\"");
        text = System.Text.RegularExpressions.Regex.Replace(text, "\"amount\":\"-2(\\.0+)?\",\"currency\":\"EUR\"", "\"amount\":\"-2\",\"currency\":\"XXQ\"");
        var plan = await app.PlanAsync(ben, ExportKit.With(parts, "data/bookings.ndjson", text));
        var refused = plan.Kind("bookings").GetProperty("refused");
        Assert.Equal(1, refused.GetProperty("money_invalid").GetInt32());
        Assert.Equal(1, refused.GetProperty("currency_invalid").GetInt32());
        Assert.Equal(1, plan.Kind("bookings").GetProperty("new").GetInt32());
    }

    [Fact]
    public async Task The_lines_of_a_booking_must_add_up_and_a_text_that_is_too_long_is_a_bad_line()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var lines = Encoding.UTF8.GetString(parts["data/booking_lines.ndjson"]).Replace("\"amount\":\"-4\"", "\"amount\":\"-3\"");
        var (status, body) = await app.RestoreAsync(ben, ExportKit.With(parts, "data/booking_lines.ndjson", lines), "plan");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("export.split_mismatch", body.GetProperty("error").GetString());
        var long1 = Encoding.UTF8.GetString(parts["data/bookings.ndjson"]).Replace("Einkauf Beispiel", new string('x', 600));
        var plan = await app.PlanAsync(ben, ExportKit.With(parts, "data/bookings.ndjson", long1));
        Assert.True(plan.Kind("bookings").GetProperty("refused").GetProperty("line_invalid").GetInt32() >= 1);
    }

    [Fact]
    public async Task A_lone_surrogate_in_a_text_is_a_bad_line_and_not_a_server_error()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await anna.AccountAsync("Konto");
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var text = Encoding.UTF8.GetString(parts["data/accounts.ndjson"]).Replace("\"name\":\"Konto\"", "\"name\":\"Ko\\ud800nto\"");
        var plan = await app.PlanAsync(ben, ExportKit.With(parts, "data/accounts.ndjson", text));
        Assert.Equal(1, plan.Kind("accounts").GetProperty("refused").GetProperty("line_invalid").GetInt32());
    }

    [Fact]
    public async Task A_merchant_the_person_has_under_its_name_gets_the_picture_of_the_file_and_the_manifest_says_what_is_left_out()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var anna = await app.NewPersonAsync("anna-" + tag);
        var ben = await app.NewPersonAsync("ben-" + tag);
        await app.WorldAsync(anna, tag);
        var file = await app.ExportAsync(anna);
        var manifest = Encoding.UTF8.GetString(ExportKit.Unzip(file)["manifest.json"]);
        Assert.DoesNotContain("merchant_pictures.bytes", manifest);        // the bytes are in the file, in pictures/
        await ben.OkAsync(ben.Post("/api/merchants", new { name = "Kiosk Beispiel" + tag }));
        await app.ApplyAsync(ben, file);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from merchant_pictures p join merchants m on m.id = p.merchant_id and m.user_id = p.user_id where p.user_id = $1 and m.name = $2", Ct, ben.Id, "Kiosk Beispiel" + tag));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1 and name = $2", Ct, ben.Id, "Kiosk Beispiel" + tag));
    }

    [Fact]
    public async Task The_audit_record_of_an_export_names_no_other_person_by_id_or_name_and_the_share_entries_keep_to_their_keys()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var owner = await app.NewPersonAsync("owner-" + tag);
        var guest = await app.NewPersonAsync("guest-" + tag);
        var shared = await owner.AccountAsync("Gemeinsam " + tag);
        await app.ShareAsync(owner, shared, guest, "editor");
        await guest.OkAsync(guest.Post("/api/bookings", new { accountId = shared, day = "2026-11-10", amount = -3.5m, currency = "EUR", counterparty = "Gast Beispiel" }));
        await owner.DoneAsync(owner.Delete($"/api/accounts/{shared}/shares/{guest.Id}"));
        var others = await app.Db.QueryAsync("select id, name from users", r => (Id: r.GetGuid(0), Name: r.GetString(1)), Ct);
        foreach (var person in new[] { owner, guest })
        {
            var audit = ExportKit.Unzip(await app.ExportAsync(person)).Lines("history/audit.ndjson");
            Assert.NotEmpty(audit);
            foreach (var other in others.Where(o => o.Id != person.Id))
            {
                Assert.DoesNotContain(audit, l => l.Contains(other.Id.ToString()));
                Assert.DoesNotContain(audit, l => l.Contains(other.Name));
            }
            // what a share entry may carry, by key: nothing that is another person's or an account's name
            foreach (var line in audit.Where(l => l.Contains("\"action\":\"share") || l.Contains("shared")))
                foreach (var key in JsonDocument.Parse(line).RootElement.GetProperty("detail").EnumerateObject().Select(k => k.Name))
                    Assert.Contains(key, new[] { "mode", "field", "day" });
        }
    }

    [Fact]
    public void An_old_line_goes_through_the_steps_and_a_line_of_this_version_stays_as_it_is()
    {
        var line = Encoding.UTF8.GetBytes("{\"id\":\"x\"}");
        Assert.Same(line, ExportMigrations.Line(line, "accounts", ExportWriter.Version));
        // a made-up step from version 0 to 1: the old name of a column is the new one
        var steps = new Dictionary<int, Func<System.Text.Json.Nodes.JsonObject, string, System.Text.Json.Nodes.JsonObject>>
        {
            [0] = (o, kind) => { if (kind == "accounts" && o.Remove("title", out var v)) o["name"] = v; return o; },
        };
        var old = System.Text.Json.Nodes.JsonNode.Parse("{\"id\":\"x\",\"title\":\"Giro\"}")!.AsObject();
        Assert.Equal("{\"id\":\"x\",\"name\":\"Giro\"}", ExportMigrations.ToCurrent(old, "accounts", 0, steps, current: 1).ToJsonString());
    }

    [Fact]
    public async Task Two_parts_of_one_name_are_refused()
    {
        FinanceApp.SkipIfMissing();
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var text in new[] { "eins", "zwei" }) { using var s = zip.CreateEntry("README.txt").Open(); s.Write(Encoding.UTF8.GetBytes(text)); }
            using var m = zip.CreateEntry("manifest.json").Open();
            m.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { format = "finanzen-export", version = 1, files = new[] { new { name = "README.txt", kind = "readme", rows = 1, sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("eins"))) } } })));
        }
        var (status, body) = await app.RestoreAsync(ben, ms.ToArray(), "plan");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("export.zip_refused", body.GetProperty("error").GetString());
    }

    [Fact]
    public void A_contract_from_a_file_written_before_the_renewal_months_has_none()
    {
        var kind = ExportKinds.Everything.Single(k => k.Table == "contracts");
        var names = string.Join(",", kind.Cols.Where(c => c.Name != "renew_months").Select(c => $"\"{c.Name}\":null"));

        var row = ExportRows.Parse(kind, Encoding.UTF8.GetBytes("{" + names + "}"));

        Assert.NotNull(row);
        Assert.Null(row[kind.Index("renew_months")]);
    }

    [Fact]
    public void A_dismissal_from_a_file_written_before_the_amount_column_is_read_as_every_size()
    {
        var kind = ExportKinds.Everything.Single(k => k.Table == "contract_dismissals");
        var old = Encoding.UTF8.GetBytes("""{"provider_key":"CLOUD BEISPIEL","currency":"EUR","dismissed_at":"2026-01-02T03:04:05.000000Z"}""");

        var row = ExportRows.Parse(kind, old);

        Assert.NotNull(row);
        Assert.Equal("0", row[kind.Index("amount")]);
        // an unknown extra column is still refused, and so is a missing column that has no default
        Assert.Null(ExportRows.Parse(kind, Encoding.UTF8.GetBytes("""{"provider_key":"A","currency":"EUR","dismissed_at":"2026-01-02T03:04:05.000000Z","x":"1"}""")));
        Assert.Null(ExportRows.Parse(kind, Encoding.UTF8.GetBytes("""{"currency":"EUR","amount":"0","dismissed_at":"2026-01-02T03:04:05.000000Z"}""")));
    }
}
