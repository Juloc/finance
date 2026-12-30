using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Bookings;
using Finance.Services;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>Planned transfers on the database (ARCHITECTURE 14.17): counted per account and never over all, settled by the booked transfer, asked about when it is missing, only their owner's. Invented data only (SEC-06).</summary>
public class TransferPlanTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private async Task<Guid> AccountAsync(Person p, string name, decimal balance, string currency = "EUR")
    {
        var id = await p.AccountAsync(name, currency);
        await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount = balance, currency, asOf = Day(0) }));
        return id;
    }

    private static TransferPlanRequest Once(Guid from, Guid to, decimal amount, int day) => new("Umzug Beispiel", from, "once", OnceOn: Today.AddDays(day), Parts: [new(to, "fixed", amount)]);

    private async Task<Guid> SaveAsync(Person p, TransferPlanRequest plan)
    {
        var made = await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, plan));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    private async Task<decimal> EndAsync(Person p, string? accounts) =>
        decimal.Parse((await p.OkAsync(p.Get($"/api/forecast?to={Day(30)}" + (accounts is null ? "" : "&accounts=" + accounts)))).GetProperty("points").EnumerateArray().Last().GetProperty("plan").GetString()!, CultureInfo.InvariantCulture);

    private async Task<TransferPlansView> ViewAsync(Person p) => (await RunAsync<ReadTransferPlans, None, TransferPlansView>(p, default)).Value;

    private async Task<Hints.Hint[]> HintsAsync(Person p, bool answered = false) =>
        [.. (await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new(Answered: answered))).Value.Items.Where(h => h.Code is "hint.transfer_missing" or "hint.short")];

    private async Task BackdateAsync(Guid plan) => await app.Db.ExecAsync("update transfer_plans set created_at = now() - interval '40 days', starts_on = current_date - 40 where id = $1", None, plan);

    [Fact]
    public async Task A_planned_transfer_moves_the_forecast_of_each_account_and_not_the_one_of_all()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 200);
        var all = await EndAsync(p, null);
        await SaveAsync(p, Once(main, saving, 300, 5));
        Assert.Equal(all, await EndAsync(p, null));
        Assert.Equal((700m, 500m), (await EndAsync(p, main.ToString()), await EndAsync(p, saving.ToString())));
        // the list of the one account shows it, over all accounts nothing is added
        var list = await RunAsync<ReadBookings, BookingsQuery, BookingsView>(p, new(AccountId: main));
        var row = Assert.Single(list.Value.Plan!, r => r.Source == "transfer");
        Assert.Equal((-300m, main), (row.Amount, row.AccountId!.Value));
        Assert.DoesNotContain((await RunAsync<ReadBookings, BookingsQuery, BookingsView>(p, new())).Value.Plan!, r => r.Source == "transfer");
    }

    [Fact]
    public async Task Frei_loses_what_goes_to_savings_and_nothing_to_another_account_that_counts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var second = await AccountAsync(p, "Zweitkonto Beispiel", 0);
        var saving = (await p.OkAsync(p.Post("/api/accounts", new { name = "Tagesgeld Beispiel", kind = "savings", currency = "EUR" }))).GetProperty("id").GetGuid();
        async Task<decimal> FreeAsync() => (await RunAsync<ReadFree, None, FreeView>(p, default)).Value.Money!.Free;
        var before = await FreeAsync();
        await SaveAsync(p, Once(main, second, 100, 0));
        Assert.Equal(before, await FreeAsync());
        await SaveAsync(p, Once(main, saving, 300, 0));
        Assert.Equal(before - 300, await FreeAsync());
    }

    [Fact]
    public async Task A_transfer_that_takes_too_much_warns_of_the_account()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 100);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        Assert.Empty(await HintsAsync(p));
        await SaveAsync(p, Once(main, saving, 300, 5));
        var hint = Assert.Single(await HintsAsync(p));
        Assert.Equal(("hint.short", "200"), (hint.Code, hint.Args["amount"]));
    }

    [Fact]
    public async Task The_booked_transfer_settles_the_run_and_it_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var id = await SaveAsync(p, Once(main, saving, 120, 0));
        var (outgoing, incoming) = (await p.BookingAsync(main, Day(0), -120m, "Umbuchung Beispiel"), await p.BookingAsync(saving, Day(0), 120m, "Umbuchung Beispiel"));
        await app.Services.GetRequiredService<TransferService>().LinkAsync(p.Id, outgoing, incoming, "manual");

        var run = Assert.Single((await ViewAsync(p)).Runs);
        Assert.Equal(("met", outgoing), (run.Parts[0].State, run.Parts[0].Booking!.Value));
        // nothing is coming any more: the entered balance of today holds the booking already
        Assert.Equal(1000m, await EndAsync(p, main.ToString()));

        var key = TransferOutlook.RefusedKey(id, run.Day, outgoing);
        Assert.True((await RunAsync<AnswerHint, HintAnswer, None>(p, new(key, "ignored"))).Ok);
        Assert.Equal("open", (await ViewAsync(p)).Runs.Single().Parts[0].State);
        Assert.Equal(880m, await EndAsync(p, main.ToString()));
        Assert.True((await RunAsync<UndoHint, HintDismiss, None>(p, new(key))).Ok);
        Assert.Equal("met", (await ViewAsync(p)).Runs.Single().Parts[0].State);
    }

    [Fact]
    public async Task A_missing_transfer_is_asked_about_and_the_answer_kept_and_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var id = await SaveAsync(p, new("Sparen Beispiel", main, "day", DayOfMonth: Today.AddDays(-5).Day, Parts: [new(saving, "fixed", 40)]));
        await BackdateAsync(id);
        var hint = Assert.Single(await HintsAsync(p), h => h.Args["day"] == Day(-5));
        Assert.Equal("Tagesgeld Beispiel", hint.Args["name"]);

        Assert.True((await RunAsync<AnswerHint, HintAnswer, None>(p, new(hint.Key, "done"))).Ok);
        Assert.DoesNotContain(await HintsAsync(p), h => h.Key == hint.Key);
        Assert.Contains(await HintsAsync(p, answered: true), h => h.Key == hint.Key);
        Assert.Equal("done", (await ViewAsync(p)).Runs.Single(r => r.Day == Today.AddDays(-5)).Parts[0].State);
        Assert.True((await RunAsync<UndoHint, HintDismiss, None>(p, new(hint.Key))).Ok);
        Assert.Contains(await HintsAsync(p), h => h.Key == hint.Key);
    }

    [Fact]
    public async Task After_the_salary_the_preview_and_the_run_share_out_the_salary()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var shared = await AccountAsync(p, "Gemeinschaft Beispiel", 0);
        await p.OkAsync(p.Post("/api/contracts", new { direction = "income", name = "Gehalt Beispiel", amount = 2000m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(10), accountId = main }));
        var request = new TransferPlanRequest("Gehalt Beispiel verteilen", main, "after_income", Keep: 100, Parts: [new(saving, "percent", Percent: 10), new(shared, "rest")]);
        var preview = (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, request)).Value;
        Assert.Equal((2000m, 100m), (preview.Whole!.Value, preview.Stays!.Value));
        Assert.Equal([200m, 1700m], preview.Parts.Select(x => x.Amount!.Value));

        await SaveAsync(p, request);
        var run = (await ViewAsync(p)).Runs.First();
        Assert.Equal((Today.AddDays(10), 200m, 1700m), (run.Day, run.Parts[0].Amount!.Value, run.Parts[1].Amount!.Value));
    }

    [Fact]
    public async Task Another_currency_and_another_persons_account_or_plan_are_refused_and_a_deleted_account_takes_its_plan()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        var main = await AccountAsync(p, "Giro Beispiel", 10);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var dollar = await AccountAsync(p, "Dollar Beispiel", 0, "USD");
        var theirs = await AccountAsync(other, "Fremd Beispiel", 0);

        var wrong = await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, Once(main, dollar, 5, 1)));
        Assert.Equal("transfer.currency", wrong.Error!.Fields!["to0"]);
        Assert.Equal("not_found", (await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, Once(main, theirs, 5, 1)))).Error!.Code);
        Assert.Equal("not_found", (await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, Once(theirs, saving, 5, 1)))).Error!.Code);

        var id = await SaveAsync(p, Once(main, saving, 5, 1));
        Assert.False((await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(other, new(id, Once(theirs, theirs, 5, 1)))).Ok);
        Assert.False((await RunAsync<DeleteTransferPlan, TransferPlanSwitch, None>(other, new(id, false))).Ok);
        Assert.False((await RunAsync<PauseTransferPlan, TransferPlanSwitch, None>(other, new(id, false))).Ok);
        Assert.False((await RunAsync<AnswerHint, HintAnswer, None>(other, new(TransferOutlook.Key(id, Today, saving), "done"))).Ok);
        Assert.Empty((await ViewAsync(other)).Plans);

        await p.DoneAsync(p.Delete($"/api/accounts/{main}"));
        Assert.Empty((await ViewAsync(p)).Plans);
    }

    private async Task<(HttpStatusCode Status, string Html)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    [Fact]
    public async Task The_window_adds_a_target_shows_the_preview_saves_and_the_keys_of_the_card_work()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        (string, string)[] fields = [("rows", "2"), ("name", "Sparen Beispiel"), ("fromId", main.ToString()), ("kind", "once"), ("onceOn", Day(3)), ("to0", saving.ToString()), ("what0", "fixed"), ("value0", "12,50"), ("what1", "fixed")];
        var more = await PostAsync(p, "/transfers/new", [.. fields, ("do", "more")]);
        Assert.Equal(HttpStatusCode.OK, more.Status);
        Assert.Contains("name=\"to2\"", more.Html);
        Assert.Matches("name=\"what2\"[^>]*value=\"fixed\"[^>]*checked|value=\"fixed\"[^>]*name=\"what2\"[^>]*checked|checked[^>]*name=\"what2\"[^>]*value=\"fixed\"", more.Html);
        var preview = await PostAsync(p, "/transfers/new", [.. fields, ("do", "preview")]);
        Assert.Contains("987,50", preview.Html);
        // the preview takes nothing away from what was entered
        Assert.Contains("value=\"12,50\"", preview.Html);
        Assert.Contains("value=\"Sparen Beispiel\"", preview.Html);
        Assert.Contains("name=\"to1\"", preview.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers/new", fields)).Status);

        var id = Assert.Single((await ViewAsync(p)).Plans).Id.ToString();
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers", ("do", "pause"), ("id", id))).Status);
        Assert.False((await ViewAsync(p)).Plans.Single().Active);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers?undo=pause&id=" + id)).Status);
        Assert.True((await ViewAsync(p)).Plans.Single().Active);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers", ("do", "delete"), ("id", id))).Status);
        Assert.Empty((await ViewAsync(p)).Plans);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers?undo=delete&id=" + id)).Status);
        var edit = await p.RawGetAsync($"/transfers/{id}/edit", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Contains("987,50", await edit.Content.ReadAsStringAsync(None));
    }

    private async Task<string> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None));
    }

    private static (string, string)[] Form(Guid from, string kind, params (string, string)[] more) => [("rows", "1"), ("fromId", from.ToString()), ("kind", kind), ("name", ""), .. more];

    private async Task SentAsync(Person p, (string, string)[] fields) => Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers/new", fields)).Status);

    [Fact]
    public async Task The_window_starts_with_one_target_sends_each_way_of_when_and_makes_the_name_left_empty()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var page = await PageAsync(p, "/transfers/new");
        Assert.Contains("name=\"to0\"", page);
        Assert.DoesNotContain("name=\"to1\"", page);
        Assert.DoesNotContain("value=\"remove0\"", page);
        (string, string)[] target = [("to0", saving.ToString()), ("what0", "fixed"), ("value0", "300")];

        // the key "Speichern" sends no "do", Enter sends the hidden key's
        await SentAsync(p, Form(main, "after_income", [.. target, ("delay", "2")]));
        await SentAsync(p, Form(main, "day", [.. target, ("day", "1"), ("do", "save")]));
        await SentAsync(p, Form(main, "weekly", [.. target, ("weekday", "1")]));
        await SentAsync(p, Form(main, "once", [.. target, ("onceOn", Day(3))]));
        var plans = (await ViewAsync(p)).Plans;
        Assert.Equal(["Gehalt verteilen", "Jeden 1. im Monat", "Jeden Montag", "Einmal am " + Today.AddDays(3).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)], plans.Select(x => x.Name));
        Assert.Equal((2, 1, 1), (plans[0].DelayDays, plans[1].DayOfMonth!.Value, plans[2].Weekday!.Value));
        Assert.All(plans, x => Assert.Equal(300m, Assert.Single(x.Parts).Amount));
    }

    [Fact]
    public async Task The_rest_is_offered_once_and_a_removed_target_takes_its_fields_along()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var shared = await AccountAsync(p, "Gemeinschaft Beispiel", 0);
        var fields = Form(main, "once", ("onceOn", Day(3)), ("to0", saving.ToString()), ("what0", "rest"));
        var more = await PostAsync(p, "/transfers/new", [.. fields, ("do", "more")]);
        Assert.Contains("name=\"what0\" value=\"rest\"", more.Html);
        Assert.Contains("name=\"what1\" value=\"percent\"", more.Html);
        Assert.DoesNotContain("name=\"what1\" value=\"rest\"", more.Html);

        var removed = await PostAsync(p, "/transfers/new", [.. Form(main, "once", ("onceOn", Day(3)), ("to0", saving.ToString()), ("what0", "fixed"), ("value0", "11,11"), ("to1", shared.ToString()), ("what1", "fixed"), ("value1", "22,22")).Select(x => x.Item1 == "rows" ? ("rows", "2") : x), ("do", "remove0")]);
        Assert.Contains("22,22", removed.Html);
        Assert.DoesNotContain("11,11", removed.Html);
        Assert.DoesNotContain("name=\"to1\"", removed.Html);

        // without script a second rest can be chosen: it is refused, at the target
        var twice = await PostAsync(p, "/transfers/new", [("rows", "2"), ("fromId", main.ToString()), ("kind", "once"), ("onceOn", Day(3)), ("to0", saving.ToString()), ("what0", "rest"), ("to1", shared.ToString()), ("what1", "rest")]);
        Assert.Contains("Den Rest kann nur ein Ziel bekommen.", WebUtility.HtmlDecode(twice.Html));
        Assert.Empty((await ViewAsync(p)).Plans);
    }

    [Fact]
    public async Task The_preview_of_the_salary_adds_up_to_the_cent()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var shared = await AccountAsync(p, "Gemeinschaft Beispiel", 0);
        await p.OkAsync(p.Post("/api/contracts", new { direction = "income", name = "Gehalt Beispiel", amount = 2480.01m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(10), accountId = main }));
        var request = new TransferPlanRequest("-", main, "after_income", Parts: [new(saving, "percent", Percent: 33.33m), new(shared, "fixed", 300)]);
        var preview = (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, request)).Value;
        Assert.Equal(2480.01m, preview.Parts.Sum(x => x.Amount!.Value) + preview.Stays!.Value);

        var page = WebUtility.HtmlDecode((await PostAsync(p, "/transfers/new", [("rows", "2"), ("fromId", main.ToString()), ("kind", "after_income"), ("to0", saving.ToString()), ("what0", "percent"), ("percent0", "33,33"),
            ("to1", shared.ToString()), ("what1", "fixed"), ("value1", "300"), ("do", "preview")])).Html);
        foreach (var figure in new[] { "2.480,01", "826,59", "300,00", "1.353,42" }) Assert.Contains(figure, page);
    }

    [Fact]
    public async Task A_pending_transfer_settles_the_part_until_the_row_ends()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        await SaveAsync(p, Once(main, saving, 120, 0));
        Assert.Equal(880m, await EndAsync(p, main.ToString()));
        // another amount is something else
        var other = await p.BookingAsync(main, Day(0), -119.99m, "Kauf Beispiel");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, other);
        Assert.Equal(TransferRunPart.Open, (await ViewAsync(p)).Runs.Single().Parts[0].State);
        await app.Db.ExecAsync("update bookings set ended_at = now() where id = $1", None, other);
        var pending = await p.BookingAsync(main, Day(0), -120m, "Umbuchung Beispiel");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, pending);

        var part = (await ViewAsync(p)).Runs.Single().Parts[0];
        Assert.Equal((TransferRunPart.Pending, Today), (part.State, part.MetOn!.Value));
        // counted once: by the pending row, not by the plan as well
        Assert.DoesNotContain((await RunAsync<ReadBookings, BookingsQuery, BookingsView>(p, new(AccountId: main))).Value.Plan!, r => r.Source == "transfer");
        Assert.Contains("bei der Bank vorgemerkt am", await PageAsync(p, "/transfers"));

        await app.Db.ExecAsync("update bookings set ended_at = now() where id = $1", None, pending);
        Assert.Equal(TransferRunPart.Open, (await ViewAsync(p)).Runs.Single().Parts[0].State);
        Assert.Equal(880m, await EndAsync(p, main.ToString()));
    }

    [Fact]
    public async Task The_list_says_where_the_money_goes_what_is_missing_and_what_is_paused()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        Assert.Contains("Noch keine Umbuchung eingeplant", await PageAsync(p, "/transfers"));
        var id = await SaveAsync(p, new("Sparen Beispiel", main, "day", DayOfMonth: Today.AddDays(-5).Day, Parts: [new(saving, "fixed", 40)]));
        await BackdateAsync(id);
        var page = await PageAsync(p, "/transfers");
        foreach (var words in new[] { "Sparen Beispiel", "Von diesem Konto", "Tagesgeld Beispiel", "40,00", "fehlt noch", "Ist erledigt", "Diesmal nicht", "nächstes Mal am", "Pausieren" }) Assert.Contains(words, page);
        Assert.True((await RunAsync<PauseTransferPlan, TransferPlanSwitch, None>(p, new(id, false))).Ok);
        var paused = await PageAsync(p, "/transfers");
        Assert.Contains("Pausiert", paused);
        Assert.Contains("is-past", paused);
        Assert.DoesNotContain("fehlt noch", paused);
    }

    [Fact]
    public async Task The_forecast_of_a_short_account_leads_to_a_plan_with_it_as_the_target()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var short_ = await AccountAsync(p, "Gemeinschaft Beispiel", 50);
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Reise Beispiel", amount = 200m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(5), accountId = short_ }));
        var href = "/transfers/new?to=" + short_.ToString("D");
        Assert.Contains(href, await PageAsync(p, new Finance.Forecast.ForecastAddress(30, Accounts: [short_]).Href()));
        Assert.DoesNotContain("/transfers/new?to=", await PageAsync(p, new Finance.Forecast.ForecastAddress(30, Accounts: [main]).Href()));
        var window = await PageAsync(p, href);
        Assert.Contains("name=\"to0\" value=\"" + short_.ToString("D"), window);
    }

    private async Task<Guid> ContractAsync(Person p, Guid account, string name, decimal amount, string anchor, string direction = "expense", string cycle = "monthly") =>
        (await p.OkAsync(p.Post("/api/contracts", new { direction, name, amount, currency = "EUR", cycle, interval = 1, anchorOn = anchor, accountId = account }))).GetProperty("id").GetGuid();

    private async Task PaidAsync(Person p, Guid account, Guid contract, int day, decimal amount, string who) =>
        await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, Day(day), amount, who)}/contract", new { contractId = contract }));

    private const int Delay = 5;

    /// <summary>A salary of 2,480.00 booked three days ago; until the next one 1,071.90 go off the account: one booked already, rent and a yearly one still to come. A standing order to savings and a payment on the next salary's day are not among them.</summary>
    /// <remarks>With <see cref="Delay"/> the run of that salary is still to come, so what was booked since is in its period.</remarks>
    private async Task<(Person P, Guid Main, Guid Saving, Guid Shared)> SalaryWorldAsync()
    {
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 3000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        var shared = await AccountAsync(p, "Gemeinschaft Beispiel", 0);
        await PaidAsync(p, main, await ContractAsync(p, main, "Gehalt Beispiel", 2480, Day(-3), "income"), -3, 2480, "Arbeit Beispiel");
        await ContractAsync(p, main, "Miete Beispiel", 900, Day(5));
        await ContractAsync(p, main, "Versicherung Beispiel", 160, Day(8), cycle: "yearly");
        await PaidAsync(p, main, await ContractAsync(p, main, "Streaming Beispiel", 11.90m, Day(-2)), -2, -11.90m, "Streaming Beispiel");
        await ContractAsync(p, main, "Am Gehaltstag Beispiel", 55, Today.AddDays(-3).AddMonths(1).ToString("yyyy-MM-dd"));
        var order = await ContractAsync(p, main, "Dauerauftrag Beispiel", 250, Day(6));
        var (outgoing, incoming) = (await p.BookingAsync(main, Day(-24), -250m, "Sparen Beispiel"), await p.BookingAsync(saving, Day(-24), 250m, "Sparen Beispiel"));
        await p.DoneAsync(p.Put($"/api/bookings/{outgoing}/contract", new { contractId = order }));
        await app.Services.GetRequiredService<TransferService>().LinkAsync(p.Id, outgoing, incoming, "manual");
        return (p, main, saving, shared);
    }

    [Fact]
    public async Task A_plan_leaves_the_contracts_of_the_account_and_what_stays_on_top()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, shared) = await SalaryWorldAsync();
        var request = new TransferPlanRequest("Verteilen Beispiel", main, "after_income", DelayDays: Delay, Keep: 200, Parts: [new(saving, "fixed", 300), new(shared, "rest")], KeepContracts: true);
        var preview = (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, request)).Value;
        Assert.Equal(["Streaming Beispiel", "Miete Beispiel", "Versicherung Beispiel"], preview.Contracts.Select(x => x.Name));
        Assert.Equal((2480m, 1071.90m, 0m), (preview.Whole!.Value, preview.ContractSum, preview.Short));
        Assert.Equal([300m, 908.10m], preview.Parts.Select(x => x.Amount!.Value));

        var id = await SaveAsync(p, request);
        await BackdateAsync(id);
        var view = await ViewAsync(p);
        Assert.True(view.Plans.Single().KeepContracts);
        var run = view.Runs.Single(r => r.Day == Today.AddDays(-3 + Delay));
        Assert.Equal((1071.90m, 908.10m), (run.Contracts!.Value, run.Parts[1].Amount!.Value));
        var card = await PageAsync(p, "/transfers");
        foreach (var words in new[] { "nach Verträgen", "Bleibt", "Verträge ", "zusätzlich 200,00" }) Assert.Contains(words, card);
        Assert.DoesNotContain("Für Verträge", card);

        // switched off it shares out as before
        var off = (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, request with { KeepContracts = false })).Value;
        Assert.Equal(1980m, off.Parts[1].Amount!.Value);
    }

    [Fact]
    public async Task The_window_keeps_the_contracts_in_a_new_plan_and_shows_them()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, shared) = await SalaryWorldAsync();
        Assert.Matches("name=\"keepContracts\"[^>]*checked", await PageAsync(p, "/transfers/new"));
        (string, string)[] fields = [("rows", "2"), ("fromId", main.ToString()), ("kind", "after_income"), ("to0", saving.ToString()), ("what0", "fixed"), ("value0", "300"), ("to1", shared.ToString()), ("what1", "rest"), ("keep", "200"), ("delay", "5")];
        var page = WebUtility.HtmlDecode((await PostAsync(p, "/transfers/new", [.. fields, ("keepContracts", "1"), ("do", "preview")])).Html);
        foreach (var words in new[] { "Verträge bis zum nächsten Gehalt", "3 Zahlungen", "1.071,90", "908,10", "zusätzlich 200,00", "vom ", "Miete Beispiel", "Zusätzlich behalten" }) Assert.Contains(words, page);
        Assert.DoesNotContain("Bleibt zusätzlich", page);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/transfers/new", fields)).Status);
        var stored = Assert.Single((await ViewAsync(p)).Plans);
        Assert.False(stored.KeepContracts);
        Assert.DoesNotMatch("name=\"keepContracts\"[^>]*checked", await PageAsync(p, $"/transfers/{stored.Id}/edit"));
    }

    [Fact]
    public async Task The_export_takes_the_switch_along_and_an_older_file_has_it_off()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 1000);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        await SaveAsync(p, Once(main, saving, 5, 1) with { KeepContracts = true });
        var file = await app.ExportAsync(p);
        var parts = ExportKit.Unzip(file);
        var line = Assert.Single(parts.Lines("data/transfer_plans.ndjson"));
        Assert.Contains("\"keep_contracts\":true", line);
        // With() writes the manifest of version 1, and the line has no such field there
        var old = ExportKit.With(parts, "data/transfer_plans.ndjson", line.Replace(",\"keep_contracts\":true", "", StringComparison.Ordinal) + "\n");

        foreach (var (zip, kept) in new[] { (file, true), (old, false) })
        {
            await app.EraseAsync(p.Id);
            await app.ApplyAsync(p, zip);
            Assert.Equal(kept, await app.Db.ScalarAsync<bool>("select keep_contracts from transfer_plans where user_id = $1", None, p.Id));
        }
    }

    private async Task<decimal> ContractSumAsync(Person p, Guid from, Guid to) =>
        (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, new("-", from, "after_income", DelayDays: Delay, Parts: [new(to, "rest")], KeepContracts: true))).Value.ContractSum;

    [Fact]
    public async Task A_standing_order_to_an_own_account_is_kept_unless_a_plan_sends_it()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, shared) = await SalaryWorldAsync();
        // savings is no target: the standing order of 250.00 leaves the account like any contract
        Assert.Equal(1321.90m, await ContractSumAsync(p, main, shared));
        Assert.Equal(1071.90m, await ContractSumAsync(p, main, saving));

        // paid in this period it counts as before, once
        var order = await app.Db.ScalarAsync<Guid>("select id from contracts where user_id = $1 and name = 'Dauerauftrag Beispiel'", None, p.Id);
        var (outgoing, incoming) = (await p.BookingAsync(main, Day(0), -250m, "Sparen Beispiel"), await p.BookingAsync(saving, Day(0), 250m, "Sparen Beispiel"));
        await app.Services.GetRequiredService<TransferService>().LinkAsync(p.Id, outgoing, incoming, "manual");
        await p.DoneAsync(p.Put($"/api/bookings/{outgoing}/contract", new { contractId = order }));
        var paid = await ContractSumAsync(p, main, shared);
        Assert.Equal(1321.90m, paid);
        Assert.Equal(1071.90m, await ContractSumAsync(p, main, saving));

        // marked as a transfer with no other side, nobody knows where it goes: kept
        await app.Db.ExecAsync("update bookings set transfer_id = null where user_id = $1", None, p.Id);
        Assert.Equal(paid, await ContractSumAsync(p, main, saving));
    }

    [Fact]
    public async Task A_payment_does_not_change_the_sum_on_the_day_it_is_booked()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, _, shared) = await SalaryWorldAsync();
        var gym = await ContractAsync(p, main, "Verein Beispiel", 30, Day(0));
        var before = await ContractSumAsync(p, main, shared);
        await PaidAsync(p, main, gym, 0, -30m, "Verein Beispiel");
        Assert.Equal(before, await ContractSumAsync(p, main, shared));
        // ended since, it was still paid
        await app.Db.ExecAsync("update contracts set ends_on = current_date - 1, is_active = false where id = $1", None, gym);
        Assert.Equal(before, await ContractSumAsync(p, main, shared));
    }

    [Fact]
    public async Task The_window_has_the_contracts_when_it_opens()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, _) = await SalaryWorldAsync();
        await ContractAsync(p, main, "Zeitung Beispiel", 20, Day(4));
        await app.Db.ExecAsync("update contracts set account_id = null where user_id = $1 and name = 'Zeitung Beispiel'", None, p.Id);
        var id = await SaveAsync(p, new("Verteilen Beispiel", main, "after_income", DelayDays: Delay, Parts: [new(saving, "fixed", 300)], KeepContracts: true));
        var page = await PageAsync(p, $"/transfers/{id}/edit");
        foreach (var words in new[] { "3 Zahlungen", "1.071,90", "Miete Beispiel", "1 Vertrag ohne Konto", "wird mit der Vorschau neu gerechnet", "TransferPlanForm" }) Assert.Contains(words, page);

        var alone = await PersonAsync();
        var only = await AccountAsync(alone, "Giro Beispiel", 500);
        await ContractAsync(alone, only, "Gehalt Beispiel", 2000, Day(2), "income");
        await ContractAsync(alone, only, "Miete Beispiel", 100, Day(5));
        var window = await PageAsync(alone, "/transfers/new");
        foreach (var words in new[] { "1 Zahlung", "100,00" }) Assert.Contains(words, window);
    }

    /// <summary>The preview of the stored plan and the next run on its card give the same day's amounts.</summary>
    private async Task<TransferPreview> SameAsTheCardAsync(Person p, TransferPlanRequest request)
    {
        var id = await SaveAsync(p, request);
        var run = (await ViewAsync(p)).Next[id]!;
        var preview = (await RunAsync<PreviewTransferPlan, TransferPlanRequest, TransferPreview>(p, request with { PlanId = id })).Value;
        Assert.Equal(run.Parts.Select(x => x.Amount), preview.Parts.Select(x => x.Amount));
        Assert.Equal((run.Contracts, run.Whole), ((decimal?)preview.ContractSum, preview.Whole));
        Assert.Equal(request.Kind == "after_income" ? run.Day.AddDays(-(request.DelayDays ?? 0)) : run.Day, preview.Day);
        Assert.True((await RunAsync<DeleteTransferPlan, TransferPlanSwitch, None>(p, new(id, false))).Ok);
        return preview;
    }

    [Fact]
    public async Task The_preview_is_the_next_run_of_the_card_for_every_way_of_when()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, shared) = await SalaryWorldAsync();
        TransferPlanRequest Request(string kind) => new("Verteilen Beispiel", main, kind, DelayDays: 2, DayOfMonth: Today.AddDays(9).Day, Weekday: 3, OnceOn: Today.AddDays(12), Keep: 200,
            Parts: [new(saving, "fixed", 300), new(shared, "rest")], KeepContracts: true);
        foreach (var kind in TransferPlan.Kinds) await SameAsTheCardAsync(p, Request(kind));
        // the salary that is coming, not the one of three days ago
        var salary = await SameAsTheCardAsync(p, Request("after_income"));
        Assert.Equal((Today.AddDays(-3).AddMonths(1), true), (salary.Day!.Value, salary.Expected));
    }

    [Fact]
    public async Task An_overdue_salary_is_not_the_one_that_is_shown()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var main = await AccountAsync(p, "Giro Beispiel", 500);
        var saving = await AccountAsync(p, "Tagesgeld Beispiel", 0);
        await ContractAsync(p, main, "Gehalt Beispiel", 2000, Day(-4), "income");
        await ContractAsync(p, main, "Miete Beispiel", 700, Day(3));
        await app.Db.ExecAsync("update contracts set created_at = now() - interval '60 days' where user_id = $1", None, p.Id);
        var preview = await SameAsTheCardAsync(p, new("Verteilen Beispiel", main, "after_income", Parts: [new(saving, "rest")], KeepContracts: true));
        Assert.Equal((Today.AddDays(-4).AddMonths(1), true), (preview.Day!.Value, preview.Expected));
    }

    [Fact]
    public async Task A_yearly_contract_of_the_next_period_is_in_the_preview()
    {
        FinanceApp.SkipIfMissing();
        var (p, main, saving, _) = await SalaryWorldAsync();
        await ContractAsync(p, main, "Jahresbeitrag Beispiel", 444, Today.AddDays(-3).AddMonths(1).AddDays(2).ToString("yyyy-MM-dd"), cycle: "yearly");
        var preview = await SameAsTheCardAsync(p, new("Verteilen Beispiel", main, "after_income", Parts: [new(saving, "rest")], KeepContracts: true));
        Assert.Contains(preview.Contracts, x => x.Name == "Jahresbeitrag Beispiel");
    }
}
