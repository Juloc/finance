using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Tests.Fixtures;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// ARCHITECTURE 13.2 and 13.3 on a real PostgreSQL, the rest of milestone 3: collections and their sums, transfers between own accounts (detection, memory,
/// review, two locks), refunds, split lines, what a file brings, and the account's reference. Invented data only (SEC-06).
/// </summary>
public class AssignApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    /// <summary>A second reference, made up in pieces so that no IBAN-shaped text stands in the source (the guard of the test data allows the one public sample only); it is not a real account number.</summary>
    private static readonly string OtherIban = string.Concat("DE", "00", new string('1', 18));

    private async Task<Person> PersonAsync(string prefix) => await app.NewPersonAsync(prefix + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> CollectionAsync(Person p, string name, string? status = null) =>
        (await p.OkAsync(p.Post("/api/collections", new { name, status }))).GetProperty("id").GetGuid();

    private static async Task<Guid> BookingIn(Person p, Guid account, string day, decimal amount, string currency, string who = "Kiosk Ecke") =>
        (await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day, amount, currency, counterparty = who }))).GetProperty("id").GetGuid();

    private static async Task<Guid> IdOfAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private static Task<JsonElement> Members(Person p, Guid collection, params Guid[] ids) => p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids }));

    // ---- collections

    [Fact]
    public async Task A_collection_adds_up_its_booked_rows_per_currency_leaves_out_ignored_transfers_and_pending_and_never_adds_across_collections()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("c");
        var (euro, dollar) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"));
        var trip = await CollectionAsync(p, "Reise");
        var also = await CollectionAsync(p, "Geschenke");
        var (a, b, c, usd) = (await BookingIn(p, euro, "2026-11-01", -10m, "EUR"), await BookingIn(p, euro, "2026-11-02", -5m, "EUR"), await BookingIn(p, euro, "2026-11-03", 3m, "EUR"), await BookingIn(p, dollar, "2026-11-02", -7m, "USD"));
        var ignored = await BookingIn(p, euro, "2026-11-04", -100m, "EUR");
        var transfer = await BookingIn(p, euro, "2026-11-04", -50m, "EUR");
        var pending = Guid.NewGuid();
        await p.OkAsync(p.Put($"/api/bookings/{ignored}", new { note = "", isIgnored = true }));
        await app.Db.ExecAsync("update bookings set is_transfer = true, transfer_source = 'manual' where id = $1", None, transfer);
        await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, first_seen_at, updated_at) values ($1, $2, $3, 'er:P', 'pending', '2026-11-05', -9, 'EUR', now(), now())", None, pending, p.Id, euro);

        var added = await Members(p, trip, a, b, c, usd, ignored, transfer, pending, Guid.NewGuid());
        await Members(p, also, a);
        var one = await p.OkAsync(p.Get($"/api/collections/{trip}"));
        var other = await p.OkAsync(p.Get($"/api/collections/{also}"));

        Assert.Equal((7, 0, 1), (added.GetProperty("changed").GetInt32(), added.GetProperty("unchanged").GetInt32(), added.GetProperty("notFound").GetInt32()));
        var sums = one.GetProperty("sums").EnumerateArray().ToDictionary(s => s.GetProperty("currency").GetString()!);
        Assert.Equal(("-15", "3", 3L), (sums["EUR"].GetProperty("out").GetString(), sums["EUR"].GetProperty("in").GetString(), sums["EUR"].GetProperty("bookings").GetInt64()));
        Assert.Equal(("-7", "0"), (sums["USD"].GetProperty("out").GetString(), sums["USD"].GetProperty("in").GetString()));
        Assert.Equal((7L, 1L), (one.GetProperty("bookings").GetInt64(), one.GetProperty("pending").GetInt64()));                     // pending rows are listed and counted, not summed
        Assert.Equal("-10", other.GetProperty("sums")[0].GetProperty("out").GetString());                                              // the same booking is in both; their sums are not added
        Assert.Equal(2, (await p.OkAsync(p.Get($"/api/bookings/{a}"))).GetProperty("booking").GetProperty("collectionIds").GetArrayLength());
    }

    [Fact]
    public async Task Bookings_are_filtered_by_collection_added_and_removed_in_bulk_and_by_hand_and_deleting_a_collection_keeps_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("f");
        var account = await p.AccountAsync();
        var (a, b, c) = (await p.BookingAsync(account, "2026-11-01", -1m), await p.BookingAsync(account, "2026-11-02", -2m), await p.BookingAsync(account, "2026-11-03", -3m));
        var one = await CollectionAsync(p, "Eins");
        var two = await CollectionAsync(p, "Zwei");

        await p.OkAsync(p.Post("/api/bookings/bulk", new { ids = new[] { a, b }, action = "collection_add", collectionId = one }));
        await p.DoneAsync(p.Put($"/api/bookings/{c}/collections", new { ids = new[] { one, two } }));
        var inOne = (await p.OkAsync(p.Get($"/api/bookings?collectionId={one}"))).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToHashSet();
        var removed = await p.OkAsync(p.Post("/api/bookings/bulk", new { ids = new[] { a }, action = "collection_remove", collectionId = one }));
        await p.DoneAsync(p.Put($"/api/bookings/{c}/collections", new { ids = new[] { two } }));
        var update = await p.OkAsync(p.Put($"/api/collections/{one}", new { name = "Eins neu", status = "completed", startsOn = "2026-11-01", endsOn = "2026-11-10" }));
        var backwards = await p.Put($"/api/collections/{one}", new { name = "Eins", startsOn = "2026-11-10", endsOn = "2026-11-01" });
        var same = await p.Post("/api/collections", new { name = "zwei" });

        Assert.Equal(new HashSet<Guid> { a, b, c }, inOne);
        Assert.Equal(1, removed.GetProperty("changed").GetInt32());
        Assert.Equal(("completed", 1L), (update.GetProperty("status").GetString(), update.GetProperty("bookings").GetInt64()));
        Assert.Equal("collection.dates", backwards.Body.GetProperty("fields").GetProperty("endsOn").GetString());
        Assert.Equal("collection.exists", same.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/collections/{two}")).Status);
        Assert.Equal(3L, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, account));          // the bookings stay
        Assert.Equal(0, (await p.OkAsync(p.Get($"/api/bookings/{c}"))).GetProperty("booking").GetProperty("collectionIds").GetArrayLength());
    }

    // ---- transfers

    private async Task<(Guid A, Guid B)> AccountsWithReferencesAsync(Person p)
    {
        var (a, b) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        await p.OkAsync(p.Put($"/api/accounts/{a}", new { name = "Giro", kind = "current", iban = FinanzguruWorkbook.SampleIban }));
        await p.OkAsync(p.Put($"/api/accounts/{b}", new { name = "Sparen", kind = "savings", iban = OtherIban }));
        return (a, b);
    }

    private Task NameTheOther(Guid booking, string iban) =>
        app.Db.ExecAsync("update bookings set counter_iban_token = $2, counter_iban_last4 = $3 where id = $1", None, booking, Convert.FromHexString(Rows.Tokens.Of(iban)), iban[^4..]);

    private async Task<(Guid? Transfer, bool Is, string? Source)> TransferOfAsync(Guid booking) =>
        (await app.Db.QueryAsync("select transfer_id, is_transfer, transfer_source from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.GetBoolean(1), r.TextOrNull(2)), None, booking)).Single();

    [Fact]
    public async Task An_account_keeps_only_a_token_and_the_last_four_characters_of_its_reference()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("i");
        var (a, _) = await AccountsWithReferencesAsync(p);

        var read = (await p.OkAsync(p.Get("/api/accounts"))).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == a);
        var bad = await p.Put($"/api/accounts/{a}", new { name = "Giro", kind = "current", iban = "x" });
        var cleared = await p.OkAsync(p.Put($"/api/accounts/{a}", new { name = "Giro", kind = "current", iban = "" }));
        var kept = await p.OkAsync(p.Put($"/api/accounts/{a}", new { name = "Giro", kind = "current" }));

        Assert.Equal(FinanzguruWorkbook.SampleIban[^4..], read.GetProperty("ibanLast4").GetString());
        Assert.DoesNotContain(FinanzguruWorkbook.SampleIban, read.ToString());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and row_to_json(accounts)::text like '%' || $2 || '%'", None, p.Id, FinanzguruWorkbook.SampleIban));
        Assert.Equal("invalid", bad.Body.GetProperty("fields").GetProperty("iban").GetString());
        Assert.False(cleared.TryGetProperty("ibanLast4", out var gone) && gone.ValueKind == JsonValueKind.String);
        Assert.False(kept.TryGetProperty("ibanLast4", out _));
    }

    [Fact]
    public async Task Two_legs_that_name_each_others_accounts_are_linked_by_themselves_and_stay_out_of_every_sum()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("t");
        var (giro, sparen) = await AccountsWithReferencesAsync(p);
        var (out1, in1) = (await p.BookingAsync(giro, "2026-11-01", -200m, "Sparplan"), await p.BookingAsync(sparen, "2026-11-02", 200m, "Giro"));
        await NameTheOther(out1, OtherIban);
        await NameTheOther(in1, FinanzguruWorkbook.SampleIban);
        var coll = await CollectionAsync(p, "Alles");
        await Members(p, coll, out1, in1);

        var preview = await p.OkAsync(p.Post("/api/transfers/detect", new { apply = false }));
        var unlinked = await TransferOfAsync(out1);
        var applied = await p.OkAsync(p.Post("/api/transfers/detect", new { apply = true }));
        var (first, second) = (await TransferOfAsync(out1), await TransferOfAsync(in1));

        Assert.Equal((2, 0), (preview.GetProperty("evaluated").GetInt32(), preview.GetProperty("linked").GetInt32()));
        Assert.Null(unlinked.Transfer);
        Assert.Equal(1, applied.GetProperty("linked").GetInt32());
        Assert.NotNull(first.Transfer);
        Assert.Equal(first, second);
        Assert.Equal((true, "auto"), (first.Is, first.Source));
        // a transfer is never spending and never income: no sum reads it, whatever its category
        Assert.Empty((await p.OkAsync(p.Get($"/api/collections/{coll}"))).GetProperty("sums").EnumerateArray());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where user_id = $1", None, p.Id));
        var detail = await p.OkAsync(p.Get($"/api/bookings/{out1}"));
        Assert.Equal(in1, detail.GetProperty("transferPartner").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Setting_an_accounts_reference_after_the_bookings_exist_links_the_pairs_it_makes_possible()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("a");
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var (out1, in1) = (await p.BookingAsync(giro, "2026-11-01", -75m, "Sparplan"), await p.BookingAsync(sparen, "2026-11-01", 75m, "Giro"));
        await NameTheOther(out1, OtherIban);
        await NameTheOther(in1, FinanzguruWorkbook.SampleIban);
        Assert.Null((await TransferOfAsync(out1)).Transfer);                          // nobody knows whose reference that is yet

        await p.OkAsync(p.Put($"/api/accounts/{giro}", new { name = "Giro", kind = "current", iban = FinanzguruWorkbook.SampleIban }));
        await p.OkAsync(p.Put($"/api/accounts/{sparen}", new { name = "Sparen", kind = "savings", iban = OtherIban }));

        Assert.NotNull((await TransferOfAsync(out1)).Transfer);
    }

    [Fact]
    public async Task A_pair_without_evidence_is_offered_and_linking_it_teaches_the_pair_so_the_next_one_links_by_itself_even_days_later()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("o");
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        // relative to the clock: an offer reaches back six months only (TransferService.OfferMonths)
        string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");
        var (out1, in1) = (await p.BookingAsync(giro, Ago(60), -150m, "Dauerauftrag Sparen"), await p.BookingAsync(sparen, Ago(59), 150m, "Von Giro"));
        var offers = await p.OkAsync(p.Get("/api/transfers/candidates"));

        var linked = await p.Post("/api/transfers/link", new { firstId = out1, secondId = in1 });
        var rules = await p.OkAsync(p.Get("/api/transfers/rules"));
        // a month later the same standing order arrives five days apart: outside the window of three, inside the confirmed one of seven
        var (out2, in2) = (await p.BookingAsync(giro, Ago(30), -150m, "Dauerauftrag Sparen"), await p.BookingAsync(sparen, Ago(25), 150m, "Von Giro"));

        Assert.Equal(1, offers.GetProperty("items").GetArrayLength());
        Assert.Equal("suggested", offers.GetProperty("items")[0].GetProperty("confidence").GetString());
        Assert.Equal(HttpStatusCode.NoContent, linked.Status);
        Assert.Equal(((await TransferOfAsync(out1)).Is, (await TransferOfAsync(out1)).Source), (true, "manual"));
        Assert.Equal(2, rules.GetProperty("items").GetArrayLength());
        Assert.NotNull((await TransferOfAsync(out2)).Transfer);
        Assert.Equal((await TransferOfAsync(out2)).Transfer, (await TransferOfAsync(in2)).Transfer);
        Assert.Equal("auto", (await TransferOfAsync(out2)).Source);
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'transfer.linked'", None, p.Id));
    }

    [Fact]
    public async Task Unlinking_takes_both_legs_apart_and_the_rules_stay_until_the_person_deletes_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("u");
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var (out1, in1) = (await p.BookingAsync(giro, "2026-10-01", -150m, "Dauerauftrag"), await p.BookingAsync(sparen, "2026-10-01", 150m, "Von Giro"));
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = out1, secondId = in1 }));
        var already = await p.Post("/api/transfers/link", new { firstId = out1, secondId = in1 });
        var rule = (await p.OkAsync(p.Get("/api/transfers/rules"))).GetProperty("items")[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post("/api/transfers/unlink", new { id = in1 })).Status);

        Assert.Equal("transfer.already_linked", already.Body.GetProperty("error").GetString());
        Assert.Equal((null, false, null), await TransferOfAsync(out1));
        Assert.Equal((null, false, null), await TransferOfAsync(in1));
        Assert.Equal(2, (await p.OkAsync(p.Get("/api/transfers/rules"))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/transfers/rules/{rule}")).Status);
    }

    [Fact]
    public async Task A_booking_marked_as_a_transfer_to_an_account_not_kept_here_marks_later_ones_of_that_counterparty_by_itself()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("n");
        var account = await p.AccountAsync();
        var first = await p.BookingAsync(account, "2026-11-01", -300m, "Tagesgeld extern");
        var later = await p.BookingAsync(account, "2026-11-05", -300m, "Tagesgeld extern");
        var wrongWay = await p.BookingAsync(account, "2026-11-05", +300m, "Tagesgeld extern");

        await p.DoneAsync(p.Put($"/api/bookings/{first}/transfer", new { mark = true }));
        var next = await p.BookingAsync(account, "2026-11-10", -80m, "Tagesgeld extern");

        Assert.Equal((true, "manual"), ((await TransferOfAsync(first)).Is, (await TransferOfAsync(first)).Source));
        Assert.False((await TransferOfAsync(later)).Is);                              // it was there before the rule: a recategorising decides it, not the mark
        Assert.Equal((true, "rule"), ((await TransferOfAsync(next)).Is, (await TransferOfAsync(next)).Source));
        Assert.False((await TransferOfAsync(wrongWay)).Is);                           // the rule is for its direction
        var reapply = await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.True((await TransferOfAsync(later)).Is);
        Assert.Equal("manual", (await TransferOfAsync(first)).Source);                // what the person set stays
        // taking the mark back forgets the rule: the next one is spending again
        await p.DoneAsync(p.Put($"/api/bookings/{first}/transfer", new { mark = false }));
        var after = await p.BookingAsync(account, "2026-11-12", -80m, "Tagesgeld extern");
        Assert.False((await TransferOfAsync(after)).Is);
        Assert.True(reapply.GetProperty("applied").GetBoolean());
    }

    [Fact]
    public async Task Two_writers_that_link_pairs_across_the_same_two_accounts_in_both_orders_at_once_do_not_wait_for_each_other()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("d");
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        var transfers = app.Services.GetRequiredService<TransferService>();
        var pairs = new List<(Guid First, Guid Second)>();
        for (var i = 0; i < 12; i++)
        {
            // one pair with the outgoing leg on A and one with it on B: the locks are asked for in opposite orders unless they are taken by id
            var (x, y) = i % 2 == 0 ? (a, b) : (b, a);
            pairs.Add((await p.BookingAsync(x, "2026-11-01", -(i + 1) * 3m, "x" + i), await p.BookingAsync(y, "2026-11-01", (i + 1) * 3m, "y" + i)));
        }

        var all = Task.WhenAll(pairs.Select(pair => Task.Run(() => transfers.LinkAsync(p.Id, pair.First, pair.Second, "manual"))));
        var finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(30)));

        Assert.Same(all, finished);
        Assert.All(await all, r => Assert.True(r.Ok, r.Error?.Code));
        Assert.Equal(12L, await app.Db.ScalarAsync<long>("select count(distinct transfer_id) from bookings where user_id = $1 and transfer_id is not null", None, p.Id));
    }

    [Fact]
    public async Task A_booking_cannot_be_linked_to_itself_to_the_same_account_or_to_a_different_amount()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("m");
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        var (x, sameAccount, other, usd) = (await p.BookingAsync(a, "2026-11-01", -10m), await p.BookingAsync(a, "2026-11-01", 10m), await p.BookingAsync(b, "2026-11-01", 11m), await BookingIn(p, b, "2026-11-01", 10m, "USD"));

        Assert.Equal("transfer.same_account", (await p.Post("/api/transfers/link", new { firstId = x, secondId = sameAccount })).Body.GetProperty("error").GetString());
        Assert.Equal("transfer.mismatch", (await p.Post("/api/transfers/link", new { firstId = x, secondId = other })).Body.GetProperty("error").GetString());
        Assert.Equal("transfer.mismatch", (await p.Post("/api/transfers/link", new { firstId = x, secondId = usd })).Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post("/api/transfers/link", new { firstId = x, secondId = x })).Status);
    }

    // ---- refunds

    [Fact]
    public async Task A_refund_reduces_the_category_of_its_original_takes_its_collections_and_never_widens_a_report_on_other_accounts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("r");
        var (shop, card) = (await p.AccountAsync("Girokonto"), await p.AccountAsync("Karte"));
        var groceries = await IdOfAsync(p, "food.groceries");
        var original = await p.BookingAsync(shop, "2026-11-01", -50m, "Wochenmarkt");
        var refund = await p.BookingAsync(card, "2026-11-06", 20m, "Wochenmarkt Erstattung");
        await p.OkAsync(p.Put($"/api/bookings/{original}/category", new { categoryId = groceries }));
        var trip = await CollectionAsync(p, "Wochenende");
        await Members(p, trip, original);

        var candidates = await p.OkAsync(p.Get($"/api/bookings/{refund}/refund-candidates"));
        var linked = await p.Put($"/api/bookings/{refund}/refund-of", new { id = original });
        var rows = await app.Db.QueryAsync("select category_id, original_account_id from counted_rows where booking_id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)), None, refund);

        Assert.Equal((original, "possible"), (candidates.GetProperty("items")[0].GetProperty("id").GetGuid(), candidates.GetProperty("items")[0].GetProperty("strength").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, linked.Status);
        Assert.Equal([(groceries, (Guid?)shop)], rows);                                  // the refund counts under the original's category, and says whose account the original was on
        Assert.Equal(1, (await p.OkAsync(p.Get($"/api/bookings/{refund}"))).GetProperty("booking").GetProperty("collectionIds").GetArrayLength());
        Assert.Equal(refund, (await p.OkAsync(p.Get($"/api/bookings/{original}"))).GetProperty("refunds")[0].GetProperty("id").GetGuid());
        // a report on "Karte" alone must not count a refund of a purchase on "Girokonto": the view carries the original's account for that
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where user_id = $1 and account_id = $2 and original_account_id is not distinct from $2", None, p.Id, card));
    }

    [Fact]
    public async Task A_refund_is_a_positive_booking_of_the_same_currency_on_an_outgoing_one_that_is_not_a_refund_itself_and_a_no_is_remembered()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("x");
        var account = await p.AccountAsync();
        var (spend, spend2, income, usd) = (await p.BookingAsync(account, "2026-11-01", -50m), await p.BookingAsync(account, "2026-11-02", -30m), await p.BookingAsync(account, "2026-11-03", 20m), await BookingIn(p, account, "2026-11-03", 9m, "USD"));
        var refund = await p.BookingAsync(account, "2026-11-04", 20m);
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = spend }));

        async Task<string> Code(object body, Guid booking) => (await p.Put($"/api/bookings/{booking}/refund-of", body)).Body.GetProperty("error").GetString()!;

        Assert.Equal("refund.not_possible", await Code(new { id = spend }, spend2));                // an outgoing booking is no refund
        Assert.Equal("refund.not_possible", await Code(new { id = spend2 }, usd));                  // another currency
        Assert.Equal("refund.not_possible", await Code(new { id = refund }, income));               // the original is a refund itself
        Assert.Equal("invalid", await Code(new { id = income }, income));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Put($"/api/bookings/{refund}/refund-of", new { id = (Guid?)null })).Status);
        // "nicht diese Ausgabe": it is not offered for this refund again
        var offered = (await p.OkAsync(p.Get($"/api/bookings/{refund}/refund-candidates"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/bookings/{refund}/refund-candidates/dismiss", new { originalId = offered[0] })).Status);
        var after = (await p.OkAsync(p.Get($"/api/bookings/{refund}/refund-candidates"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray();
        Assert.DoesNotContain(offered[0], after);
        Assert.Empty((await p.OkAsync(p.Get($"/api/bookings/{spend}/refund-candidates"))).GetProperty("items").EnumerateArray());          // an outgoing booking has nothing to refund
    }

    // ---- splits

    [Fact]
    public async Task Split_lines_add_up_to_the_booking_to_the_cent_and_every_sum_then_reads_the_lines()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("s");
        var account = await p.AccountAsync();
        var (groceries, household) = (await IdOfAsync(p, "food.groceries"), await IdOfAsync(p, "shopping.household"));
        var booking = await p.BookingAsync(account, "2026-11-01", -75.80m, "Versandhandel");
        var refund = await p.BookingAsync(account, "2026-11-02", 5m, "Rückgabe");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = booking }));

        async Task<string> Code(object lines, Guid id) => (await p.Put($"/api/bookings/{id}/lines", new { lines })).Body.GetProperty("error").GetString()!;

        Assert.Equal("split.sum_mismatch", await Code(new[] { new { amount = -50.80m, categoryId = groceries, note = "" }, new { amount = -25.01m, categoryId = household, note = "" } }, booking));
        Assert.Equal("split.too_few", await Code(new[] { new { amount = -75.80m, categoryId = groceries, note = "" } }, booking));
        Assert.Equal("split.zero", await Code(new[] { new { amount = -75.80m, categoryId = groceries, note = "" }, new { amount = 0m, categoryId = household, note = "" } }, booking));
        Assert.Equal("split.refund", await Code(new[] { new { amount = 2m, categoryId = groceries, note = "" }, new { amount = 3m, categoryId = household, note = "" } }, refund));
        // a line of the other sign is allowed: a deposit inside a purchase
        var ok = await p.Put($"/api/bookings/{booking}/lines", new { lines = new[] { new { amount = -80.80m, categoryId = groceries, note = "Einkauf" }, new { amount = 5m, categoryId = household, note = "Pfand" } } });
        var detail = await p.OkAsync(p.Get($"/api/bookings/{booking}"));
        var counted = await app.Db.QueryAsync("select amount, category_id from counted_rows where booking_id = $1 and line_id is not null order by amount", r => (r.GetDecimal(0), r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)), None, booking);
        var refundCategory = await app.Db.ScalarAsync<Guid?>("select category_id from counted_rows where booking_id = $1", None, refund);

        Assert.Equal(HttpStatusCode.NoContent, ok.Status);
        Assert.True(detail.GetProperty("booking").GetProperty("hasLines").GetBoolean());
        Assert.Equal(2, detail.GetProperty("lines").GetArrayLength());
        Assert.Equal([(-80.80m, groceries), (5m, household)], counted);                  // the booking itself is no row any more: only its lines
        Assert.Equal(groceries, refundCategory);                                         // a refund of a split original goes to the line that is largest
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = $1 and line_id is null", None, booking));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Put($"/api/bookings/{booking}/lines", new { lines = Array.Empty<object>() })).Status);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = $1 and line_id is null", None, booking));      // no lines: the booking's own category again
    }

    // ---- what a file brings

    [Fact]
    public async Task A_finanzguru_file_brings_its_categories_as_the_persons_own_and_its_transfer_mark_and_a_rollback_takes_them_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync("g");
        var bytes = FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample);

        var dry = await p.OkAsync(p.UploadAsync("finanzguru.xlsx", bytes));
        var run = dry.GetProperty("accounts")[0];
        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        var rows = (await app.Db.QueryAsync(
            """
            select b.counterparty, c.name, b.category_source, b.is_transfer, b.transfer_source, c.is_default from bookings b left join categories c on c.id = b.category_id
            where b.user_id = $1 order by b.counterparty
            """, r => (r.GetString(0), r.TextOrNull(1), r.TextOrNull(2), r.GetBoolean(3), r.TextOrNull(4), r.IsDBNull(5) ? (bool?)null : r.GetBoolean(5)), None, p.Id)).ToDictionary(r => r.Item1);

        // "Gehalt" is the sub category and a default of the German seed; "Supermarkt" is not, but the main category "Lebensmittel" is; "Umbuchung" is not a category of the seed
        Assert.Equal(("Gehalt", "import"), (rows["Beispiel Arbeitgeber GmbH"].Item2, rows["Beispiel Arbeitgeber GmbH"].Item3));
        Assert.Equal(("Lebensmittel", "import"), (rows["Wochenmarkt Beispielstadt"].Item2, rows["Wochenmarkt Beispielstadt"].Item3));
        Assert.Equal((true, "import"), (rows["Tagesgeld"].Item4, rows["Tagesgeld"].Item5));
        var lines = await app.Db.QueryAsync("select c.name from booking_lines l join categories c on c.id = l.category_id where l.user_id = $1 order by c.name", r => r.GetString(0), None, p.Id);
        Assert.Equal(["Einkaufen", "Haushalt"], lines);                                    // a line's categories came from the file too: Finanzguru's "Shopping" is the catalogue's "Einkaufen" (FileCategoryMap)
        var made = await app.Db.QueryAsync("select name, is_default from categories where name in ('Shopping', 'Haushalt', 'Umbuchung') and user_id = $1 order by name", r => (r.GetString(0), r.GetBoolean(1)), None, p.Id);
        Assert.Equal([("Haushalt", true)], made);      // "Sparen › Umbuchung": the sub is unknown, the main is the catalogue's "Sparen & Anlegen" (FileCategoryMap), so no own category is made

        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/rollback"));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));
    }

    // ---- the guards

    [Fact]
    public Task Nothing_sums_the_amount_of_bookings_for_a_report_outside_counted_rows_and_the_balance_code()
    {
        FinanceApp.SkipIfMissing();
        var offenders = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(f.Text, @"\bsum\s*\(\s*(?!octet_length)"))
            // the files that may: the balance code (a balance walks the booked rows of an account day by day: the store of the bookings, the store of the balances, the head of a day in Buchungen, what is noted on top of a balance (Standing) and the forecast's start figure, which is the balance of each account on today, asked for all of them at once), the filter of Buchungen, which says the sum of exactly the rows its list shows, without the transfers, and what reads counted_rows
            // and "Aufräumen", which says beside a payee what the bookings listed under it come to: no report, and only rows that count anyway (no transfer, no refund, not ignored, not split)
            // and the question before doubles are put together: what a row will count as once it is one booking is in no view yet (a test holds its figures to counted_rows before and after)
            .Where(f => f.Name is not ("MergeServices.cs" or "TidyServices.cs" or "BookingStore.cs" or "BalanceStore.cs" or "DayEnds.cs" or "Standing.cs" or "ForecastService.cs" or "ExportRestore.cs" or "BookingsFilterRead.cs") && !f.Text.Contains("counted_rows", StringComparison.Ordinal))
            .Select(f => f.Name).ToArray();

        Assert.True(offenders.Length == 0, "sums amounts outside counted_rows: " + string.Join(", ", offenders));
        return Task.CompletedTask;
    }
}

/// <summary>The cost of looking for transfers over a person's whole history: it runs after every apply and every page of a sync, so it must not grow with the history.</summary>
public class TransferCostTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public async Task Looking_for_transfers_over_a_hundred_thousand_bookings_on_two_accounts_takes_seconds_not_minutes()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("z" + Guid.NewGuid().ToString("N")[..8]);
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        await app.Db.ExecAsync(
            """
            insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at)
            select gen_random_uuid(), $1, case when n % 2 = 0 then $2 else $3 end, 'k' || n, 'booked', date '2016-01-01' + (n % 3650),
                   (case when n % 10 = 0 then 1 else -1 end) * (100 + (n * 7919) % 30000) / 100.0, 'EUR', 'Laden ' || (n % 300), 'LADEN ' || (n % 300), now(), now()
            from generate_series(1, 100000) n
            """, CancellationToken.None, p.Id, a, b);
        var transfers = app.Services.GetRequiredService<TransferService>();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var (summary, _) = await transfers.DetectAsync(p.Id, [a], apply: false);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed} for {summary.Evaluated} candidates");
    }
}
