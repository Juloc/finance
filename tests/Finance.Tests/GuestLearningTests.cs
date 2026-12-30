using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>What a person with a write share sets teaches nothing: the owner's automatic categories come from what the owner and their files set (ARCHITECTURE 13.2, 17.2). Invented data only.</summary>
public class GuestLearningTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private Task<Guid?> CategoryOfAsync(Guid booking) => app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, booking);

    private static async Task CategoriseAsync(Person by, Guid booking, Guid category)
    {
        var seen = await by.OkAsync(by.Get($"/api/bookings/{booking}"));
        await by.OkAsync(by.Put($"/api/bookings/{booking}/category", new { categoryId = category, updatedAt = seen.GetProperty("booking").GetProperty("updatedAt").GetDateTimeOffset() }));
    }

    [Fact]
    public async Task A_category_a_guest_sets_stands_but_teaches_the_owner_nothing()
    {
        FinanceApp.SkipIfMissing();
        var world = await ShareWorld.MakeAsync(app);
        var (owner, guest) = (world.Owner, world.Editor);
        var shared = new List<Guid>();
        for (var i = 1; i <= 3; i++) shared.Add(await owner.BookingAsync(world.Shared, $"2026-10-0{i}", -5m, "Laden Gastwort"));
        foreach (var id in shared) await CategoriseAsync(guest, id, world.Leisure);
        // bookings the guest made are no evidence either, whoever categorised them
        for (var i = 1; i <= 3; i++)
        {
            var made = (await guest.OkAsync(guest.Post("/api/bookings", new { accountId = world.Shared, day = $"2026-10-1{i}", amount = -5m, currency = "EUR", counterparty = "Laden Gastbuchung" }))).GetProperty("id").GetGuid();
            await CategoriseAsync(owner, made, world.Leisure);
        }
        Assert.Equal(world.Leisure, await CategoryOfAsync(shared[0]));

        var fromGuests = await owner.BookingAsync(world.Private, "2026-11-20", -5m, "Laden Gastwort");
        var fromGuestBookings = await owner.BookingAsync(world.Private, "2026-11-21", -5m, "Laden Gastbuchung");
        Assert.Null(await CategoryOfAsync(fromGuests));
        Assert.Null(await CategoryOfAsync(fromGuestBookings));
    }

    [Fact]
    public async Task The_owners_own_three_still_teach_also_after_a_guest_had_set_them()
    {
        FinanceApp.SkipIfMissing();
        var world = await ShareWorld.MakeAsync(app);
        var owner = world.Owner;
        var three = new List<Guid>();
        for (var i = 1; i <= 3; i++) three.Add(await owner.BookingAsync(world.Shared, $"2026-10-0{i}", -5m, "Laden Eigenwort"));
        foreach (var id in three) await CategoriseAsync(world.Editor, id, world.Food);
        foreach (var id in three) await CategoriseAsync(owner, id, world.Leisure);
        var next = await owner.BookingAsync(world.Private, "2026-11-20", -5m, "Laden Eigenwort");
        Assert.Equal(world.Leisure, await CategoryOfAsync(next));
    }
}
