using Base.Data;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The hard cases that need the database: an ignored booking is left alone, one deleted and entered again is linked again. Invented data only (SEC-06).</summary>
public class TransferHardDbTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task An_ignored_booking_is_left_alone_and_one_entered_again_is_linked_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("hard");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        Task<bool> LinkedAsync(Guid id) => app.Db.ScalarAsync<bool>("select transfer_id is not null from bookings where id = $1", None, id);

        var ignored = await p.BookingAsync(giro, "2026-11-02", -70m, "Beispiel");
        await app.Db.ExecAsync("update bookings set is_ignored = true where id = $1", None, ignored);
        await p.BookingAsync(save, "2026-11-02", 70m, "");
        Assert.False(await LinkedAsync(ignored));

        var leaves = await p.BookingAsync(giro, "2026-11-09", -90m, "Urlaub");
        var arrives = await p.BookingAsync(save, "2026-11-09", 90m, "");
        Assert.True(await LinkedAsync(leaves));
        await p.DoneAsync(p.Delete($"/api/bookings/{arrives}"));
        Assert.False(await LinkedAsync(leaves));
        await p.BookingAsync(save, "2026-11-09", 90m, "");
        Assert.True(await LinkedAsync(leaves));
    }

    private Task<string> StateAsync(Guid id) => app.Db.ScalarAsync<string>("select is_transfer || ' ' || coalesce(transfer_source, '-') || ' ' || (transfer_id is not null) from bookings where id = $1", None, id)!;

    [Fact]
    public async Task Taking_a_link_apart_puts_back_what_the_person_had_marked()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("marked");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var leaves = await p.BookingAsync(giro, "2026-11-02", -70m, "Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{leaves}/transfer", new { mark = true }));
        var arrives = await p.BookingAsync(save, "2026-11-02", 70m, "Beispiel Zwei");
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = leaves, secondId = arrives }));
        await p.DoneAsync(p.Post("/api/transfers/unlink", new { id = arrives }));
        Assert.Equal(("true manual false", "false - false"), (await StateAsync(leaves), await StateAsync(arrives)));
    }

    [Fact]
    public async Task A_run_that_stops_halfway_loses_no_line_and_take_all_back_leaves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("halt");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        for (var i = 1; i <= 5; i++)
        {
            await p.BookingAsync(giro, $"2026-0{i}-02", -50m, "Urlaub");
            await p.BookingAsync(save, $"2026-0{i}-02", 50m, "");
        }
        // one pair stays as a bank's sync would have linked it before the run; the others are as before the update
        await app.Db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null where user_id = $1 and day > date '2026-01-31'", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        await app.Db.ExecAsync($"create function stop_run() returns trigger language plpgsql as $f$ begin if (select count(*) from transfer_run_pairs where user_id = new.user_id) >= 3 then raise exception 'stopped'; end if; return new; end $f$", None);
        await app.Db.ExecAsync("create trigger stop_run before insert on transfer_run_pairs for each row execute function stop_run()", None);
        var transfers = app.Services.GetRequiredService<TransferService>();
        await Assert.ThrowsAnyAsync<Exception>(() => transfers.HistoryAsync(p.Id));
        await app.Db.ExecAsync("drop trigger stop_run on transfer_run_pairs", None);
        // the pair that could not be listed is not linked either
        Assert.Equal(3L * 2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and transfer_id is not null", None, p.Id));
        await transfers.HistoryAsync(p.Id);

        var request = Person.Request(HttpMethod.Post, "/bookings/transfers/apart", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["n"] = "5", ["_"] = "1" });
        await p.SendRawAsync(request);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id));
        await transfers.DetectAsync(p.Id, null, true, None);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id));
    }

    [Fact]
    public async Task A_deleted_leg_lets_the_other_one_count_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("gone");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var leaves = await p.BookingAsync(giro, "2026-11-09", -90m, "Urlaub");
        var arrives = await p.BookingAsync(save, "2026-11-09", 90m, "");
        await p.DoneAsync(p.Delete($"/api/bookings/{arrives}"));
        Assert.Equal("false - false", await StateAsync(leaves));
    }
}
