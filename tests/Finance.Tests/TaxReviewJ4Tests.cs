using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Data;
using Finance.Bookings;
using Finance.Imports;
using Finance.Tax;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>What the independent review of phase J found (J4, ARCHITECTURE 20.10), each on a real PostgreSQL: a decided case survives an edit of its split line and a restructure is refused, a decided booking is never deleted by a sync or a
/// rollback, refunds spread over lines and count in their own year, the counts of "Immer so zuordnen", the job and a busy person, the restore's checks. Invented data only (SEC-06).</summary>
public class TaxReviewJ4Tests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("j" + Guid.NewGuid().ToString("N")[..8]);

    private static Task<JsonElement> AnalyseAsync(Person p, int year = 2026) => p.OkAsync(p.Post($"/api/tax/years/{year}/analyse"));

    private static async Task<List<JsonElement>> CasesAsync(Person p, int year = 2026, string status = "") =>
        (await p.OkAsync(p.Get($"/api/tax/candidates?year={year}&limit=100" + (status == "" ? "" : "&status=" + status)))).GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();

    private static Task<(HttpStatusCode Status, JsonElement Body)> SplitAsync(Person p, Guid booking, params (decimal Amount, string Note)[] lines) =>
        p.Put($"/api/bookings/{booking}/lines", new { lines = lines.Select(l => new { amount = l.Amount, note = l.Note }).ToArray() });

    private static async Task<long> ChecklistAsync(Person p, string code, int year = 2026)
    {
        var list = (await p.OkAsync(p.Get($"/api/tax/years/{year}"))).GetProperty("checklist").EnumerateArray().Where(c => c.GetProperty("code").GetString() == code).ToList();
        return list.Count == 0 ? 0 : list[0].GetProperty("count").GetInt64();
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> DecideAsync(Person p, JsonElement tc, string status) =>
        p.Put($"/api/tax/candidates/{tc.GetProperty("id").GetGuid()}", new { status });

    // ---- 1: the split and a decided case

    [Fact]
    public async Task Editing_a_split_line_keeps_its_id_and_its_decided_case_and_a_change_of_the_structure_is_refused_until_the_case_is_reopened()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var booking = await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Beispiel");
        await p.DoneAsync(SplitAsync(p, booking, (-20m, "eins"), (-10m, "zwei")));
        var ids = await app.Db.QueryAsync("select id from booking_lines where booking_id = $1 order by sort", r => r.GetGuid(0), None, booking);
        await AnalyseAsync(p);
        var cases = await CasesAsync(p);
        Assert.Equal(2, cases.Count);
        var first = cases.Single(c => c.GetProperty("lineId").GetGuid() == ids[0]);
        await p.OkAsync(DecideAsync(p, first, "confirmed"));

        // a note and an amount of an existing line: the line stays the same row and its case stays
        await p.DoneAsync(SplitAsync(p, booking, (-18m, "andere Notiz"), (-12m, "zwei")));
        Assert.Equal(ids, await app.Db.QueryAsync("select id from booking_lines where booking_id = $1 order by sort", r => r.GetGuid(0), None, booking));
        Assert.Equal(("confirmed", ids[0]), (await app.Db.QueryAsync("select status, line_id from tax_candidates where id = $1", r => (r.GetString(0), r.GetGuid(1)), None, first.GetProperty("id").GetGuid())).Single());

        // a third line, or no lines at all, changes what a case is about: refused, nothing moved
        var (status, body) = await SplitAsync(p, booking, (-18m, "a"), (-6m, "b"), (-6m, "c"));
        Assert.Equal((HttpStatusCode.Conflict, "tax.decided_case"), (status, body.GetProperty("error").GetString()));
        Assert.Equal("tax.decided_case", (await SplitAsync(p, booking)).Body.GetProperty("error").GetString());
        Assert.Equal(ids, await app.Db.QueryAsync("select id from booking_lines where booking_id = $1 order by sort", r => r.GetGuid(0), None, booking));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1", None, booking));

        // reopened, it is the sorter's again: the structure may change, the cases of the lines that stay stay, the ones of a line that goes go
        await p.OkAsync(DecideAsync(p, first, "suggested"));
        await p.DoneAsync(SplitAsync(p, booking, (-18m, "a"), (-12m, "b"), (-0.5m, "c"), (0.5m, "d")));
        Assert.Equal(ids, (await app.Db.QueryAsync("select id from booking_lines where booking_id = $1 order by sort", r => r.GetGuid(0), None, booking)).Take(2));
        await p.DoneAsync(SplitAsync(p, booking));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1", None, booking));
    }

    [Fact]
    public async Task A_confirmed_case_of_the_whole_booking_stops_a_later_split_and_a_suggested_one_is_made_over_not_counted_twice()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var confirmed = await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Eins");
        var open = await p.BookingAsync(account, "2026-03-05", -40m, "Hilfswerk Zwei");
        await AnalyseAsync(p);
        var cases = await CasesAsync(p);
        await p.OkAsync(DecideAsync(p, cases.Single(c => c.GetProperty("bookingId").GetGuid() == confirmed), "confirmed"));

        Assert.Equal("tax.decided_case", (await SplitAsync(p, confirmed, (-20m, "a"), (-10m, "b"))).Body.GetProperty("error").GetString());
        Assert.False(await app.Db.ScalarAsync<bool>("select exists (select 1 from booking_lines where booking_id = $1)", None, confirmed));

        // the open suggestion of the other one is dropped with the split, and the run makes the lines' own
        await p.DoneAsync(SplitAsync(p, open, (-25m, "a"), (-15m, "b")));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1", None, open));
        await AnalyseAsync(p);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1 and line_id is not null", None, open));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1 and line_id is null", None, open));
    }

    [Fact]
    public async Task The_store_method_a_shared_editor_calls_refuses_a_restructure_too()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var booking = await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Beispiel");
        await p.DoneAsync(SplitAsync(p, booking, (-20m, "eins"), (-10m, "zwei")));
        await AnalyseAsync(p);
        await p.OkAsync(DecideAsync(p, (await CasesAsync(p))[0], "rejected"));
        // the same store method a share goes through (SplitStore.SetInAsync), called as a guest does: with the owner's id
        var split = app.Services.GetRequiredService<SplitStore>();
        var lines = await split.LinesAsync(p.Id, booking, None);
        var result = await split.SetAsync(p.Id, booking, [new(-10m, null, ""), new(-10m, null, ""), new(-10m, null, "")], None);
        Assert.Equal("tax.decided_case", result.Error!.Code);
        Assert.Equal(2, (await split.LinesAsync(p.Id, booking, None)).Count);
        Assert.Equal(lines.Select(l => l.Id), (await split.LinesAsync(p.Id, booking, None)).Select(l => l.Id));
    }

    // ---- 2: a sync and a rollback never take a booking whose case was decided

    [Fact]
    public async Task A_booking_with_a_decided_case_is_not_untouched_and_a_rollback_keeps_it_and_says_so()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var giro = await p.AccountAsync("Giro");
        var run = (await app.Services.GetRequiredService<ImportStore>().PlanAsync(p.Id, new ImportUpload(Guid.CreateVersion7(), "csv", "konto.csv", SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString())), null),
            Source(Row("2026-10-01", -50m, "Hilfswerk Rolle"), Row("2026-10-02", -9m, "Kiosk Rolle")), giro, None)).Value;
        await p.OkAsync(p.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest }));
        var ids = await app.Db.QueryAsync("select id, counterparty from bookings where account_id = $1", r => (r.GetGuid(0), r.GetString(1)), None, giro);
        var (decided, plain) = (ids.Single(i => i.Item2.StartsWith("Hilfswerk")).Item1, ids.Single(i => i.Item2.StartsWith("Kiosk")).Item1);
        await AnalyseAsync(p);
        await p.OkAsync(DecideAsync(p, (await CasesAsync(p)).Single(), "confirmed"));
        var untouched = $"select count(*) from bookings b where b.id = $1 and {BookingStore.Untouched("b")}";
        Assert.Equal((0, 1), (await app.Db.ScalarAsync<long>(untouched, None, decided), await app.Db.ScalarAsync<long>(untouched, None, plain)));

        var rolled = await p.OkAsync(p.Post($"/api/imports/{run.Id}/rollback"));

        Assert.Equal(1, rolled.GetProperty("deleted").GetInt32());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", None, decided));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", None, plain));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1 and status = 'confirmed'", None, decided));
        Assert.Equal("1", (await app.Db.QueryAsync("select detail ->> 'tax_kept' from app_audit where user_id = $1 and action = 'import.rolled_back'", r => r.GetString(0), None, p.Id)).Single());
    }

    // ---- 5, 6, 7: shares, the count of "Immer so zuordnen", refunds

    [Fact]
    public async Task The_household_codes_ask_about_their_share_and_the_names_say_chosen_share()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.BookingAsync(account, "2026-03-04", -400m, "Elektriker Beispiel");
        await AnalyseAsync(p);
        await p.OkAsync(DecideAsync(p, (await CasesAsync(p)).Single(), "confirmed"));
        Assert.Equal(1, await ChecklistAsync(p, "share_unchecked"));
        Assert.All(new[] { "haushalt.handwerker", "haushalt.nahe_dienstleistungen" }, c => Assert.True(GermanyTax.Find(c)!.NeedsShare));
        Assert.Contains("Gewählter Anteil (Betrag)", TaxExport.Header);
        Assert.DoesNotContain(TaxExport.Header, h => h.Contains("nerkennb"));
    }

    [Fact]
    public async Task The_count_of_always_assign_is_the_years_rows_of_that_merchant_the_mapping_would_change()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        // the same counterparty four times in 2026 and once in 2025: only the first has the category that makes it a suggestion
        var first = await p.BookingAsync(account, "2026-02-01", -10m, "Muster Schutz AG");
        await p.OkAsync(p.Put($"/api/bookings/{first}/category", new { categoryId = tree["insurance"] }));
        var second = await p.BookingAsync(account, "2026-03-01", -10m, "Muster Schutz AG");
        var third = await p.BookingAsync(account, "2026-04-01", -10m, "Muster Schutz AG");
        await p.BookingAsync(account, "2025-04-01", -10m, "Muster Schutz AG");
        await p.BookingAsync(account, "2026-04-02", 10m, "Muster Schutz AG");                // income: no
        await AnalyseAsync(p);
        var one = (await CasesAsync(p)).Single();
        Assert.Equal(first, one.GetProperty("bookingId").GetGuid());
        Assert.Equal(2, one.GetProperty("similar").GetInt32());                               // the second and the third have no case yet, and would get one
        // a decided case of the same merchant is not changed by it
        await p.OkAsync(p.Post("/api/tax/candidates", new { bookingId = second, taxCode = "sonderausgaben.versicherungen", eligiblePercent = 100 }));
        Assert.Equal(1, (await CasesAsync(p, 2026, "suggested")).Single().GetProperty("similar").GetInt32());
        _ = third;
    }

    [Fact]
    public async Task The_count_of_always_assign_pins_both_kinds_of_case_both_kinds_of_match_and_leaves_out_the_own_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var shop = Guid.NewGuid();
        var other = Guid.NewGuid();
        await app.Db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $3, 'Laden Beispiel', 'laden beispiel', now(), now()), ($2, $3, 'Kiosk Kette', 'kiosk kette', now(), now())", None, shop, other, p.Id);
        async Task<Guid> Row(string day, decimal amount, string who, bool merchant, string? status = null, bool reviewed = false, Guid? with = null)
        {
            var id = await p.BookingAsync(account, day, amount, who);
            if (merchant) await app.Db.ExecAsync("update bookings set merchant_id = $2 where id = $1", None, id, with ?? shop);
            if (status is not null)
                await app.Db.ExecAsync("insert into tax_candidates (id, user_id, tax_year, booking_id, tax_code, status, eligible_percent, source, reason, rule_version, created_at, updated_at, reviewed_at) values (gen_random_uuid(), $1, 2026, $2, 'spenden', $3, 100, 'manual', 'manual', $4, now(), now(), case when $5 then now() end)",
                    None, p.Id, id, status, GermanyTax.RuleVersion(2026), reviewed);
            return id;
        }
        // the merchant: a suggestion, one with no case, a reviewed suggestion, a confirmed and two rejected cases; an expense of 2025 and an income count in no case
        var m1 = await Row("2026-02-01", -10m, "Laden 1", true, "suggested");
        await Row("2026-02-02", -10m, "Laden 2", true);
        await Row("2026-02-03", -10m, "Laden 3", true, "suggested", reviewed: true);
        await Row("2026-02-04", -10m, "Laden 4", true, "confirmed");
        var r1 = await Row("2026-02-05", -10m, "Laden 5", true, "rejected");
        var r2 = await Row("2026-02-06", -10m, "Laden 6", true, "rejected");
        await Row("2025-02-07", -10m, "Laden 7", true);
        await Row("2026-02-08", 10m, "Laden 8", true);
        // the counterparty without a merchant: a suggestion, one with no case, a rejected one; the same text with a merchant, and another text, are no match
        var c1 = await Row("2026-03-01", -5m, "Kiosk Beispiel", false, "suggested");
        await Row("2026-03-02", -5m, "Kiosk Beispiel", false);
        var c3 = await Row("2026-03-03", -5m, "Kiosk Beispiel", false, "rejected");
        await Row("2026-03-04", -5m, "Kiosk Beispiel", true, with: other);
        await Row("2026-03-05", -5m, "Anderer Kiosk", false);

        var similar = (await CasesAsync(p)).ToDictionary(c => c.GetProperty("bookingId").GetGuid(), c => c.GetProperty("similar").GetInt32());
        Assert.Equal(1, similar[m1]);   // not rejected: the other merchant row with no case (the reviewed, decided and rejected ones are left alone)
        Assert.Equal(2, similar[r1]);   // rejected: the other open suggestions, the unreviewed and the reviewed one
        Assert.Equal(2, similar[r2]);
        Assert.Equal(1, similar[c1]);   // not rejected, counterparty: the row with no case
        Assert.Equal(1, similar[c3]);   // rejected, counterparty: the other open suggestion
    }

    [Fact]
    public async Task A_refund_of_a_split_booking_is_spread_over_its_lines_and_a_booking_refunded_in_full_has_no_case()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var booking = await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Beispiel");
        await p.DoneAsync(SplitAsync(p, booking, (-20m, "gross"), (-10m, "klein")));
        var back = await p.BookingAsync(account, "2026-03-20", 25m, "Hilfswerk Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{back}/refund-of", new { id = booking }));

        await AnalyseAsync(p);

        // 25 back: the larger line (20) is paid back fully, the other one by 5
        var rest = Assert.Single(await CasesAsync(p));
        Assert.Equal(("5", "klein"), (rest.GetProperty("amount").GetString(), await app.Db.ScalarAsync<string>("select note from booking_lines where id = $1", None, rest.GetProperty("lineId").GetGuid())));
        // the rest comes back too: no case on either line
        var more = await p.BookingAsync(account, "2026-03-21", 5m, "Hilfswerk Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{more}/refund-of", new { id = booking }));
        var run = await AnalyseAsync(p);
        Assert.Empty(await CasesAsync(p));
        Assert.Equal(1, run.GetProperty("removed").GetInt32());
    }

    [Fact]
    public async Task A_refund_of_a_later_year_never_lowers_the_earlier_year_and_the_later_year_names_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var spend = await p.BookingAsync(account, "2025-12-20", -30m, "Hilfswerk Beispiel");
        var back = await p.BookingAsync(account, "2026-01-10", 30m, "Hilfswerk Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{back}/refund-of", new { id = spend }));

        await AnalyseAsync(p, 2025);

        var case25 = Assert.Single(await CasesAsync(p, 2025));
        Assert.Equal("30", case25.GetProperty("amount").GetString());                          // the filed year stays as it was
        Assert.Equal(1, await ChecklistAsync(p, "refund_other_year", 2026));
        Assert.Equal(0, await ChecklistAsync(p, "refund_other_year", 2025));
    }

    [Fact]
    public async Task A_refund_of_a_later_year_is_a_negative_case_of_that_year_with_the_code_of_its_original()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var spend = await p.BookingAsync(account, "2025-12-20", -30m, "Hilfswerk Beispiel");
        var back = await p.BookingAsync(account, "2026-01-10", 12m, "Hilfswerk Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{back}/refund-of", new { id = spend }));
        await AnalyseAsync(p, 2025);
        var original = Assert.Single(await CasesAsync(p, 2025));

        await AnalyseAsync(p, 2026);
        await AnalyseAsync(p, 2026);                                                            // a second run changes nothing

        var negative = Assert.Single(await CasesAsync(p, 2026));
        Assert.Equal(back, negative.GetProperty("bookingId").GetGuid());
        Assert.Equal(original.GetProperty("code").GetString(), negative.GetProperty("code").GetString());
        Assert.Equal("suggested", negative.GetProperty("status").GetString());
        Assert.Equal("-12", negative.GetProperty("eligible").GetString());
        Assert.Equal("30", Assert.Single(await CasesAsync(p, 2025)).GetProperty("amount").GetString());   // the earlier year is as it was
        var year = await p.OkAsync(p.Get("/api/tax/years/2026"));
        Assert.Equal(-12m, decimal.Parse(year.GetProperty("suggested").GetProperty("total").GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture));

        await DecideAsync(p, original, "rejected");                                              // the original no longer counts: the negative line goes with it
        await AnalyseAsync(p, 2026);
        Assert.Empty(await CasesAsync(p, 2026));
    }

    [Fact]
    public async Task A_confirmed_case_whose_booking_is_ignored_afterwards_stays_counted_and_the_checklist_names_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var booking = await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Beispiel");
        await AnalyseAsync(p);
        await p.OkAsync(DecideAsync(p, (await CasesAsync(p)).Single(), "confirmed"));
        await p.OkAsync(p.Put($"/api/bookings/{booking}", new { isIgnored = true }));
        await AnalyseAsync(p);

        var overview = await p.OkAsync(p.Get("/api/tax/years/2026"));
        Assert.Equal(1, overview.GetProperty("confirmed").GetProperty("count").GetInt64());
        Assert.Equal(1, await ChecklistAsync(p, "decided_ignored"));
    }

    // ---- 8: the restore

    [Fact]
    public async Task A_restore_refuses_a_case_with_an_unknown_code_or_a_line_of_another_booking_and_the_new_caps_and_the_switch_travel()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        await anna.OkAsync(anna.Put("/api/tax/settings", new { autoSuggest = false }));
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        Assert.Single(ExportKit.Lines(parts, "data/tax_settings.ndjson"));

        // the case with a made-up code, and the same case pointed at a line of a booking that is not its own
        var node = JsonNode.Parse(ExportKit.Lines(parts, "data/tax_candidates.ndjson")[0])!.AsObject();
        var line = JsonNode.Parse(ExportKit.Lines(parts, "data/booking_lines.ndjson")[0])!["id"]!.GetValue<string>();
        var badCode = (JsonObject)node.DeepClone();
        badCode["id"] = Guid.NewGuid().ToString();
        badCode["tax_code"] = "erfunden";
        var badLine = (JsonObject)node.DeepClone();
        badLine["id"] = Guid.NewGuid().ToString();
        badLine["line_id"] = line;
        var text = Encoding.UTF8.GetString(parts["data/tax_candidates.ndjson"]) + badCode.ToJsonString() + "\n" + badLine.ToJsonString() + "\n";
        var plan = await app.PlanAsync(ben, ExportKit.With(parts, "data/tax_candidates.ndjson", text));

        var refused = plan.Kind("tax_candidates").GetProperty("refused");
        Assert.Equal((1, 1), (refused.GetProperty("tax_code_unknown").GetInt32(), refused.GetProperty("line_mismatch").GetInt32()));
        Assert.Equal(1, plan.Kind("tax_candidates").GetProperty("new").GetInt32());
        Assert.Equal(1, plan.Kind("tax_settings").GetProperty("new").GetInt32());

        // the switch comes back with the file
        await app.ApplyAsync(ben, ExportKit.With(parts, "data/tax_candidates.ndjson", text));
        Assert.False((await ben.OkAsync(ben.Get("/api/tax/settings"))).GetProperty("autoSuggest").GetBoolean());
        Assert.True((await ben.OkAsync(ben.Get("/api/tax/settings"))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task A_restore_that_would_pass_the_caps_of_cases_or_mappings_is_refused_whole()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-" + Guid.NewGuid().ToString("N")[..6]);
        var ben = await app.NewPersonAsync("ben-" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(anna);
        var parts = ExportKit.Unzip(await app.ExportAsync(anna));
        var mapping = JsonNode.Parse(ExportKit.Lines(parts, "data/tax_mappings.ndjson")[0])!.AsObject();
        var sb = new StringBuilder();
        for (var i = 0; i < TaxStore.MaxMappings + 1; i++)
        {
            var row = (JsonObject)mapping.DeepClone();
            row["id"] = Guid.NewGuid().ToString();
            row["merchant_id"] = null;
            row["match_kind"] = "counterparty_norm";
            row["counterparty_norm"] = "laden " + i;
            sb.Append(row.ToJsonString()).Append('\n');
        }
        var (status, body) = await app.RestoreAsync(ben, ExportKit.With(parts, "data/tax_mappings.ndjson", sb.ToString()), "plan");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(("export.cap_exceeded", "tax_mappings"), (body.GetProperty("error").GetString(), body.GetProperty("fields").GetProperty("kind").GetString()));
    }

    // ---- 9: the daily job and a person whose own run is going on

    [Fact]
    public async Task The_daily_job_leaves_a_person_alone_whose_own_run_is_going_on()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.BookingAsync(account, "2026-03-04", -30m, "Hilfswerk Beispiel");
        var store = app.Services.GetRequiredService<TaxStore>();
        var service = new TaxService(store, app.Services.GetRequiredService<Finance.Rates.RateStore>(), new NoReceipts(), NullLogger<TaxService>.Instance, app.Days(new Base.Core.ManualTime(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero))));

        await using (var hold = await store.TryHoldAsync(p.Id, None))
        {
            Assert.NotNull(hold);
            await service.RunAsync(None);
            Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
        }
        await service.RunAsync(None);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
    }
}
