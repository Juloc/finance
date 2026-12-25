using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Hints;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The question "is this the same payment?" against a database: the hint, the two answers, taking them back, another person's and a gone pair. Invented data only (SEC-06).</summary>
public class SamePaymentAnswerTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static string Day(int ahead) => DateOnly.FromDateTime(DateTime.Now).AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private Task<Result<None>> AnswerAsync(Person p, string key, string answer) => RunAsync<AnswerHint, HintAnswer, None>(p, new(key, answer));
    private Task<Result<None>> UndoAsync(Person p, string key) => RunAsync<UndoHint, HintDismiss, None>(p, new(key));

    private async Task<List<string>> KeysAsync(Person p, bool answered = false) =>
        [.. (await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new(Answered: answered))).Value.Items.Where(h => h.Code == "hint.double").Select(h => h.Key)];

    private async Task<bool> IgnoredAsync(Guid booking) =>
        (bool)(await app.Db.CreateCommand($"select is_ignored from bookings where id = '{booking:D}'").ExecuteScalarAsync(None))!;

    /// <summary>One payment twice: one booked by hand, one as the bank reads it.</summary>
    private async Task<(Person Person, Guid Hand, Guid Bank, string Key)> TwiceAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Doppelt");
        var hand = await p.BookingAsync(account, Day(-3), -12.99m, "Markt Beispiel");
        var bank = await p.BookingAsync(account, Day(-2), -12.99m, "Markt Beispiel");
        await app.Db.ExecAsync("delete from booking_origins where booking_id = $1", None, bank);
        await app.Db.ExecAsync("update bookings set key = 'er:' || id::text where id = $1", None, bank);
        return (p, hand, bank, SamePayment.Key(hand, bank));
    }

    [Fact]
    public async Task The_same_payment_hides_exactly_one_booking_and_taking_it_back_shows_it_again()
    {
        FinanceApp.SkipIfMissing();
        var (p, hand, bank, key) = await TwiceAsync();
        Assert.Equal([key], await KeysAsync(p));
        var view = (await RunAsync<ReadSamePayment, HintDismiss, SamePaymentView>(p, new(key))).Value;
        Assert.Equal([("manual", false), ("bank", true)], view.Sides.Select(s => (s.Origin, s.Kept)));

        var done = await AnswerAsync(p, key, "done");
        Assert.True(done.Ok, done.Error?.Code);
        Assert.True(await IgnoredAsync(hand));      // the bank's counts on
        Assert.False(await IgnoredAsync(bank));
        Assert.Empty(await KeysAsync(p));
        Assert.Equal([key], await KeysAsync(p, answered: true));

        var undone = await UndoAsync(p, key);
        Assert.True(undone.Ok, undone.Error?.Code);
        Assert.False(await IgnoredAsync(hand));
        Assert.Equal([key], await KeysAsync(p));
        Assert.Equal("not_found", (await UndoAsync(p, key)).Error?.Code);
    }

    [Fact]
    public async Task Two_payments_are_never_asked_about_again_and_nothing_is_hidden()
    {
        FinanceApp.SkipIfMissing();
        var (p, hand, bank, key) = await TwiceAsync();
        Assert.True((await AnswerAsync(p, key, "ignored")).Ok);
        Assert.Empty(await KeysAsync(p));
        Assert.False(await IgnoredAsync(hand));
        Assert.False(await IgnoredAsync(bank));
        Assert.True((await UndoAsync(p, key)).Ok);
        Assert.Equal([key], await KeysAsync(p));
    }

    [Fact]
    public async Task Another_persons_pair_and_a_pair_that_is_gone_are_not_found()
    {
        FinanceApp.SkipIfMissing();
        var (p, hand, bank, key) = await TwiceAsync();
        var other = await PersonAsync();
        Assert.Empty(await KeysAsync(other));
        foreach (var answer in HintStore.Answers) Assert.Equal("not_found", (await AnswerAsync(other, key, answer)).Error?.Code);
        Assert.Equal("not_found", (await RunAsync<ReadSamePayment, HintDismiss, SamePaymentView>(other, new(key))).Error?.Code);
        Assert.False(await IgnoredAsync(hand));
        // the key the other way round is no question
        Assert.Equal("not_found", (await AnswerAsync(p, SamePayment.Key(bank, hand), "done")).Error?.Code);

        await p.DoneAsync(p.Delete($"/api/bookings/{hand}"));
        Assert.Equal("not_found", (await AnswerAsync(p, key, "done")).Error?.Code);
        Assert.False(await IgnoredAsync(bank));
    }

    [Fact]
    public async Task The_start_page_asks_in_at_most_ten_trips()
    {
        FinanceApp.SkipIfMissing();
        var (p, hand, bank, _) = await TwiceAsync();
        var response = await p.RawGetAsync("/", withCookie: true);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        Assert.Contains("Ist das dieselbe Zahlung?", html);
        Assert.Contains($"/bookings/same/{hand:D}/{bank:D}", html);
        var counts = response.Headers.GetValues("X-Base-Counts").Single();
        Assert.True(PageBudgetTests.TripsOf(counts) <= 10, counts);
    }
}
