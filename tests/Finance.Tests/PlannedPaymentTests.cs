using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Contracts;
using Finance.Expected;
using Finance.Hints;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>Planned payments on the database (ARCHITECTURE 14.13): stored, on the one list of what is coming, met by a booking, asked about, taken back, and only their owner's. Invented data only (SEC-06).</summary>
public class PlannedPaymentTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string In(int days) => Today.AddDays(days).ToString("yyyy-MM-dd");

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

    private async Task<Guid> PlanAsync(Person p, decimal amount, int day, string name = "Reparatur Fahrrad", string direction = "expense", Guid? account = null, Guid? contract = null, bool about = false)
    {
        var made = await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(p, new(direction, name, amount, About: about, Day: Today.AddDays(day), AccountId: account, ContractId: contract));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    private async Task<PlannedPageView> ViewAsync(Person p, Guid id) => (await RunAsync<ReadPlannedPayment, ById, PlannedPageView>(p, new(id))).Value;

    private async Task<string?> AnswerAsync(Person p, Guid id, Guid booking, bool? yes) => (await RunAsync<AnswerPlannedPayment, PlannedAnswer, None>(p, new(id, booking, yes))).Error?.Code;

    private async Task<List<AheadRow>> AheadAsync(Person p) =>
        [.. (await RunAsync<ReadAhead, AheadQuery, AheadPage>(p, new())).Value.Items.Where(r => r.Source == ExpectedGenerator.PlannedSource)];

    private async Task<string[]> HintsAsync(Person p) => [.. (await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new())).Value.Items.Select(h => h.Code).Where(c => c.StartsWith("hint.planned", StringComparison.Ordinal))];

    [Fact]
    public async Task A_planned_payment_is_on_the_list_of_what_is_coming_until_a_booking_that_names_it_takes_its_place()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var id = await PlanAsync(p, 64.90m, 3);
        Assert.Equal(id, Assert.Single(await AheadAsync(p)).RefId);

        var booking = await p.BookingAsync(account, In(0), -64.90m, "Fahrrad Beispiel");
        var view = await ViewAsync(p, id);
        Assert.Equal(("met", booking, false), (view.Payment.Status, view.Booking!.Id, view.ByHand));
        Assert.Empty(await AheadAsync(p));

        // the link is taken back: it is open again, and that booking is not linked by itself a second time
        Assert.True((await RunAsync<UnlinkPlannedPayment, ById, None>(p, new(id))).Ok);
        await p.BookingAsync(account, In(0), -1m, "Kiosk Beispiel");
        view = await ViewAsync(p, id);
        Assert.Equal(("open", null), (view.Payment.Status, view.Booking));
        Assert.Single(await AheadAsync(p));
    }

    [Fact]
    public async Task A_booking_with_another_name_is_asked_about_and_the_answer_is_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var id = await PlanAsync(p, 64.90m, 0);
        var booking = await p.BookingAsync(account, In(0), -64.90m, "Radladen Beispiel");

        Assert.Equal(booking, (await ViewAsync(p, id)).Asked!.Id);
        Assert.Equal(["hint.planned"], await HintsAsync(p));
        Assert.Null(await AnswerAsync(p, id, booking, false));
        Assert.Null((await ViewAsync(p, id)).Asked);
        Assert.Empty(await HintsAsync(p));

        Assert.Null(await AnswerAsync(p, id, booking, null));                 // the "no" is taken back: asked again
        Assert.Equal(booking, (await ViewAsync(p, id)).Asked!.Id);
        Assert.Null(await AnswerAsync(p, id, booking, true));
        var view = await ViewAsync(p, id);
        Assert.Equal(("met", true), (view.Payment.Status, view.ByHand));
        Assert.NotNull(await AnswerAsync(p, await PlanAsync(p, 64.90m, 1), booking, true));      // one booking meets one payment

        // the booking is deleted: the payment is open again
        await p.DoneAsync(p.Delete($"/api/bookings/{booking}"));
        Assert.Equal("open", (await ViewAsync(p, id)).Payment.Status);
    }

    [Fact]
    public async Task One_that_did_not_come_is_asked_about_after_14_days_and_dropped_or_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var late = await PlanAsync(p, 20m, -14);
        var gone = await PlanAsync(p, 30m, -15, "Verkauf Beispiel", "income");
        Assert.Equal(late, Assert.Single(await AheadAsync(p)).RefId);
        Assert.Equal(["hint.planned_late"], await HintsAsync(p));

        Assert.True((await RunAsync<DropPlannedPayment, PlannedState, None>(p, new(gone, true))).Ok);
        Assert.Equal("dropped", (await ViewAsync(p, gone)).Payment.Status);
        Assert.Empty(await HintsAsync(p));
        Assert.True((await RunAsync<DropPlannedPayment, PlannedState, None>(p, new(gone, false))).Ok);
        Assert.Equal(["hint.planned_late"], await HintsAsync(p));
    }

    [Fact]
    public async Task A_payment_of_a_contract_meets_none_of_its_regular_ones_and_is_no_price_change()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Strom Beispiel", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = In(5), accountId = account }))).GetProperty("id").GetGuid();
        foreach (var ago in new[] { 62, 31 })
            await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, In(-ago), -50m, "Strom Beispiel")}/contract", new { contractId = contract }));
        var before = (await RunAsync<ReadContract, ById, ContractDetail>(p, new(contract))).Value.Contract;

        var id = await PlanAsync(p, 180m, 0, "Nachzahlung", contract: contract);
        var paid = await p.BookingAsync(account, In(0), -180m, "Strom Beispiel");
        Assert.Equal(paid, (await ViewAsync(p, id)).Booking?.Id);
        await p.DoneAsync(p.Put($"/api/bookings/{paid}/contract", new { contractId = contract }));

        var after = (await RunAsync<ReadContract, ById, ContractDetail>(p, new(contract))).Value;
        Assert.Equal((before.NextDay, before.Amount, before.PerYear), (after.Contract.NextDay, after.Contract.Amount, after.Contract.PerYear));
        Assert.Empty((await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new())).Value.PriceChanges);
    }

    [Fact]
    public async Task A_deleted_account_or_contract_leaves_the_payment_and_clears_the_link()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Strom Beispiel", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = In(5) }))).GetProperty("id").GetGuid();
        var id = await PlanAsync(p, 180m, 9, "Nachzahlung", account: account, contract: contract);
        await p.DoneAsync(p.Delete($"/api/contracts/{contract}"));
        await app.Db.ExecAsync("delete from accounts where user_id = $1 and id = $2", None, p.Id, account);
        var payment = (await ViewAsync(p, id)).Payment;
        Assert.Equal((null, null, "Nachzahlung"), (payment.ContractId, payment.AccountId, payment.Name));
    }

    [Fact]
    public async Task Nothing_of_another_persons_planned_payment_can_be_read_changed_or_named()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var annas = await anna.AccountAsync();
        var bens = await ben.AccountAsync();
        var id = await PlanAsync(anna, 64.90m, 3, account: annas);
        var own = await PlanAsync(ben, 5m, 3);
        var annasBooking = await anna.BookingAsync(annas, In(0), -5m, "Fahrrad Beispiel");
        var bensBooking = await ben.BookingAsync(bens, In(0), -64.90m, "Fahrrad Beispiel");
        var annasContract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Strom Beispiel", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = In(5) }))).GetProperty("id").GetGuid();
        var annasCategory = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items")[0].GetProperty("id").GetGuid();

        static void NotFound<T>(Result<T> r) => Assert.Equal(404, r.Error?.Status);
        NotFound(await RunAsync<ReadPlannedPayment, ById, PlannedPageView>(ben, new(id)));
        NotFound(await RunAsync<UpdatePlannedPayment, Finance.Planned.PlannedUpdate, None>(ben, new(id, "expense", "x", 1m, Day: Today)));
        NotFound(await RunAsync<DropPlannedPayment, PlannedState, None>(ben, new(id, true)));
        NotFound(await RunAsync<AnswerPlannedPayment, PlannedAnswer, None>(ben, new(id, bensBooking, true)));
        NotFound(await RunAsync<AnswerPlannedPayment, PlannedAnswer, None>(ben, new(own, annasBooking, true)));
        NotFound(await RunAsync<UnlinkPlannedPayment, ById, None>(ben, new(id)));
        NotFound(await RunAsync<DeletePlannedPayment, ById, None>(ben, new(id)));
        foreach (var (account, category, contract) in new (Guid?, Guid?, Guid?)[] { (annas, null, null), (null, annasCategory, null), (null, null, annasContract) })
        {
            NotFound(await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(ben, new("expense", "x", 1m, Day: Today, AccountId: account, CategoryId: category, ContractId: contract)));
            NotFound(await RunAsync<UpdatePlannedPayment, Finance.Planned.PlannedUpdate, None>(ben, new(own, "expense", "x", 1m, Day: Today, AccountId: account, CategoryId: category, ContractId: contract)));
        }
        Assert.Equal([own], (await RunAsync<ReadPlannedPayments, PlannedQuery, PlannedList>(ben, new())).Value.Items.Select(i => i.Id));
        Assert.Equal([own], (await AheadAsync(ben)).Select(r => r.RefId));
        Assert.Equal(("open", 64.90m), await One(id));

        async Task<(string, decimal)> One(Guid x) => (await app.Db.QueryAsync("select state, amount from planned_payments where id = $1", r => (r.GetString(0), r.GetDecimal(1)), None, x))[0];
    }

    [Fact]
    public async Task A_guest_of_a_shared_account_sees_no_planned_payment_of_it()
    {
        FinanceApp.SkipIfMissing();
        var (owner, guest) = (await PersonAsync(), await PersonAsync());
        var account = await owner.AccountAsync();
        await app.ShareAsync(owner, account, guest, "editor");
        var id = await PlanAsync(owner, 64.90m, 3, account: account);
        Assert.Empty(await AheadAsync(guest));
        Assert.Empty((await RunAsync<ReadPlannedPayments, PlannedQuery, PlannedList>(guest, new())).Value.Items);
        Assert.Equal(404, (await RunAsync<ReadPlannedPayment, ById, PlannedPageView>(guest, new(id))).Error?.Status);
        var made = await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(guest, new("expense", "x", 1m, Day: Today, AccountId: account));
        Assert.Equal(404, made.Error?.Status);
    }
}
