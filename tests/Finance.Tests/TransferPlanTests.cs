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
        var preview = await PostAsync(p, "/transfers/new", [.. fields, ("do", "preview")]);
        Assert.Contains("987,50", preview.Html);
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
}
