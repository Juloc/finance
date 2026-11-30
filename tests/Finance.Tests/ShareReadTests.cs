using System.Net;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 17.1, 17.2, 17.8: what a guest reads of a shared account, and nothing else: the columns, the 404 for what is not shared, the sums that never mix.</summary>
public class ShareReadTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private ShareWorld? _w;
    private async Task<ShareWorld> WorldAsync() => _w ??= await ShareWorld.MakeAsync(app);

    [Fact]
    public async Task A_guest_sees_the_shared_account_beside_his_own_and_only_with_the_columns_the_view_carries()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        foreach (var guest in w.Guests)
        {
            var own = await guest.AccountAsync("Eigenes " + guest.Id.ToString("N")[..4]);
            var list = await guest.OkAsync(guest.Get("/api/accounts"));
            Assert.Equal([own], list.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));                   // his own list is his own
            var shared = list.GetProperty("shared").EnumerateArray().Single();
            Assert.Equal(w.Shared, shared.GetProperty("id").GetGuid());
            Assert.Empty(shared.EnumerateObject().Select(p => p.Name).Except(["balance", "balances", "currency", "ibanLast4", "id", "institution", "isActive", "kind", "mode", "name", "owner", "source"]));   // nothing else, and a null is left out
            Assert.Equal("500", shared.GetProperty("balance").GetProperty("amount").GetString());
            Assert.Equal(guest == w.Editor ? "editor" : "viewer", shared.GetProperty("mode").GetString());
            Assert.DoesNotContain(w.Private.ToString(), list.GetRawText());                                                                   // the owner's other account is not there
        }
        // the owner's list says nothing of the guests, the invited one sees nothing yet, the stranger sees nothing
        Assert.Empty((await w.Owner.OkAsync(w.Owner.Get("/api/accounts"))).GetProperty("shared").EnumerateArray());
        foreach (var nobody in new[] { w.Invited, w.Stranger }) Assert.Empty((await nobody.OkAsync(nobody.Get("/api/accounts"))).GetProperty("shared").EnumerateArray());
    }

    [Fact]
    public async Task The_bookings_of_a_shared_account_come_through_the_view_in_pages_and_the_other_account_is_not_found()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        foreach (var guest in w.Guests)
        {
            var first = await guest.OkAsync(guest.Get($"/api/bookings?accountId={w.Shared}&limit=2"));
            Assert.Equal([w.Booking, w.Split], first.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()));    // newest day first
            var next = first.GetProperty("next").GetString()!;
            var second = await guest.OkAsync(guest.Get($"/api/bookings?accountId={w.Shared}&limit=2&cursor=" + Uri.EscapeDataString(next)));
            Assert.Equal([w.Contracted], second.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()));
            var one = first.GetProperty("items")[0];
            Assert.Equal("Notiz " + w.CanaryAccount, one.GetProperty("note").GetString());                                                    // what the owner wrote is part of the booking
            Assert.Equal(w.Food, one.GetProperty("categoryId").GetGuid());
            Assert.Equal(w.Merchant, one.GetProperty("merchantId").GetGuid());
            Assert.True(one.GetProperty("updatedAt").ValueKind == JsonValueKind.String);
            Assert.True(first.GetProperty("items")[1].GetProperty("hasLines").GetBoolean());
            // filters: words and direction work on the shared rows; the ones that name the owner's own rows are refused
            Assert.Single((await guest.OkAsync(guest.Get($"/api/bookings?accountId={w.Shared}&q=Einkauf"))).GetProperty("items").EnumerateArray());
            Assert.Empty((await guest.OkAsync(guest.Get($"/api/bookings?accountId={w.Shared}&direction=in"))).GetProperty("items").EnumerateArray());
            foreach (var filter in new[] { $"categoryIds={w.Food}", $"merchantId={w.Merchant}", $"contractId={w.Contract}", $"collectionId={Guid.NewGuid()}", $"accountIds={w.Shared}", "counted=1", "transfers=true" })
                Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/api/bookings?accountId={w.Shared}&{filter}")).Status);
            // the unfiltered timeline is his own: nothing of the shared account is in it
            Assert.DoesNotContain(w.Booking.ToString(), (await guest.OkAsync(guest.Get("/api/bookings"))).GetRawText());
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/api/bookings?accountId={w.Private}")).Status);
        }
        foreach (var nobody in new[] { w.Invited, w.Stranger }) Assert.Equal(HttpStatusCode.NotFound, (await nobody.Get($"/api/bookings?accountId={w.Shared}")).Status);
    }

    [Fact]
    public async Task One_shared_booking_with_its_lines_and_nothing_that_points_into_the_owners_other_rows()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        foreach (var guest in w.Guests)
        {
            var detail = await guest.OkAsync(guest.Get($"/api/bookings/{w.Split}"));
            Assert.Equal(2, detail.GetProperty("lines").GetArrayLength());
            Assert.Equal(w.Leisure, detail.GetProperty("lines")[0].GetProperty("categoryId").GetGuid());
            Assert.False(detail.TryGetProperty("contract", out var link) && link.ValueKind != JsonValueKind.Null);
            Assert.Empty(detail.GetProperty("budgets").EnumerateArray());
            var paid = await guest.OkAsync(guest.Get($"/api/bookings/{w.Contracted}"));
            Assert.False(paid.GetProperty("booking").TryGetProperty("contractId", out _));                                // the link is the owner's
            Assert.DoesNotContain(w.Contract.ToString(), paid.GetRawText());
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/api/bookings/{w.PrivateBooking}")).Status);
        }
        foreach (var nobody in new[] { w.Invited, w.Stranger }) Assert.Equal(HttpStatusCode.NotFound, (await nobody.Get($"/api/bookings/{w.Booking}")).Status);
    }

    [Fact]
    public async Task The_canary_no_answer_to_a_guest_holds_a_column_that_is_not_shared()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var raw = new[] { "\"raw\"", "manual:", "counterIban", "ibanToken", "firstSeenAt", "countsAsId", "inNetWorth", "groupId", "connection", w.Contract.ToString(), w.Private.ToString(), w.CanaryPrivate };
        foreach (var guest in w.Guests)
        {
            foreach (var url in new[] { "/api/accounts", $"/api/bookings?accountId={w.Shared}", $"/api/bookings/{w.Booking}", $"/api/bookings/{w.Split}", $"/api/bookings/{w.Contracted}", "/api/shares", $"/api/shares/categories?accountId={w.Shared}", $"/api/shares/merchants?accountId={w.Shared}" })
            {
                var text = (await guest.OkAsync(guest.Get(url))).GetRawText();
                foreach (var forbidden in raw) Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task The_columns_of_the_shared_views_are_golden_a_new_column_of_the_tables_does_not_reach_a_guest_until_the_view_says_so()
    {
        FinanceApp.SkipIfMissing();
        async Task<string> Columns(string view) => string.Join(",", await app.Db.QueryAsync("select column_name from information_schema.columns where table_schema = current_schema() and table_name = $1 order by ordinal_position", r => r.GetString(0), None, view));
        Assert.Equal("person_id,owner_id,access,id,kind,name,institution,currency,iban_last4,source,is_active", await Columns("shared_accounts"));
        Assert.Equal("person_id,id,account_id,amount,currency,type,source,as_of,captured_at", await Columns("shared_balances"));
        Assert.Equal("person_id,owner_id,access,id,account_id,status,day,booking_day,value_day,amount,currency,counterparty,purpose,mcc,note,is_ignored,is_transfer,category_id,category_source,merchant_id,updated_at,ended_at,is_manual,made_by_me,refund_of_id,has_lines", await Columns("shared_bookings"));
        Assert.Equal("person_id,id,booking_id,amount,note,sort,category_id", await Columns("shared_booking_lines"));
        Assert.Equal("person_id,id,name,color,icon,picture_version", await Columns("shared_merchants"));
        Assert.Equal("person_id,owner_id,id,key,parent_id,name,color,icon,sort,archived", await Columns("shared_categories"));
        Assert.Equal("person_id,owner_id,id,visibility", await Columns("shared_budgets"));
        Assert.Equal("person_id,owner_id,id,visibility", await Columns("shared_contracts"));
        Assert.Equal("account_id,owner_id,person_id,access", await Columns("account_access"));
    }

    [Fact]
    public async Task The_merchant_picture_goes_to_a_guest_through_a_booking_that_names_it_and_to_nobody_else()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var other = (await w.Owner.OkAsync(w.Owner.Post("/api/merchants", new { name = "Anderer " + w.CanaryAccount }))).GetProperty("merchant").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await w.Owner.PutBytesAsync($"/api/merchants/{other}/picture", Images.RealPng(64))).StatusCode);
        foreach (var guest in w.Guests)
        {
            Assert.Equal(HttpStatusCode.OK, (await guest.RawGetAsync($"/api/merchants/{w.Merchant}/picture", withCookie: true)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.RawGetAsync($"/api/merchants/{other}/picture", withCookie: true)).StatusCode);   // no shared booking names it
            var names = (await guest.OkAsync(guest.Get($"/api/shares/merchants?accountId={w.Shared}"))).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(w.Merchant, names.Single().GetProperty("id").GetGuid());
            Assert.Empty(names.Single().EnumerateObject().Select(p => p.Name).Except(["color", "icon", "id", "name", "pictureVersion"]));
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/api/merchants/{w.Merchant}")).Status);                                       // the merchant itself is the owner's
        }
        foreach (var nobody in new[] { w.Invited, w.Stranger }) Assert.Equal(HttpStatusCode.NotFound, (await nobody.RawGetAsync($"/api/merchants/{w.Merchant}/picture", withCookie: true)).StatusCode);
    }

    [Fact]
    public async Task The_picker_shows_the_owners_categories_the_booked_ones_with_their_parents_to_a_viewer_and_the_whole_tree_to_an_editor()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var viewer = (await w.Viewer.OkAsync(w.Viewer.Get($"/api/shares/categories?accountId={w.Shared}"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToHashSet();
        var editor = (await w.Editor.OkAsync(w.Editor.Get($"/api/shares/categories?accountId={w.Shared}"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Contains(w.Food, viewer);
        Assert.Contains(w.Leisure, viewer);
        Assert.DoesNotContain(w.Housing, viewer);                                                                 // nobody booked it
        Assert.Contains(w.Housing, editor);
        Assert.True(editor.IsSupersetOf(viewer));
        Assert.Empty(editor.Intersect((await w.Stranger.OkAsync(w.Stranger.Get("/api/categories"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())));   // his own tree is apart
        foreach (var nobody in new[] { w.Invited, w.Stranger })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await nobody.Get($"/api/shares/categories?accountId={w.Shared}")).Status);
            Assert.Empty((await nobody.OkAsync(nobody.Get("/api/shares/categories"))).GetProperty("items").EnumerateArray());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await w.Editor.Get($"/api/shares/categories?accountId={w.Private}")).Status);
    }

    [Fact]
    public async Task A_share_never_changes_a_figure_of_either_person_the_sums_do_not_mix()
    {
        FinanceApp.SkipIfMissing();
        // before any share: a fresh owner with a book, a fresh guest with his own
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (owner, guest) = (await app.NewPersonAsync("mix-owner-" + tag), await app.NewPersonAsync("mix-guest-" + tag));
        var (ownerAccount, guestAccount) = (await owner.AccountAsync("Mein Konto"), await guest.AccountAsync("Sein Konto"));
        var day = DateTime.Now.AddDays(-3).ToString("yyyy-MM-dd");
        await owner.BookingAsync(ownerAccount, day, -40m, "Markt");
        await owner.BookingAsync(ownerAccount, day, 100m, "Gehalt");
        await owner.OkAsync(owner.Post($"/api/accounts/{ownerAccount}/balances", new { amount = 300m, currency = "EUR", asOf = day }));
        await guest.BookingAsync(guestAccount, day, -7m, "Laden");
        var figures = new[] { "/api/accounts/totals", "/api/wealth", "/api/analysis?period=month", "/api/forecast", "/api/hints", "/api/start", "/api/bookings", "/api/budgets", "/api/contracts", "/api/groups", "/api/categories", "/api/collections", "/api/merchants", "/api/bookings/ahead" };
        async Task<string[]> Take(Person p) => [.. await Task.WhenAll(figures.Select(async f => { var (s, b) = await p.Get(f); return $"{f} {(int)s} {Strip(b)}"; }))];
        var before = (await Take(owner), await Take(guest));
        await app.ShareAsync(owner, ownerAccount, guest, "editor");
        var after = (await Take(owner), await Take(guest));
        Assert.Equal(before.Item1, after.Item1);
        Assert.Equal(before.Item2, after.Item2);
        // and what the guest does on the shared account moves the owner's figures (it is the owner's account) and still none of the guest's own
        await guest.OkAsync(guest.Post("/api/bookings", new { accountId = ownerAccount, day, amount = -5m, currency = "EUR", counterparty = "Kiosk" }));
        Assert.Equal(before.Item2, await Take(guest));
        Assert.NotEqual(before.Item1.Single(x => x.StartsWith("/api/bookings ")), (await Take(owner)).Single(x => x.StartsWith("/api/bookings ")));
    }

    /// <summary>The answer without the moments that change by themselves (when it was made).</summary>
    private static string Strip(JsonElement body) => System.Text.RegularExpressions.Regex.Replace(body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText(), "\"(generatedAt|computedAt|at)\":\"[^\"]*\"", "");
}
