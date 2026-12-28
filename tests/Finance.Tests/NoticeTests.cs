using System.Text.Json;
using Base.Data;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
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
    private static readonly DateOnly Until = new(2026, 12, 30);
    private static List<Notice> Of(IEnumerable<Hint> hints, OwedMoney? owed = null, BankDebit[]? debits = null, NoticeChoice? choice = null) => NoticeRules.Of(hints, owed, debits ?? [], Rates, "EUR", Today, Until, choice ?? NoticeChoice.Usual);

    [Theory]
    [InlineData("2027-03-11", null)]
    [InlineData("2027-03-10", "deadline3")]
    [InlineData("2027-02-11", "deadline3")]
    [InlineData("2027-02-10", "deadline2")]
    [InlineData("2027-01-11", "deadline2")]
    [InlineData("2027-01-10", "deadline1")]
    [InlineData("2026-12-11", "deadline1")]                                                       // the last call is not switched on
    public void A_cancellation_is_reminded_of_three_two_and_one_month_before(string day, string? group)
    {
        Assert.Equal(group, Of([H("hint.contract.deadline", day: day)]).SingleOrDefault()?.Group);
    }

    [Fact]
    public void Each_reminder_is_an_occurrence_of_its_own_and_only_the_chosen_ones_come()
    {
        Assert.Equal("k:2", Of([H("hint.contract.deadline", day: "2027-02-10")]).Single().Key);
        Assert.Empty(Of([H("hint.contract.deadline", day: "2026-12-25")], choice: new(Remind: [NoticeChoice.TwoWeeks])));
        Assert.Equal("deadline0", Of([H("hint.contract.deadline", day: "2026-12-24")], choice: new(Remind: [NoticeChoice.TwoWeeks])).Single().Group);
        Assert.Empty(Of([H("hint.contract.deadline", day: "2026-12-24")], choice: new(Remind: [])));
        Assert.Empty(Of([H("hint.contract.price_down"), H("hint.spending"), H("hint.transfers")]));
    }

    [Fact]
    public void An_account_that_will_not_hold_is_told_once_the_salary_is_there_and_again_shortly_before()
    {
        Assert.Equal(("short_early", "k:early"), Of([H("hint.short", day: "2026-12-14")]).Select(n => (n.Group, n.Key)).Single());
        Assert.Equal(("short", "k"), Of([H("hint.short", day: "2026-12-13")]).Select(n => (n.Group, n.Key)).Single());
        Assert.Empty(Of([H("hint.short", day: "2026-12-14")], choice: new(Early: false)));
        Assert.Equal("short", Of([H("hint.short", day: "2026-12-14")], choice: new(Early: false, NearDays: 4)).Single().Group);
    }

    [Fact]
    public void An_instalment_is_told_once_the_salary_is_there_and_again_shortly_before()
    {
        Guid card = Guid.NewGuid(), other = Guid.NewGuid(), book = Guid.NewGuid();
        Finance.Expected.ExpectedItem Debit(Guid id, string day) => new("card", id, DateOnly.Parse(day), -50m, "EUR", null, null, "Karte", false);
        var owed = new OwedMoney("EUR", Today, 140m, [new(book, "Buchladen Beispiel", "", 40m, 40m, "EUR", new(2026, 12, 20), new(2026, 12, 20), true)], [], null, null, [])
        { Debits = [Debit(card, "2026-12-12"), Debit(other, "2026-12-30"), Debit(card, "2026-12-31")] };
        Assert.Equal([("owed", $"owed:{card:N}:2026-12-12"), ("owed_early", $"owed:{other:N}:2026-12-30:early"), ("owed_early", $"owed:{book:N}:early")], Of([], owed).Select(n => (n.Group, n.Key)));
        Assert.Equal(["owed"], Of([], owed, choice: new(Early: false)).Select(n => n.Group));
    }

    [Fact]
    public void What_a_contract_takes_less_often_than_monthly_is_told_ahead()
    {
        Assert.Equal([false, false, true, true, true, false, true], new[] { ("weekly", 1), ("monthly", 1), ("monthly", 2), ("quarterly", 1), ("yearly", 1), ("weekly", 4), ("weekly", 5) }.Select(c => ContractCycle.Rare(c.Item1, c.Item2)));
        var (rent, fee, club) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        static Move Takes(Guid id, DateOnly day, string name, decimal amount, bool late = false) => new(ExpectedGenerator.ContractSource, id, day, name, amount, "EUR", late, true, true);
        static ExpectedContract C(Guid id, string name, string cycle, int interval = 1) => new(id, name, "expense", 10m, "EUR", cycle, interval, new(2026, 1, 1), null, null, null, default, []);
        Move[] moves = [Takes(rent, new(2026, 12, 12), "Miete Beispiel", -400m), Takes(fee, new(2026, 12, 12), "Gebühr Beispiel", -55m), Takes(club, new(2026, 12, 28), "Verein Beispiel", -90m), Takes(fee, new(2026, 12, 9), "Gebühr Beispiel", -55m, true)];
        var plan = new ForecastPlan("EUR", Today, Today.AddDays(90), [], moves, Rates, [], [], [C(rent, "Miete Beispiel", "monthly"), C(fee, "Gebühr Beispiel", "quarterly"), C(club, "Verein Beispiel", "monthly", 6)], false);
        List<Notice> Rare(NoticeChoice choice) => NoticeRules.Of([], null, [], Rates, "EUR", Today, Until, choice, RarePayments.Of(plan));
        Assert.Equal([("rare", $"rare:{fee:N}:2026-12-12"), ("rare_early", $"rare:{club:N}:2026-12-28:early")], Rare(NoticeChoice.Usual).Select(n => (n.Group, n.Key)));
        Assert.Equal(["rare"], Rare(new(Early: false)).Select(n => n.Group));
    }

    [Fact]
    public void What_is_still_to_be_told_stands_on_its_day()
    {
        var owed = new OwedMoney("EUR", Today, 40m, [new(Guid.NewGuid(), "Buchladen Beispiel", "", 40m, 40m, "EUR", new(2026, 12, 20), new(2026, 12, 20), true)], [], null, null, []);
        var (job, rent, today) = (Guid.NewGuid(), Guid.NewGuid(), Today);
        Move[] moves =
        [
            new(ExpectedGenerator.ContractSource, job, new(2026, 12, 14), "Gehalt Beispiel", 2000m, "EUR", false, true, true), new(ExpectedGenerator.ContractSource, job, new(2027, 1, 14), "Gehalt Beispiel", 2000m, "EUR", false, true, true),
            new(ExpectedGenerator.ContractSource, rent, new(2026, 12, 30), "Miete Beispiel", -900m, "EUR", false, true, true), new(ExpectedGenerator.BudgetSource, Guid.NewGuid(), new(2026, 12, 31), "Alltag", -900m, "EUR", false, true, false),
        ];
        List<Coming> Plan(NoticeChoice choice, Guid? salary) => NoticePlan.Of([], moves, owed, salary, today, choice, Rates, "EUR");
        DateOnly[] Told(NoticeChoice choice, Guid? salary) => [.. Plan(choice, salary).Single(n => n.Name == "Buchladen Beispiel").Told];

        // everything that is to come stands there by its day, a budget is no payment; the salary is a look at the accounts, the rent a large debit
        Assert.Equal(["Gehalt Beispiel", "Buchladen Beispiel", "Miete Beispiel", "Gehalt Beispiel"], Plan(NoticeChoice.Usual, job).Select(n => n.Name));
        Assert.Equal([new DateOnly(2026, 12, 14)], Plan(NoticeChoice.Usual, job)[0].Told);
        Assert.Equal([(ComingWhy.Salary, null), (ComingWhy.Later, NoticeChoice.Owed), (ComingWhy.Contract, NoticeChoice.Debit), (ComingWhy.Salary, null)], Plan(NoticeChoice.Usual, job).Select(n => (n.Why, n.Notice)));
        Assert.All(Plan(new([.. NoticeChoice.Kinds]), job), n => Assert.Null(n.Notice));            // nothing is told: no line has the colour of a kind
        Assert.Equal((true, false), (Plan(NoticeChoice.Usual, job)[2].Large, Plan(new([NoticeChoice.Debit]), job)[2].Large));
        // told with the salary and again shortly before, or only what is switched on; a day that is today or past is not to come
        Assert.Equal([new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 17)], Told(NoticeChoice.Usual, job));
        Assert.Equal([new DateOnly(2026, 12, 17)], Told(new(Early: false), job));
        Assert.Empty(Told(new([NoticeChoice.Owed]), job));
        Assert.Empty(Told(new(NearDays: 10), null));
    }

    [Fact]
    public void A_currency_of_its_own_amount_counts_in_its_own_money()
    {
        var choice = new NoticeChoice(Large: 500m, Larges: new Dictionary<string, decimal> { ["IDR"] = 5_000_000m });
        // no rate for it: the own amount needs none
        Assert.True(choice.IsLarge(5_000_000m, "IDR", RateBook.Empty, "EUR", Today));
        Assert.False(choice.IsLarge(4_999_999.99m, "IDR", RateBook.Empty, "EUR", Today));
        Assert.False(new NoticeChoice(Large: 500m).IsLarge(9_000_000m, "IDR", RateBook.Empty, "EUR", Today));
        var back = NoticeChoice.Read(choice.Write());
        Assert.Equal((500m, 5_000_000m), (back.Large, back.Larges!["IDR"]));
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
        var c = new NoticeChoice([NoticeChoice.Price], 250.50m, [3, 0], false, 5);
        var back = NoticeChoice.Read(c.Write());
        Assert.Equal((250.50m, false, 5, false, true), (back.Large, back.Early, back.NearDays, back.Wants(NoticeChoice.Price), back.Wants(NoticeChoice.Bank)));
        Assert.Equal([3, 0], back.Reminded);
        Assert.Equal([3, 2, 1], NoticeChoice.Read("{\"large\":\"300\",\"cancel\":20,\"owed\":4}").Reminded);      // a choice from before the reminders is still one
        Assert.Equal(300m, NoticeChoice.Read("{\"large\":\"300\",\"cancel\":20,\"owed\":4}").Large);
        foreach (var wrong in new[] { "[]", "{\"off\":[\"x\"]}", "{\"large\":\"0\"}", "{\"large\":5}", "{\"remind\":[4]}", "{\"early\":1}", "{\"owed\":0}", "{\"other\":1}", "{\"larges\":{\"IDR\":\"0\"}}", "{\"larges\":{\"XXQ\":\"5\"}}", "{\"larges\":[]}" })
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

        var fields = new[] { ("large", "600"), ("remind3", "1"), ("early", "1"), ("owed", "3"), ("_", "1") }.Concat(NoticeChoice.Kinds.Where(k => k != NoticeChoice.Debit).Select(k => ("kind", k)));
        using var request = Person.Request(HttpMethod.Post, "/settings/notices", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        var saved = await p.SendRawAsync(request);
        Assert.StartsWith("/settings/notices", saved.Headers.Location?.OriginalString);
        await BankAsync(-900m);
        Assert.Equal(0, await notices.RunAsync(p.Id, None));
        Assert.Single(await SentAsync());
    }
}
