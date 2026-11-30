using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Export;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The export and its restore (ARCHITECTURE 18): what is in the file, what is never in it, and that it comes back the same.</summary>
public class ExportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Every_table_with_an_owner_is_exported_or_named_as_left_out_and_every_column_too()
    {
        FinanceApp.SkipIfMissing();
        var columns = await app.Db.QueryAsync("select table_name, column_name from information_schema.columns where table_schema = current_schema() and table_name in (select c.table_name from information_schema.columns c join information_schema.tables t using (table_schema, table_name) where c.table_schema = current_schema() and c.column_name = 'user_id' and t.table_type = 'BASE TABLE') order by 1, 2",
            r => (Table: r.GetString(0), Column: r.GetString(1)), Ct);
        var kinds = ExportKinds.Everything.ToDictionary(k => k.Table);
        var leftTables = ExportKinds.ExcludedTables.Select(l => l.Table).ToHashSet();
        var missing = new List<string>();
        foreach (var group in columns.GroupBy(c => c.Table))
        {
            if (!kinds.TryGetValue(group.Key, out var kind)) { if (!leftTables.Contains(group.Key)) missing.Add("table " + group.Key); continue; }
            var written = kind.Cols.Select(c => c.Name).ToHashSet();
            var left = ExportKinds.Excluded.Where(l => l.Table == group.Key).Select(l => l.Column).ToHashSet();
            missing.AddRange(group.Where(c => c.Column != "user_id" && !written.Contains(c.Column) && !left.Contains(c.Column)).Select(c => $"column {group.Key}.{c.Column}"));
            // and a list that names a column the table does not have is stale
            missing.AddRange(written.Concat(left).Where(w => group.All(c => c.Column != w)).Select(w => $"stale {group.Key}.{w}"));
        }
        // a table without a user_id that is named neither way (the shares, which name a person) is named too
        Assert.True(missing.Count == 0, "neither exported nor named as left out: " + string.Join(", ", missing));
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
        Assert.Equal(1, manifest.GetProperty("version").GetInt32());
        foreach (var f in manifest.GetProperty("files").EnumerateArray())
            Assert.Equal(f.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(zip[f.GetProperty("name").GetString()!])));
        Assert.Equal(8, zip.Lines("data/bookings.ndjson").Length);
        Assert.Equal(9, zip.Lines("csv/bookings.csv").Length);
        foreach (var kind in new[] { "accounts", "account_groups", "categories", "merchants", "category_rules", "collections", "contracts", "budgets", "budget_accounts", "budget_categories", "loans", "loan_balances", "assets", "asset_valuations",
                     "asset_debts", "securities", "security_prices", "depot_trades", "net_worth_parts", "booking_lines", "booking_collections", "transfer_rules", "balances", "merchant_pictures", "merchant_spellings" })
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
    public async Task Another_persons_rows_are_refused_and_nothing_of_his_is_taken()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var file = await app.ExportAsync(anna);
        var plan = await app.PlanAsync(ben, file);
        Assert.True(plan.Kind("accounts").GetProperty("refused").GetProperty("id_taken").GetInt32() > 0);
        Assert.Equal(8, plan.Kind("bookings").GetProperty("refused").GetProperty("id_taken").GetInt32());
        await app.ApplyAsync(ben, file);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, ben.Id));
        Assert.Equal(8, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, anna.Id));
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
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares", Ct));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and made_by is not null", Ct, other.Id));
        Assert.Equal(9, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", Ct, other.Id));
    }

    [Fact]
    public async Task Writing_it_needs_a_fresh_proof_and_is_limited_and_audited_without_amounts()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        // no proof at all, and a proof that is older than the minute
        var res = await anna.SendRawAsync(Person.Request(HttpMethod.Post, "/api/export", new { }, anna.Cookie));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        await app.Db.ExecAsync("update sessions set confirmed_at = now() - interval '3 minutes' where user_id = $1", Ct, anna.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.SendRawAsync(Person.Request(HttpMethod.Post, "/api/export", new { }, anna.Cookie))).StatusCode);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action like 'export.%'", Ct, anna.Id));
        for (var i = 0; i < 3; i++) await app.ExportAsync(anna);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ExportAgain(anna)).StatusCode);
        var detail = await app.Db.ScalarAsync<string>("select detail::text from app_audit where user_id = $1 and action = 'export.written' limit 1", Ct, anna.Id);
        Assert.Contains("bookings", detail);
        Assert.DoesNotContain("Beispiel", detail);
        Assert.DoesNotContain("12.30", detail);
        var info = await anna.OkAsync(anna.Get("/api/export/info"));
        Assert.Equal(8, info.GetProperty("counts").GetProperty("bookings").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, info.GetProperty("lastExport").ValueKind);
    }

    private async Task<HttpResponseMessage> ExportAgain(Person p)
    {
        await app.ConfirmAsync(p);
        return await p.SendRawAsync(Person.Request(HttpMethod.Post, "/api/export", new { }, p.Cookie));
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
        Assert.Equal("export.too_new", await Code(ExportKit.Zip(new() { ["README.txt"] = bytes("x") }, version: 2)));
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
        Assert.Same(line, ExportMigrations.ToCurrent(line, "accounts", 1));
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
}
