using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>One person's setup state (the way, the marks, the dismissed reminder) is theirs: another person neither reads nor changes it (DATA-03).</summary>
public sealed class SetupIsolationTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> SendAsync(Person p, HttpMethod method, string url, params (string, string)[] fields)
    {
        var request = Person.Request(method, url, null, p.Cookie);
        if (method == HttpMethod.Post) request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = method == HttpMethod.Post ? await p.SendRawAsync(request) : await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Annas_choice_marks_and_dismissal_are_not_seen_or_changed_by_Ben()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("sa" + Guid.NewGuid().ToString("N")[..8]);
        var ben = await app.NewPersonAsync("sb" + Guid.NewGuid().ToString("N")[..8]);
        await SendAsync(anna, HttpMethod.Post, "/einrichtung/hi", ("do", "next"));
        await SendAsync(anna, HttpMethod.Post, "/einrichtung/way", ("do", "next"), ("way", "fints"));
        await SendAsync(anna, HttpMethod.Post, "/einrichtung/fints", ("do", "skip"));
        await SendAsync(anna, HttpMethod.Post, "/einrichtung/end", ("do", "dismiss"));

        // Ben starts from nothing: his first step, his own default way, none of Anna's marks
        Assert.Equal("/einrichtung/hi", (await SendAsync(ben, HttpMethod.Get, "/einrichtung")).Location);
        var way = (await SendAsync(ben, HttpMethod.Get, "/einrichtung/way")).Html;
        Assert.Matches(@"value=""eb""[^>]*checked", way);
        Assert.DoesNotMatch(@"value=""fints""[^>]*checked", way);
        Assert.Equal(HttpStatusCode.SeeOther, (await SendAsync(ben, HttpMethod.Get, "/einrichtung/fints")).Status);   // the step of Anna's way is not his

        // the rows are two, each with its own owner and its own values
        var rows = await app.Db.QueryAsync("select user_id, way, dismissed from setup_progress where user_id = any($1)", r => (r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetBoolean(2)), None, new[] { anna.Id, ben.Id });
        Assert.Equal([(anna.Id, "fints", true)], rows);

        // Ben's own press writes only Ben's row
        await SendAsync(ben, HttpMethod.Post, "/einrichtung/hi", ("do", "next"));
        var after = await app.Db.QueryAsync("select user_id, marks::text from setup_progress where user_id = any($1) order by marks::text", r => (r.GetGuid(0), r.GetString(1)), None, new[] { anna.Id, ben.Id });
        Assert.Equal(2, after.Count);
        Assert.Contains(after, x => x.Item1 == ben.Id && x.Item2 == """{"hi": "confirmed"}""");
        Assert.Contains(after, x => x.Item1 == anna.Id && x.Item2.Contains("fints") && x.Item2.Contains("skipped"));
    }
}
