using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>The dialogs of one booking send their form to the address that takes it: split, collections and transfer are opened, filled in and saved the way a browser does it.</summary>
public class BookingDialogsSaveTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Opens the page, takes the address and the hidden fields of its form as they are written, and posts them with what is typed.</summary>
    private static async Task<(HttpStatusCode Status, string Html)> SaveAsync(Person p, string page, params (string, string)[] typed)
    {
        var html = await (await p.SendRawAsync(Person.Request(HttpMethod.Get, page, null, p.Cookie))).Content.ReadAsStringAsync(None);
        var form = Regex.Match(html, "<form[^>]*id=\"dialog-form\".*?</form>", RegexOptions.Singleline).Value;
        var fields = Regex.Matches(form, "<input[^>]*type=\"hidden\"[^>]*>").Select(m => new KeyValuePair<string, string>(Part(m.Value, "name"), Part(m.Value, "value"))).Where(f => f.Key != "_token").ToList();
        var request = Person.Request(HttpMethod.Post, Part(form[..(form.IndexOf('>') + 1)], "action"), null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields, .. typed.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static string Part(string tag, string name) => WebUtility.HtmlDecode(Regex.Match(tag, " " + name + "=\"([^\"]*)\"").Groups[1].Value);

    [Fact]
    public async Task Split_collections_and_transfer_are_saved_from_their_pages()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("dlg" + Guid.NewGuid().ToString("N")[..6]);
        var (cash, box) = (await p.AccountAsync("Bargeld Beispiel"), await p.AccountAsync("Sparbuch Beispiel"));
        var booking = await p.BookingAsync(cash, "2026-11-12", -20m, "Laden Beispiel");
        Task<long> CountAsync(string sql) => app.Db.ScalarAsync<long>(sql, None, booking);

        // lines that do not make the amount: said at the form, with what was typed, and nothing is saved
        var wrong = await SaveAsync(p, $"/bookings/{booking}/split", ("lines.0.amount", "-15"), ("lines.1.amount", "-4"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("value=\"-15\"", wrong.Html);
        Assert.Equal(0, await CountAsync("select count(*) from booking_lines where booking_id = $1"));
        Assert.Equal(HttpStatusCode.SeeOther, (await SaveAsync(p, $"/bookings/{booking}/split", ("lines.0.amount", "-15"), ("lines.1.amount", "-5"))).Status);
        Assert.Equal(2, await CountAsync("select count(*) from booking_lines where booking_id = $1"));

        var trip = (await p.OkAsync(p.Post("/api/collections", new { name = "Ausflug Beispiel" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.SeeOther, (await SaveAsync(p, $"/bookings/{booking}/collections", ("collections", trip.ToString()))).Status);
        Assert.Equal(1, await CountAsync("select count(*) from booking_collections where booking_id = $1"));

        var moved = await p.BookingAsync(cash, "2026-11-13", -30m, "Eigenes Konto");
        Assert.Equal(HttpStatusCode.SeeOther, (await SaveAsync(p, $"/bookings/{moved}/transfer", ("to", box.ToString()))).Status);
        Assert.True(await app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1", None, moved));
    }
}
