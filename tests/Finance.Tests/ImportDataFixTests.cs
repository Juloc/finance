using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Data;
using Finance.Export;
using Finance.Imports;
using Finance.Services;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The findings of the review of import, export and restore (2026-12-13, IMP-1 to IMP-15, AI-4, AI-7): pure logic first, the restore against the database where the database is the point.</summary>
public class ImportDataFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    // ---- IMP-2: a CSV header and the records of the column step are bounded -----------------------------------------------

    [Fact]
    public void A_header_of_a_million_separators_is_refused_not_built()
    {
        var table = CsvReader.Table(Encoding.UTF8.GetBytes("a" + new string(';', 1_000_000) + "\n1\n"));
        Assert.False(table.Ok);
        Assert.Equal("import.too_wide", table.Error!.Code);
    }

    [Fact]
    public void A_cell_longer_than_a_cell_may_be_is_refused_in_the_header_and_in_the_first_records_only()
    {
        Assert.Equal("import.too_wide", CsvReader.Table(Encoding.UTF8.GetBytes("a;" + new string('x', CsvReader.MaxCellChars + 1) + "\n1;2\n")).Error!.Code);
        Assert.Equal("import.too_wide", CsvReader.Table(Encoding.UTF8.GetBytes("a;b\n1;" + new string('y', CsvReader.MaxCellChars + 1) + "\n")).Error!.Code);
        // a long cell in a record after the ten the page shows is a refused or clipped row, never a refused file
        var late = "a;b\n" + string.Concat(Enumerable.Repeat("1;2\n", CsvReader.PreviewRows)) + "1;" + new string('y', CsvReader.MaxCellChars + 1) + "\n";
        Assert.True(CsvReader.Table(Encoding.UTF8.GetBytes(late)).Ok);
    }

    [Fact]
    public void The_limit_is_two_hundred_columns_exactly()
    {
        string File(int columns) => string.Join(';', Enumerable.Range(0, columns).Select(i => "c" + i)) + "\n" + string.Join(';', Enumerable.Repeat("1", columns)) + "\n";
        Assert.True(CsvReader.Table(Encoding.UTF8.GetBytes(File(CsvReader.MaxColumns))).Ok);
        Assert.False(CsvReader.Table(Encoding.UTF8.GetBytes(File(CsvReader.MaxColumns + 1))).Ok);
    }

    // ---- IMP-3, IMP-4: a line of a restore is a row or it is refused ------------------------------------------------------

    /// <summary>A valid line of a kind made from its columns: every column of its type.</summary>
    private static JsonObject Line(Kind kind)
    {
        var o = new JsonObject();
        foreach (var c in kind.Cols)
            o[c.Name] = c.Type switch
            {
                ColType.Uuid => Guid.NewGuid().ToString("D"),
                ColType.Int => 1,
                ColType.Bool => false,
                ColType.Num => "12.30",
                ColType.Day => "2026-01-02",
                ColType.Time => "2026-01-02T03:04:05.000000Z",
                ColType.Json => JsonNode.Parse("{}"),
                _ => c.Name.EndsWith("currency", StringComparison.Ordinal) ? "EUR" : "x",
            };
        return o;
    }

    private static string?[]? Parse(JsonObject line, bool[]? notNull = null) => ExportRows.Parse(ExportKinds.Bookings, Encoding.UTF8.GetBytes(line.ToJsonString()), notNull);

    [Fact]
    public void A_made_line_is_a_row()
    {
        Assert.NotNull(Parse(Line(ExportKinds.Bookings)));
    }

    [Theory]
    [InlineData("1.234,56")]
    [InlineData("12,30")]
    [InlineData("12.30-")]
    [InlineData("€ 5")]
    [InlineData("1e3")]
    [InlineData("+5")]
    [InlineData("1,234.56")]
    [InlineData(" 5")]
    [InlineData("")]
    public void An_amount_that_is_not_the_one_shape_of_the_file_is_a_bad_line(string amount)
    {
        var line = Line(ExportKinds.Bookings);
        line["amount"] = amount;
        Assert.Null(Parse(line));
    }

    [Theory]
    [InlineData("-12.30")]
    [InlineData("0")]
    [InlineData("1234.560")]
    [InlineData("0.125")]
    public void An_amount_in_the_shape_of_the_file_is_read_by_value(string amount)
    {
        var line = Line(ExportKinds.Bookings);
        line["amount"] = amount;
        Assert.NotNull(Parse(line));
    }

    [Fact]
    public void A_null_in_a_column_the_table_does_not_take_empty_is_a_bad_line_not_a_thrown_exception()
    {
        var kind = ExportKinds.Bookings;
        var notNull = kind.Cols.Select(c => c.Name is "id" or "amount" or "account_id" or "first_seen_at").ToArray();
        foreach (var column in new[] { "id", "amount", "account_id", "first_seen_at" })
        {
            var line = Line(kind);
            line[column] = null;
            Assert.Null(Parse(line, notNull));
        }
        var empty = Line(kind);
        empty["mcc"] = null;
        Assert.NotNull(Parse(empty, notNull));
    }

    // ---- AI-4: the format version ------------------------------------------------------------------------------------------

    [Fact]
    public void Version_seven_is_written_older_ones_are_still_read_and_version_eight_is_not()
    {
        Assert.Equal(7, ExportWriter.Version);
        Assert.True(ExportMigrations.Reads(1));
        Assert.True(ExportMigrations.Reads(2));
        Assert.True(ExportMigrations.Reads(3));
        Assert.True(ExportMigrations.Reads(4));
        Assert.True(ExportMigrations.Reads(5));
        Assert.True(ExportMigrations.Reads(6));
        Assert.True(ExportMigrations.Reads(7));
        Assert.False(ExportMigrations.Reads(8));
        var line = Encoding.UTF8.GetBytes("{\"id\":\"x\"}");
        Assert.Equal("{\"id\":\"x\"}", Encoding.UTF8.GetString(ExportMigrations.Line(line, "accounts", 1)));
        Assert.Equal("{\"id\":\"x\"}", Encoding.UTF8.GetString(ExportMigrations.Line(line, "accounts", 2)));
    }

    [Fact]
    public void The_new_kinds_are_listed_and_their_money_is_checked_with_the_currency()
    {
        var goals = ExportKinds.All.Single(k => k.Name == "savings_goals");
        Assert.True(goals.Cols.Single(c => c.Name == "target").Money);
        Assert.True(goals.Cols.Single(c => c.Name == "saved").Money);
        Assert.DoesNotContain(ExportKinds.All, k => k.Name == "ai_access");
    }

    // ---- IMP-6: an :86: after the closing balance is not the last booking's ------------------------------------------------

    [Fact]
    public void Information_for_the_account_owner_after_the_closing_balance_stays_out_of_the_last_booking()
    {
        var read = Mt940Reader.Read(
            """
            :20:STARTUMS
            :25:DE89370400440532013000
            :60F:C260101EUR100,00
            :61:2601020102D10,00NMSCNONREF
            :62F:C260102EUR90,00
            :86:ACCOUNT INFO
            -
            """, Today, Tokens);
        Assert.True(read.Ok);
        var booking = Assert.Single(Assert.Single(read.Value).Candidates);
        Assert.DoesNotContain("ACCOUNT INFO", booking.Purpose + booking.Counterparty);
    }

    [Fact]
    public void An_information_line_right_after_its_booking_still_belongs_to_it()
    {
        var read = Mt940Reader.Read(
            """
            :20:STARTUMS
            :25:DE89370400440532013000
            :60F:C260101EUR100,00
            :61:2601020102D10,00NMSCNONREF
            :86:Zinsen
            :62F:C260102EUR90,00
            -
            """, Today, Tokens);
        Assert.Equal("Zinsen", Assert.Single(Assert.Single(read.Value).Candidates).Purpose);
    }

    // ---- IMP-10: number cells of a workbook in float form -----------------------------------------------------------------

    [Theory]
    [InlineData("19.989999999999998", "19.99")]
    [InlineData("1E-3", "0.001")]
    [InlineData("-12.5", "-12.5")]
    [InlineData("100", "100")]
    [InlineData("0.1", "0.1")]
    public void A_number_cell_in_float_form_is_the_amount_it_stands_for(string cell, string expected) => Assert.Equal(expected, ImportFile.NumberCell(cell));

    [Fact]
    public void A_cell_that_is_no_number_is_given_back_for_the_parser_to_refuse()
    {
        Assert.Equal("abc", ImportFile.NumberCell("abc"));
        Assert.Null(ImportFile.NumberCell(null));
        Assert.Equal("1E+300", ImportFile.NumberCell("1E+300"));
        Assert.Equal(19.99m, ImportFile.Money(ImportFile.NumberCell("19.989999999999998"), ImportNumber.ThreeDigitTail.Decimal, "EUR").Amount);
    }

    // ---- IMP-11: the day of the person ------------------------------------------------------------------------------------

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void The_day_of_an_import_is_the_day_in_the_zone_of_the_person()
    {
        var late = new FixedTime(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateOnly(2026, 12, 13), PersonDay.Of(late, TimeZoneInfo.Utc));
        Assert.Equal(new DateOnly(2026, 12, 14), PersonDay.Of(late, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));
        Assert.Equal(new DateOnly(2026, 12, 13), PersonDay.Of(late, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")));
    }

    // ---- IMP-14: the Finanzguru reader names the lost originals once ---------------------------------------------------

    // (covered by the fixture tests of the reader: the same refusals, a set instead of a scan)

    // ---- against the database -----------------------------------------------------------------------------------------------

    private static string[] Lines(Dictionary<string, byte[]> zip, string name) => Encoding.UTF8.GetString(zip[name]).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static byte[] Replace(Dictionary<string, byte[]> parts, string name, IEnumerable<string> lines) => ExportKit.With(parts, name, string.Join('\n', lines) + "\n");

    [Fact]
    public async Task A_restore_without_the_partner_of_a_transfer_leg_never_leaves_a_lone_leg()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var bookings = Lines(parts, "data/bookings.ndjson");
        Assert.Equal(2, bookings.Count(l => l.Contains("\"transfer_id\":\"")));

        // the whole pair comes back linked
        var whole = await app.EraseThenAsync(anna.Id, () => app.ApplyAsync(ben, ExportKit.With(parts, "README.txt", "x")));
        Assert.Equal(8, whole.Kind("bookings").GetProperty("new").GetInt32());
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and transfer_id is not null", Ct, ben.Id));

        // without the leg of the second account the first one loses its link and says so
        await app.EraseAsync(ben.Id);
        var partner = bookings.Single(l => l.Contains("\"transfer_id\":\"") && l.Contains("\"amount\":\"100"));
        var done = await app.ApplyAsync(ben, Replace(parts, "data/bookings.ndjson", bookings.Where(l => l != partner)));
        var kind = done.Kind("bookings");
        Assert.Equal(6, kind.GetProperty("new").GetInt32());
        Assert.Equal(1, kind.GetProperty("needsAction").GetProperty("transfer_unlinked").GetInt32());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from (select transfer_id from bookings where user_id = $1 and transfer_id is not null group by 1 having count(*) = 1) x", Ct, ben.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and counterparty = 'Umbuchung Beispiel' and transfer_id is null", Ct, ben.Id));
    }

    [Fact]
    public async Task A_restore_never_unlinks_what_the_person_already_has()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var zip = await app.ExportAsync(anna);
        // the same file again onto the same person: every booking is there, nothing is new, the pair stays
        var again = await app.ApplyAsync(anna, zip);
        Assert.Equal(0, again.Kind("bookings").GetProperty("new").GetInt32());
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and transfer_id is not null", Ct, anna.Id));
    }

    [Fact]
    public async Task A_line_with_a_null_id_is_one_refused_line_and_not_a_failed_job()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var categories = Lines(parts, "data/categories.ndjson").ToList();
        categories.Add(System.Text.RegularExpressions.Regex.Replace(categories[0], "\"id\":\"[0-9a-f-]+\"", "\"id\":null"));
        var plan = await app.PlanAsync(ben, Replace(parts, "data/categories.ndjson", categories));
        Assert.Equal(1, plan.Kind("categories").GetProperty("refused").GetProperty("line_invalid").GetInt32());
    }

    [Fact]
    public async Task Savings_goals_travel_and_a_file_of_version_one_restores_without_them()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        var cleo = await app.NewPersonAsync("cleo-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        Assert.Single(Lines(parts, "data/savings_goals.ndjson"));
        Assert.False(parts.ContainsKey("data/ai_access.ndjson"));

        var done = await app.ApplyAsync(ben, ExportKit.With(parts, "README.txt", "x"));
        Assert.Equal(1, done.Kind("savings_goals").GetProperty("new").GetInt32());
        Assert.Equal((1500.00m, 250.50m), (await app.Db.QueryAsync("select target, saved from savings_goals where user_id = $1", r => (r.GetDecimal(0), r.GetDecimal(1)), Ct, ben.Id)).Single());

        // a second run changes nothing
        var second = await app.PlanAsync(ben, ExportKit.With(parts, "README.txt", "x"));
        Assert.Equal(0, second.Kind("savings_goals").GetProperty("new").GetInt32());

        // a file as version 1 wrote it (no savings goals): everything else comes
        var old = parts.Where(p => p.Key is not ("manifest.json" or "data/savings_goals.ndjson" or "data/savings_goal_steps.ndjson")).ToDictionary(p => p.Key, p => p.Value);
        var v1 = ExportKit.Zip(old, version: 1);
        var restored = await app.ApplyAsync(cleo, v1);
        Assert.Equal(8, restored.Kind("bookings").GetProperty("new").GetInt32());
        Assert.DoesNotContain(restored.GetProperty("kinds").EnumerateArray(), k => k.GetProperty("kind").GetString() is "savings_goals");
    }

    [Fact]
    public async Task The_course_of_a_goal_travels_and_a_file_without_it_starts_one_at_what_the_goal_says()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        var cleo = await app.NewPersonAsync("cleo-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        Assert.Equal(2, Lines(parts, "data/savings_goal_steps.ndjson").Length);
        const string read = "select saved from savings_goal_steps where user_id = $1 order by at";

        var done = await app.ApplyAsync(ben, ExportKit.With(parts, "README.txt", "x"));
        Assert.Equal(2, done.Kind("savings_goal_steps").GetProperty("new").GetInt32());
        Assert.Equal([100.00m, 250.50m], await app.Db.QueryAsync(read, r => r.GetDecimal(0), Ct, ben.Id));
        // the goal is there now: a second run adds nothing to its course
        var second = await app.PlanAsync(ben, ExportKit.With(parts, "README.txt", "x"));
        Assert.Equal(0, second.Kind("savings_goal_steps").GetProperty("new").GetInt32());

        // a file of version 2 (goals, no steps): one step, the saved figure at the goal's last change
        var old = parts.Where(p => p.Key is not ("manifest.json" or "data/savings_goal_steps.ndjson")).ToDictionary(p => p.Key, p => p.Value);
        await app.ApplyAsync(cleo, ExportKit.Zip(old, version: 2));
        Assert.Equal([250.50m], await app.Db.QueryAsync(read, r => r.GetDecimal(0), Ct, cleo.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from savings_goal_steps s join savings_goals g on g.id = s.goal_id and g.user_id = s.user_id where s.user_id = $1 and s.at = g.updated_at", Ct, cleo.Id));
    }

    [Fact]
    public async Task A_second_restore_of_an_iban_rule_asks_for_nothing_and_a_doubled_id_is_one_row()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var file = ExportKit.With(parts, "README.txt", "x");
        var first = await app.ApplyAsync(ben, file);
        // one outcome per row: the rule that needs its IBAN is needs_action and not also new
        var rules = first.Kind("category_rules");
        Assert.Equal(1, rules.GetProperty("needsAction").GetProperty("iban_needed").GetInt32());
        var all = Lines(parts, "data/category_rules.ndjson").Length;
        Assert.True(rules.GetProperty("new").GetInt32() <= all - 1);
        var second = await app.PlanAsync(ben, file);
        Assert.Empty(second.Kind("category_rules").GetProperty("needsAction").EnumerateObject());

        // a line twice in one batch is written once and counted once
        var merchants = Lines(parts, "data/merchants.ndjson").ToList();
        var plain = await app.PlanAsync(await app.NewPersonAsync("dora-" + Guid.NewGuid().ToString("N")[..6]), file);
        merchants.Add(merchants[0]);
        var doubled = await app.PlanAsync(await app.NewPersonAsync("emil-" + Guid.NewGuid().ToString("N")[..6]), Replace(parts, "data/merchants.ndjson", merchants));
        Assert.Equal(plain.Kind("merchants").GetProperty("new").GetInt32(), doubled.Kind("merchants").GetProperty("new").GetInt32());
        Assert.Equal(plain.Kind("merchants").GetProperty("differs").GetInt32() + 1, doubled.Kind("merchants").GetProperty("differs").GetInt32());
    }

    [Fact]
    public async Task The_lines_of_a_split_are_amounts_of_their_currency()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var half = new[] { 0.005m, -0.005m };
        var lines = Lines(parts, "data/booking_lines.ndjson").Select((l, n) =>
        {
            var o = JsonNode.Parse(l)!.AsObject();
            o["amount"] = (decimal.Parse(o["amount"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) + half[n % 2]).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return o.ToJsonString();
        }).ToArray();
        Assert.Equal(2, lines.Length);
        var plan = await app.PlanAsync(ben, Replace(parts, "data/booking_lines.ndjson", lines));
        // the half cents are refused as money (a currency of two decimals has no half cent), not written because they happen to cancel
        Assert.Equal(2, plan.Kind("booking_lines").GetProperty("refused").GetProperty("money_invalid").GetInt32());
    }

    // ---- IMP-13 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_old_upload_of_a_restore_is_swept_with_the_old_exports()
    {
        var folder = Path.GetTempPath();
        var old = Path.Combine(folder, "finanzen-import-" + Guid.NewGuid().ToString("N") + ".zip");
        var young = Path.Combine(folder, "finanzen-import-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllText(old, "x");
        File.WriteAllText(young, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-3));
        try
        {
            ExportDownload.SweepOld(TimeProvider.System);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(young));
        }
        finally { File.Delete(old); File.Delete(young); }
    }
}
