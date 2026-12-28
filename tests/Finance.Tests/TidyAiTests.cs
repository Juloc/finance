using System.Net;
using Base.Core;
using Base.Data;
using Base.Web;
using Finance.Categories;
using Finance.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>What the AI is asked about categories and what becomes of its answer (ARCHITECTURE 13.13). The AI is made up here; nothing leaves the test. Invented data only.</summary>
public class TidyAiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData("Miete DE89 3704 0044 0532 0130 00 Dez", "Miete # Dez")]
    [InlineData("DE89370400440532013000", "#")]
    [InlineData("Karte 4111 1111 1111 1111 Laden 12", "Karte # Laden 12")]
    [InlineData("Rechnung 2026-11-04 an wer@beispiel.example", "Rechnung # an #")]
    [InlineData("Zeile eins\r\nZeile|zwei", "Zeile eins Zeile zwei")]
    [InlineData(null, "")]
    public void What_leaves_the_house_holds_no_numbers_of_accounts_or_cards_and_no_address(string? text, string clean) => Assert.Equal(clean, TidyPrompt.Clean(text, 80));

    [Fact]
    public void Only_pairs_of_our_own_numbers_are_read_from_an_answer()
    {
        TidyTarget[] targets = [new(Guid.NewGuid(), "Wohnen"), new(Guid.NewGuid(), "Freizeit")];
        var read = TidyPrompt.Read("Gladly:\n```json\n[[1,2],[2,0],[3,9],[7,1],[1,1],[\"4\",1],[4],{\"5\":1}]\n```", targets, 5)!;
        Assert.Equal(new Dictionary<int, Guid?> { [0] = targets[1].Id, [1] = null }, read);
        foreach (var none in new[] { "", "I cannot do that.", "[[1,2", "]1,2[" }) Assert.Null(TidyPrompt.Read(none, targets, 5));
        Assert.Empty(TidyPrompt.Read("[]", targets, 5)!);
    }

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("ta" + Guid.NewGuid().ToString("N")[..8]);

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

    /// <summary>An AI that gives every payee of the question the category with this name.</summary>
    private TidyAi Answering(List<string> asked, string category) => new(app.Db, (_, _, text, _) =>
    {
        asked.Add(text);
        var number = text.Split('\n').Single(l => l.EndsWith("|" + category, StringComparison.Ordinal)).Split('|')[0];
        var payees = text[(text.IndexOf("Payees:", StringComparison.Ordinal) + 8)..].Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        return Task.FromResult<Result<string>>("[" + string.Join(',', Enumerable.Range(1, payees).Select(n => $"[{n},{number}]")) + "]");
    }, TimeProvider.System);

    private Task<string?> CategoryAsync(Guid booking) => app.Db.ScalarAsync<string?>("select c.key from bookings b left join categories c on c.id = b.category_id where b.id = $1", None, booking);

    [Fact]
    public async Task The_AI_only_proposes_the_person_takes_all_with_one_press_and_takes_them_back_with_one()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var (open, hidden) = (await p.AccountAsync("Offen"), await p.AccountAsync("Geheim"));
        await p.OkAsync(p.Get("/api/categories"));
        var one = await p.BookingAsync(open, "2026-11-01", -5m, "Pflanzenhof Zwei");
        var two = await p.BookingAsync(open, "2026-11-02", -6m, "Schuster Drei");
        var secret = await p.BookingAsync(hidden, "2026-11-03", -7m, "Geheimer Laden");
        await PostAsync(p, "/settings/tidy-ai", ("shown", open.ToString()), ("shown", hidden.ToString()), ("see", open.ToString()));

        var asked = new List<string>();
        var ai = Answering(asked, "Wohnen");
        var end = await ai.RunAsync(p.Id, JobProgress.None, None);

        Assert.Equal(new TidyOffered(2), end.Result);
        Assert.Contains("|Pflanzenhof Zwei|", Assert.Single(asked));
        Assert.DoesNotContain("Geheimer", asked[0]);
        Assert.Null(await CategoryAsync(one));
        // what was answered is not asked again
        Assert.Equal(new TidyOffered(0), (await ai.RunAsync(p.Id, JobProgress.None, None)).Result);
        Assert.Single(asked);

        var html = await HtmlAsync(p, "/tidy?what=offers");
        Assert.Contains("Vorschlag der KI", html);
        Assert.DoesNotContain("Geheimer Laden", html);
        Assert.DoesNotContain("Pflanzenhof", await HtmlAsync(stranger, "/tidy?what=offers"));

        var home = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and key = 'housing'", None, p.Id);
        (string, string)[] form = [("do", "take"), ("take", home + "|o.n.PFLANZENHOF ZWEI"), ("take", home + "|o.n.SCHUSTER DREI")];
        await PostAsync(stranger, "/tidy?what=offers", form);
        Assert.Null(await CategoryAsync(one));
        Assert.Equal((HttpStatusCode.SeeOther, "/tidy?what=offers"), await PostAsync(p, "/tidy?what=offers", form));
        Assert.Equal(("housing", "housing", null), (await CategoryAsync(one), await CategoryAsync(two), await CategoryAsync(secret)));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from category_rules where user_id = $1", None, p.Id));
        Assert.Contains("Wohnen · 2 Buchungen", await HtmlAsync(p, "/history"));

        // money between the person's own accounts can be proposed too, and goes back with the rest
        var own = await p.BookingAsync(open, "2026-11-04", -50m, "Mein Sparkonto Beispiel");
        await Answering([], TidyTarget.Move.Path).RunAsync(p.Id, JobProgress.None, None);
        Assert.Contains("Umbuchung", await HtmlAsync(p, "/tidy?what=offers"));
        await PostAsync(p, "/tidy?what=offers", ("do", "take"), ("take", Guid.Empty + "|o.n.MEIN SPARKONTO BEISPIEL"));
        Task<bool> Moved() => app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1 and category_id is null", None, own);
        Assert.True(await Moved());
        await PostAsync(p, "/tidy?what=offers&undo=" + await app.Db.ScalarAsync<Guid>("select batch_id from tidy_steps where user_id = $1 and transfer = 'always'", None, p.Id));
        Assert.False(await Moved());

        var batch = await app.Db.ScalarAsync<Guid>("select batch_id from tidy_steps where user_id = $1 and transfer is null limit 1", None, p.Id);
        await PostAsync(p, "/tidy?what=offers&undo=" + batch);
        Assert.Equal((null, null), (await CategoryAsync(one), await CategoryAsync(two)));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from category_rules where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task What_the_persons_own_bookings_say_costs_no_question_and_an_unusable_answer_keeps_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var home = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "housing").GetProperty("id").GetGuid();
        await p.OkAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Nord")}/category", new { categoryId = home }));
        await p.BookingAsync(account, "2026-11-02", -6m, "Pflanzenhof Sued");
        var asked = new List<string>();
        await Answering(asked, "Wohnen").RunAsync(p.Id, JobProgress.None, None);
        Assert.Empty(asked);
        Assert.Contains("wie frühere Buchungen", await HtmlAsync(p, "/tidy?what=offers"));

        await p.BookingAsync(account, "2026-11-03", -7m, "Schuster Drei");
        var talk = await new TidyAi(app.Db, (_, _, _, _) => Task.FromResult<Result<string>>("No list today."), TimeProvider.System).RunAsync(p.Id, JobProgress.None, None);
        Assert.Equal("ai_failed", talk.Failure!.Code);
        var away = await new TidyAi(app.Db, (_, _, _, _) => Task.FromResult<Result<string>>(AiCodes.LimitError()), TimeProvider.System).RunAsync(p.Id, JobProgress.None, None);
        Assert.Equal("ai_limit", away.Failure!.Code);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from tidy_offers where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task Without_an_AI_the_key_leads_to_its_settings_and_only_who_asked_for_it_is_looked_at_weekly()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        Assert.StartsWith("/settings/ai?next=", (await PostAsync(p, "/tidy?what=offers", ("do", "ask"))).Location);
        await PostAsync(p, "/settings/tidy-ai", ("weekly", "1"));
        var people = await Answering([], "Wohnen").WeeklyPeopleAsync(None);
        Assert.Contains(p.Id, people);
        Assert.DoesNotContain(other.Id, people);
    }

    [Fact]
    public async Task The_page_says_which_AI_answers_and_never_shows_its_key()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        async Task<string> PageAsync() => WebUtility.HtmlDecode(await (await p.RawGetAsync("/settings/tidy-ai", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("Keine KI verbunden", await PageAsync());
        var keys = app.Services.GetRequiredService<HubKeyStore>();
        await keys.SaveAiAsync("https://ai.example.com", null, "made-up-key-of-the-ai", None);
        try
        {
            var html = await PageAsync();
            Assert.Contains("ai.example.com", html);
            Assert.Contains("Standardmodell", html);
            Assert.Contains("Aktivieren", html);
            Assert.DoesNotContain("made-up-key-of-the-ai", html);
            await app.Db.ExecAsync("insert into instance_settings (key, value) values ('ai.model', '\"maker/model-one\"')", None);
            await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.enabled', 'true')", None, p.Id);
            html = await PageAsync();
            Assert.Contains("Modell maker/model-one", html);
            Assert.DoesNotContain("Aktivieren", html);
        }
        finally { await app.Db.ExecAsync("delete from instance_settings where key like 'ai.%'", None); }
    }
}
