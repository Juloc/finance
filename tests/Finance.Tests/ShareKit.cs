using System.Net;
using System.Text.Json;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>What the sharing tests share: the step-up the base asks for before a person gives access, and a share made in both steps. The cast: Anna owns, Ben may change, Carla may read, Dan is nobody's guest.</summary>
internal static class ShareKit
{
    /// <summary>The proof of the last minutes the base asks for (AUTH-15): the session of the person counts as confirmed now.</summary>
    public static Task ConfirmAsync(this FinanceApp app, Person person) =>
        app.Db.ExecAsync("update sessions set confirmed_at = now() where user_id = $1", CancellationToken.None, person.Id);

    public static async Task<string> NameOfAsync(this FinanceApp app, Person person) =>
        (await app.Db.ScalarAsync<string?>("select name from users where id = $1", CancellationToken.None, person.Id))!;

    /// <summary>The owner invites the guest, the guest accepts: an active share.</summary>
    public static async Task ShareAsync(this FinanceApp app, Person owner, Guid account, Person guest, string mode)
    {
        await app.ConfirmAsync(owner);
        await owner.OkAsync(owner.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(guest), mode }));
        await guest.DoneAsync(guest.Post($"/api/shares/{account}/accept", new { mode }));
    }

    public static async Task<(HttpStatusCode Status, string Code)> CodeAsync(this Task<(HttpStatusCode Status, JsonElement Body)> call)
    {
        var (status, body) = await call;
        return (status, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) ? e.GetString()! : "");
    }
}

/// <summary>
/// The cast and the data of the sharing tests: an owner with a shared manual account (a booking with a category, a merchant with a picture, a split, a note, one that pays a contract) and a private one,
/// an editor and a viewer of the shared account, a stranger, and a person who is only invited. Every name is made apart, so the tests of one class do not meet.
/// </summary>
internal sealed class ShareWorld
{
    public required Person Owner, Editor, Viewer, Invited, Stranger;
    public required Guid Shared, Private, Booking, Split, Contracted, PrivateBooking, Merchant, Contract, Food, Leisure, Housing, MerchantFood;
    public required string CanaryAccount, CanaryPrivate;

    public IEnumerable<Person> Guests => [Editor, Viewer];

    public static async Task<ShareWorld> MakeAsync(FinanceApp app)
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var owner = await app.NewPersonAsync("owner-" + tag);
        var (editor, viewer, invited, stranger) = (await app.NewPersonAsync("editor-" + tag), await app.NewPersonAsync("viewer-" + tag), await app.NewPersonAsync("invited-" + tag), await app.NewPersonAsync("stranger-" + tag));
        var canary = "KANARIE" + tag;
        var shared = await owner.AccountAsync("Gemeinsam " + canary);
        var priv = await owner.AccountAsync("Privat " + canary);
        var tree = (await owner.OkAsync(owner.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var merchant = (await owner.OkAsync(owner.Post("/api/merchants", new { name = "Kiosk " + canary }))).GetProperty("merchant").GetProperty("id").GetGuid();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await owner.PutBytesAsync($"/api/merchants/{merchant}/picture", Images.RealPng(64))).StatusCode);
        var booking = await owner.BookingAsync(shared, "2026-11-01", -12.34m, "Kiosk " + canary);
        await owner.OkAsync(owner.Put($"/api/bookings/{booking}", new { note = "Notiz " + canary, isIgnored = false }));
        await owner.OkAsync(owner.Put($"/api/bookings/{booking}/category", new { categoryId = tree["food"] }));
        var split = await owner.BookingAsync(shared, "2026-10-05", -10m, "Einkauf");
        await owner.DoneAsync(owner.Put($"/api/bookings/{split}/lines", new { lines = new object[] { new { amount = -4m, categoryId = tree["leisure"], note = "Spiel" }, new { amount = -6m, note = "" } } }));
        var contracted = await owner.BookingAsync(shared, "2026-09-09", -9.99m, "Streaming " + canary);
        var contract = (await owner.OkAsync(owner.Post("/api/contracts", new { name = "Streaming " + canary, amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = "2026-09-09" }))).GetProperty("id").GetGuid();
        await owner.DoneAsync(owner.Put($"/api/bookings/{contracted}/contract", new { contractId = contract }));
        var privateBooking = await owner.BookingAsync(priv, "2026-11-02", -5m, "Geheim " + canary);
        await owner.OkAsync(owner.Post($"/api/accounts/{shared}/balances", new { amount = 500m, currency = "EUR", asOf = "2026-11-01" }));
        var world = new ShareWorld
        {
            Owner = owner, Editor = editor, Viewer = viewer, Invited = invited, Stranger = stranger, Shared = shared, Private = priv, Booking = booking, Split = split, Contracted = contracted, PrivateBooking = privateBooking,
            Merchant = merchant, Contract = contract, Food = tree["food"], Leisure = tree["leisure"], Housing = tree["housing"], MerchantFood = tree["food"], CanaryAccount = canary, CanaryPrivate = "Geheim " + canary,
        };
        await app.ShareAsync(owner, shared, editor, "editor");
        await app.ShareAsync(owner, shared, viewer, "viewer");
        await app.ConfirmAsync(owner);
        await owner.OkAsync(owner.Post($"/api/accounts/{shared}/shares", new { person = await app.NameOfAsync(invited), mode = "editor" }));        // invited, never accepted
        return world;
    }
}
