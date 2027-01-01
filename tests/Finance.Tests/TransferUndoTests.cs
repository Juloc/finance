using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>The page of the possible transfers: each of its two answers can be taken back from its message, without a trace of what the link taught, and only by the person who gave it. Invented data only (SEC-06).</summary>
public class TransferUndoTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private const string Url = "/bookings/transfers";
    private static readonly CancellationToken None = CancellationToken.None;

    private static Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return p.SendRawAsync(request);
    }

    private static async Task<int> OffersAsync(Person p) => Regex.Matches(await (await p.RawGetAsync(Url, withCookie: true)).Content.ReadAsStringAsync(None), "value=\"dismiss\"").Count;

    private Task<long> CountAsync(string table, Person p) => app.Db.ScalarAsync<long>($"select count(*) from {table} where user_id = $1", None, p.Id);

    private async Task<(Person P, string Out, string In)> PairAsync()
    {
        var p = await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);
        var (giro, savings) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var leaves = await p.BookingAsync(giro, today.AddDays(-9).ToString("yyyy-MM-dd"), -75m, "Beispiel Ausgang");
        var arrives = await p.BookingAsync(savings, today.AddDays(-7).ToString("yyyy-MM-dd"), 75m, "Beispiel Eingang");
        return (p, leaves.ToString("D"), arrives.ToString("D"));
    }

    [Theory]
    [InlineData("link")]
    [InlineData("dismiss")]
    public async Task An_answer_is_taken_back_with_all_it_left_behind_and_only_by_its_person(string answer)
    {
        FinanceApp.SkipIfMissing();
        var (p, first, second) = await PairAsync();
        Assert.Equal(1, await OffersAsync(p));
        await PostAsync(p, Url, ("do", answer), ("first", first), ("second", second));
        Assert.Equal(0, await OffersAsync(p));

        var back = $"{Url}?undo={answer}&first={first}&second={second}";
        var other = await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);
        await PostAsync(other, back);
        Assert.Equal(0, await OffersAsync(p));

        await PostAsync(p, back);
        Assert.Equal(1, await OffersAsync(p));
        Assert.Equal((0L, 0L), (await CountAsync("transfer_rules", p), await CountAsync("transfer_dismissals", p)));
    }
}
