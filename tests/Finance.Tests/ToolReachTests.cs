using System.Reflection;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Shares;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>AI-3: the owner's AI switch counts for the owner's data in a shared account. A call that does not come from the browser gets none of it when the owner has the switch off; a page is never refused.</summary>
public class ToolReachTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input, Via via) where TService : Service<TIn, TOut>
    {
        await using var scopeOfRequest = app.Services.CreateAsyncScope();
        var sp = scopeOfRequest.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        var caller = read.Caller! with { Via = via };
        if (via == Via.Token)
        {
            // a write checks inside its transaction that the token still holds: a real row of a person who can sign in
            var token = Guid.NewGuid();
            await app.Db.ExecAsync("update users set totp_confirmed = true where id = $1", None, p.Id);
            await app.Db.ExecAsync("insert into access_tokens (id, user_id, name, hash, created_at, expires_at) values ($1, $2, 'test', $3, now(), now() + interval '30 days')", None, token, p.Id, token.ToString("N"));
            caller = caller with { SessionId = token };
        }
        scope.UseCaller(caller);
        return await scope.Run(app.Services.GetRequiredService<TService>(), input, None);
    }

    private Task SwitchAsync(Person p, string word) =>
        app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.tools', to_jsonb($2::text)) on conflict (user_id, key) do update set value = excluded.value", None, p.Id, word);

    [Fact]
    public async Task A_tool_call_of_a_guest_gets_nothing_of_an_owner_whose_ai_switch_is_off_and_a_page_still_does()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben) = (w.Owner, w.Editor);
        await SwitchAsync(anna, "off");
        await SwitchAsync(ben, "on");
        var note = await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, w.Booking);

        // a tool call: the same answer as an id that does not exist
        var read = await RunAsync<Finance.Services.ReadBooking, Finance.Services.ById, Finance.Services.BookingView>(ben, new(w.Booking), Via.Token);
        var absent = await RunAsync<Finance.Services.ReadBooking, Finance.Services.ById, Finance.Services.BookingView>(ben, new(Guid.NewGuid()), Via.Token);
        Assert.False(read.Ok);
        Assert.Equal(absent.Error!.Code, read.Error!.Code);
        Assert.Equal(absent.Error.Kind, read.Error.Kind);
        var list = await RunAsync<Finance.Services.ReadBookings, Finance.Bookings.BookingsQuery, Finance.Bookings.BookingsView>(ben, new(AccountId: w.Shared), Via.Token);
        Assert.False(list.Ok);
        Assert.Equal(ErrorKind.NotFound, list.Error!.Kind);
        var accounts = await RunAsync<Finance.Services.ReadAccounts, Finance.Accounts.AccountsQuery, Finance.Accounts.AccountsView>(ben, new(), Via.Hub);
        Assert.True(accounts.Ok);
        Assert.Empty(accounts.Value.Shared);
        var budgets = await RunAsync<Finance.Services.ReadBudgets, Finance.Services.BudgetsQuery, Finance.Budgets.BudgetsView>(ben, new(), Via.Token);
        Assert.Empty(budgets.Value.Shared);
        var contracts = await RunAsync<Finance.Services.ReadContracts, Finance.Services.ContractsQuery, Finance.Contracts.ContractsView>(ben, new(), Via.Token);
        Assert.Empty(contracts.Value.Shared);
        var written = await RunAsync<Finance.Services.SetBookingNote, Finance.Services.NoteChange, Finance.Bookings.BookingDto>(ben, new(w.Booking, "changed by a tool", null), Via.Token);
        Assert.Equal(ErrorKind.NotFound, written.Error!.Kind);
        Assert.Equal(note, await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, w.Booking));

        // the same calls from the browser still work
        Assert.True((await RunAsync<Finance.Services.ReadBooking, Finance.Services.ById, Finance.Services.BookingView>(ben, new(w.Booking), Via.Browser)).Ok);
        Assert.True((await RunAsync<Finance.Services.ReadBookings, Finance.Bookings.BookingsQuery, Finance.Bookings.BookingsView>(ben, new(AccountId: w.Shared), Via.Browser)).Ok);
        Assert.NotEmpty((await RunAsync<Finance.Services.ReadAccounts, Finance.Accounts.AccountsQuery, Finance.Accounts.AccountsView>(ben, new(), Via.Browser)).Value.Shared);

        // the owner turns it on: the guest's tool sees the account again, and may note
        await SwitchAsync(anna, "on");
        Assert.True((await RunAsync<Finance.Services.ReadBooking, Finance.Services.ById, Finance.Services.BookingView>(ben, new(w.Booking), Via.Token)).Ok);
        Assert.True((await RunAsync<Finance.Services.ReadBookings, Finance.Bookings.BookingsQuery, Finance.Bookings.BookingsView>(ben, new(AccountId: w.Shared), Via.Token)).Ok);
        Assert.NotEmpty((await RunAsync<Finance.Services.ReadAccounts, Finance.Accounts.AccountsQuery, Finance.Accounts.AccountsView>(ben, new(), Via.Token)).Value.Shared);
    }

    [Fact]
    public async Task A_guest_with_read_rights_is_refused_by_the_new_write_tools_and_the_shared_account_stays_as_it_was()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var viewer = w.Viewer;
        await SwitchAsync(w.Owner, "on");
        await SwitchAsync(viewer, "on");
        var count = await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, w.Shared);

        var created = await RunAsync<Finance.Services.CreateBooking, Finance.Bookings.BookingRequest, Finance.Bookings.BookingDto>(viewer, new(w.Shared, new DateOnly(2026, 11, 3), -1m, "EUR", "Tool", "x", null), Via.Token);
        Assert.False(created.Ok);
        var deleted = await RunAsync<Finance.Services.DeleteBooking, Finance.Services.ById, Base.Service.None>(viewer, new(w.Booking), Via.Token);
        Assert.False(deleted.Ok);

        Assert.Equal(count, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, w.Shared));
        Assert.True(await app.Db.ScalarAsync<bool>("select exists (select 1 from bookings where id = $1)", None, w.Booking));
    }

    [Fact]
    public async Task A_guest_with_read_rights_is_refused_by_the_write_tools_of_contracts_and_loses_nothing_of_the_owner()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        await SwitchAsync(w.Owner, "on");
        await SwitchAsync(w.Viewer, "on");
        var link = await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, w.Contracted);
        var gone = await RunAsync<Finance.Services.DeleteContract, Finance.Services.ById, Base.Service.None>(w.Viewer, new(w.Contract), Via.Token);
        Assert.False(gone.Ok);
        Assert.Equal(ErrorKind.NotFound, gone.Error!.Kind);
        var unlinked = await RunAsync<Finance.Services.SetBookingContract, Finance.Services.BookingContractChange, Base.Service.None>(w.Viewer, new(w.Contracted, new(null, true)), Via.Token);
        Assert.False(unlinked.Ok);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from contracts where id = $1", None, w.Contract));
        Assert.Equal(link, await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, w.Contracted));
    }

    [Fact]
    public async Task A_guests_tool_gets_no_name_of_an_owner_whose_ai_switch_is_off_from_the_shares_and_the_invitations()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        await SwitchAsync(w.Owner, "off");
        await SwitchAsync(w.Editor, "on");
        await SwitchAsync(w.Invited, "on");

        async Task<(int Received, int Incoming, int Alone)> CountAsync(Person p, Via via)
        {
            var shares = await RunAsync<Finance.Services.ReadShares, Base.Service.None, Finance.Services.SharesView>(p, new(), via);
            var alone = await RunAsync<Finance.Services.ReadInvitations, Base.Service.None, IReadOnlyList<Finance.Shares.InvitationDto>>(p, new(), via);
            return (shares.Value.Received.Count, shares.Value.Incoming.Count, alone.Value.Count);
        }

        Assert.Equal((0, 0, 0), await CountAsync(w.Editor, Via.Token));
        Assert.Equal((0, 0, 0), await CountAsync(w.Invited, Via.Token));
        Assert.Equal((1, 0, 0), await CountAsync(w.Editor, Via.Browser));
        Assert.Equal((0, 1, 1), await CountAsync(w.Invited, Via.Browser));
        await SwitchAsync(w.Owner, "on");
        Assert.Equal((0, 1, 1), await CountAsync(w.Invited, Via.Token));
    }

    [Fact]
    public void A_tool_named_read_is_a_read_for_the_door_and_so_never_waits_for_an_approval()
    {
        FinanceApp.SkipIfMissing();
        var tools = typeof(Finance.Services.ReadBookings).Assembly.GetTypes().Where(t => t.GetCustomAttribute<ToolAttribute>() is not null && t.Name.StartsWith("Read", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(tools);
        Assert.Empty(tools.Where(t => ((ServiceInfo)t.GetProperty("Info")!.GetValue(app.Services.GetRequiredService(t))!).Op != Op.Read).Select(t => t.Name));
    }
}
