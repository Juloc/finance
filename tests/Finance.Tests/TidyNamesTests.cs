using System.Net;
using Base.Core;
using Base.Data;
using Finance.Categories;
using Finance.Jobs;
using Finance.Merchants;

namespace Finance.Tests;

/// <summary>"Gleicher Händler" and "Doppelte" of Aufräumen (ARCHITECTURE 13.14): which bank texts belong together, putting them together, and the way back. Invented data only.</summary>
public class TidyNamesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly HashSet<string> Nothing = [];

    private static BankName Text(string example, long count = 1, bool open = true) => new(MerchantIndex.Spelling(example), example, count, open);

    private static IReadOnlyList<MerchantGroup> Groups(BankName[] names, KnownSpelling[]? known = null, NameOffer[]? offers = null, HashSet<string>? apart = null) => MerchantGroups.Build(names, known ?? [], offers ?? [], apart ?? Nothing);

    private static KnownSpelling Known(Guid id, string name, string? spelling = null) => new(MerchantIndex.Spelling(spelling ?? name), id, name, DateTimeOffset.UnixEpoch);

    [Fact]
    public void The_same_words_without_numbers_and_legal_form_are_one_merchant()
    {
        var group = Assert.Single(Groups([Text("Drogerie Sonne", 3), Text("DROGERIE SONNE 0412"), Text("DROGERIE SONNE GMBH"), Text("Drogerie Mond"), Text("Kino am Park"), Text("Kino")]));
        Assert.Equal(("Drogerie Sonne", 5L, true, false), (group.Name, group.Bookings, group.Whole, group.ByAi));
        Assert.Equal(["DROGERIE SONNE", "DROGERIE SONNE 0412", "DROGERIE SONNE GMBH"], group.Names.Select(n => n.Norm).Order());
        // the answer "not the same" ends it
        Assert.Empty(Groups([Text("Drogerie Sonne"), Text("DROGERIE SONNE 0412")], apart: [MerchantGroups.ApartPrefix + group.Key]));
    }

    [Fact]
    public void A_text_that_only_differs_in_its_umlauts_goes_to_the_merchant_there_is()
    {
        var id = Guid.NewGuid();
        var group = Assert.Single(Groups([Text("BAECKEREI GRUEN 12"), Text("Bäckerei Grün", open: false)], [Known(id, "Bäckerei Grün")]));
        Assert.Equal((id, "Bäckerei Grün", false), (group.Merchant!.Value, group.Name, group.Whole));
        Assert.Equal("BAECKEREI GRUEN 12", Assert.Single(group.Names).Norm);
    }

    [Fact]
    public void A_group_never_takes_a_text_from_a_merchant_and_shows_what_its_spellings_take_along()
    {
        var id = Guid.NewGuid();
        var taking = Groups([Text("BLMKST"), Text("Tulpe Nord"), Text("Mein Tulpe Nord Laden")], offers: [new("Blumen", ["BLMKST", "TULPE NORD"])]);
        Assert.Contains(Assert.Single(taking).Names, n => n.Norm == "MEIN TULPE NORD LADEN");
        // "TULPE NORD" is longer than the "LADEN" its merchant finds the third text by, so it would win that text
        Assert.Empty(Groups([Text("BLMKST"), Text("Tulpe Nord"), Text("Mein Tulpe Nord Laden", open: false)], [Known(id, "Laden", "LADEN")], [new("Blumen", ["BLMKST", "TULPE NORD"])]));
    }

    [Fact]
    public void Only_a_name_and_numbers_of_ours_are_read_from_an_answer()
    {
        var read = MerchantPrompt.Read("Sure:\n```json\n[[\"Blumen|kiste\",1,2,9,1],[\"Zwei\",2,3],[\"\",4],[7,4],[\"X\",4],\"no\",{\"a\":1}]\n```", 4)!;
        Assert.Equal(["Blumen kiste", "Zwei"], read.Select(g => g.Name));
        Assert.Equal([0, 1], read[0].Texts);
        Assert.Equal([2], read[1].Texts);
        foreach (var none in new[] { "", "I cannot do that.", "[[\"a\",1" }) Assert.Null(MerchantPrompt.Read(none, 4));
    }

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("tn" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None));
    }

    private Task<string?> MerchantOfAsync(Guid booking) => app.Db.ScalarAsync<string?>("select m.name from bookings b left join merchants m on m.id = b.merchant_id where b.id = $1", None, booking);

    private async Task<IReadOnlyList<MerchantGroup>> OfAsync(Person p) => MerchantGroups.Build(await app.Db.QueryAsync(MerchantGroups.NamesSql(false), MerchantGroups.ReadName, None, p.Id),
        await app.Db.QueryAsync(MerchantGroups.MerchantsSql, MerchantGroups.ReadMerchant, None, p.Id), await app.Db.QueryAsync(MerchantGroups.OffersSql, MerchantGroups.ReadOffer, None, p.Id), Nothing);

    private Task<Guid> StepAsync(Person p) => app.Db.ScalarAsync<Guid>("select batch_id from tidy_name_steps where user_id = $1 and undone_at is null order by created_at desc limit 1", None, p.Id);

    [Fact]
    public async Task One_press_puts_them_together_new_bookings_follow_and_one_press_takes_them_apart()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var account = await p.AccountAsync();
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Drogerie Sonne");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "DROGERIE SONNE 0412");
        var other = await p.BookingAsync(account, "2026-11-03", -7m, "Schuster Drei");
        Assert.Contains("DROGERIE SONNE 0412", await HtmlAsync(p, "/tidy/merchants"));
        Assert.DoesNotContain("DROGERIE", await HtmlAsync(stranger, "/tidy/merchants"));
        var group = Assert.Single(await OfAsync(p));
        var box = ("take", group.Key + "|" + group.Stamp);

        // nobody else can take it, and a group that looked different is passed over
        await PostAsync(stranger, "/tidy/merchants", box);
        await PostAsync(p, "/tidy/merchants", ("take", group.Key + "|" + MerchantGroups.Hash("old")));
        Assert.Null(await MerchantOfAsync(one));

        Assert.Equal((HttpStatusCode.SeeOther, "/tidy/merchants"), await PostAsync(p, "/tidy/merchants", box));
        Assert.Equal(("Drogerie Sonne", "Drogerie Sonne", null), (await MerchantOfAsync(one), await MerchantOfAsync(two), await MerchantOfAsync(other)));
        Assert.Equal("Drogerie Sonne", await MerchantOfAsync(await p.BookingAsync(account, "2026-11-04", -8m, "DROGERIE SONNE 9 NORD")));
        Assert.Empty(await OfAsync(p));

        var step = await StepAsync(p);
        await PostAsync(stranger, "/tidy/merchants?undo=" + step);
        Assert.Equal("Drogerie Sonne", await MerchantOfAsync(one));
        await PostAsync(p, "/tidy/merchants?undo=" + step);
        Assert.Null(await MerchantOfAsync(one));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1", None, p.Id));
        Assert.Single(await OfAsync(p));
    }

    [Fact]
    public async Task A_merchant_that_was_used_since_stays_and_one_that_was_there_only_loses_what_it_got()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await p.BookingAsync(account, "2026-11-01", -5m, "Drogerie Sonne");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "DROGERIE SONNE 0412");
        var group = Assert.Single(await OfAsync(p));
        await PostAsync(p, "/tidy/merchants/" + group.Key, ("stamp", group.Stamp), ("name", "Sonne"), ("names", "DROGERIE SONNE"), ("names", "DROGERIE SONNE 0412"));
        Assert.Equal("Sonne", await MerchantOfAsync(two));
        await app.Db.ExecAsync("update merchants set color = 3, updated_at = now() + interval '1 second' where user_id = $1", None, p.Id);
        await PostAsync(p, "/tidy/merchants?undo=" + await StepAsync(p));
        Assert.Equal("Sonne", await MerchantOfAsync(two));

        // the merchant there is gets one more spelling and gives it back
        await p.OkAsync(p.Post("/api/merchants", new { name = "Bäckerei Grün", spellings = Array.Empty<string>() }));
        var bread = await p.BookingAsync(account, "2026-11-05", -3m, "BAECKEREI GRUEN 12");
        Assert.Null(await MerchantOfAsync(bread));
        var known = Assert.Single(await OfAsync(p));
        await PostAsync(p, "/tidy/merchants", ("take", known.Key + "|" + known.Stamp));
        Assert.Equal("Bäckerei Grün", await MerchantOfAsync(bread));
        await PostAsync(p, "/tidy/merchants?undo=" + await StepAsync(p));
        Assert.Null(await MerchantOfAsync(bread));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1 and name = 'Bäckerei Grün'", None, p.Id));
    }

    [Fact]
    public async Task Two_groups_that_get_one_name_in_one_press_go_back_with_one_press()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await p.BookingAsync(account, "2026-11-01", -5m, "Drogerie Sonne");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "DROGERIE SONNE 0412");
        var three = await p.BookingAsync(account, "2026-11-03", -7m, "SNN*ONLINE");
        await p.BookingAsync(account, "2026-11-04", -8m, "Sonnenversand");
        var ai = new MerchantAi(app.Db, (_, _, _, _) => Task.FromResult<Result<string>>("[[\"Drogerie Sonne\",1,2]]"), TimeProvider.System);
        await ai.RunAsync(p.Id, JobProgress.None, None);
        var groups = await OfAsync(p);
        Assert.Equal(2, groups.Count);
        await PostAsync(p, "/tidy/merchants", [.. groups.Select(g => ("take", g.Key + "|" + g.Stamp))]);
        Assert.Equal(("Drogerie Sonne", "Drogerie Sonne"), (await MerchantOfAsync(two), await MerchantOfAsync(three)));
        await PostAsync(p, "/tidy/merchants?undo=" + await StepAsync(p));
        Assert.Equal((null, null), (await MerchantOfAsync(two), await MerchantOfAsync(three)));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task What_was_left_out_must_not_hold_what_was_chosen_and_no_is_remembered_until_it_is_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await p.BookingAsync(account, "2026-11-01", -5m, "Drogerie Sonne");
        await p.BookingAsync(account, "2026-11-02", -6m, "DROGERIE SONNE 0412");
        var group = Assert.Single(await OfAsync(p));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/tidy/merchants/" + group.Key, ("stamp", group.Stamp), ("name", "Sonne"), ("names", "DROGERIE SONNE"))).Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1", None, p.Id));

        await PostAsync(p, "/tidy/merchants", ("do", "apart"), ("key", group.Key));
        Assert.DoesNotContain("DROGERIE SONNE 0412", await HtmlAsync(p, "/tidy/merchants"));
        Assert.Contains("/tidy/merchants?again=" + group.Key, await HtmlAsync(p, "/history"));
        await PostAsync(p, "/tidy/merchants?again=" + group.Key);
        Assert.Contains("DROGERIE SONNE 0412", await HtmlAsync(p, "/tidy/merchants"));
    }

    [Fact]
    public async Task The_AI_sees_no_hidden_account_is_asked_once_and_only_proposes()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (open, hidden) = (await p.AccountAsync("Offen"), await p.AccountAsync("Geheim"));
        var one = await p.BookingAsync(open, "2026-11-01", -5m, "BLMKST*ONLINE");
        await p.BookingAsync(open, "2026-11-02", -6m, "Blumenkiste Versand");
        await p.BookingAsync(hidden, "2026-11-03", -7m, "Geheimer Laden");
        await PostAsync(p, "/settings/tidy-ai", ("shown", open.ToString()), ("shown", hidden.ToString()), ("see", open.ToString()));
        var asked = new List<string>();
        var ai = new MerchantAi(app.Db, (_, _, text, _) => { asked.Add(text); return Task.FromResult<Result<string>>("[[\"Blumenkiste\",1,2]]"); }, TimeProvider.System);

        Assert.Equal(new TidyOffered(1), (await ai.RunAsync(p.Id, JobProgress.None, None)).Result);
        Assert.DoesNotContain("Geheimer", Assert.Single(asked));
        Assert.Null(await MerchantOfAsync(one));
        Assert.Contains("Vorschlag der KI", await HtmlAsync(p, "/tidy/merchants"));
        // nothing new, no second question
        await ai.RunAsync(p.Id, JobProgress.None, None);
        Assert.Single(asked);
        var group = Assert.Single(await OfAsync(p));
        await PostAsync(p, "/tidy/merchants", ("take", group.Key + "|" + group.Stamp));
        Assert.Equal("Blumenkiste", await MerchantOfAsync(one));

        await p.BookingAsync(open, "2026-11-04", -6m, "Neuer Laden");
        var talk = new MerchantAi(app.Db, (_, _, _, _) => Task.FromResult<Result<string>>("No list today."), TimeProvider.System);
        Assert.NotNull((await talk.RunAsync(p.Id, JobProgress.None, None)).Failure);
    }

    [Fact]
    public async Task A_payment_that_stands_twice_is_answered_in_the_list_and_the_answer_goes_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var account = await p.AccountAsync();
        var day = DateTime.Now.AddDays(-5).ToString("yyyy-MM-dd");
        var hand = await p.BookingAsync(account, day, -86.40m, "Werkstatt Beispiel");
        var bank = await p.BookingAsync(account, day, -86.40m, "Werkstatt Beispiel");
        await app.Db.ExecAsync("delete from booking_origins where booking_id = $1", None, bank);
        await app.Db.ExecAsync("update bookings set key = 'er:' || id, first_seen_at = first_seen_at + interval '1 minute' where id = $1", None, bank);
        var key = Finance.Hints.SamePayment.Key(hand, bank);
        Assert.Contains(key, await HtmlAsync(p, "/tidy/double"));
        Task<bool> HiddenAsync() => app.Db.ScalarAsync<bool>("select is_ignored from bookings where id = $1", None, hand);

        await PostAsync(stranger, "/tidy/double", ("key", key), ("do", "same"));
        Assert.False(await HiddenAsync());
        await PostAsync(p, "/tidy/double", ("key", key), ("do", "same"));
        Assert.True(await HiddenAsync());
        Assert.Contains("Als eine Zahlung gespeichert", await HtmlAsync(p, "/history"));
        await PostAsync(p, "/tidy/double?again=" + Uri.EscapeDataString(key));
        Assert.False(await HiddenAsync());
        await PostAsync(p, "/tidy/double", ("key", key), ("do", "two"));
        Assert.False(await HiddenAsync());
        Assert.Contains("Keine Duplikate", await HtmlAsync(p, "/tidy/double"));
    }
}
