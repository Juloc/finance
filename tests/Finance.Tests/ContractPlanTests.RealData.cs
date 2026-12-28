using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Tests;

/// <summary>What real payments do to a contract (ARCHITECTURE 14.2, 14.12): the usual day, payments that stopped, the same contract under a new name. Invented data only (SEC-06).</summary>
public partial class ContractPlanTests
{
    /// <summary>The day of a month some months before this one.</summary>
    private static DateOnly MonthsAgo(int months, int day) => First.AddMonths(-months).AddDays(day - 1);

    // ---- the usual day -------------------------------------------------------------------------------------------------

    [Theory]
    // stored on the 14th, paid on the 24th and 25th: the middle day
    [InlineData("2026-01-14", "monthly", 1, "2026-03-25 2026-04-24 2026-05-25 2026-06-24 2026-07-24 2026-08-25", "2026-01-25")]
    [InlineData("2026-01-14", "monthly", 1, "2026-06-25 2026-07-25 2026-08-25", "2026-01-25")]
    // two payments tell nothing, and an anchor after the newest payment was set by the person
    [InlineData("2026-01-14", "monthly", 1, "2026-07-25 2026-08-25", "2026-01-14")]
    [InlineData("2026-09-14", "monthly", 1, "2026-06-25 2026-07-25 2026-08-25", "2026-09-14")]
    // days all over the month are no usual day; one that is far from the others does not hide it
    [InlineData("2026-01-14", "monthly", 1, "2026-05-02 2026-06-19 2026-07-09 2026-08-27", "2026-01-14")]
    [InlineData("2026-01-14", "monthly", 1, "2026-04-25 2026-05-25 2026-06-05 2026-07-25 2026-08-25", "2026-01-25")]
    // a weekend does not move the day: the 1st of August 2026 is a Saturday, the 1st of November a Sunday
    [InlineData("2026-01-01", "monthly", 1, "2026-08-03 2026-11-02 2026-12-01", "2026-01-01")]
    [InlineData("2026-01-25", "monthly", 1, "2026-07-27 2026-09-25 2026-10-26", "2026-01-25")]
    // a month end stays the month end, in a month long enough to carry it
    [InlineData("2026-02-14", "monthly", 1, "2026-05-31 2026-06-30 2026-07-31", "2026-01-31")]
    // quarterly and yearly keep their month
    [InlineData("2026-03-02", "quarterly", 1, "2026-03-19 2026-06-18 2026-09-18", "2026-03-18")]
    [InlineData("2023-05-02", "yearly", 1, "2024-05-20 2025-05-20 2026-05-20", "2023-05-20")]
    // a weekday: stored on a Monday, paid on Thursdays
    [InlineData("2026-01-05", "weekly", 1, "2026-08-13 2026-08-20 2026-08-27", "2026-08-27")]
    public void The_days_of_a_contract_are_counted_from_its_usual_day(string anchor, string cycle, int interval, string paid, string expected) =>
        Assert.Equal(D(expected), ContractSchedule.DueAnchor(D(anchor), cycle, interval, paid.Split(' ').Select(D)));

    [Fact]
    public async Task A_contract_stored_on_another_day_is_due_on_the_day_it_is_paid_and_the_stored_day_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var stored = MonthsAgo(8, 4);
        var contract = await ContractAsync(p, "Strom Beispiel", 40m, stored, account: account);
        await OldAsync(contract);
        foreach (var ago in new[] { 3, 2, 1 }) await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, MonthsAgo(ago, 18).ToString("yyyy-MM-dd"), -40m, "Strom Beispiel")}/contract", new { contractId = contract }));

        var view = await ViewAsync(p);
        var row = Assert.Single(view.Items);
        Assert.Equal(stored, row.AnchorOn);
        Assert.Equal(18, row.DueAnchor.Day);
        Assert.Equal(18, row.NextDay!.Value.Day);
        Assert.All(Assert.Single(view.FixedCosts).Ahead, m => Assert.Equal(18, Assert.Single(m.Items).Day.Day));
        var ahead = (await p.OkAsync(p.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Where(r => r.GetProperty("source").GetString() == "contract").Select(r => r.GetProperty("day").GetString()![8..]).Distinct();
        Assert.Equal(["18"], ahead);
        // a payment with another amount is linked near the usual day, not near the stored one
        var dearer = await p.BookingAsync(account, row.NextDay!.Value.AddMonths(-1).ToString("yyyy-MM-dd"), -46m, "Strom Beispiel");
        Assert.Equal(contract, await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, dearer));
    }

    // ---- payments that stopped ---------------------------------------------------------------------------------------

    [Theory]
    // one missed day is late, two in a row stopped
    [InlineData("monthly", 1, "2026-05-03", "2026-06-20", 1, false)]
    [InlineData("monthly", 1, "2026-04-03", "2026-06-20", 2, true)]
    // the second day is not past its window yet
    [InlineData("monthly", 1, "2026-04-03", "2026-06-10", 1, false)]
    // half a year and rarer: one, after 60 days
    [InlineData("yearly", 1, "2025-04-03", "2026-06-02", 1, false)]
    [InlineData("yearly", 1, "2025-04-03", "2026-06-05", 1, true)]
    [InlineData("monthly", 6, "2025-10-03", "2026-06-05", 1, true)]
    [InlineData("quarterly", 1, "2026-01-03", "2026-06-20", 1, false)]
    public void Two_missed_days_in_a_row_are_payments_that_stopped(string cycle, int interval, string paid, string today, int missed, bool stopped)
    {
        var anchor = D(paid);
        var gap = ContractSchedule.Gap(anchor, anchor, cycle, interval, null, [new(Guid.NewGuid(), anchor)], D(today), D(today));
        Assert.Equal((missed, stopped), (gap.Count, ContractSchedule.Stopped(cycle, interval, gap, D(today))));
    }

    [Fact]
    public void A_gap_ends_where_the_account_was_read_at_a_new_payment_and_before_a_day_the_person_set()
    {
        var paid = new Payment[] { new(Guid.NewGuid(), D("2026-01-03")) };
        List<DateOnly> Gap(Payment[] payments, string stored, string readTo) => ContractSchedule.Gap(D(stored), D(stored), "monthly", 1, null, payments, D("2026-06-20"), D(readTo));
        Assert.Equal([D("2026-02-03"), D("2026-03-03")], Gap(paid, "2026-01-03", "2026-03-15"));
        Assert.Empty(Gap([.. paid, new(Guid.NewGuid(), D("2026-06-04"))], "2026-01-03", "2026-06-20"));
        Assert.Equal([D("2026-06-03")], Gap(paid, "2026-06-03", "2026-06-20"));
        Assert.Empty(Gap([], "2026-01-03", "2026-06-20"));
    }

    /// <summary>A contract paid on a day of each of the given months before this one, on an account that is read up to today.</summary>
    private async Task<Guid> PaidAsync(Person p, Guid account, string name, decimal amount, params int[] monthsAgo)
    {
        var contract = await ContractAsync(p, name, amount, MonthsAgo(monthsAgo.Max(), 1), account: account);
        foreach (var ago in monthsAgo) await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, MonthsAgo(ago, 1).ToString("yyyy-MM-dd"), -amount, name)}/contract", new { contractId = contract }));
        return contract;
    }

    private Task ReadTodayAsync(Person p, Guid account) => p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -3m, "Bäckerei Beispiel");

    [Fact]
    public async Task A_stopped_payment_names_the_first_missed_day_and_Beendet_ends_on_the_last_payment_and_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await PaidAsync(p, account, "Verein Beispiel", 12m, 6, 5, 4);
        await ReadTodayAsync(p, account);

        var view = await ViewAsync(p);
        var row = Assert.Single(view.Items);
        Assert.Equal(MonthsAgo(3, 1), row.StoppedSince);
        var hint = Assert.Single(view.Hints);
        Assert.Equal(("hint.contract.stopped", $"contract:{contract:N}:{MonthsAgo(3, 1):yyyy-MM-dd}:stopped"), (hint.Code, hint.Key));
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("Keine Zahlung mehr für Verein Beispiel", page);
        Assert.Contains("nichts mehr, sonst 12,00", page);

        // "Kommt noch" about the late payment, said before the second one was missed, does not hide that the payments stopped
        var late = hint.Key.Replace(":stopped", ":missing", StringComparison.Ordinal);
        Assert.True((await AnswerAsync(p, late)).Ok);
        Assert.Single((await ViewAsync(p)).Hints);

        // "Kommt noch" about the stop: the answer holds for the whole gap
        Assert.True((await AnswerAsync(p, hint.Key)).Ok);
        Assert.Empty((await ViewAsync(p)).Hints);
        Assert.True((await UndoAsync(p, hint.Key)).Ok);

        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{contract}/cancel", ("endsOn", MonthsAgo(4, 1).ToString("yyyy-MM-dd")))).Status);
        var ended = Assert.Single((await ViewAsync(p)).Items);
        Assert.Equal((true, MonthsAgo(4, 1)), (ended.Ended, ended.EndsOn!.Value));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{contract}/cancel?undo=cancel&id={contract}&s=none&e=&cs=&cc=")).Status);
        var back = Assert.Single((await ViewAsync(p)).Items);
        Assert.Equal((false, (DateOnly?)null), (back.Ended, back.EndsOn));

        // a payment comes again
        await p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -12m, "Verein Beispiel");
        Assert.Null(Assert.Single((await ViewAsync(p)).Items).StoppedSince);
    }

    [Fact]
    public async Task A_stopped_contract_is_in_no_figure_stays_in_the_list_and_counts_again_with_a_payment()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var stopped = await PaidAsync(p, account, "Verein Beispiel", 12m, 6, 5, 4);
        var running = await PaidAsync(p, account, "Miete Beispiel", 700m, 3, 2, 1);
        await p.BookingAsync(account, First.ToString("yyyy-MM-dd"), -700m, "Miete Beispiel");

        var view = await ViewAsync(p, new(Group: "due"));
        var costs = Assert.Single(view.FixedCosts);
        Assert.Equal(("700", 1L), (costs.PerMonth, costs.Contracts));
        Assert.Equal("700", Assert.Single(view.Summary).PerMonth);
        Assert.All(costs.Ahead, m => Assert.Equal(running, Assert.Single(m.Items).Contract));
        Assert.Equal((stopped, "none"), (view.Groups[^1].Ids.Single(), view.Groups[^1].Key));
        Assert.Empty(view.Groups[^1].Sums);
        Assert.Null(view.Items.Single(c => c.Id == stopped).NextDay);
        foreach (var kind in new[] { "category", "account", "amount" })
            Assert.Equal((ContractGroups.Stopped, stopped), (await ViewAsync(p, new(Group: kind))).Groups is [.., var last] ? (last.Key, last.Ids.Single()) : default);
        var refs = (await p.OkAsync(p.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("refId").GetGuid()).Distinct();
        Assert.Equal([running], refs);
        var forecast = await p.RawGetAsync("/forecast", withCookie: true);
        Assert.DoesNotContain("Verein Beispiel", await forecast.Content.ReadAsStringAsync(None));
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("Keine Zahlung mehr", page);
        Assert.Contains("nichts mehr", page);

        await p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -12m, "Verein Beispiel");
        Assert.Equal(2L, Assert.Single((await ViewAsync(p)).FixedCosts).Contracts);
    }

    // ---- the same contract under a new name ----------------------------------------------------------------------------

    [Theory]
    // one month after the old one ended, four percent dearer, two days later: the same
    [InlineData("monthly", "12", "2026-04-01", "2026-05-03", "12.50", true)]
    [InlineData("monthly", "12", "2026-04-01", "2026-05-03", "12.70", false)]     // more than 5 %
    [InlineData("monthly", "12", "2026-04-01", "2026-05-07", "12", false)]        // six days apart
    [InlineData("monthly", "12", "2026-04-01", "2026-06-01", "12", false)]        // a month is between them
    [InlineData("monthly", "12", "2026-04-01", "2026-04-02", "12", false)]        // two that run side by side
    public void A_contract_that_goes_on_under_another_name_is_found(string cycle, string amount, string lastOld, string firstNew, string newAmount, bool pair)
    {
        var account = Guid.NewGuid();
        ContractRow Row(string name, string size, DateOnly first, DateOnly last) =>
            new(Guid.NewGuid(), "expense", name, size, "EUR", cycle, 1, first, null, null, null, true, true, false, null, null, null, false, "none", null, null, "", "", "", null, "0", "0", null, null, 1, last, null, false, "")
            { DueAnchor = first, FirstPaid = first, UsualAccount = account };
        var found = ContractRenames.Pairs([Row("Alt", amount, D("2026-01-01"), D(lastOld)), Row("Neu", newAmount, D(firstNew), D(firstNew))]);
        Assert.Equal(pair ? ["Alt Neu"] : [], found.Select(f => f.Old.Name + " " + f.New.Name));
    }

    [Fact]
    public async Task The_question_of_two_names_counts_the_newer_one_only_and_Sind_zwei_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var old = await PaidAsync(p, account, "Turnverein Beispiel", 12m, 3, 2, 1);
        var fresh = await PaidAsync(p, account, "Sportgemeinschaft Muster", 12.50m, 0);

        var view = await ViewAsync(p);
        var hint = Assert.Single(view.Hints);
        Assert.Equal(("hint.contract.renamed", $"rename:{old:N}:{fresh:N}"), (hint.Code, hint.Key));
        Assert.Equal(("12.50", 1L), (Assert.Single(view.FixedCosts).PerMonth, view.FixedCosts[0].Contracts));
        Assert.NotNull(view.Items.Single(c => c.Id == old).StoppedSince);
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("Turnverein Beispiel und Sportgemeinschaft Muster sind vermutlich derselbe Vertrag", page);
        Assert.Contains($"/contracts/merge?survivor={fresh}&amp;absorbed={old}", page);
        var merge = await PageAsync(p, $"/contracts/merge?survivor={fresh}&absorbed={old}");
        Assert.Matches($"<option[^>]*(selected[^>]*{old}|{old}[^>]*selected)", merge);
        Assert.Equal(2, (await ViewAsync(p)).Items.Count);                                                         // nothing was merged by looking

        Assert.True((await AnswerAsync(p, hint.Key, "ignored")).Ok);
        view = await ViewAsync(p);
        Assert.Empty(view.Hints);
        Assert.Equal(2L, Assert.Single(view.FixedCosts).Contracts);
        Assert.True((await UndoAsync(p, hint.Key)).Ok);
        Assert.Equal(hint.Key, Assert.Single((await ViewAsync(p)).Hints).Key);
    }

    // ---- the figures -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_category_is_grey_and_no_category_colour()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await ContractAsync(p, "Miete Beispiel", 700m, First.AddMonths(2));
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("class=\"vt-cat vt-nocat\"", page);
        Assert.DoesNotContain("vt-cat cat-9", page);
        var css = await File.ReadAllTextAsync(Path.Combine(Repository.Root, "src", "Finance", "Pages", "Plan", "ContractsPage.css"), None);
        Assert.Contains(".vt-cat.vt-nocat { --cat: var(--text-2); }", css);       // a token that follows light and dark
    }

    // ---- the page of one contract --------------------------------------------------------------------------------------

    [Fact]
    public async Task The_page_of_a_contract_shows_the_hints_of_Braucht_dich_and_an_answer_stays_on_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var stopped = await PaidAsync(p, account, "Verein Beispiel", 12m, 6, 5, 4);
        var deadline = await ContractAsync(p, "Fitness Beispiel", 30m, Today.AddDays(5), term: Today.AddDays(40), notice: 30, renews: true);
        await ReadTodayAsync(p, account);

        var page = await PageAsync(p, $"/contracts/{stopped}");
        Assert.Contains("Keine Zahlung mehr für Verein Beispiel", page);
        Assert.Contains("Beendet", page);
        Assert.Contains("Kommt noch", page);
        Assert.DoesNotContain("Zahlung fehlt", page);
        Assert.DoesNotContain("Fitness Beispiel kündigen?", page);
        var key = (await ViewAsync(p)).Hints.Single(h => h.Code == "hint.contract.stopped").Key;
        var answered = await PostAsync(p, $"/contracts/{stopped}", ("do", "answer"), ("key", key));
        Assert.Equal((System.Net.HttpStatusCode.SeeOther, true), (answered.Status, answered.Location!.StartsWith($"/contracts/{stopped}", StringComparison.Ordinal)));
        Assert.DoesNotContain("Keine Zahlung mehr für Verein Beispiel", await PageAsync(p, $"/contracts/{stopped}"));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{stopped}?undo=answer&h={Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16]}")).Status);
        Assert.Contains("Keine Zahlung mehr für Verein Beispiel", await PageAsync(p, $"/contracts/{stopped}"));

        // the day to cancel by is said once, in the card "Kündigung" with its key
        var due = await PageAsync(p, $"/contracts/{deadline}");
        Assert.DoesNotContain("Fitness Beispiel kündigen?", due);
        Assert.Contains($"/contracts/{deadline}/cancel", due);
        var cancelled = await PostAsync(p, $"/contracts/{deadline}/cancel", ("endsOn", ""));
        Assert.StartsWith($"/contracts/{deadline}", cancelled.Location);
        Assert.DoesNotContain("Fitness Beispiel kündigen?", await PageAsync(p, $"/contracts/{deadline}"));
    }

    // ---- "Zurück" of an answer to a price ------------------------------------------------------------------------------

    [Theory]
    [InlineData("price_confirm")]
    [InlineData("price_ignore")]
    public async Task An_answer_to_a_price_can_be_taken_back_while_nothing_newer_changed_the_contract(string answer)
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        var contract = await ContractAsync(p, "Streaming Beispiel", 10m, Today.AddDays(-5));
        var change = Guid.NewGuid();
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values ($1, $2, $3, 10, 12, 20, $4, now())", None, change, p.Id, contract, Today);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<UndoPriceAnswer, ById, None>(p, new(change))).Error!.Kind);      // nothing answered yet

        var posted = await PostAsync(p, $"/contracts/{contract}", ("do", answer), ("id", change.ToString()));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, posted.Status);
        Assert.Equal(answer == "price_confirm" ? "12" : "10", Assert.Single((await ViewAsync(p)).Items).Amount);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<UndoPriceAnswer, ById, None>(other, new(change))).Error!.Kind);

        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts?undo=price&id={change}")).Status);
        var view = await ViewAsync(p);
        Assert.Equal("10", Assert.Single(view.Items).Amount);
        Assert.Equal(change, Assert.Single(view.PriceChanges).Id);

        // something newer on the contract: the answer stays
        Assert.True((await RunAsync<ResolvePriceChange, PriceChangeAnswer, None>(p, new(change, answer == "price_confirm"))).Ok);
        Assert.True((await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract, Today.AddDays(30)))).Ok);
        Assert.Equal("contract.price_undo_late", (await RunAsync<UndoPriceAnswer, ById, None>(p, new(change))).Error!.Code);
        Assert.Empty((await ViewAsync(p)).PriceChanges);
    }

    // ---- "Verlängert sich um … Monate" ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_renewal_in_months_is_kept_shown_and_survives_a_merge()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        object Body(string name, int? renew) => new { name, amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = Today.AddDays(5).ToString("yyyy-MM-dd"), autoRenews = true, noticeValue = 1, noticeUnit = "months",
            minTermEndsOn = Today.AddDays(45).ToString("yyyy-MM-dd"), renewMonths = renew };
        var policy = (await p.OkAsync(p.Post("/api/contracts", Body("Police Beispiel", 12)))).GetProperty("id").GetGuid();
        var plain = (await p.OkAsync(p.Post("/api/contracts", Body("Police Muster", null)))).GetProperty("id").GetGuid();
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await p.Post("/api/contracts", Body("Zu lang Beispiel", 121))).Status);

        var view = await ViewAsync(p);
        Assert.Equal((12, (int?)null), (view.Items.Single(c => c.Id == policy).RenewMonths, view.Items.Single(c => c.Id == plain).RenewMonths));
        var page = await PageAsync(p, $"/contracts/{policy}");
        Assert.Contains("um 12 Monate", page);
        Assert.Contains("läuft er ein Jahr weiter", page);
        Assert.Contains("120,00", page);
        Assert.Contains("name=\"renewMonths\"", await PageAsync(p, $"/contracts/{policy}/edit"));

        // the survivor has none: it takes the other's
        Assert.True((await RunAsync<MergeContracts, MergeRequest, MergePreview>(p, new(plain, [policy], false))).Ok);
        Assert.Equal(12, Assert.Single((await ViewAsync(p)).Items).RenewMonths);
    }

    private static async Task<(System.Net.HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }
}
