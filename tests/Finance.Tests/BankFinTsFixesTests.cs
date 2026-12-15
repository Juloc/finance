using System.Net;
using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The fixes of the bank review of 2026-12-13 that concern the FinTS bank: the TAN page posts to its own connection (BANKS-1), a hiccup during a poll keeps the
/// challenge (BANKS-2) and a new PIN has a limit of tries (BANKS-4). Against the bank's side in memory; all data is invented (SEC-06).
/// </summary>
public class BankFinTsFixesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Lazy<Task<string>> PasswordHash = new(() => new PasswordHasher().HashAsync(FinanceApp.Password));
    private FakeFinTsBank Bank => app.FinTs;

    private async Task<Person> PersonAsync()
    {
        Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", None, person.Id, await PasswordHash.Value);
        return person;
    }

    private static async Task<Guid> ConnectAsync(Person person, string pin = FakeFinTsBank.FirstPin) =>
        (await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin }))).GetProperty("id").GetGuid();

    private static async Task<(HttpStatusCode Status, string? Location)> PostPageAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    private static async Task<string> StateAsync(Person p, Guid id) => (await p.Get($"/api/bank/connections/{id}/challenge")).Status == HttpStatusCode.OK ? "challenge" : "none";

    [Fact]
    public async Task A_TAN_posted_to_the_TAN_page_reaches_its_own_connection()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtOpen = true;
        var id = await ConnectAsync(person);

        // BANKS-1: the page's Post runs on a fresh page without Load, so it must read the id from the route
        var wrong = await PostPageAsync(person, $"/settings/banks/{id}/tan", ("tan", "000000"));
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000000", wrong.Location ?? "");
        Assert.Equal("challenge", await StateAsync(person, id));                  // a refused TAN leaves the challenge: the person may try again

        var right = await PostPageAsync(person, $"/settings/banks/{id}/tan", ("tan", FakeFinTsBank.TanCode));
        Assert.Equal(HttpStatusCode.SeeOther, right.Status);
        Assert.Equal("active", (await person.OkAsync(person.Get($"/api/bank/connections/{id}"))).GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_TAN_page_polls_and_cancels_its_own_connection()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtOpen = Bank.Decoupled = true;
        var id = await ConnectAsync(person);

        var pending = await PostPageAsync(person, $"/settings/banks/{id}/tan", ("do", "poll"));
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000000", pending.Location ?? "");
        Bank.Approved = true;
        var done = await PostPageAsync(person, $"/settings/banks/{id}/tan", ("do", "poll"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("active", (await person.OkAsync(person.Get($"/api/bank/connections/{id}"))).GetProperty("state").GetString());

        Bank.Approved = false;
        Bank.TanAtOpen = true;
        var other = await PersonAsync();
        Bank.TanAtOpen = Bank.Decoupled = true;
        var attempt = await ConnectAsync(other);
        await PostPageAsync(other, $"/settings/banks/{attempt}/tan", ("do", "cancel"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Get($"/api/bank/connections/{attempt}/challenge")).Status);
    }

    [Fact]
    public async Task A_network_hiccup_during_a_poll_keeps_the_attempt_and_its_challenge()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtOpen = Bank.Decoupled = true;
        var id = await ConnectAsync(person);

        Bank.FailNext = 1;
        var (status, _) = await person.Post($"/api/bank/connections/{id}/poll");
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal("challenge", await StateAsync(person, id));                  // BANKS-2: the attempt is still there

        Bank.Approved = true;
        Assert.Equal("active", (await person.OkAsync(person.Post($"/api/bank/connections/{id}/poll"))).GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_new_PIN_has_two_tries_in_fifteen_minutes()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        var id = await ConnectAsync(person);

        var tries = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++) tries.Add((await person.Put($"/api/bank/connections/{id}/pin", new { pin = "9999" + i })).Status);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], tries);
    }

    [Fact]
    public void The_connect_limit_counts_per_bank_code_not_per_person()
    {
        var limiter = new Finance.Export.ExportLimiter(TimeProvider.System);
        var person = Guid.NewGuid();
        var window = TimeSpan.FromMinutes(15);
        var first = Finance.Banks.FinTs.FinTsService.ConnectKey("50010517");
        var other = Finance.Banks.FinTs.FinTsService.ConnectKey("12030000");
        Assert.NotEqual(first, other);
        Assert.Equal(0, limiter.Try(person, 2, window, first));
        Assert.Equal(0, limiter.Try(person, 2, window, first));
        Assert.True(limiter.Try(person, 2, window, first) > 0);                  // two tries at one bank are used
        Assert.Equal(0, limiter.Try(person, 2, window, other));                   // another bank code is not blocked
        Assert.Equal((1, 0), limiter.Peek(person, 2, window, other));             // looking uses nothing
        Assert.Equal((1, 0), limiter.Peek(person, 2, window, other));
        Assert.Equal(0, limiter.Peek(person, 2, window, first).Left);
    }

    [Fact]
    public async Task The_PIN_page_shows_the_tries_left_before_and_shuts_its_button_when_none_is_left()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'zone', '\"Europe/Berlin\"'::jsonb) on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, person.Id);
        var id = await ConnectAsync(person);
        var limiter = app.Services.GetRequiredService<Finance.Export.ExportLimiter>();
        var window = TimeSpan.FromMinutes(15);

        async Task<string> PageAsync() => await (await person.RawGetAsync($"/settings/banks/{id}/pin", withCookie: true)).Content.ReadAsStringAsync();
        var open = await PageAsync();
        Assert.Contains("Noch 2 Versuche, dann 15 Minuten Pause", open);
        Assert.DoesNotContain("disabled", open);
        Assert.Equal(0, limiter.Try(person.Id, 2, window, "fints_pin:" + id));
        Assert.Contains("Noch 1 Versuch, dann 15 Minuten Pause", await PageAsync());
        Assert.Equal(0, limiter.Try(person.Id, 2, window, "fints_pin:" + id));

        var shut = await PageAsync();
        Assert.Contains("Wieder möglich ab", shut);
        // the time is the person's own (Europe/Berlin here), not the server's UTC: 11:35 on the page was 12:35 for the owner (15 Dec)
        var shown = TimeOnly.ParseExact(System.Text.RegularExpressions.Regex.Match(shut, @"Wieder möglich ab (\d{1,2}:\d{2})").Groups[1].Value, ["H:mm", "HH:mm"]);
        var berlin = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).DateTime);
        Assert.InRange((shown - berlin).TotalMinutes, 0, 16);                     // TimeOnly subtraction wraps at midnight
        Assert.Matches(@"<button[^>]*disabled", shut);                           // the button cannot be pressed
        // a request that still arrives (a race) comes back to the form with the note, not to the bare error page
        var request = Person.Request(HttpMethod.Post, $"/settings/banks/{id}/pin", null, person.Cookie);
        request.Content = new FormUrlEncodedContent([new("pin", FakeFinTsBank.FirstPin), new("_", "1")]);
        var html = await (await person.SendRawAsync(request)).Content.ReadAsStringAsync();
        Assert.Contains("Wieder möglich ab", html);
        Assert.Contains("name=\"pin\"", html);
    }
}
