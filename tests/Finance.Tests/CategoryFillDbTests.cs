using Base.Data;
using Finance.Categories;
using Finance.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The parts of "fewer bookings without a category" that need a PostgreSQL (ARCHITECTURE 13.2, 13.3): the contract's category on insert, the person's history, the transfer
/// between own accounts by the counterparty's IBAN token, the one-time fill of old bookings with its notice and its way back. Invented data only (SEC-06).
/// </summary>
public class CategoryFillDbTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("k" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> IdOfAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private async Task<(Guid? Category, string? Source, bool Transfer)> StateAsync(Guid booking) =>
        (await app.Db.QueryAsync("select category_id, category_source, is_transfer from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.TextOrNull(1), r.GetBoolean(2)), None, booking)).Single();

    // ---- the contract's category

    [Fact]
    public async Task A_booking_that_pays_a_contract_with_a_category_gets_it_and_a_category_the_person_set_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (utilities, leisure) = (await IdOfAsync(p, "housing.utilities"), await IdOfAsync(p, "leisure"));
        var made = await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = DateTime.Now.AddDays(-10).ToString("yyyy-MM-dd"), countsAsFixedCost = true }));
        await app.Db.ExecAsync("update contracts set category_id = $2 where user_id = $1", None, p.Id, utilities);

        var paid = await p.BookingAsync(account, "2026-11-03", -9.99m, "Streaming Beispiel");
        var other = await p.BookingAsync(account, "2026-11-03", -9.99m, "Bude Beispiel");

        Assert.Equal(((Guid?)utilities, "contract", false), await StateAsync(paid));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(other));

        await p.OkAsync(p.Put($"/api/bookings/{paid}/category", new { categoryId = leisure }));
        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(((Guid?)leisure, "manual", false), await StateAsync(paid));
    }

    // ---- a transfer between own accounts, by the counterparty's IBAN token

    private static readonly string SecondIban = string.Concat("DE", "00", new string('1', 18)), ThirdIban = string.Concat("DE", "00", new string('2', 18)), StrangerIban = string.Concat("DE", "00", new string('3', 18));

    private static byte[] Token(string iban) => Convert.FromHexString(Rows.Tokens.Of(iban));

    [Fact]
    public async Task A_booking_to_another_account_of_the_person_is_an_Umbuchung_by_the_IBAN_token_and_a_stranger_is_not()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, savings, kept) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"), await p.AccountAsync("Partner"));
        await p.OkAsync(p.Put($"/api/accounts/{giro}", new { name = "Giro", kind = "current", iban = FinanzguruWorkbook.SampleIban }));
        await p.OkAsync(p.Put($"/api/accounts/{savings}", new { name = "Sparen", kind = "savings", iban = SecondIban }));
        // an account kept for somebody else is the person's too; it is known by an id of account_ids
        await app.Db.ExecAsync("insert into account_ids (user_id, account_id, kind, token, last4, created_at) values ($1, $2, 'iban', $3, 'xxxx', now())", None, p.Id, kept, Token(ThirdIban));

        var toSavings = await p.BookingAsync(giro, "2026-11-03", -100m, "Max Beispiel");
        var toKept = await p.BookingAsync(giro, "2026-11-04", -40m, "Erika Beispiel");
        var toStranger = await p.BookingAsync(giro, "2026-11-05", -30m, "Kiosk Beispiel");
        var toItself = await p.BookingAsync(giro, "2026-11-06", -20m, "Eigenes Konto");
        var noToken = await p.BookingAsync(giro, "2026-11-07", -10m, "Ohne Angabe");
        foreach (var (id, iban) in new[] { (toSavings, SecondIban), (toKept, ThirdIban), (toStranger, StrangerIban), (toItself, FinanzguruWorkbook.SampleIban) })
            await app.Db.ExecAsync("update bookings set counter_iban_token = $2, counter_iban_last4 = $3 where id = $1", None, id, Token(iban), iban[^4..]);

        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));

        Assert.True((await StateAsync(toSavings)).Transfer);
        Assert.True((await StateAsync(toKept)).Transfer);
        Assert.Equal("rule", await app.Db.ScalarAsync<string>("select transfer_source from bookings where id = $1", None, toSavings));
        Assert.False((await StateAsync(toStranger)).Transfer);
        Assert.False((await StateAsync(toItself)).Transfer);                    // its own account is no other account
        Assert.False((await StateAsync(noToken)).Transfer);

        // another person's account with the same IBAN is not the person's own
        var q = await PersonAsync();
        var account = await q.AccountAsync("Giro");
        var lone = await q.BookingAsync(account, "2026-11-03", -5m, "Max Beispiel");
        await app.Db.ExecAsync("update bookings set counter_iban_token = $2 where id = $1", None, lone, Token(SecondIban));
        await q.OkAsync(q.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.False((await StateAsync(lone)).Transfer);
    }

    [Fact]
    public async Task A_person_seeded_before_Gambling_existed_gets_it_under_Freizeit_and_a_booking_of_Lotto24_lands_there()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var gambling = await IdOfAsync(p, "leisure.gambling");
        var booking = await p.BookingAsync(await p.AccountAsync(), "2026-11-03", -12m, "Lotto24 GmbH");
        Assert.Equal(((Guid?)gambling, "chain", false), await StateAsync(booking));

        // an earlier person: the key is gone, the migration's statement puts it back under their Freizeit, once
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where id = $1", None, booking);
        await app.Db.ExecAsync("delete from categories where user_id = $1 and key = 'leisure.gambling'", None, p.Id);
        const string sql = "insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at) select gen_random_uuid(), p.user_id, 'leisure.gambling', p.id, case when s.language = 'en' then 'Gambling' else 'Glücksspiel' end, null, 'star', 104, true, now(), now() from categories p join category_seeds s on s.user_id = p.user_id where p.user_id = $1 and p.key = 'leisure' and not exists (select 1 from categories x where x.user_id = p.user_id and x.key = 'leisure.gambling')";
        await app.Db.ExecAsync(sql, None, p.Id);
        await app.Db.ExecAsync(sql, None, p.Id);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and key = 'leisure.gambling'", None, p.Id));
    }

    // ---- the one-time fill of old bookings, its notice and its way back

    [Fact]
    public async Task The_fill_categorises_only_what_is_certain_counts_it_and_takes_back_exactly_those_that_are_unchanged()
    {
        FinanceApp.SkipIfMissing();
        var store = app.Services.GetRequiredService<CategoryFillStore>();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (leisure, food, gambling) = (await IdOfAsync(p, "leisure"), await IdOfAsync(p, "food"), await IdOfAsync(p, "leisure.gambling"));
        async Task<Guid> Old(string who, decimal amount = -5m) => await p.BookingAsync(account, "2026-10-01", amount, who);

        // history: three of "Kiosk Beispiel" were put in Freizeit by the person, one is still open; "Bunt Beispiel" has two categories among its decided ones
        var kiosk = new[] { await Old("Kiosk Beispiel"), await Old("Kiosk Beispiel"), await Old("Kiosk Beispiel") };
        var kioskOpen = await Old("Kiosk Beispiel");
        var bunt = new[] { await Old("Bunt Beispiel"), await Old("Bunt Beispiel"), await Old("Bunt Beispiel") };
        var buntOpen = await Old("Bunt Beispiel");
        var lotto = await Old("Lotto24 GmbH", -12m);
        var unknown = await Old("Unbekannter Laden");
        var manualOne = await Old("Wieder Beispiel");
        foreach (var id in kiosk) await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = leisure }));
        await p.OkAsync(p.Put($"/api/bookings/{bunt[0]}/category", new { categoryId = leisure }));
        await p.OkAsync(p.Put($"/api/bookings/{bunt[1]}/category", new { categoryId = leisure }));
        await p.OkAsync(p.Put($"/api/bookings/{bunt[2]}/category", new { categoryId = food }));
        await p.OkAsync(p.Put($"/api/bookings/{manualOne}/category", new { categoryId = food }));
        // as they were before this version: the open ones and the lottery have no category
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where id = any($1)", None, new[] { kioskOpen, buntOpen, lotto, unknown });
        // an Umbuchung to the person's own savings account, named by its IBAN token
        var savings = await p.AccountAsync("Sparen");
        await p.OkAsync(p.Put($"/api/accounts/{savings}", new { name = "Sparen", kind = "savings", iban = SecondIban }));
        var toSavings = await Old("Max Beispiel", -50m);
        await app.Db.ExecAsync("update bookings set counter_iban_token = $2 where id = $1", None, toSavings, Token(SecondIban));

        Assert.Null(await store.NoticeAsync(p.Id, None));
        var changed = await store.RunAsync(p.Id, None);

        Assert.Equal(3L, changed);                                                           // the kiosk, the lottery and the transfer
        Assert.Equal(((Guid?)leisure, "learned", false), await StateAsync(kioskOpen));
        Assert.Equal(((Guid?)gambling, "chain", false), await StateAsync(lotto));
        Assert.Equal(((Guid?)null, (string?)null, true), await StateAsync(toSavings));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(buntOpen));       // two categories: not sure
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(unknown));
        Assert.Equal(((Guid?)food, "manual", false), await StateAsync(manualOne));           // what the person set is never touched
        var notice = (await store.NoticeAsync(p.Id, None))!;
        Assert.Equal(3L, notice.Count);
        var list = (await store.ListAsync(p.Id, notice.RunId, None))!;
        Assert.Equal(3, list.Rows.Count);
        Assert.All(list.Rows, r => Assert.True(r.Unchanged));
        Assert.Null(await store.ListAsync((await PersonAsync()).Id, notice.RunId, None));    // a run of somebody else is not found
        Assert.Equal(0L, await store.RunAsync(p.Id, None));                                  // a second pass finds nothing more

        // the person changes one of them; "Rückgängig" takes back the others only
        await p.OkAsync(p.Put($"/api/bookings/{lotto}/category", new { categoryId = food }));
        var undone = await store.UndoAsync(p.Id, notice.RunId, None);
        Assert.Equal(2L, undone.Value);
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(kioskOpen));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(toSavings));
        Assert.Equal(((Guid?)food, "manual", false), await StateAsync(lotto));
        Assert.Equal(((Guid?)leisure, "manual", false), await StateAsync(kiosk[0]));
        Assert.Null(await store.NoticeAsync(p.Id, None));
        Assert.False((await store.UndoAsync(p.Id, notice.RunId, None)).Ok);                  // closed: nothing to take back twice
        Assert.Equal(0L, await store.RunAsync(p.Id, None));                                  // what was taken back is not filled again
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(kioskOpen));
    }

    [Fact]
    public async Task Hiding_the_notice_closes_the_persons_own_fill_and_never_the_one_of_somebody_else()
    {
        FinanceApp.SkipIfMissing();
        var (p, other, run) = (await PersonAsync(), await PersonAsync(), Guid.NewGuid());
        await app.Db.ExecAsync("insert into category_fills (id, user_id, created_at) values ($1, $2, now())", None, run, p.Id);

        async Task<System.Net.HttpStatusCode> HideAsync(Person who)
        {
            var request = Person.Request(HttpMethod.Post, $"/bookings/filled/{run}/dismiss", null, who.Cookie);
            request.Content = new FormUrlEncodedContent([new("_", "1")]);
            return (await who.SendRawAsync(request)).StatusCode;
        }
        Task<string?> ClosedAsync() => app.Db.ScalarAsync<string?>("select closed_by from category_fills where id = $1", None, run);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, await HideAsync(other));
        Assert.Null(await ClosedAsync());
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, await HideAsync(p));
        Assert.Equal("dismissed", await ClosedAsync());
    }

    [Fact]
    public async Task Giving_an_account_its_IBAN_on_the_page_links_the_transfer_it_makes_possible()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, savings) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var gone = await p.BookingAsync(giro, "2026-11-03", -100m, "Max Beispiel");
        var came = await p.BookingAsync(savings, "2026-11-03", 100m, "Max Beispiel");
        await app.Db.ExecAsync("update bookings set counter_iban_token = $2, counter_iban_last4 = $3 where id = $1", None, gone, Token(SecondIban), SecondIban[^4..]);
        Assert.False((await StateAsync(gone)).Transfer);

        var request = Person.Request(HttpMethod.Post, $"/accounts/{savings}/edit", null, p.Cookie);
        request.Content = new FormUrlEncodedContent([new("name", "Sparkonto"), new("kind", "savings"), new("currency", "EUR"), new("inNetWorth", "on"), new("iban", SecondIban), new("_", "1")]);
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await p.SendRawAsync(request)).StatusCode);

        Assert.Equal("Sparkonto", await app.Db.ScalarAsync<string>("select name from accounts where id = $1", None, savings));
        Assert.True((await StateAsync(gone)).Transfer);
        Assert.True((await StateAsync(came)).Transfer);
    }

    // ---- the shops: the run over old bookings, its way back and the sentence

    [Fact]
    public async Task The_run_over_old_bookings_knows_shops_leaves_linked_transfers_alone_and_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, savings) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var bakery = await p.BookingAsync(giro, "2026-11-03", -4m, "Landbäckerei Beispiel");
        var chain = await p.BookingAsync(giro, "2026-11-04", -30m, "HUNDM 0815");
        var person = await p.BookingAsync(giro, "2026-11-05", -20m, "Hans Bäcker");
        var leg = await p.BookingAsync(giro, "2026-11-06", -50m, "Bäckerei Beispiel");
        var other = await p.BookingAsync(savings, "2026-11-06", 50m, "Bäckerei Beispiel");
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("update bookings set transfer_id = $2, is_transfer = true, transfer_source = 'auto' where id in ($1, $3)", None, leg, Guid.NewGuid(), other);
        var fills = app.Services.GetRequiredService<CategoryFillStore>();

        Assert.Equal(2, await fills.RunAsync(p.Id, None));

        var (food, clothing) = (await IdOfAsync(p, "food.bakery"), await IdOfAsync(p, "shopping.clothing"));
        Assert.Equal(((Guid?)food, "word", false), await StateAsync(bakery));
        Assert.Equal(((Guid?)clothing, "chain", false), await StateAsync(chain));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(person));
        Assert.Equal(((Guid?)null, (string?)null, true), await StateAsync(leg));
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), await app.Db.ScalarAsync<DateOnly>("select category_decided_on from bookings where id = $1", None, bakery));
        var window = await (await p.RawGetAsync($"/bookings/{bakery}/edit", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("steht im Namen", window);

        var run = (await fills.NoticeAsync(p.Id, None))!;
        Assert.Equal(2, (await fills.UndoAsync(p.Id, run.RunId, None)).Value);
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(bakery));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(chain));
        Assert.Equal(0, await fills.RunAsync(p.Id, None));
    }
}
