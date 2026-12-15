using System.Net;
using Base.Core;
using Finance.Banks.FinTs;

namespace Finance.Tests;

/// <summary>A PIN reaches the bank once (a doubled tap made two logins two seconds apart, each using one of two tries). All data is invented (SEC-06).</summary>
public class FinTsOnceTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly string Key = Convert.ToBase64String(new byte[32]);
    private const string Own = "86420", Wrong = "11357", Other = "22468", Third = "33579";

    private static Task<Result<FinTsAnswer>> Answer() => Task.FromResult<Result<FinTsAnswer>>(new FinTsAnswer(Guid.Empty, "active", null, null));

    [Fact]
    public async Task The_same_PIN_within_a_minute_runs_once_a_running_call_says_so_another_PIN_runs_and_after_a_minute_it_runs_again()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var once = new FinTsOnce(new ContentMac(Key), time);
        var (user, id, runs) = (Guid.NewGuid(), Guid.NewGuid().ToString(), 0);
        var gate = new TaskCompletionSource();
        Task<Result<FinTsAnswer>> Run() => once.RunAsync("relogin", user, id, Wrong, () => { runs++; return Answer(); });

        var first = once.RunAsync("relogin", user, id, Wrong, async () => { runs++; await gate.Task; return await Answer(); });
        Assert.Equal("bank.fints_running", (await Run()).Error!.Code);              // while it runs
        gate.SetResult();
        Assert.True((await first).Ok);
        Assert.True((await Run()).Ok);                                               // the first answer, no new run
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.True((await Run()).Ok);
        Assert.Equal(1, runs);

        Assert.True((await once.RunAsync("relogin", user, id, Other, () => { runs++; return Answer(); })).Ok);   // another PIN is sent
        Assert.Equal(2, runs);
        time.Advance(TimeSpan.FromSeconds(2));                                       // 61 s after the bank's answer
        Assert.True((await Run()).Ok);
        Assert.Equal(3, runs);
    }

    [Fact]
    public async Task A_refusal_by_the_limit_is_not_kept()
    {
        var once = new FinTsOnce(new ContentMac(Key), new ManualTime(DateTimeOffset.UnixEpoch));
        var (user, runs) = (Guid.NewGuid(), 0);
        Task<Result<FinTsAnswer>> Limited() { runs++; return Task.FromResult<Result<FinTsAnswer>>(Error.TooMany(30)); }
        await once.RunAsync("pin", user, "x", Wrong, Limited);
        await once.RunAsync("pin", user, "x", Wrong, Limited);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_doubled_relogin_with_a_wrong_PIN_makes_one_login_at_the_bank_uses_one_try_and_leaves_the_PIN_out_of_the_log()
    {
        FinanceApp.SkipIfMissing();
        var bank = app.FinTs;
        bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        bank.Pin = Own;
        var linked = await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = Own }));
        var id = linked.GetProperty("id").GetGuid();

        var both = await Task.WhenAll(person.Post($"/api/bank/connections/{id}/relogin", new { pin = Wrong }), person.Post($"/api/bank/connections/{id}/relogin", new { pin = Wrong }));

        Assert.All(both, r => Assert.NotEqual(HttpStatusCode.OK, r.Status));
        Assert.Equal(1, bank.WrongPinsOf(Wrong));
        await person.Post($"/api/bank/connections/{id}/relogin", new { pin = Wrong });
        Assert.Equal(1, bank.WrongPinsOf(Wrong));                                    // not sent again
        await person.Post($"/api/bank/connections/{id}/relogin", new { pin = Other });
        Assert.Equal(1, bank.WrongPinsOf(Other));                                    // a different PIN is sent: the second of two tries
        Assert.Equal(HttpStatusCode.TooManyRequests, (await person.Post($"/api/bank/connections/{id}/relogin", new { pin = Third })).Status);   // so the doubled one used exactly one
        Assert.Equal(0, bank.WrongPinsOf(Third));
        foreach (var pin in new[] { Wrong, Other, Third }) Assert.DoesNotContain(app.Logs.Lines, l => l.Contains(pin));
    }
}
