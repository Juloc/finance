using System.Text.Json;
using Base.Data;
using Finance.Hints;
using Finance.Notices;
using Finance.Owed;
using Finance.Rates;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The notices (ARCHITECTURE 19.5): what is told, once, without a name or a figure. Invented data only.</summary>
public class NoticeTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly RateBook Rates = new([(Today, "USD", 2m)]);

    private static Hint H(string code, string key = "k", string? day = null) => new(key, 0, code, day is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["day"] = day }, "/x");
    private static List<Notice> Of(IEnumerable<Hint> hints, OwedMoney? owed = null, BankDebit[]? debits = null, NoticeChoice? choice = null) => NoticeRules.Of(hints, owed, debits ?? [], Rates, "EUR", Today, choice ?? NoticeChoice.Usual);

    [Fact]
    public void A_deadline_is_told_only_when_it_is_near_and_a_cheaper_contract_not_at_all()
    {
        Assert.Single(Of([H("hint.contract.deadline", day: "2026-12-24")]));
        Assert.Empty(Of([H("hint.contract.deadline", day: "2026-12-25"), H("hint.contract.price_down"), H("hint.spending"), H("hint.transfers")]));
        Assert.Single(Of([H("hint.contract.deadline", day: "2026-12-25")], choice: new(CancelDays: 15)));
    }

    [Fact]
    public void A_large_debit_counts_from_the_amount_in_the_report_currency_and_never_on_a_guess()
    {
        BankDebit D(decimal amount, string currency = "EUR") => new(Guid.NewGuid(), amount, currency);
        Assert.Single(Of([], debits: [D(-500m), D(-499.99m), D(900m)]));
        Assert.Empty(Of([], debits: [D(-999m, "USD"), D(-9000m, "XTS")]));                      // 999 dollars at 2 are 499.50; no rate, no notice
        Assert.Single(Of([], debits: [D(-1000m, "USD")]));
    }

    [Fact]
    public void Each_occurrence_is_told_once_again_after_days_without_it_and_given_back_when_it_is_over()
    {
        Notice a = new(NoticeChoice.Budget, "over", "a", "/x"), s = new(NoticeChoice.Short, "short", "s", "/x");
        Assert.Equal([s], NoticeRules.Turn([a, s], []).New);                                     // the first look: only what cannot wait
        Told[] told = [new(NoticeRules.Run, Now), new("a", Now)];
        Assert.Empty(NoticeRules.Turn([a], told).New);
        Assert.Equal([s], NoticeRules.Turn([a, s], told).New);
        Assert.Equal(["a"], NoticeRules.Turn([], told).Over);
        Assert.Empty(NoticeRules.Turn([], [new(NoticeRules.Run, Now), new("a", Now.AddHours(-1))]).Over);      // given back already
        Assert.Empty(NoticeRules.Turn([a], [new(NoticeRules.Run, Now), new("a", Now.AddDays(-2))]).New);
        Assert.Equal([a], NoticeRules.Turn([a], [new(NoticeRules.Run, Now), new("a", Now.AddDays(-4))]).New);
    }

    [Fact]
    public void The_choice_reads_back_and_a_wrong_one_is_none()
    {
        var c = new NoticeChoice([NoticeChoice.Price], 250.50m, 20, 5);
        var back = NoticeChoice.Read(c.Write());
        Assert.Equal((250.50m, 20, 5, false, true), (back.Large, back.CancelDays, back.OwedDays, back.Wants(NoticeChoice.Price), back.Wants(NoticeChoice.Bank)));
        foreach (var wrong in new[] { "[]", "{\"off\":[\"x\"]}", "{\"large\":\"0\"}", "{\"large\":5}", "{\"cancel\":61}", "{\"owed\":0}", "{\"other\":1}" })
        {
            using var d = JsonDocument.Parse(wrong);
            Assert.Null(NoticeChoice.Normalize(d.RootElement));
        }
    }

    [Fact]
    public async Task What_a_bank_took_is_told_once_without_a_name_or_a_figure_and_only_while_it_is_switched_on()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("no" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Alltag Beispiel");
        var notices = app.Services.GetRequiredService<NoticeService>();
        async Task<Guid> BankAsync(decimal amount)
        {
            var id = await p.BookingAsync(account, DateTime.Today.ToString("yyyy-MM-dd"), amount, "Autohaus Beispiel");
            await app.Db.ExecAsync("update booking_origins set kind = 'bank' where booking_id = $1", None, id);
            return id;
        }
        Task<List<(string Title, string Body, string? Link)>> SentAsync() =>
            app.Db.QueryAsync("select title, body, link from notifications where user_id = $1 order by id", r => (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)), None, p.Id);

        await BankAsync(-800m);
        Assert.Equal(0, await notices.RunAsync(p.Id, None));                                     // the first look only remembers
        await p.BookingAsync(account, DateTime.Today.ToString("yyyy-MM-dd"), -700m, "Von Hand");  // no bank brought it
        var id = await BankAsync(-812.34m);
        Assert.Equal(1, await notices.RunAsync(p.Id, None));
        Assert.Equal(0, await notices.RunAsync(p.Id, None));
        var one = Assert.Single(await SentAsync());
        Assert.Equal($"/bookings/{id}", one.Link);
        foreach (var hidden in new[] { "812", "Autohaus", "Alltag" }) Assert.DoesNotContain(hidden, one.Title + one.Body);

        var fields = new[] { ("large", "600"), ("cancel", "14"), ("owed", "3"), ("_", "1") }.Concat(NoticeChoice.Kinds.Where(k => k != NoticeChoice.Debit).Select(k => ("kind", k)));
        using var request = Person.Request(HttpMethod.Post, "/settings/notices", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        var saved = await p.SendRawAsync(request);
        Assert.StartsWith("/settings/notices", saved.Headers.Location?.OriginalString);
        await BankAsync(-900m);
        Assert.Equal(0, await notices.RunAsync(p.Id, None));
        Assert.Single(await SentAsync());
    }
}
