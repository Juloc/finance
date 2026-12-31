using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Finance.Accounts;
using Finance.Imports;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>Plan, apply and rollback on a real PostgreSQL (ARCHITECTURE 3.1, TEST-01). Plans are made through the store; the upload comes with slice 1d.</summary>
public class ImportApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private ImportStore Imports => app.Services.GetRequiredService<ImportStore>();

    private async Task<PlannedRun> PlanAsync(Person person, Guid account, string format, params Candidate[] rows) =>
        (await Imports.PlanAsync(person.Id, new ImportUpload(Guid.CreateVersion7(), format, "konto." + format, SHA256.HashData(Encoding.UTF8.GetBytes(format + rows.Length)), null),
            Source(rows), account, None)).Value;

    private static Task<JsonElement> ApplyAsync(Person person, PlannedRun run, params int[] keep) =>
        person.OkAsync(person.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest, keep }));

    /// <summary>Everything stored on an account (bookings with their lines, balances), as text to compare before and after.</summary>
    private async Task<string> AccountStateAsync(Guid userId, Guid account)
    {
        var rows = new List<string>();
        foreach (var sql in new[]
        {
            "select row_to_json(b)::text from bookings b where user_id = $1 and account_id = $2",
            "select row_to_json(l)::text from booking_lines l join bookings b on b.id = l.booking_id where l.user_id = $1 and b.account_id = $2",
            "select row_to_json(x)::text from balances x where user_id = $1 and account_id = $2",
        })
            rows.AddRange((await app.Db.QueryAsync(sql, r => r.GetString(0), None, userId, account)).Order(StringComparer.Ordinal));
        return string.Join("\n", rows);
    }

    private static string[] Outcomes(PlannedRun run) => [.. run.Plan.Rows.Select(r => r.Outcome)];

    [Fact]
    public async Task Reading_500_unchanged_rows_again_asks_no_statement_per_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("i" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var rows = Enumerable.Range(0, 500).Select(i => Row(new DateOnly(2026, 1, 1).AddDays(i % 300).ToString("yyyy-MM-dd"), -1m - i)).ToArray();
        await ApplyAsync(p, await PlanAsync(p, account, "csv", rows));
        var again = await PlanAsync(p, account, "csv", rows);
        Assert.All(Outcomes(again), o => Assert.Equal(Ingest.Same, o));

        var counter = new DbCounter();
        var before = RequestDb.Enter(counter);
        try { Assert.True((await Imports.ApplyAsync(p.Id, again.Id, Convert.FromHexString(again.Digest), new HashSet<int>(), None)).Ok); }
        finally { RequestDb.Enter(before); }

        Assert.InRange(counter.Statements, 1, 100);
    }

    [Theory]
    [InlineData("csv")]
    [InlineData(Ingest.Finanzguru)]
    public async Task Applying_the_same_file_twice_changes_nothing_the_second_time(string format)
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Zweimal " + format);
        string? Id(string id) => format == Ingest.Finanzguru ? id : null;
        Candidate[] file =
        [
            Row("2026-10-02", -4.5m, id: Id("fg-1"), balance: 95.5m),
            Row("2026-10-02", -4.5m, id: Id("fg-2"), balance: 91m),        // the same payment twice on one day: two bookings
            Row("2026-10-03", 10m, "Arbeitgeber Beispiel", "Lohn", id: Id("fg-3"), lines: [new(6m, "Lohn"), new(4m, "Zulage")], balance: 101m),
        ];

        var first = await PlanAsync(anna, account, format, file);
        var applied = await ApplyAsync(anna, first);
        var afterFirst = await AccountStateAsync(anna.Id, account);
        var second = await PlanAsync(anna, account, format, file);
        var again = await ApplyAsync(anna, second);

        Assert.Equal(["new", "new", "new"], Outcomes(first));
        Assert.Equal(3, applied.GetProperty("new").GetInt32());
        Assert.Equal(1, applied.GetProperty("balances").GetInt32());
        Assert.Equal(["same", "same", "same"], Outcomes(second));
        Assert.Equal(Ingest.Same, second.Plan.Balance!.Outcome);
        Assert.Equal((0, 0), (again.GetProperty("new").GetInt32(), again.GetProperty("balances").GetInt32()));
        Assert.Equal(afterFirst, await AccountStateAsync(anna.Id, account));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from booking_lines l join bookings b on b.id = l.booking_id where b.user_id = $1 and b.account_id = $2", None, anna.Id, account));
        Assert.Equal(101m, await app.Db.ScalarAsync<decimal>("select amount from balances where user_id = $1 and account_id = $2 and source = 'file' and as_of = '2026-10-03'", None, anna.Id, account));
        // an applied run keeps no plan, and cannot be applied a second time
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from import_runs where user_id = $1 and id = any($2) and (plan is not null or plan_digest is not null)", None, anna.Id, new[] { first.Id, second.Id }));
        var (status, body) = await anna.Post($"/api/imports/{first.Id}/apply", new { digest = first.Digest });
        Assert.Equal((HttpStatusCode.Conflict, "import.not_open"), (status, body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task A_changed_account_between_plan_and_apply_is_refused_with_the_new_plan()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Geändert");
        var run = await PlanAsync(anna, account, "csv", Row("2026-10-01", -3m, "Kiosk Beispiel"), Row("2026-10-02", -7m), Row("2026-10-03", -9m));
        var empty = await AccountStateAsync(anna.Id, account);
        // meanwhile a booking of the same amount appears three days before the file's first row, under another name: that row is now only probably new
        await anna.BookingAsync(account, "2026-09-28", -3m, "Anderer Laden");
        var withManual = await AccountStateAsync(anna.Id, account);

        var (status, body) = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("import.changed", body.GetProperty("error").GetString());
        var plan = body.GetProperty("plan");
        // the answer is the new dry run of the file, with its first pages
        Assert.Equal(["new", "new"], plan.GetProperty("coming").GetProperty("items").EnumerateArray().Select(r => r.GetProperty("outcome").GetString()));
        Assert.Equal(["near_day"], plan.GetProperty("probablySame").GetProperty("items").EnumerateArray().Select(r => r.GetProperty("reason").GetString()));
        var digest = plan.GetProperty("accounts")[0].GetProperty("digest").GetString();
        Assert.NotEqual(empty, withManual);
        Assert.Equal(withManual, await AccountStateAsync(anna.Id, account));          // nothing was written

        // the new plan is the run's plan now: applied with its digest, it goes through
        var applied = await anna.OkAsync(anna.Post($"/api/imports/{run.Id}/apply", new { digest }));
        Assert.Equal((2, 1), (applied.GetProperty("new").GetInt32(), applied.GetProperty("probablySame").GetInt32()));
    }

    [Fact]
    public async Task Rollback_deletes_what_it_created_restores_what_it_enriched_and_keeps_what_a_person_changed()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Zurück");
        var market = await anna.BookingAsync(account, "2026-10-05", -20m, "Markt Beispiel");
        var fuel = await anna.BookingAsync(account, "2026-10-06", -30m, "Tankstelle Beispiel");
        var before = await AccountStateAsync(anna.Id, account);
        var run = await PlanAsync(anna, account, Ingest.Finanzguru,
            Row("2026-10-05", -20m, "MARKT-BEISPIEL", id: "fg-1", lines: [new(-15m, "Essen"), new(-5m, "Haushalt")], balance: 80m),
            Row("2026-10-06", -30m, "Tankstelle Beispiel", id: "fg-2", lines: [new(-25m, "Benzin"), new(-5m, "Kaffee")], balance: 50m),
            Row("2026-10-07", -1m, "Neu Beispiel", id: "fg-3", balance: 49m));
        Assert.Equal(["enriches", "enriches", "new"], Outcomes(run));
        await ApplyAsync(anna, run);
        // the person writes a note on one of the enriched bookings: that booking is theirs to keep
        await anna.OkAsync(anna.Put($"/api/bookings/{fuel}", new { note = "Urlaubsfahrt" }));

        var result = await anna.OkAsync(anna.Post($"/api/imports/{run.Id}/rollback"));

        Assert.Equal(1, result.GetProperty("deleted").GetInt32());
        Assert.Equal(1, result.GetProperty("restored").GetInt32());
        Assert.Equal([fuel], result.GetProperty("kept").EnumerateArray().Select(e => e.GetGuid()));
        var rows = await app.Db.QueryAsync("select row_to_json(b)::text from bookings b where user_id = $1 and id = $2", r => r.GetString(0), None, anna.Id, market);
        Assert.Contains(rows.Single(), before);                                         // put back exactly as it was, its moment of change too
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from booking_lines where user_id = $1 and booking_id = $2", None, anna.Id, market));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from booking_lines where user_id = $1 and booking_id = $2", None, anna.Id, fuel));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and account_id = $2", None, anna.Id, account));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from balances where user_id = $1 and account_id = $2", None, anna.Id, account));
        Assert.Equal("rolled_back", await app.Db.ScalarAsync<string>("select state from import_runs where user_id = $1 and id = $2", None, anna.Id, run.Id));
        // the audit has both steps with counts, never an amount (ARCHITECTURE 8)
        var details = await app.Db.QueryAsync("select action, detail::text from app_audit where user_id = $1 and subject = $2 order by at", r => (r.GetString(0), r.GetString(1)), None, anna.Id, run.Id);
        Assert.Equal(["import.applied", "import.rolled_back"], details.Select(d => d.Item1));
        // ids are taken out first: a random id can hold "-20" (seen on GitHub, 2026-12-14)
        Assert.All(details, d => Assert.DoesNotContain("-20", System.Text.RegularExpressions.Regex.Replace(d.Item2, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", "")));
        var (status, body) = await anna.Post($"/api/imports/{run.Id}/rollback");
        Assert.Equal((HttpStatusCode.Conflict, "import.not_applied"), (status, body.GetProperty("error").GetString()));
    }

    /// <summary>
    /// Two dry runs of the same file on one account, applied at the same moment. The test holds the account's lock, so both applies are seen waiting
    /// (one for the account's, one behind it for the person's); then the first writes, and the second, planning again inside the lock, finds the rows there and refuses instead of writing them twice.
    /// </summary>
    [Fact]
    public async Task Two_applies_on_one_account_are_serialised_by_the_lock()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Wettlauf");
        Candidate[] file = [Row("2026-10-02", -5m), Row("2026-10-03", -6m)];
        var first = await PlanAsync(anna, account, "csv", file);
        var second = await PlanAsync(anna, account, "csv", file);

        Task<Base.Core.Result<ApplyOutcome>>[] applies;
        await using (var holder = await app.Db.OpenConnectionAsync())
        await using (var tx = await holder.BeginTransactionAsync())
        {
            await holder.ExecAsync(tx, AccountLock.Sql, None, account);
            applies = [.. new[] { first, second }.Select(run => Task.Run(() => Imports.ApplyAsync(anna.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), None)))];
            var waiting = 0L;
            for (var i = 0; i < 500 && waiting < 2; i++)
            {
                await Task.Delay(20);
                // one apply holds the person's lock and waits for the account's, the other waits for the person's (the order every writer keeps)
                waiting = await app.Db.ScalarAsync<long>(
                    """
                     select count(*) from pg_locks l, (select hashtextextended('account:' || $1::text, 0) as a, hashtextextended('person:' || $2::text, 0) as p) key
                     where l.locktype = 'advisory' and not l.granted and l.objsubid = 1
                       and ((l.classid::bigint = ((key.a >> 32) & 4294967295) and l.objid::bigint = (key.a & 4294967295))
                         or (l.classid::bigint = ((key.p >> 32) & 4294967295) and l.objid::bigint = (key.p & 4294967295)))
                     """, None, account, anna.Id);
            }
            Assert.Equal(2, waiting);
            await tx.CommitAsync();
        }
        var outcomes = await Task.WhenAll(applies);

        Assert.All(outcomes, o => Assert.True(o.Ok));
        Assert.Single(outcomes, o => o.Value is Applied);
        Assert.Single(outcomes, o => o.Value is Changed);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and account_id = $2", None, anna.Id, account));
    }

    /// <summary>A plan sealed before the raw rows stood apart (its candidates carry them, it has no <c>w</c> pieces) still applies, with the raw row of the file.</summary>
    [Fact]
    public async Task A_plan_without_raw_pieces_still_applies_with_the_raw_row_of_the_file()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var box = app.Services.GetRequiredService<SecretBox>();
        var account = await anna.AccountAsync("Altplan");
        var run = await PlanAsync(anna, account, "csv", Row("2026-10-06", -7m, "Altladen Beispiel", "Zweck Alt"));
        var sealedPlan = (await app.Db.ScalarAsync<byte[]>("select plan from import_runs where user_id = $1 and id = $2", None, anna.Id, run.Id))!;
        var pieces = new List<(char Kind, byte[] Sealed)>();
        for (var at = 0; at < sealedPlan.Length; at += 5 + pieces[^1].Sealed.Length)
            pieces.Add(((char)sealedPlan[at + 4], sealedPlan[(at + 5)..(at + 5 + BinaryPrimitives.ReadInt32LittleEndian(sealedPlan.AsSpan(at)))]));
        static string Unpacked(string text) { using var z = new BrotliStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress); return new StreamReader(z).ReadToEnd(); }
        static string Packed(string json)
        {
            var packed = new MemoryStream();
            using (var z = new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true)) z.Write(Encoding.UTF8.GetBytes(json));
            return Convert.ToBase64String(packed.ToArray());
        }
        var expected = Encoding.UTF8.GetBytes("2026-10-06;-7;Altladen Beispiel;Zweck Alt");
        var old = Unpacked(box.Open("import_runs", "plan.c0", run.Id, pieces[1].Sealed)!).Replace("\"raw\":\"\"", $"\"raw\":\"{Convert.ToBase64String(expected)}\"");
        Assert.Contains(Convert.ToBase64String(expected), old);
        var oldPieces = new[] { pieces[0], ('c', box.Seal("import_runs", "plan.c0", run.Id, Packed(old))), pieces[2] };
        var oldPlan = new byte[oldPieces.Sum(p => 5 + p.Item2.Length)];
        var pos = 0;
        foreach (var (kind, piece) in oldPieces)
        {
            BinaryPrimitives.WriteInt32LittleEndian(oldPlan.AsSpan(pos), piece.Length);
            oldPlan[pos + 4] = (byte)kind;
            piece.CopyTo(oldPlan, pos + 5);
            pos += 5 + piece.Length;
        }
        await app.Db.ExecAsync("update import_runs set plan = $3 where user_id = $1 and id = $2", None, anna.Id, run.Id, oldPlan);

        await ApplyAsync(anna, run);
        var (bookingId, raw) = (await app.Db.QueryAsync("select id, raw from bookings where user_id = $1 and account_id = $2", r => (r.GetGuid(0), r.GetFieldValue<byte[]>(1)), None, anna.Id, account)).Single();
        Assert.Equal(expected, Convert.FromBase64String(box.Open("bookings", "raw", bookingId, raw)!));
    }

    /// <summary>A plan planned again for another account is sealed again from the opened plan, whose candidates have no raw rows: the booking still gets the row of the file.</summary>
    [Fact]
    public async Task A_plan_mapped_to_another_account_keeps_the_raw_rows()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var box = app.Services.GetRequiredService<SecretBox>();
        var (first, second) = (await anna.AccountAsync("Erst"), await anna.AccountAsync("Zweit"));
        var upload = new ImportUpload(Guid.CreateVersion7(), "csv", "konto.csv", SHA256.HashData("map"u8), null);
        var planned = (await Imports.PlanAsync(anna.Id, upload, Source(Row("2026-10-07", -8m, "Mapladen Beispiel", "Zweck Map")), first, None)).Value;
        var mapped = (await Imports.MapAsync(anna.Id, upload.Id, new Dictionary<string, Guid?> { [planned.Source.Key] = second }, None)).Value.Single();

        await ApplyAsync(anna, mapped);
        var (bookingId, raw) = (await app.Db.QueryAsync("select id, raw from bookings where user_id = $1 and account_id = $2", r => (r.GetGuid(0), r.GetFieldValue<byte[]>(1)), None, anna.Id, second)).Single();
        Assert.Equal("2026-10-07;-8;Mapladen Beispiel;Zweck Map", Encoding.UTF8.GetString(Convert.FromBase64String(box.Open("bookings", "raw", bookingId, raw)!)));
    }

    [Fact]
    public async Task The_stored_plan_and_the_raw_row_are_encrypted_and_open_only_in_their_own_row()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var box = app.Services.GetRequiredService<SecretBox>();
        var account = await anna.AccountAsync("Verschlossen");
        var run = await PlanAsync(anna, account, "csv", Row("2026-10-04", -2m, "Geheimladen Beispiel", "Zweck Beispiel"));
        var other = await PlanAsync(anna, account, "csv", Row("2026-10-05", -3m));
        var sealedPlan = await app.Db.ScalarAsync<byte[]>("select plan from import_runs where user_id = $1 and id = $2", None, anna.Id, run.Id);

        Assert.DoesNotContain("Geheimladen", Encoding.Latin1.GetString(sealedPlan!));
        Assert.DoesNotContain("Geheimladen", Encoding.UTF8.GetString(sealedPlan!));
        // the plan is stored in sealed pieces, each as its length (4 bytes), its kind (1) and its ciphertext: the head, then the candidates and the plan's rows
        // that belong to them; a piece is the base64 of compressed JSON
        var pieces = new List<(char Kind, byte[] Sealed)>();
        for (var at = 0; at < sealedPlan!.Length; at += 5 + pieces[^1].Sealed.Length)
            pieces.Add(((char)sealedPlan[at + 4], sealedPlan[(at + 5)..(at + 5 + BinaryPrimitives.ReadInt32LittleEndian(sealedPlan.AsSpan(at)))]));
        Assert.Equal("hcrw", string.Concat(pieces.Select(p => p.Kind)));
        string Unpacked(string? text) { using var z = new BrotliStream(new MemoryStream(Convert.FromBase64String(text!)), CompressionMode.Decompress); return new StreamReader(z).ReadToEnd(); }
        Assert.Contains("Geheimladen", Unpacked(box.Open("import_runs", "plan.c0", run.Id, pieces[1].Sealed)));
        // the candidates carry no raw row: it stands in a piece of its own, which opens in its own place only
        var rawText = Convert.ToBase64String(Encoding.UTF8.GetBytes("2026-10-04;-2;Geheimladen Beispiel;Zweck Beispiel"));
        Assert.DoesNotContain(rawText, Unpacked(box.Open("import_runs", "plan.c0", run.Id, pieces[1].Sealed)));
        Assert.Contains(rawText, Unpacked(box.Open("import_runs", "plan.w0", run.Id, pieces[3].Sealed)));
        Assert.Null(box.Open("import_runs", "plan.c0", run.Id, pieces[3].Sealed));
        Assert.Null(box.Open("import_runs", "plan.c0", other.Id, pieces[1].Sealed));
        Assert.Null(box.Open("import_runs", "plan.h", run.Id, pieces[1].Sealed));    // a piece does not open in another place of the same plan
        Assert.Null(box.Open("import_runs", "plan.r0", run.Id, pieces[1].Sealed));   // nor as another kind of piece
        Assert.Null(box.Open("bookings", "raw", run.Id, pieces[1].Sealed));

        // copied into the other run, with its digest, the plan does not open there and nothing is applied
        await app.Db.ExecAsync("update import_runs set plan = $3, plan_digest = $4 where user_id = $1 and id = $2", None, anna.Id, other.Id, sealedPlan, Convert.FromHexString(run.Digest));
        var (status, body) = await anna.Post($"/api/imports/{other.Id}/apply", new { digest = run.Digest });
        Assert.Equal((HttpStatusCode.Conflict, "import.not_open"), (status, body.GetProperty("error").GetString()));

        // a plan cut off after its head has lost its candidates, which the head counts: it does not open either
        await app.Db.ExecAsync("update import_runs set plan = $3 where user_id = $1 and id = $2", None, anna.Id, run.Id, sealedPlan[..(5 + pieces[0].Sealed.Length)]);
        (status, body) = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest });
        Assert.Equal((HttpStatusCode.Conflict, "import.not_open"), (status, body.GetProperty("error").GetString()));
        // a plan whose raw piece was dropped would make bookings without their raw row: it does not open
        await app.Db.ExecAsync("update import_runs set plan = $3 where user_id = $1 and id = $2", None, anna.Id, run.Id, sealedPlan[..^(5 + pieces[3].Sealed.Length)]);
        (status, body) = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest });
        Assert.Equal((HttpStatusCode.Conflict, "import.not_open"), (status, body.GetProperty("error").GetString()));
        await app.Db.ExecAsync("update import_runs set plan = $3 where user_id = $1 and id = $2", None, anna.Id, run.Id, sealedPlan);

        await ApplyAsync(anna, run);
        var (bookingId, raw) = (await app.Db.QueryAsync("select id, raw from bookings where user_id = $1 and account_id = $2", r => (r.GetGuid(0), r.GetFieldValue<byte[]>(1)), None, anna.Id, account)).Single();
        Assert.DoesNotContain("Geheimladen", Encoding.UTF8.GetString(raw));
        Assert.Equal("2026-10-04;-2;Geheimladen Beispiel;Zweck Beispiel", Encoding.UTF8.GetString(Convert.FromBase64String(box.Open("bookings", "raw", bookingId, raw)!)));
        Assert.Null(box.Open("bookings", "raw", Guid.CreateVersion7(), raw));
        // the bookings answer never carries it
        var listed = await anna.OkAsync(anna.Get($"/api/bookings?accountId={account}"));
        Assert.False(listed.GetProperty("items")[0].TryGetProperty("raw", out _));
    }

    [Fact]
    public async Task A_plan_older_than_24_hours_is_cleared_and_cannot_be_applied()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Alt");
        var old = await PlanAsync(anna, account, "csv", Row("2026-10-04", -2m));
        var fresh = await PlanAsync(anna, account, "csv", Row("2026-10-05", -2m));
        await app.Db.ExecAsync("update import_runs set created_at = created_at - interval '24 hours 1 second' where user_id = $1 and id = $2", None, anna.Id, old.Id);

        var cleared = await Imports.ExpireAsync(anna.Id, None);
        var (status, body) = await anna.Post($"/api/imports/{old.Id}/apply", new { digest = old.Digest });

        Assert.Equal(1, cleared);
        Assert.Equal((HttpStatusCode.Conflict, "import.expired"), (status, body.GetProperty("error").GetString()));
        var runs = await app.Db.QueryAsync("select id, state, plan is null from import_runs where user_id = $1 and id = any($2)", r => (r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), None, anna.Id, new[] { old.Id, fresh.Id });
        Assert.Contains((old.Id, "expired", true), runs);
        Assert.Contains((fresh.Id, "previewed", false), runs);
    }

    [Fact]
    public async Task Apply_needs_the_digest_and_keeps_only_rows_that_are_probably_the_same()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Auswahl");
        await anna.BookingAsync(account, "2026-09-28", -3m, "Anderer Laden");
        var run = await PlanAsync(anna, account, "csv", Row("2026-10-01", -3m, "Kiosk Beispiel", "anders geschrieben"), Row("2026-10-02", -4m));

        var missing = await anna.Post($"/api/imports/{run.Id}/apply", new { keep = new[] { 0 } });
        var notProbable = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest, keep = new[] { 1 } });
        var kept = await ApplyAsync(anna, run, 0);

        Assert.Equal((HttpStatusCode.BadRequest, "required"), (missing.Status, missing.Body.GetProperty("fields").GetProperty("digest").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "import.keep_invalid"), (notProbable.Status, notProbable.Body.GetProperty("fields").GetProperty("keep").GetString()));
        Assert.Equal((1, 1, 0), (kept.GetProperty("new").GetInt32(), kept.GetProperty("kept").GetInt32(), kept.GetProperty("probablySame").GetInt32()));
        Assert.Equal(3, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and account_id = $2", None, anna.Id, account));
        var listed = (await anna.OkAsync(anna.Get("/api/imports?limit=200"))).GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == run.Id);
        Assert.Equal("applied", listed.GetProperty("state").GetString());
        Assert.False(listed.TryGetProperty("plan", out _));
    }

    /// <summary>The booking a file's row is probably the same as, planned: one row, probably the same, and the booking it matches.</summary>
    private async Task<(PlannedRun Run, Guid Booking)> ProbablyAsync(Person person, Guid account, string bankWho, string fileWho, string fileDay = "2026-10-01", string filePurpose = "")
    {
        var booking = (await person.OkAsync(person.Post("/api/bookings", new { accountId = account, day = "2026-10-01", amount = -10.68m, currency = "EUR", counterparty = bankWho, purpose = "Ihr Einkauf" }))).GetProperty("id").GetGuid();
        var run = await PlanAsync(person, account, Ingest.Finanzguru, Row(fileDay, -10.68m, fileWho, filePurpose, id: "fg-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.Equal([Ingest.ProbablySame], run.Plan.Rows.Select(r => r.Outcome));
        Assert.Equal(booking, run.Plan.Rows[0].Matches[0]);
        return (run, booking);
    }

    private async Task<(Guid? Merchant, string Counterparty, string Purpose)> StateOfAsync(Guid booking) =>
        (await app.Db.QueryAsync("select merchant_id, counterparty, purpose from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.GetString(1), r.GetString(2)), None, booking))[0];

    [Fact]
    public async Task Dieselbe_with_who_from_the_file_gives_that_booking_the_merchant_and_leaves_the_banks_text_alone()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dw" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Dieselbe");
        var (run, booking) = await ProbablyAsync(p, account, "Muster Handel AG", "Kartenhaus");

        var applied = await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), same: [new SamePick(0, Alias: true)]);

        Assert.True(applied.Ok);
        var merchant = await app.Db.ScalarAsync<Guid?>("select id from merchants where user_id = $1 and name = 'Kartenhaus'", None, p.Id);
        Assert.NotNull(merchant);
        Assert.Equal((merchant, "Muster Handel AG", "Ihr Einkauf"), await StateOfAsync(booking));          // the bank's text and purpose are as they were
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));          // nothing was made twice
        // the alias: the bank's text is another spelling of the merchant
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2 and spelling_norm = 'MUSTER HANDEL AG'", None, p.Id, merchant));
    }

    [Fact]
    public async Task Dieselbe_without_the_alias_names_only_that_booking_and_adds_no_spelling()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dn" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Dieselbe");
        var (run, booking) = await ProbablyAsync(p, account, "Muster Handel AG", "Kartenhaus");

        Assert.True((await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), same: [new SamePick(0, Alias: false)])).Ok);

        Assert.NotNull((await StateOfAsync(booking)).Merchant);
        Assert.Equal(["KARTENHAUS"], await app.Db.QueryAsync("select spelling_norm from merchant_spellings where user_id = $1", r => r.GetString(0), None, p.Id));
    }

    [Fact]
    public async Task A_payment_provider_gets_the_merchant_for_that_one_booking_but_no_spelling_even_when_the_alias_is_asked_for()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dp" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Dieselbe");
        var (run, booking) = await ProbablyAsync(p, account, "PayPal Europe S.à r.l. et Cie S.C.A.", "Skinport");

        Assert.True((await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), same: [new SamePick(0, Alias: true)])).Ok);

        var state = await StateOfAsync(booking);
        Assert.NotNull(state.Merchant);
        Assert.Equal(("PayPal Europe S.à r.l. et Cie S.C.A.", "Ihr Einkauf"), (state.Counterparty, state.Purpose));
        Assert.Equal(["SKINPORT"], await app.Db.QueryAsync("select spelling_norm from merchant_spellings where user_id = $1", r => r.GetString(0), None, p.Id));      // only the merchant's own name, never "PAYPAL …"
    }

    private async Task<(DateOnly? Day, string? Purpose, string? Source)> ShownOfAsync(Guid booking) =>
        (await app.Db.QueryAsync("select shown_day, shown_purpose, merchant_source from bookings where id = $1", r => (r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)), None, booking))[0];

    [Fact]
    public async Task A_merchant_chosen_in_Doppelte_is_not_decided_again_by_the_spellings_and_a_rollback_puts_the_booking_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dr" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Dieselbe");
        var other = (await p.OkAsync(p.Post("/api/merchants", new { name = "Handelsriese", spellings = new[] { "Muster Handel" } }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var (run, booking) = await ProbablyAsync(p, account, "Muster Handel AG", "Kartenhaus", "2026-10-02", "Kauf");
        Assert.Equal(other, (await StateOfAsync(booking)).Merchant);                                         // before: the spelling gives it the other merchant

        Assert.True((await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), same: [new SamePick(0, Alias: false, Wer: true, Datum: true, Zweck: PurposePick.File)])).Ok);

        var named = await StateOfAsync(booking);
        Assert.NotEqual(other, named.Merchant);
        Assert.Equal(("import", new DateOnly(2026, 10, 2), "Kauf"), ((await ShownOfAsync(booking)).Source, (await ShownOfAsync(booking)).Day, (await ShownOfAsync(booking)).Purpose));
        Assert.Equal(("Muster Handel AG", "Ihr Einkauf"), (named.Counterparty, named.Purpose));              // the bank's text and purpose
        Assert.Equal(new DateOnly(2026, 10, 1), await app.Db.ScalarAsync<DateOnly>("select day from bookings where id = $1", None, booking));    // and day stay
        // the assigner decides again for every booking (a new spelling, "Erneut anwenden"): the chosen merchant stays
        await p.OkAsync(p.Post($"/api/merchants/{other}/spellings", new { text = "Ihr Einkauf" }));
        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(named.Merchant, (await StateOfAsync(booking)).Merchant);
        // the booking page shows the file's day and purpose and the bank's original under them
        var page = System.Net.WebUtility.HtmlDecode(await (await p.RawGetAsync("/bookings/" + booking, withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("2. Oktober 2026", page);
        Assert.Contains(">Kauf<", page);
        Assert.Contains("Bank: Ihr Einkauf · 01.10.2026", page);

        // the rollback gives the booking back as it was
        Assert.True((await Imports.RollbackAsync(p.Id, run.Id)).Ok);
        Assert.Equal((other, null, null), ((await StateOfAsync(booking)).Merchant, (await ShownOfAsync(booking)).Day, (await ShownOfAsync(booking)).Purpose));
        Assert.Null((await ShownOfAsync(booking)).Source);
    }

    [Fact]
    public async Task A_row_that_is_not_probably_the_same_cannot_be_named_as_dieselbe()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dx" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Dieselbe");
        var run = await PlanAsync(p, account, "csv", Row("2026-10-02", -4m));

        var refused = await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>(), same: [new SamePick(0, Alias: false)]);

        Assert.Equal("import.same_invalid", refused.Error!.Fields!.Values.Single());
    }

    /// <summary>The kept view of a file holds every row of it; an apply needs the room, so it lets go of it first (the heap ceiling, 100 000 rows).</summary>
    [Fact]
    public async Task An_apply_after_a_dry_run_leaves_no_kept_view_of_the_file()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("kept-" + Guid.NewGuid().ToString("N")[..6]);
        var statement = File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", "statement.mt940"));
        var dry = await p.OkAsync(p.UploadAsync("auszug.sta", statement));
        var upload = dry.GetProperty("id").GetGuid();
        var run = dry.GetProperty("accounts")[0];
        var lists = app.Services.GetRequiredService<Finance.Imports.DryRunLists>();
        var digestOf = async () => Finance.Imports.DryRunView.DigestOf((await app.Services.GetRequiredService<Finance.Imports.ImportStore>().OpenDigestsAsync(p.Id, upload, CancellationToken.None)).Value);
        var before = await digestOf();
        Assert.NotNull(lists.Find(p.Id, upload, before));

        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));

        Assert.Null(lists.Find(p.Id, upload, before));
    }

    /// <summary>A stored bank booking with a code as its text, and the file's row that is the same as it (same day, amount and purpose) with a real name. Planned: one row, "same".</summary>
    private async Task<(PlannedRun Run, Guid Booking)> SameWithCodeAsync(Person person, Guid account, string bankWho, string fileWho)
    {
        var booking = (await person.OkAsync(person.Post("/api/bookings", new { accountId = account, day = "2026-10-01", amount = -10.68m, currency = "EUR", counterparty = bankWho, purpose = "Ihr Einkauf" }))).GetProperty("id").GetGuid();
        var run = await PlanAsync(person, account, Ingest.Finanzguru, Row("2026-10-01", -10.68m, fileWho, "Ihr Einkauf", id: "fg-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.Equal([Ingest.Same], run.Plan.Rows.Select(r => r.Outcome));
        Assert.Equal(booking, run.Plan.Rows[0].Matches[0]);
        return (run, booking);
    }

    [Fact]
    public async Task A_same_row_with_a_real_name_gives_a_booking_that_shows_only_a_code_the_files_merchant_and_leaves_the_banks_text()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("cn" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Code");
        var (run, booking) = await SameWithCodeAsync(p, account, "A-1a2b3c4d5e6f", "Beispielgrab");

        Assert.True((await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>())).Ok);

        var state = await StateOfAsync(booking);
        Assert.Equal("A-1a2b3c4d5e6f", state.Counterparty);                                                    // the stored text stays
        Assert.Equal(await app.Db.ScalarAsync<Guid?>("select id from merchants where user_id = $1 and name = 'Beispielgrab'", None, p.Id), state.Merchant);
        Assert.NotNull(state.Merchant);
        Assert.Equal("import", (await ShownOfAsync(booking)).Source);
        // a rollback puts the booking back
        await p.OkAsync(p.Post($"/api/imports/{run.Id}/rollback"));
        Assert.Null((await StateOfAsync(booking)).Merchant);
    }

    [Fact]
    public async Task A_same_row_never_changes_a_booking_with_a_real_name_or_a_merchant_the_person_set()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("cm" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Code");
        var (run, booking) = await SameWithCodeAsync(p, account, "Muster Handel AG", "Beispielgrab");
        Assert.True((await Imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>())).Ok);
        Assert.Null((await StateOfAsync(booking)).Merchant);                                                   // a real name already: nothing to give

        var account2 = await p.AccountAsync("Code zwei");
        var (run2, booking2) = await SameWithCodeAsync(p, account2, "A-1a2b3c4d5e6f", "Beispielgrab");
        var mine = (await p.OkAsync(p.Post("/api/merchants", new { name = "Mein Laden", spellings = new[] { "A-1a2b3c4d5e6f" } }))).GetProperty("merchant").GetProperty("id").GetGuid();
        await app.Db.ExecAsync("update bookings set merchant_id = $2, merchant_source = 'manual' where id = $1", None, booking2, mine);
        Assert.True((await Imports.ApplyAsync(p.Id, run2.Id, Convert.FromHexString(run2.Digest), new HashSet<int>())).Ok);
        Assert.Equal(mine, (await StateOfAsync(booking2)).Merchant);                                           // the person's merchant stays
    }
}
