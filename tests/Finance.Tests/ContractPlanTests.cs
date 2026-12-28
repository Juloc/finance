using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Contracts;
using Finance.Expected;
using Finance.Hints;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The rules under Verträge (ARCHITECTURE 14.12): the answers to a hint (done, ignored, taken back, shown again only for a new reason), "Ist gekündigt", the groups with their sums and the filters, and the fixed costs month by month.
/// Invented data only (SEC-06).
/// </summary>
public partial class ContractPlanTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static readonly DateOnly First = new(Today.Year, Today.Month, 1);

    private static DateOnly D(string day) => DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private async Task<ContractsView> ViewAsync(Person p, ContractsQuery? q = null)
    {
        var r = await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, q ?? new());
        Assert.True(r.Ok, r.Error?.Code);
        return r.Value;
    }

    private Task<Result<None>> AnswerAsync(Person p, string key, string answer = "done") => RunAsync<AnswerHint, HintAnswer, None>(p, new(key, answer));
    private Task<Result<None>> UndoAsync(Person p, string key) => RunAsync<UndoHint, HintDismiss, None>(p, new(key));

    private static async Task<Guid> ContractAsync(Person p, string name, decimal amount, DateOnly anchor, string cycle = "monthly", int interval = 1, string currency = "EUR", string direction = "expense",
        Guid? account = null, Guid? category = null, DateOnly? term = null, int? notice = null, bool renews = false, DateOnly? ends = null) =>
        (await p.OkAsync(p.Post("/api/contracts", new { name, amount, currency, cycle, interval, direction, anchorOn = anchor.ToString("yyyy-MM-dd"), accountId = account, categoryId = category, minTermEndsOn = term?.ToString("yyyy-MM-dd"),
            noticeValue = notice, noticeUnit = notice is null ? null : "days", autoRenews = renews, endsOn = ends?.ToString("yyyy-MM-dd") }))).GetProperty("id").GetGuid();

    /// <summary>The contract was made long ago, so a payment it expected since can be missing.</summary>
    private Task OldAsync(Guid contract) => app.Db.ExecAsync("update contracts set created_at = now() - interval '200 days' where id = $1", None, contract);

    // ---- hints ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("done")]
    [InlineData("ignored")]
    public async Task An_answered_deadline_is_gone_everywhere_can_be_taken_back_and_the_next_term_is_a_new_hint(string answer)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var contract = await ContractAsync(p, "Fitness Beispiel", 30m, Today.AddDays(5), term: Today.AddDays(40), notice: 30, renews: true);
        var key = $"contract:{contract:N}:{Today.AddDays(10):yyyy-MM-dd}:deadline";
        Assert.Contains((await ViewAsync(p)).Hints, h => h.Key == key);

        Assert.True((await AnswerAsync(p, key, answer)).Ok);

        var view = await ViewAsync(p);
        Assert.DoesNotContain(view.Hints, h => h.Key == key);
        var done = Assert.Single(view.Answered);
        Assert.Equal((key, answer), (done.Key, done.Answer));
        Assert.NotNull(done.AnsweredAt);
        Assert.DoesNotContain((await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new())).Value.Items, h => h.Key == key);
        Assert.Contains((await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new(Answered: true))).Value.Items, h => h.Key == key);
        // the hint only: the contract is as it was
        Assert.Equal("none", Assert.Single(view.Items).CancelState);

        // a new reason: another term is another deadline
        await app.Db.ExecAsync("update contracts set min_term_ends_on = $2 where id = $1", None, contract, Today.AddDays(45));
        var next = await ViewAsync(p);
        Assert.Contains(next.Hints, h => h.Key == $"contract:{contract:N}:{Today.AddDays(15):yyyy-MM-dd}:deadline");
        Assert.Empty(next.Answered);
        await app.Db.ExecAsync("update contracts set min_term_ends_on = $2 where id = $1", None, contract, Today.AddDays(40));

        Assert.True((await UndoAsync(p, key)).Ok);
        Assert.Contains((await ViewAsync(p)).Hints, h => h.Key == key);
        Assert.Equal(ErrorKind.NotFound, (await UndoAsync(p, key)).Error!.Kind);
    }

    [Fact]
    public async Task A_price_change_that_was_answered_asks_nowhere_and_another_amount_asks_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await ContractAsync(p, "Streaming Beispiel", 10m, Today.AddDays(-65));
        foreach (var ago in new[] { 65, 34, 4 }) await p.BookingAsync(account, Today.AddDays(-ago).ToString("yyyy-MM-dd"), -12m, "Streaming Beispiel");
        await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'manual', made_by = null where user_id = $1", None, p.Id, contract);
        async Task<Guid> ChangeAsync(decimal amount)
        {
            var id = Guid.NewGuid();
            await app.Db.ExecAsync("delete from contract_price_changes where user_id = $1 and status = 'pending'", None, p.Id);
            await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values ($1, $2, $3, 10, $4, $5, $6, now())", None, id, p.Id, contract, amount, (amount - 10m) * 10m, Today);
            return id;
        }
        var first = await ChangeAsync(12m);
        Assert.Contains((await ViewAsync(p)).Hints, h => h.Key == ContractHints.PriceKey(first));

        Assert.True((await AnswerAsync(p, ContractHints.PriceKey(first), "ignored")).Ok);
        var view = await ViewAsync(p);
        Assert.DoesNotContain(view.Hints, h => h.Code.StartsWith("hint.contract.price", StringComparison.Ordinal));
        Assert.Empty(view.PriceChanges);
        // the contract has not taken the price: that is the other question
        Assert.Equal("10", Assert.Single(view.Items).Amount);
        Assert.True((await UndoAsync(p, ContractHints.PriceKey(first))).Ok);
        Assert.Single((await ViewAsync(p)).PriceChanges);

        Assert.True((await AnswerAsync(p, ContractHints.PriceKey(first))).Ok);
        var second = await ChangeAsync(13m);
        Assert.Contains((await ViewAsync(p)).Hints, h => h.Key == ContractHints.PriceKey(second));

        // confirmed: the answer has done its work, so the same price after another one is a new reason
        Assert.True((await AnswerAsync(p, ContractHints.PriceKey(second))).Ok);
        Assert.True((await RunAsync<ResolvePriceChange, PriceChangeAnswer, None>(p, new(second, true))).Ok);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where user_id = $1 and key = $2", None, p.Id, ContractHints.PriceKey(second)));
    }

    [Fact]
    public async Task A_found_contract_is_a_hint_whose_answer_is_the_answer_to_the_proposal_and_another_size_is_new()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Today.AddDays(-ago).ToString("yyyy-MM-dd"), -9.99m, "ZEITUNG: BEISPIEL");
        var hint = Assert.Single((await ViewAsync(p)).Hints);
        Assert.StartsWith(ContractHints.ProposalPrefix, hint.Key);
        Assert.Equal("hint.contract.new", hint.Code);

        Assert.True((await AnswerAsync(p, hint.Key)).Ok);
        var view = await ViewAsync(p);
        Assert.Empty(view.Hints);
        Assert.Empty(view.Proposals);
        Assert.Equal("done", Assert.Single(view.Answered).Answer);
        // the other answer replaces the first
        Assert.True((await AnswerAsync(p, hint.Key, "ignored")).Ok);
        Assert.Equal("ignored", Assert.Single((await ViewAsync(p)).Answered).Answer);

        Assert.True((await UndoAsync(p, hint.Key)).Ok);
        Assert.Single((await ViewAsync(p)).Proposals);
        // "Nein" on the proposal itself is the same answer, and can be taken back the same way
        var d = Assert.Single((await ViewAsync(p)).Proposals);
        Assert.True((await RunAsync<DismissProposal, ProposalRequest, None>(p, ContractHints.Proposal(hint.Key)!)).Ok);
        Assert.Equal("ignored", Assert.Single((await ViewAsync(p)).Answered).Answer);
        Assert.True((await UndoAsync(p, ContractHints.Of(d).Key)).Ok);

        // answered for another size: this one is a new find
        await app.Db.ExecAsync("insert into contract_dismissals (user_id, provider_key, currency, amount, dismissed_at) values ($1, $2, 'EUR', 30, now())", None, p.Id, d.ProviderKey);
        Assert.Single((await ViewAsync(p)).Proposals);
    }

    [Fact]
    public async Task Only_hints_about_contracts_can_be_answered_for_good_and_a_hidden_one_can_be_brought_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        foreach (var key in new[] { $"bank:{Guid.NewGuid():N}:expired", "rate:USD", "proposal:EUR:expense", "proposal:EUR:expense:monthly:1:0:X", "proposal:QQQ:expense:monthly:1:5:X", "proposal:EUR:expense:hourly:1:5:X", " " })
            Assert.False((await AnswerAsync(p, key)).Ok, key);
        Assert.False((await AnswerAsync(p, "contract:x", "later")).Ok);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select (select count(*) from hint_answers where user_id = $1) + (select count(*) from contract_dismissals where user_id = $1)", None, p.Id));

        var contract = await ContractAsync(p, "Fitness Beispiel", 30m, Today.AddDays(5), term: Today.AddDays(40), notice: 30, renews: true);
        var hint = Assert.Single((await ViewAsync(p)).Hints);
        Assert.True((await RunAsync<DismissHint, HintDismiss, None>(p, new(hint.Key))).Ok);
        Assert.Equal("hidden", Assert.Single((await ViewAsync(p)).Answered).Answer);
        Assert.True((await UndoAsync(p, hint.Key)).Ok);
        Assert.Equal(hint.Key, Assert.Single((await ViewAsync(p)).Hints).Key);
        Assert.NotEqual(Guid.Empty, contract);
    }

    [Fact]
    public async Task The_answers_are_each_persons_own_and_the_oldest_goes_when_there_are_too_many()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var contract = await ContractAsync(anna, "Fitness Beispiel", 30m, Today.AddDays(5), term: Today.AddDays(40), notice: 30, renews: true);
        var key = Assert.Single((await ViewAsync(anna)).Hints).Key;

        // he may write a line of his own about any text: it says nothing about hers, and hers is not his to take back
        Assert.True((await AnswerAsync(ben, key)).Ok);
        Assert.Single((await ViewAsync(anna)).Hints);
        Assert.Empty((await ViewAsync(ben)).Answered);
        Assert.True((await AnswerAsync(anna, key)).Ok);
        Assert.True((await UndoAsync(ben, key)).Ok);
        Assert.False((await UndoAsync(ben, key)).Ok);
        Assert.Single((await ViewAsync(anna)).Answered);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<CancelContract, ContractCancel, DateOnly>(ben, new(contract, Today.AddDays(9)))).Error!.Kind);
        Assert.Null(Assert.Single((await ViewAsync(anna)).Items).EndsOn);

        await app.Db.ExecAsync("insert into hint_answers (user_id, key, answer, answered_at) select $1, 'contract:' || n, 'done', now() - n * interval '1 minute' from generate_series(1, $2) n", None, ben.Id, HintStore.MaxAnswers);
        Assert.True((await AnswerAsync(ben, "contract:new")).Ok);
        Assert.Equal((long)HintStore.MaxAnswers, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where user_id = $1", None, ben.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where user_id = $1 and key = 'contract:new'", None, ben.Id));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where user_id = $1 and key = $2", None, ben.Id, "contract:" + HintStore.MaxAnswers));
    }

    [Fact]
    public void Every_payment_that_was_missed_is_listed_and_one_that_was_met_is_not()
    {
        var payments = new[] { new Payment(Guid.NewGuid(), D("2026-05-02")) };
        Assert.Equal([D("2026-04-01"), D("2026-06-01")], ContractSchedule.Unmet(D("2026-04-01"), "monthly", 1, null, D("2026-01-01"), payments, D("2026-06-20")));
        Assert.Equal(D("2026-04-01"), ContractSchedule.Missing(D("2026-04-01"), "monthly", 1, null, D("2026-01-01"), payments, D("2026-06-20")));
        Assert.Empty(ContractSchedule.Unmet(D("2026-07-01"), "monthly", 1, null, D("2026-01-01"), [], D("2026-06-20")));
    }

    // ---- "Ist gekündigt" -----------------------------------------------------------------------------------------------

    [Theory]
    // a term that runs, the notice in time; too late for it: the next one; too late and it does not renew: it ends anyway
    [InlineData("2026-12-31", 30, true, "2026-06-15", "2026-12-31")]
    [InlineData("2026-06-30", 30, true, "2026-06-15", "2026-07-30")]
    [InlineData("2026-06-30", 30, false, "2026-06-15", "2026-06-30")]
    // renewed since: the term that runs now
    [InlineData("2026-01-31", 5, true, "2026-06-15", "2026-06-30")]
    // no term, and one that is over: the day before the next payment
    [InlineData(null, null, false, "2026-06-15", "2026-06-30")]
    [InlineData("2026-01-31", 30, false, "2026-06-15", "2026-06-30")]
    // no term, with a notice: the day before the first day it is due after the notice has run
    [InlineData(null, 30, false, "2026-06-15", "2026-07-31")]
    [InlineData(null, 16, false, "2026-06-15", "2026-07-31")]
    [InlineData(null, 15, false, "2026-06-15", "2026-06-30")]
    // sent long ago: it counts from that day, not from today; a day to come counts as today
    [InlineData("2026-01-31", 5, true, "2026-02-10", "2026-02-28")]
    [InlineData("2026-12-31", 30, true, "2027-03-01", "2026-12-31")]
    public void The_proposed_last_day_is_the_end_of_the_term_that_can_still_be_left(string? term, int? notice, bool renews, string cancelled, string expected) =>
        Assert.Equal(D(expected), ContractTerm.SuggestedEnd(term is null ? null : D(term), notice, notice is null ? null : "days", renews, "monthly", 1, D("2026-07-01"), D(cancelled), D("2026-06-15")));

    [Fact]
    public void A_notice_sent_long_ago_ends_a_contract_without_a_term_back_then()
    {
        // paid on the first, the anchor a day of the past: 30 days from 15 March ran out on 14 April, the next first is 1 May
        Assert.Equal(D("2026-04-30"), ContractTerm.SuggestedEnd(null, 30, "days", false, "monthly", 1, D("2026-06-01"), D("2026-03-15"), D("2026-06-15")));
        Assert.Equal(D("2026-03-31"), ContractTerm.SuggestedEnd(null, null, null, false, "monthly", 1, D("2026-06-01"), D("2026-03-15"), D("2026-06-15")));
    }

    [Fact]
    public async Task A_cancelled_contract_runs_and_counts_until_its_last_day_and_is_not_expected_after_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var next = First.AddMonths(1).AddDays(9);
        var contract = await ContractAsync(p, "Fitness Beispiel", 30m, next, term: First.AddMonths(3).AddDays(-1), notice: 10, renews: true);
        var end = First.AddMonths(3).AddDays(-1);
        Assert.Equal(end, (await RunAsync<ReadContract, ById, ContractDetail>(p, new(contract))).Value.SuggestedEnd);

        var done = await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(end, done.Value);

        var view = await ViewAsync(p, new("cancelled"));
        var row = Assert.Single(view.Items);
        Assert.Equal((false, true, "confirmed", end, null), (row.Ended, row.Cancelled, row.CancelState, row.EndsOn, row.CancelConfirmedOn));
        Assert.Empty(view.Hints);                                                              // nothing to cancel in time any more
        Assert.Single((await ViewAsync(p, new("active"))).Items);
        Assert.Empty((await ViewAsync(p, new("ended"))).Items);
        var costs = Assert.Single(view.FixedCosts);
        Assert.Equal(("30", 1L), (costs.PerMonth, costs.Contracts));
        Assert.Equal(["30", "30", "0", "0"], costs.Ahead.Take(4).Select(m => m.Amount));
        Assert.Null((await RunAsync<ReadContract, ById, ContractDetail>(p, new(contract))).Value.SuggestedEnd);

        // a last day that is known already is the proposal
        var fixedEnd = await ContractAsync(p, "Kurs Beispiel", 5m, next, ends: next.AddMonths(4));
        Assert.Equal(next.AddMonths(4), (await RunAsync<ReadContract, ById, ContractDetail>(p, new(fixedEnd))).Value.SuggestedEnd);
        await p.DoneAsync(p.Delete($"/api/contracts/{fixedEnd}"));

        // another day replaces it, the day it was cancelled and the note stay unless they are said again; without a day it stays as it is
        Assert.Equal(Today, (await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract, Today, Today.AddDays(-2), "Per Brief"))).Value);
        Assert.Equal(Today, (await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract))).Value);
        Assert.Equal((Today.AddDays(-2), "Per Brief"), (Assert.Single((await ViewAsync(p, new("cancelled"))).Items).CancelConfirmedOn!.Value, (await ViewAsync(p, new("cancelled"))).Items[0].Note));
        Assert.Equal("contract.cancelled_ahead", (await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract, Today, Today.AddDays(1)))).Error!.Fields!["cancelledOn"]);
        // over: under Beendet, and there is nothing left to cancel
        await app.Db.ExecAsync("update contracts set ends_on = $2 where id = $1", None, contract, Today.AddDays(-1));
        Assert.Empty((await ViewAsync(p, new("cancelled"))).Items);
        Assert.Single((await ViewAsync(p, new("ended"))).Items);
        Assert.Equal("contract.already_ended", (await RunAsync<CancelContract, ContractCancel, DateOnly>(p, new(contract, Today))).Error!.Code);
        Assert.Equal(2L + 1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'contract.cancelled'", None, p.Id));
    }

    [Fact]
    public async Task A_contract_that_ended_in_the_past_stands_under_Ended_gives_no_hint_and_can_run_on_after_all()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await PaidAsync(p, account, "Verein Beispiel", 12m, 6, 5, 4);
        await ReadTodayAsync(p, account);
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values (gen_random_uuid(), $1, $2, 12, 15, 25, $3, now())", None, p.Id, contract, Today.AddDays(-3));
        Assert.Equal("hint.contract.stopped", Assert.Single((await ViewAsync(p)).Hints).Code);

        // "Beendet" opens the window with the day of the last payment
        Assert.Contains($"/contracts/{contract}/cancel?last=1", await PageAsync(p, "/contracts"));
        var window = await PageAsync(p, $"/contracts/{contract}/cancel?last=1&to=%2Fcontracts%3Fstate%3Dactive");
        Assert.Contains($"value=\"{MonthsAgo(4, 1):yyyy-MM-dd}\"", window);
        Assert.Contains("href=\"/contracts?state=active\"", window);
        Assert.DoesNotContain("//example.org", await PageAsync(p, $"/contracts/{contract}/cancel?to=%2F%2Fexample.org"));
        var posted = await PostAsync(p, $"/contracts/{contract}/cancel?last=1&to=%2Fcontracts%3Fstate%3Dactive", ("endsOn", MonthsAgo(4, 1).ToString("yyyy-MM-dd")), ("cancelledOn", ""), ("note", ""));
        Assert.StartsWith("/contracts?state=active", posted.Location);

        var over = await ViewAsync(p);
        Assert.Equal((true, "confirmed", MonthsAgo(4, 1)), (over.Items[0].Ended, over.Items[0].CancelState, over.Items[0].EndsOn!.Value));
        Assert.Empty(over.Hints);
        Assert.Single((await ViewAsync(p, new("ended"))).Items);
        Assert.DoesNotContain((await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new())).Value.Items, h => h.Code.StartsWith("hint.contract", StringComparison.Ordinal));

        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{contract}", ("do", "reactivate"))).Status);
        var again = Assert.Single((await ViewAsync(p)).Items);
        Assert.Equal((false, "none", null, null), (again.Ended, again.CancelState, again.EndsOn, again.CancelConfirmedOn));
        // an end the contract has without a cancellation stays when it runs on
        var course = await ContractAsync(p, "Kurs Beispiel", 5m, Today.AddDays(3), ends: Today.AddDays(90));
        await app.Db.ExecAsync("update contracts set is_active = false where id = $1", None, course);
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{course}", ("do", "reactivate"))).Status);
        Assert.Equal((false, Today.AddDays(90)), (await ViewAsync(p)).Items.Where(c => c.Id == course).Select(c => (c.Ended, c.EndsOn!.Value)).Single());
    }

    // ---- groups and filters --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "none")]
    [InlineData("2026-06-10", "week")]
    [InlineData("2026-06-22", "week")]
    [InlineData("2026-06-23", "month")]
    [InlineData("2026-07-31", "next_month")]
    [InlineData("2026-08-01", "later")]
    [InlineData("2027-06-20", "later")]
    public void A_contract_is_due_in_one_of_five_groups(string? next, string key) => Assert.Equal(key, ContractGroups.DueKey(next is null ? null : D(next), D("2026-06-15")));

    [Theory]
    [InlineData(9.99, "0-10")]
    [InlineData(10, "10-25")]
    [InlineData(249.99, "100-250")]
    [InlineData(250, "250-")]
    public void A_band_holds_its_lower_limit_and_not_its_upper_one(double amount, string key) => Assert.Equal(key, ContractGroups.Band((decimal)amount, ContractGroups.AmountLimits));

    [Fact]
    public async Task Every_grouping_holds_each_running_contract_once_with_exact_sums_per_currency_and_direction()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, card) = (await p.AccountAsync("Giro Beispiel"), await p.AccountAsync("Karte Beispiel"));
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToList();
        var main = tree.First(c => c.GetProperty("key").GetString() == "leisure").GetProperty("id").GetGuid();
        var sub = (await p.OkAsync(p.Post("/api/categories", new { name = "Serien Beispiel", parentId = main }))).GetProperty("id").GetGuid();
        var day = First.AddMonths(3);
        var a = await ContractAsync(p, "A Beispiel", 10.01m, day, "yearly", account: giro, category: main);
        var b = await ContractAsync(p, "B Beispiel", 10.01m, day, "yearly", account: giro, category: sub);
        var c = await ContractAsync(p, "C Beispiel", 300m, day, account: card);
        var usd = await ContractAsync(p, "D Beispiel", 5m, day, currency: "USD");
        var pay = await ContractAsync(p, "E Beispiel", 2000m, day, direction: "income", account: giro);
        var over = await ContractAsync(p, "F Beispiel", 7m, Today.AddDays(-60), ends: Today.AddDays(-3));
        Guid[] running = [a, b, c, usd, pay];

        foreach (var kind in ContractGroups.Kinds)
        {
            var groups = (await ViewAsync(p, new(Group: kind))).Groups;
            Assert.Equal(running.Order(), groups.SelectMany(g => g.Ids).Order());
            Assert.Equal(groups.Count, groups.Select(g => g.Key).Distinct().Count());
        }
        Assert.Empty((await ViewAsync(p)).Groups);
        Assert.Equal([over], (await ViewAsync(p, new("ended", Group: "due"))).Groups.SelectMany(g => g.Ids));

        // the main category holds what is under it; the sum is exact and rounded once (2 × 10.01 / 12 = 1.668…)
        var byCategory = (await ViewAsync(p, new(Group: "category"))).Groups;
        var leisure = byCategory.Single(g => g.Key == main.ToString("D"));
        Assert.Equal(new[] { a, b }.Order(), leisure.Ids.Order());
        Assert.Equal(new ContractGroupSum("EUR", "expense", "20.02", "1.67", "20.02", 2), Assert.Single(leisure.Sums));
        Assert.Equal("none", byCategory[^1].Key);
        // never added across currencies or directions
        Assert.Equal([("EUR", "expense", "300"), ("EUR", "income", "2000"), ("USD", "expense", "5")], byCategory[^1].Sums.Select(s => (s.Currency, s.Direction, s.PerMonth)));

        Assert.Equal(["Giro Beispiel", "Karte Beispiel", null], (await ViewAsync(p, new(Group: "account"))).Groups.Select(g => g.Name));
        Assert.Equal(["monthly:1", "yearly:1"], (await ViewAsync(p, new(Group: "cycle"))).Groups.Select(g => g.Key));
        Assert.Equal(["250-", "10-25", "0-10"], (await ViewAsync(p, new(Group: "amount"))).Groups.Select(g => g.Key));
        Assert.Equal(["1000-", "0-100"], (await ViewAsync(p, new(Group: "year"))).Groups.Select(g => g.Key));

        // the filters: several values widen one filter, two filters narrow each other, and the summary stays the whole
        async Task<IEnumerable<Guid>> Ids(ContractsQuery q) => (await ViewAsync(p, q)).Items.Select(i => i.Id).Order();
        Assert.Equal(new[] { a, b }.Order(), await Ids(new(CategoryIds: main.ToString())));
        Assert.Equal([b], await Ids(new(CategoryIds: sub.ToString())));
        Assert.Equal(new[] { a, b, c, pay }.Order(), await Ids(new(AccountIds: $"{giro},{card}")));
        Assert.Equal(new[] { a, b }.Order(), await Ids(new("active", AccountIds: $"{giro},{card}", Cycles: "yearly")));
        Assert.Empty(await Ids(new(Cycles: "monthly:3")));
        Assert.Equal([a], await Ids(new(Q: "a beisp")));
        Assert.Equal((await ViewAsync(p)).Summary, (await ViewAsync(p, new(CategoryIds: sub.ToString(), Group: "due"))).Summary);

        foreach (var wrong in new ContractsQuery[] { new(Group: "color"), new(AccountIds: "x"), new(CategoryIds: $"{main},y"), new(Cycles: "daily"), new(Cycles: "monthly:0"), new("gone") })
            Assert.False((await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, wrong)).Ok, wrong.ToString());
    }

    [Fact]
    public async Task The_address_of_the_page_carries_the_filters_and_the_grouping_and_a_wrong_value_is_no_filter()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Beispiel");
        await ContractAsync(p, "Miete Beispiel", 700m, First.AddMonths(3), account: account);
        await ContractAsync(p, "Verein Beispiel", 80m, First.AddMonths(3), "yearly");

        var page = await PageAsync(p, "/contracts?group=account");
        Assert.Contains("Giro Beispiel", page);
        Assert.Contains("Ohne Konto", page);
        page = await PageAsync(p, "/contracts?group=year&cycles=yearly");
        Assert.Contains("Teuerster im Jahr zuerst", page);
        Assert.DoesNotContain("Miete Beispiel", page);
        // a chip takes its own filter off and keeps what else is chosen, so the list a person made can be handed on
        Assert.Contains("href=\"/contracts?group=year\"", page);
        page = await PageAsync(p, "/contracts?group=color&accountIds=x&cycles=daily&state=gone");
        Assert.Contains("Miete Beispiel", page);
        Assert.Contains("Verein Beispiel", page);
    }

    private static async Task<string> PageAsync(Person p, string path)
    {
        var answer = await p.RawGetAsync(path, withCookie: true);
        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        return System.Net.WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync()).Replace("&", "&amp;");
    }

    // ---- fixed costs, month by month -------------------------------------------------------------------------------------

    [Fact]
    public void This_month_is_what_was_paid_plus_what_is_open_and_the_months_ahead_hold_each_payment_where_it_falls()
    {
        var today = D("2026-06-15");
        Guid rent = Guid.NewGuid(), power = Guid.NewGuid(), insurance = Guid.NewGuid(), gym = Guid.NewGuid(), wage = Guid.NewGuid(), cloud = Guid.NewGuid();
        var paid = new LinkedPayment(rent, Guid.NewGuid(), D("2026-06-01"), -700m, "EUR", true);
        var noted = new LinkedPayment(power, Guid.NewGuid(), D("2026-06-14"), -61m, "EUR", false);
        var gone = new LinkedPayment(Guid.NewGuid(), Guid.NewGuid(), D("2026-06-03"), -5m, "EUR", true);
        ExpectedContract C(Guid id, decimal amount, string anchor, string cycle = "monthly", string currency = "EUR", string direction = "expense", string? ends = null, params LinkedPayment[] payments) =>
            new(id, "x", direction, amount, currency, cycle, 1, D(anchor), ends is null ? null : D(ends), null, null, D("2026-01-01"), [.. payments.Select(l => new Payment(l.Id, l.Day))]);
        var plan = FixedCostPlan.Of([new("EUR", "800.00", "9600.00", 4), new("USD", "9.00", "108.00", 1)],
        [
            C(rent, 700m, "2026-06-01", payments: paid), C(power, 60m, "2026-06-14", payments: noted), C(insurance, 240m, "2026-11-03", "yearly"), C(gym, 30m, "2026-06-20", ends: "2026-07-31"),
            C(wage, 2000m, "2026-06-28", direction: "income"), C(cloud, 9m, "2026-06-30", currency: "USD"),
        ], [paid, noted, gone], today);

        Assert.Equal(["EUR", "USD"], plan.Select(f => f.Currency));
        var eur = plan[0];
        // paid: the rent and the last payment of a contract that is over; open: the noted one with its own amount, and the gym
        Assert.Equal(new FixedCostMonth(D("2026-06-01"), "796", "705", "91"), eur.ThisMonth with { Items = [] });
        Assert.Equal(("800.00", "9600.00", 4L), (eur.PerMonth, eur.PerYear, eur.Contracts));
        Assert.Equal(FixedCostPlan.Months, eur.Ahead.Count);
        Assert.Equal((D("2026-07-01"), "790"), (eur.Ahead[0].Month, eur.Ahead[0].Amount));             // the cancelled gym once more
        Assert.Equal("760", eur.Ahead[1].Amount);
        Assert.Equal((D("2026-11-01"), "1000"), (eur.Ahead[4].Month, eur.Ahead[4].Amount));            // the yearly premium in its own month
        Assert.Equal(D("2027-06-01"), eur.Ahead[^1].Month);
        Assert.All(eur.Ahead, m => Assert.Equal(("0", m.Amount), (m.Paid, m.Open)));
        Assert.Equal(new FixedCostMonth(D("2026-06-01"), "9", "0", "9"), plan[1].ThisMonth with { Items = [] });
        Assert.Empty(FixedCostPlan.Of([], [], [], today));
    }

    [Fact]
    public void A_payment_that_is_late_from_the_month_before_is_open_this_month()
    {
        var contract = new ExpectedContract(Guid.NewGuid(), "x", "expense", 40m, "EUR", "monthly", 1, D("2026-05-29"), null, null, null, D("2026-01-01"), []);
        var month = Assert.Single(FixedCostPlan.Of([], [contract], [], D("2026-06-02"))).ThisMonth;
        Assert.Equal(("80", "0", "80"), (month.Amount, month.Paid, month.Open));                        // the late one and the one of the 29th
        // one of this month that never came is open until the month is over, one of the month before is given up after its days
        contract = contract with { Anchor = D("2026-05-02") };
        Assert.Equal("40", Assert.Single(FixedCostPlan.Of([], [contract], [], D("2026-06-28"))).ThisMonth.Open);
        Assert.Empty(ExpectedGenerator.Contracts([contract], D("2026-06-28"), D("2026-06-30")));
    }

    [Fact]
    public async Task The_fixed_costs_read_the_linked_bookings_and_leave_out_ignored_ones_income_and_what_does_not_count()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var rent = await ContractAsync(p, "Miete Beispiel", 700m, First, account: account);
        var pay = await ContractAsync(p, "Lohn Beispiel", 2000m, First, direction: "income");
        await OldAsync(rent);
        async Task LinkAsync(Guid contract, decimal amount, bool ignored = false)
        {
            var id = await p.BookingAsync(account, First.ToString("yyyy-MM-dd"), amount, "Zahlung Beispiel");
            await p.DoneAsync(p.Put($"/api/bookings/{id}/contract", new { contractId = contract }));
            if (ignored) await app.Db.ExecAsync("update bookings set is_ignored = true where id = $1", None, id);
        }
        var before = Assert.Single((await ViewAsync(p)).FixedCosts);
        Assert.Equal((700m, 0m, 700m), Num(before.ThisMonth));
        await LinkAsync(rent, -700m);
        await LinkAsync(rent, -700m, ignored: true);
        await LinkAsync(pay, 2000m);

        var costs = Assert.Single((await ViewAsync(p, new("income"))).FixedCosts);                     // whatever the list shows
        Assert.Equal((700m, 700m, 0m), Num(costs.ThisMonth));
        Assert.Equal((700m, 0m, 700m), Num(costs.Ahead[0]));
        Assert.Equal(First.AddMonths(1), costs.Ahead[0].Month);

        static (decimal, decimal, decimal) Num(FixedCostMonth m) => (N(m.Amount), N(m.Paid), N(m.Open));
        static decimal N(string s) => decimal.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }
}
