using System.Text.Json.Nodes;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The ways a pending row used to stay for good although its payment was booked or gone (ARCHITECTURE 6.6). Invented rows only.</summary>
public class PendingStaysTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private Task<List<string>> StatesAsync(Guid accountId) =>
        app.Db.QueryAsync("select key || ' ' || status || case when ended_at is null then '' else ' ended' end from bookings where account_id = $1 order by key", r => r.GetString(0), None, accountId);

    private static string Day(int ago) => DateOnly.FromDateTime(DateTime.Now).AddDays(-ago).ToString("yyyy-MM-dd");

    private string LastWindow() => app.Bank.Calls.Where(IsTransactions).Last().Path;

    [Fact]
    public async Task A_pending_row_older_than_the_overlap_is_asked_about_again_and_goes_when_the_bank_has_booked_it_under_another_name()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", Day(41), -12.5m), Tx("ER-P", Day(40), -45.10m, "Tankstelle Muster", "PDNG"));
        await SyncAsync(app, link);
        // the hold stays while the account moves on: the newest booking is weeks after it
        Rows(app, Tx("ER-1", Day(41), -12.5m), Tx("ER-P", Day(40), -45.10m, "Tankstelle Muster", "PDNG"), Tx("ER-2", Day(10), -4m));
        await SyncAsync(app, link);

        Rows(app, Tx("ER-1", Day(41), -12.5m), Tx("ER-B", Day(38), -45.10m, "MUSTER OIL GMBH"), Tx("ER-2", Day(10), -4m));
        var summary = await SyncAsync(app, link);

        Assert.Contains("date_from=" + Day(40), LastWindow());
        Assert.Equal(1, Count(summary, "resolved"));
        Assert.Equal(["er:ER-1 booked", "er:ER-2 booked", "er:ER-B booked"], await StatesAsync(link.AccountId));

        // nothing is open any more: the next read asks for the usual window
        await SyncAsync(app, link);
        Assert.Contains("date_from=" + Day(17), LastWindow());
    }

    [Fact]
    public async Task A_pending_row_the_bank_still_reports_stays_however_old_it_is()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", Day(40), -45.10m, "Hotel Beispiel", "PDNG"), Tx("ER-2", Day(10), -4m));
        await SyncAsync(app, link);
        var summary = await SyncAsync(app, link);

        Assert.Equal(0, Count(summary, "resolved"));
        Assert.Contains("er:ER-P pending", await StatesAsync(link.AccountId));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task The_same_reference_pending_and_booked_in_one_read_is_booked_and_the_read_is_complete(bool bookedFirst, int pageSize)
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        app.Bank.PageSize = pageSize == 0 ? 100 : pageSize;
        Rows(app, Tx("ER-O", Day(6), -9m, "Kino Beispiel", "PDNG"), Tx("ER-X", Day(5), -20m, "Kiosk Beispiel", "PDNG"));
        await SyncAsync(app, link);

        JsonObject[] both = [Tx("ER-X", Day(5), -20m, "Kiosk Beispiel", "PDNG"), Tx("ER-X", Day(4), -20m, "Kiosk Beispiel")];
        Rows(app, bookedFirst ? [both[1], both[0]] : both);
        var summary = await SyncAsync(app, link);

        Assert.Equal("success", summary.Result);
        Assert.Equal(["er:ER-X booked"], await StatesAsync(link.AccountId));                 // the other pending row is gone too: the read was complete
        Assert.Equal(["er:ER-X booked"], await AgainAsync(link));
        app.Bank.PageSize = 100;
    }

    private async Task<List<string>> AgainAsync(Linked link)
    {
        await SyncAsync(app, link);
        return await StatesAsync(link.AccountId);
    }

    [Fact]
    public async Task A_pending_row_without_a_day_goes_when_the_bank_no_longer_reports_it()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var open = Tx("ER-P", Day(1), -9m, "Kino Beispiel", "PDNG");
        open.Remove("value_date");
        open.Remove("transaction_date");
        Rows(app, Tx("ER-1", Day(3), -12.5m), open);
        await SyncAsync(app, link);
        Assert.Contains("er:ER-P pending", await StatesAsync(link.AccountId));

        Rows(app, Tx("ER-1", Day(3), -12.5m));
        await SyncAsync(app, link);

        Assert.Equal(["er:ER-1 booked"], await StatesAsync(link.AccountId));
    }

    [Fact]
    public async Task A_pending_row_older_than_any_bank_answers_for_goes_and_one_a_person_worked_on_is_only_marked()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", Day(5), -9m, "Kino Beispiel", "PDNG"), Tx("ER-Q", Day(5), -8m, "Imbiss Beispiel", "PDNG"), Tx("ER-2", Day(4), -4m));
        await SyncAsync(app, link);
        await app.Db.ExecAsync("update bookings set booking_day = current_date - 200, value_day = null, note = case when key = 'er:ER-Q' then 'meins' else '' end where account_id = $1 and status = 'pending'", None, link.AccountId);

        Rows(app, Tx("ER-2", Day(4), -4m));
        await SyncAsync(app, link);

        Assert.DoesNotContain("date_from=" + Day(200), LastWindow());
        Assert.Equal(["er:ER-2 booked", "er:ER-Q pending ended"], await StatesAsync(link.AccountId));
    }

    [Fact]
    public async Task A_read_with_a_row_that_cannot_be_read_still_lets_go_of_what_is_long_gone_but_of_nothing_recent()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-OLD", Day(30), -9m, "Kino Beispiel", "PDNG"), Tx("ER-NEW", Day(3), -8m, "Imbiss Beispiel", "PDNG"), Tx("ER-2", Day(4), -4m));
        await SyncAsync(app, link);

        var broken = Tx("ER-3", Day(4), -1m);
        broken["status"] = "????";
        Rows(app, Tx("ER-2", Day(4), -4m), broken);
        var summary = await SyncAsync(app, link);

        Assert.Equal("partial", summary.Result);
        Assert.Equal(["er:ER-2 booked", "er:ER-NEW pending"], await StatesAsync(link.AccountId));
    }

    [Fact]
    public async Task Reading_kept_answers_again_brings_no_old_pending_row_back_and_unbooks_nothing()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", Day(6), -9m, "Kino Beispiel", "PDNG"), Tx("ER-X", Day(6), -20m, "Kiosk Beispiel", "PDNG"));
        await SyncAsync(app, link);
        Rows(app, Tx("ER-B", Day(5), -9m, "LICHTSPIEL GMBH"), Tx("ER-X", Day(5), -20m, "Kiosk Beispiel"));
        await SyncAsync(app, link);
        await app.Db.ExecAsync("update booking_successors set at = at - interval '120 days' where account_id = $1", None, link.AccountId);
        var before = await StatesAsync(link.AccountId);

        await app.Services.GetRequiredService<BankReplayService>().ReplayAsync(link.Person.Id, link.BankAccountId, None);

        Assert.Equal(["er:ER-B booked", "er:ER-X booked"], before);
        Assert.Equal(before, await StatesAsync(link.AccountId));
    }
}
