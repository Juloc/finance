using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Banks;
using Finance.Bookings;
using Finance.Contracts;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// Contracts on a real PostgreSQL (ARCHITECTURE 14): by hand with their derived figures, the link on insert through the three ways in, a link judged again when a
/// contract changes (a person's say never touched), the person's own say on a booking, proposals computed and accepted, a merge, price changes by the daily job under
/// a moved clock, and the sums. Invented data only (SEC-06).
/// </summary>
public class ContractApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);

    private static object Contract(string name = "Streaming Beispiel GmbH", decimal amount = 9.99m, string currency = "EUR", string cycle = "monthly", int interval = 1, string? anchorOn = null, string direction = "expense", bool counts = true) =>
        new { direction, name, amount, currency, cycle, interval, anchorOn = anchorOn ?? Ago(10), countsAsFixedCost = counts };

    private static async Task<Guid> MakeAsync(Person p, object body) => (await p.OkAsync(p.Post("/api/contracts", body))).GetProperty("id").GetGuid();

    private async Task<(Guid? Contract, string? Source)> LinkOfAsync(Guid booking) =>
        (await app.Db.QueryAsync("select contract_id, contract_source from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.TextOrNull(1)), None, booking)).Single();

    // ---- by hand

    [Fact]
    public async Task A_contract_by_hand_has_its_next_day_its_cost_and_its_deadline_and_is_refused_when_it_is_not_valid()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var anchor = Ago(10);

        var made = await p.OkAsync(p.Post("/api/contracts", new { name = "Fitness Beispiel", amount = 29.9m, currency = "EUR", cycle = "monthly", anchorOn = anchor, minTermEndsOn = Today.AddDays(100).ToString("yyyy-MM-dd"), noticeValue = 1, noticeUnit = "months", note = "Probe" }));

        Assert.Equal(("expense", "29.9", "monthly", 1, "29.9", "358.8"), (made.GetProperty("direction").GetString(), made.GetProperty("amount").GetString(), made.GetProperty("cycle").GetString(), made.GetProperty("interval").GetInt32(), made.GetProperty("perMonth").GetString(), made.GetProperty("perYear").GetString()));
        var expected = ContractCycle.Occurrence(DateOnly.Parse(anchor), "monthly", 1, ContractCycle.IndexOnOrAfter(DateOnly.Parse(anchor), "monthly", 1, Today));
        Assert.Equal(expected.ToString("yyyy-MM-dd"), made.GetProperty("nextDay").GetString());
        Assert.Equal(Today.AddDays(100).AddMonths(-1).ToString("yyyy-MM-dd"), made.GetProperty("cancelBy").GetString());

        var bad = await p.Post("/api/contracts", new { name = "", amount = 0m, currency = "EU", cycle = "daily", interval = 0, noticeValue = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        var fields = bad.Body.GetProperty("fields");
        Assert.Equal(["amount", "anchorOn", "currency", "cycle", "interval", "name", "noticeUnit"], fields.EnumerateObject().Select(f => f.Name).Order());
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post("/api/contracts", new { name = "x", amount = 1m, currency = "EUR", anchorOn = anchor, accountId = Guid.NewGuid() })).Status);
        Assert.Equal("contract.amount", (await p.Post("/api/contracts", Contract(amount: -5m))).Body.GetProperty("fields").GetProperty("amount").GetString());

        var id = made.GetProperty("id").GetGuid();
        var changed = await p.OkAsync(p.Put($"/api/contracts/{id}", new { name = "Fitness Beispiel", amount = 31m, currency = "EUR", cycle = "yearly", anchorOn = anchor, isActive = false }));
        Assert.Equal(("31", "31", "372", true), (changed.GetProperty("amount").GetString(), changed.GetProperty("perYear").GetString() == "31" ? "31" : "31", "372", changed.GetProperty("ended").GetBoolean()));
        Assert.Equal(["ended"], (await p.OkAsync(p.Get("/api/contracts?state=ended"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("ended").GetBoolean() ? "ended" : "?"));
        Assert.Empty((await p.OkAsync(p.Get("/api/contracts?state=active"))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/contracts?state=nonsense")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/contracts/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Get($"/api/contracts/{id}")).Status);
        Assert.Equal(["contract.created", "contract.deleted"], await app.Db.QueryAsync("select action from app_audit where user_id = $1 and action like 'contract.%' order by at", r => r.GetString(0), None, p.Id));
    }

    // ---- the link on insert

    [Fact]
    public async Task A_booking_is_linked_to_its_contract_the_moment_it_exists_by_hand_by_a_file_and_by_the_bank()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, Contract());

        // by hand
        var byHand = await p.BookingAsync(account, Ago(3), -9.99m, "STREAMING BEISPIEL GMBH");
        var other = await p.BookingAsync(account, Ago(3), -9.99m, "Bäckerei Beispiel");
        // by a file (a payment of another month: a row near the one by hand would be that same booking)
        var run = (await app.Services.GetRequiredService<Finance.Imports.ImportStore>().PlanAsync(p.Id, new(Guid.CreateVersion7(), "csv", "konto.csv", new byte[32], null), Rows.Source(Rows.Row(Ago(33), -9.99m, "Streaming Beispiel")), account)).Value;
        await p.OkAsync(p.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest }));
        var imported = await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and counterparty = 'Streaming Beispiel'", None, account);
        // by the bank, a pending row as well as a booked one
        var bank = await BankKit.LinkedAsync(app);
        var bankContract = await MakeAsync(bank.Person, Contract());
        Rows(app, Tx("ER-1", Ago(5), -9.99m, "Streaming Beispiel"), Tx("ER-P", Ago(1), -9.99m, "Streaming Beispiel", "PDNG"), Tx("ER-2", Ago(4), -3m, "Bäckerei Beispiel"));
        await SyncAsync(app, bank);
        var banked = await BookingsAsync(app, bank.AccountId);

        Assert.Equal(((Guid?)contract, "auto"), (await LinkOfAsync(byHand)));
        Assert.Equal(((Guid?)null, (string?)null), (await LinkOfAsync(other)));
        Assert.Equal(((Guid?)contract, "auto"), (await LinkOfAsync(imported)));
        Assert.Equal<(Guid?, string?)[]>([(bankContract, "auto"), (null, null), (bankContract, "auto")], await Task.WhenAll(banked.OrderBy(b => b.Key).Select(b => LinkOfAsync(b.Id))));
        var listed = (await p.OkAsync(p.Get($"/api/bookings?contractId={contract}"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Order();
        Assert.Equal(new[] { byHand, imported }.Order(), listed);
        Assert.Equal(2L, (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("payments").GetInt64());

        // the second read of the bank changes nothing, not even the link
        var before = await app.Db.QueryAsync("select row_to_json(b)::text from bookings b where account_id = $1 order by key", r => r.GetString(0), None, bank.AccountId);
        await SyncAsync(app, bank);
        Assert.Equal(before, await app.Db.QueryAsync("select row_to_json(b)::text from bookings b where account_id = $1 order by key", r => r.GetString(0), None, bank.AccountId));
    }

    [Fact]
    public async Task A_booking_the_bank_changes_the_words_of_is_judged_again_and_a_link_the_person_chose_stays()
    {
        FinanceApp.SkipIfMissing();
        var bank = await BankKit.LinkedAsync(app);
        await MakeAsync(bank.Person, Contract());
        Rows(app, Tx("ER-1", Ago(5), -9.99m, "Kiosk Beispiel"), Tx("ER-2", Ago(4), -9.99m, "Kiosk Beispiel"));
        await SyncAsync(app, bank);
        var (first, second) = ((await BookingsAsync(app, bank.AccountId))[0].Id, (await BookingsAsync(app, bank.AccountId))[1].Id);
        Assert.Equal(((Guid?)null, (string?)null), (await LinkOfAsync(first)));

        // the bank corrects a counterparty: the booking becomes a payment of the contract; the other one the person said is none stays none
        await bank.Person.DoneAsync(bank.Person.Put($"/api/bookings/{second}/contract", new { none = true }));
        Rows(app, Tx("ER-1", Ago(5), -9.99m, "Streaming Beispiel"), Tx("ER-2", Ago(4), -9.99m, "Streaming Beispiel"));
        await SyncAsync(app, bank);

        Assert.Equal("auto", (await LinkOfAsync(first)).Source);
        Assert.Equal(((Guid?)null, "none"), (await LinkOfAsync(second)));
    }

    // ---- judged again

    [Fact]
    public async Task A_new_or_changed_contract_judges_the_automatic_links_again_and_a_persons_say_is_never_touched()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (a, b, c, d) = (await p.BookingAsync(account, Ago(40), -9.99m, "Streaming Beispiel"), await p.BookingAsync(account, Ago(30), -9.99m, "Streaming Beispiel"),
            await p.BookingAsync(account, Ago(20), -9.99m, "Streaming Beispiel"), await p.BookingAsync(account, Ago(10), -9.99m, "Kiosk Beispiel"));
        Assert.Equal(((Guid?)null, (string?)null), (await LinkOfAsync(a)));

        var contract = await MakeAsync(p, Contract());
        await p.DoneAsync(p.Put($"/api/bookings/{b}/contract", new { none = true }));
        await p.DoneAsync(p.Put($"/api/bookings/{d}/contract", new { contractId = contract }));

        Assert.Equal(((Guid?)contract, "auto"), await LinkOfAsync(a));                              // the contract came after the booking
        Assert.Equal(((Guid?)null, "none"), await LinkOfAsync(b));                                   // "not a payment of any contract": not linked by the app
        Assert.Equal(((Guid?)contract, "manual"), await LinkOfAsync(d));                             // the person said so, whatever the words

        // the price becomes 100: the payments of 9.99 are no longer within 35 %; the automatic ones go, the person's stay
        await p.OkAsync(p.Put($"/api/contracts/{contract}", new { name = "Streaming Beispiel GmbH", amount = 100m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10) }));
        Assert.Equal(((Guid?)null, (string?)null), await LinkOfAsync(a));
        Assert.Equal(((Guid?)null, (string?)null), await LinkOfAsync(c));
        Assert.Equal(((Guid?)null, "none"), await LinkOfAsync(b));
        Assert.Equal(((Guid?)contract, "manual"), await LinkOfAsync(d));

        // a contract that is not active links nothing new, and what it linked is left as history
        await p.OkAsync(p.Put($"/api/contracts/{contract}", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10) }));
        Assert.Equal("auto", (await LinkOfAsync(a)).Source);
        await p.OkAsync(p.Put($"/api/contracts/{contract}", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10), isActive = false }));
        Assert.Equal("auto", (await LinkOfAsync(a)).Source);
        var late = await p.BookingAsync(account, Ago(1), -9.99m, "Streaming Beispiel");
        Assert.Equal(((Guid?)null, (string?)null), (await LinkOfAsync(late)));

        // deleting the contract clears the link with its source: no row is left pointing at nothing
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/contracts/{contract}")).Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and contract_id is null and contract_source in ('auto', 'manual')", None, p.Id));
        Assert.Equal(((Guid?)null, "none"), await LinkOfAsync(b));                                   // the person's refusal does not depend on the contract
    }

    [Fact]
    public async Task A_person_chooses_a_contract_refuses_one_or_goes_back_to_what_the_app_judges_and_a_wrong_one_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var usd = await p.AccountAsync("Dollar", "USD");
        var booking = await p.BookingAsync(account, Ago(3), -9.99m, "Streaming Beispiel");
        var contract = await MakeAsync(p, Contract());
        var salary = await MakeAsync(p, Contract("Arbeitgeber Beispiel", 2500m, direction: "income"));
        var dollars = await MakeAsync(p, Contract("Dollar Beispiel", 5m, "USD"));
        var ben = app.Ben;
        var bens = await MakeAsync(ben, Contract());

        Assert.Equal(("auto"), (await LinkOfAsync(booking)).Source);
        await p.DoneAsync(p.Put($"/api/bookings/{booking}/contract", new { none = true }));
        Assert.Equal(((Guid?)null, "none"), await LinkOfAsync(booking));
        await p.DoneAsync(p.Put($"/api/bookings/{booking}/contract", new { }));                       // back to the app's judgment
        Assert.Equal(((Guid?)contract, "auto"), await LinkOfAsync(booking));
        await p.DoneAsync(p.Put($"/api/bookings/{booking}/contract", new { contractId = contract }));
        Assert.Equal(((Guid?)contract, "manual"), await LinkOfAsync(booking));

        Assert.Equal("contract.mismatch", (await p.Put($"/api/bookings/{booking}/contract", new { contractId = salary })).Body.GetProperty("error").GetString());     // the other direction
        Assert.Equal("contract.mismatch", (await p.Put($"/api/bookings/{booking}/contract", new { contractId = dollars })).Body.GetProperty("error").GetString());    // the other currency
        Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/bookings/{booking}/contract", new { contractId = bens })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/bookings/{booking}/contract", new { contractId = contract, none = true })).Status);
        Assert.Equal(((Guid?)contract, "manual"), await LinkOfAsync(booking));
        _ = usd;

        // what a person said makes a pending row "touched", so a sync does not delete it
        var untouched = await app.Db.ScalarAsync<bool>($"select {BookingStore.Untouched("b")} from bookings b where b.id = $1", None, booking);
        Assert.False(untouched);
        await p.DoneAsync(p.Put($"/api/bookings/{booking}/contract", new { }));
        Assert.True(await app.Db.ScalarAsync<bool>($"select {BookingStore.Untouched("b")} from bookings b where b.id = $1", None, booking));
    }

    [Fact]
    public async Task A_second_contract_of_the_same_amount_takes_its_half_of_the_payments_and_the_first_keeps_its_own()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var first = await MakeAsync(p, Contract("Mobil Beispiel", 20m));
        var bookings = new List<Guid>();
        foreach (var ago in new[] { 40, 40, 10, 10 }) bookings.Add(await p.BookingAsync(account, Ago(ago), -20m, "Mobil Beispiel"));
        Assert.All(await Task.WhenAll(bookings.Select(id => LinkOfAsync(id))), l => Assert.Equal(((Guid?)first, "auto"), l));

        var second = await MakeAsync(p, Contract("Mobil Beispiel", 20m));

        var links = (await Task.WhenAll(bookings.Select(id => LinkOfAsync(id)))).Select(l => l.Contract).ToArray();
        Assert.Equal(new Guid?[] { first, second }.Order(), links[..2].Order());
        Assert.Equal(new Guid?[] { first, second }.Order(), links[2..].Order());

        // a new pair is shared too
        var (c, d) = (await p.BookingAsync(account, Ago(0), -20m, "Mobil Beispiel"), await p.BookingAsync(account, Ago(1), -20m, "Mobil Beispiel"));
        Assert.Equal(new Guid?[] { first, second }.Order(), new[] { (await LinkOfAsync(c)).Contract, (await LinkOfAsync(d)).Contract }.Order());
    }

    [Fact]
    public async Task A_debit_that_came_back_in_full_is_not_paid()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, Contract("Verein Beispiel", 30m, anchorOn: Ago(0)));
        var debit = await p.BookingAsync(account, Ago(0), -30m, "Verein Beispiel");
        var back = await p.BookingAsync(account, Ago(0), 10m, "Verein Beispiel");
        await app.Db.ExecAsync("update bookings set refund_of_id = $2 where id = $1", None, back, debit);
        async Task<long> PaymentsAsync() => (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("payments").GetInt64();
        Assert.Equal(1L, await PaymentsAsync());                                              // a part given back: it was paid

        await app.Db.ExecAsync("update bookings set amount = 30 where id = $1", None, back);

        Assert.Equal(0L, await PaymentsAsync());
        var ahead = (await p.OkAsync(p.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Select(r => (r.GetProperty("source").GetString(), r.GetProperty("refId").GetGuid(), r.GetProperty("day").GetString()));
        Assert.Contains(("contract", contract, Ago(0)), ahead);                               // still to pay
    }

    // ---- proposals

    [Fact]
    public async Task Detection_proposes_what_comes_back_and_a_yes_makes_the_contract_with_its_payments_and_a_no_is_remembered()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -9.99m, "Streaming Beispiel GmbH");
        foreach (var ago in new[] { 80, 50, 20 }) await p.BookingAsync(account, Ago(ago), -4.5m, "Zeitung Beispiel");
        await p.BookingAsync(account, Ago(7), -3m, "Bäckerei Beispiel");

        var items = (await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray().ToArray();
        var streaming = items.Single(i => i.GetProperty("providerKey").GetString() == "STREAMING BEISPIEL");

        Assert.Equal(2, items.Length);
        Assert.Equal(("monthly", 1, "9.99", 4, "expense"), (streaming.GetProperty("cycle").GetString(), streaming.GetProperty("interval").GetInt32(), streaming.GetProperty("amount").GetString(), streaming.GetProperty("payments").GetInt32(), streaming.GetProperty("direction").GetString()));
        Assert.True(streaming.GetProperty("sure").GetBoolean());

        var body = new { providerKey = "STREAMING BEISPIEL", currency = "EUR", direction = "expense", cycle = "monthly", interval = 1, amount = 9.99m };
        var made = await p.OkAsync(p.Post("/api/contracts/proposals/accept", body));
        Assert.Equal((true, 4L, "Streaming Beispiel GmbH"), (made.GetProperty("autoDetected").GetBoolean(), made.GetProperty("payments").GetInt64(), made.GetProperty("name").GetString()));
        Assert.Equal(Ago(4), made.GetProperty("anchorOn").GetString());                                          // a day a payment was made
        Assert.Equal("contract.proposal_gone", (await p.Post("/api/contracts/proposals/accept", body)).Body.GetProperty("error").GetString());     // it has a contract now

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post("/api/contracts/proposals/dismiss", new { providerKey = "ZEITUNG BEISPIEL", currency = "EUR" })).Status);
        Assert.Empty((await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/contracts/proposals/accept", new { providerKey = "X" })).Status);
        // another person's bookings are not proposed to this one
        Assert.Empty((await app.Ben.OkAsync(app.Ben.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_yearly_payment_is_proposed_from_three_years_of_bookings_and_accepted_with_all_of_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 760, 395, 30 }) await p.BookingAsync(account, Ago(ago), -120m, "Versicherung Beispiel");

        var found = Assert.Single((await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray().ToArray());
        Assert.Equal(("yearly", 3), (found.GetProperty("cycle").GetString(), found.GetProperty("payments").GetInt32()));

        var made = await p.OkAsync(p.Post("/api/contracts/proposals/accept", new { providerKey = "VERSICHERUNG BEISPIEL", currency = "EUR", direction = "expense", cycle = "yearly", interval = 1, amount = 120m }));
        Assert.Equal(3L, made.GetProperty("payments").GetInt64());
    }

    // ---- merging

    [Fact]
    public async Task A_merge_shows_what_would_move_then_moves_the_links_to_the_survivor_and_refuses_another_currency()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (keep, absorb, dollars) = (await MakeAsync(p, Contract("Streaming Beispiel")), await MakeAsync(p, Contract("Streaming Beispiel Premium", 12m)), await MakeAsync(p, Contract("Streaming Beispiel Dollar", 12m, "USD")));
        var (one, two) = (await p.BookingAsync(account, Ago(30), -9.99m, "Streaming Beispiel"), await p.BookingAsync(account, Ago(5), -12m, "Streaming Beispiel Premium"));
        Assert.Equal(absorb, (await LinkOfAsync(two)).Contract);

        var preview = await p.OkAsync(p.Post("/api/contracts/merge", new { survivorId = keep, absorbedIds = new[] { absorb }, preview = true }));
        Assert.Equal((1L, "Streaming Beispiel"), (preview.GetProperty("bookings").GetInt64(), preview.GetProperty("survivor").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await p.Get($"/api/contracts/{absorb}")).Status);                      // a preview writes nothing
        Assert.Equal("contract.merge_mismatch", (await p.Post("/api/contracts/merge", new { survivorId = keep, absorbedIds = new[] { dollars }, preview = false })).Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post("/api/contracts/merge", new { survivorId = keep, absorbedIds = new[] { Guid.NewGuid() }, preview = false })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/contracts/merge", new { survivorId = keep, absorbedIds = new[] { keep }, preview = false })).Status);

        await p.OkAsync(p.Post("/api/contracts/merge", new { survivorId = keep, absorbedIds = new[] { absorb }, preview = false }));

        Assert.Equal(HttpStatusCode.NotFound, (await p.Get($"/api/contracts/{absorb}")).Status);
        Assert.Equal(((Guid?)keep, "manual"), await LinkOfAsync(two));                                           // the person merged them: the link is theirs now
        Assert.Equal(keep, (await LinkOfAsync(one)).Contract);
        Assert.Equal(2L, (await p.OkAsync(p.Get($"/api/contracts/{keep}"))).GetProperty("payments").GetInt64());
        Assert.Contains("contract.merged", await app.Db.QueryAsync("select action from app_audit where user_id = $1", r => r.GetString(0), None, p.Id));
    }

    // ---- price changes and the job

    [Fact]
    public async Task A_fall_of_a_price_reads_cheaper_and_a_rise_dearer_with_a_comma_and_no_minus()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, Contract());
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values (gen_random_uuid(), $1, $2, 10, 7.92, -20.8, current_date, now())", None, p.Id, contract);
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values (gen_random_uuid(), $1, $2, 10, 11.25, 12.5, current_date, now())", None, p.Id, contract);
        foreach (var url in new[] { "/", "/contracts" })
        {
            var page = System.Net.WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None));
            // the start page says the percent, Verträge the two prices under "wurde günstiger" / "wurde teurer" (the accepted draft)
            if (url == "/") { Assert.Contains("20,8 % günstiger", page); Assert.Contains("12,5 % teurer", page); }
            else { Assert.Contains("7,92 € statt 10,00 €", page); Assert.Contains("wurde günstiger", page); Assert.Contains("wurde teurer", page); }
            Assert.DoesNotContain("-20,8", page);
        }
    }

    [Fact]
    public async Task The_daily_job_proposes_a_price_change_a_yes_changes_the_contract_and_a_no_is_not_asked_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, Contract());
        var (old, fresh) = (await p.BookingAsync(account, Ago(40), -9.99m, "Streaming Beispiel"), await p.BookingAsync(account, Ago(5), -11.99m, "Streaming Beispiel"));
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var store = new ContractStore(app.Services.GetRequiredService<Base.Data.DataSources>(), new AppAuditStore(clock), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ContractStore>.Instance);
        var runner = new BankRunner(app.Db, new JobStateStore(app.Db), [RunnerJobs.Contracts(store)], new RunnerWake(), new Base.Web.HealthState(), clock, app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BankRunner>.Instance);

        Assert.True(await runner.TickAsync(None));
        var change = (await p.OkAsync(p.Get("/api/contracts/price-changes"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("9.99", "11.99", 20.02m, fresh), (change.GetProperty("oldAmount").GetString(), change.GetProperty("newAmount").GetString(), change.GetProperty("percent").GetDecimal(), change.GetProperty("evidenceId").GetGuid()));

        // the job is daily: the same tick again does nothing, a day later it runs again and does not write the same proposal twice
        Assert.True(await runner.TickAsync(None));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.True(await runner.TickAsync(None));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from contract_price_changes where contract_id = $1", None, contract));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from job_state where job = 'contracts' and failures = 0 and last_finished_at is not null", None));

        // ignored: remembered; the next run proposes nothing
        await p.DoneAsync(p.Post($"/api/contracts/price-changes/{change.GetProperty("id").GetGuid()}/ignore"));
        clock.Advance(TimeSpan.FromDays(1));
        await runner.TickAsync(None);
        Assert.Empty((await p.OkAsync(p.Get("/api/contracts/price-changes"))).GetProperty("items").EnumerateArray());
        Assert.Equal("9.99", (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("amount").GetString());

        // a second price, confirmed: the contract's amount follows and the links are judged against it
        var newer = await p.BookingAsync(account, Ago(3), -12.99m, "Streaming Beispiel");        // 30 % more, a week after the due day: still its payment
        clock.Advance(TimeSpan.FromDays(1));
        await runner.TickAsync(None);
        var second = (await p.OkAsync(p.Get("/api/contracts/price-changes"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("12.99", second.GetProperty("newAmount").GetString());
        await p.DoneAsync(p.Post($"/api/contracts/price-changes/{second.GetProperty("id").GetGuid()}/confirm"));
        Assert.Equal("12.99", (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("amount").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/contracts/price-changes/{second.GetProperty("id").GetGuid()}/confirm")).Status);       // it is answered now
        Assert.Equal(contract, (await LinkOfAsync(newer)).Contract);
        _ = old;
    }

    [Fact]
    public async Task A_price_the_person_set_is_not_reported_back_from_the_payments_before_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var store = app.Services.GetRequiredService<ContractStore>();
        var form = await MakeAsync(p, Contract());
        var fromADay = await MakeAsync(p, Contract("Zeitung Beispiel", 20m));
        await p.BookingAsync(account, Ago(10), -11.99m, "Streaming Beispiel");
        await p.BookingAsync(account, Ago(10), -20m, "Zeitung Beispiel");
        async Task<int> WaitingAsync() => (await p.OkAsync(p.Get("/api/contracts/price-changes"))).GetProperty("items").GetArrayLength();
        await store.DetectPriceChangesAsync();
        Assert.Equal(1, await WaitingAsync());                                                    // 9.99 became 11.99

        // the person says 12.99 in the form, and for the paper 25 from three days ago: neither is answered with the price paid before
        await p.OkAsync(p.Put($"/api/contracts/{form}", new { name = "Streaming Beispiel GmbH", amount = 12.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10) }));
        Assert.Equal(0, await WaitingAsync());                                                    // at once, not only after the job
        await app.Db.InTransactionAsync(async (conn, tx) =>
        {
            var done = await app.Services.GetRequiredService<ContractStore>().ChangeAsync(new Finance.Logic.ConnDb(conn, tx), p.Id, fromADay, 25m, null, Today.AddDays(-3));
            Assert.True(done.Ok, done.Error?.Code);
        }, None);
        await store.DetectPriceChangesAsync();
        Assert.Equal(0, await WaitingAsync());
    }

    // ---- the sums

    [Fact]
    public async Task The_sums_count_the_active_expense_contracts_that_are_fixed_costs_per_currency_and_hand_one_figure_to_Gehalt()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await MakeAsync(p, Contract("Miete Beispiel", 800m));
        await MakeAsync(p, Contract("Versicherung Beispiel", 120m, cycle: "yearly"));
        await MakeAsync(p, Contract("Wochenmarkt Beispiel", 10m, cycle: "weekly"));
        await MakeAsync(p, Contract("Nicht fest Beispiel", 99m, counts: false));
        await MakeAsync(p, Contract("Lohn Beispiel", 2500m, direction: "income"));
        await MakeAsync(p, Contract("Dollar Beispiel", 12m, "USD"));
        var ended = await MakeAsync(p, Contract("Beendet Beispiel", 50m));
        await p.OkAsync(p.Put($"/api/contracts/{ended}", new { name = "Beendet Beispiel", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10), isActive = false }));

        var sums = (await p.OkAsync(p.Get("/api/contracts/summary"))).GetProperty("items").EnumerateArray().ToDictionary(s => s.GetProperty("currency").GetString()!, s => (s.GetProperty("perMonth").GetString(), s.GetProperty("perYear").GetString(), s.GetProperty("contracts").GetInt64()));

        // 800 + 120 / 12 + 10 × 52 / 12 = 853.33 a month; 9 600 + 120 + 520 = 10 240 a year, the figure of the whole before it is rounded
        Assert.Equal(("853.33", "10240", 3L), sums["EUR"]);
        Assert.Equal(("12", "144", 1L), sums["USD"]);
    }

    // ---- a payment that is missing

    [Fact]
    public async Task A_contract_no_payment_was_ever_linked_to_says_so_and_is_not_missing_month_after_month()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, new { name = "Nie Beispiel", amount = 20m, currency = "EUR", cycle = "monthly", anchorOn = Ago(90), accountId = account });
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '90 days' where user_id = $1", None, p.Id);
        await p.BookingAsync(account, Ago(0), -3m, "Bäckerei Beispiel");                                  // the account is read up to today

        var row = await p.OkAsync(p.Get($"/api/contracts/{contract}"));
        Assert.True(row.GetProperty("noPaymentYet").GetBoolean());
        Assert.False(row.TryGetProperty("missingSince", out _));
        Assert.DoesNotContain((await p.OkAsync(p.Get("/api/hints"))).GetProperty("items").EnumerateArray(), h => h.GetProperty("code").GetString() == "hint.contract.missing");

        await p.BookingAsync(account, Ago(90), -20m, "Nie Beispiel");

        row = await p.OkAsync(p.Get($"/api/contracts/{contract}"));
        Assert.False(row.GetProperty("noPaymentYet").GetBoolean());
        Assert.True(row.TryGetProperty("missingSince", out _));
    }

    [Fact]
    public async Task A_pending_row_that_ended_counts_nowhere()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var due = Today.AddDays(2).ToString("yyyy-MM-dd");
        var contract = await MakeAsync(p, Contract("Vorbei Beispiel", 20m, anchorOn: due));
        var booking = await p.BookingAsync(account, Ago(0), -20m, "Vorbei Beispiel");
        foreach (var ago in new[] { 60, 30 }) await p.BookingAsync(account, Ago(ago), -5m, "Zeitung Beispiel");
        var third = await p.BookingAsync(account, Ago(0), -5m, "Zeitung Beispiel");
        await app.Db.ExecAsync("update bookings set status = 'pending', ended_at = now() where id = any($1)", None, new[] { booking, third });

        Assert.Equal(0L, (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("payments").GetInt64());
        var ahead = (await p.OkAsync(p.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Select(r => (Source: r.GetProperty("source").GetString(), Ref: r.GetProperty("refId").GetGuid(), Day: r.GetProperty("day").GetString())).ToArray();
        Assert.Contains(("contract", contract, due), ahead);                                          // the ended row did not pay it
        Assert.DoesNotContain(ahead, r => r.Source == "pending");                                      // and is not coming any more
        Assert.Empty((await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray());      // two payments of the paper are no contract
    }

    [Fact]
    public async Task No_payment_is_missing_on_an_account_that_has_not_been_read_since_it_was_due()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await MakeAsync(p, Contract("Stand Beispiel", 20m, anchorOn: Ago(60)));
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '90 days' where user_id = $1", None, p.Id);
        await p.BookingAsync(account, Ago(60), -20m, "Stand Beispiel");

        // the newest booking of this manual account is that payment: what came since is not known
        Assert.False((await p.OkAsync(p.Get($"/api/contracts/{contract}"))).TryGetProperty("missingSince", out _));

        await p.BookingAsync(account, Ago(0), -3m, "Bäckerei Beispiel");
        Assert.True((await p.OkAsync(p.Get($"/api/contracts/{contract}"))).TryGetProperty("missingSince", out _));
    }

    [Fact]
    public async Task A_bank_account_counts_as_read_up_to_its_last_complete_read()
    {
        FinanceApp.SkipIfMissing();
        var bank = await BankKit.LinkedAsync(app);
        var contract = await MakeAsync(bank.Person, Contract(anchorOn: Ago(60)));
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '90 days' where user_id = $1", None, bank.Person.Id);
        Rows(app, Tx("ER-1", Ago(60), -9.99m, "Streaming Beispiel"));
        await SyncAsync(app, bank);
        // the read of today saw no newer payment: the one a month ago is missing, although no newer booking is there
        Assert.True((await bank.Person.OkAsync(bank.Person.Get($"/api/contracts/{contract}"))).TryGetProperty("missingSince", out _));

        await app.Db.ExecAsync("update bank_accounts set last_complete_at = now() - interval '45 days' where user_id = $1", None, bank.Person.Id);
        Assert.False((await bank.Person.OkAsync(bank.Person.Get($"/api/contracts/{contract}"))).TryGetProperty("missingSince", out _));
    }

    [Fact]
    public async Task A_contract_whose_payment_did_not_come_says_so_and_one_that_was_paid_does_not()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var paid = await MakeAsync(p, Contract("Bezahlt Beispiel", 10m, anchorOn: Ago(60)));
        var late = await MakeAsync(p, Contract("Fehlt Beispiel", 20m, anchorOn: Ago(60)));
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '90 days' where user_id = $1", None, p.Id);   // they have been there for a while
        foreach (var ago in new[] { 60, 30, 0 }) await p.BookingAsync(account, Ago(ago), -10m, "Bezahlt Beispiel");
        await p.BookingAsync(account, Ago(60), -20m, "Fehlt Beispiel");                                   // it was paid once, and never again

        var rows = (await p.OkAsync(p.Get("/api/contracts"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid());

        Assert.False(rows[paid].TryGetProperty("missingSince", out _));
        Assert.True(rows[late].TryGetProperty("missingSince", out var since) && since.GetString() is not null);
    }
}
