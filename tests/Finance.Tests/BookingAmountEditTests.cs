using System.Net;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Bookings;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The amount of a booking made by hand can be changed by its owner in the booking's dialog; a booking of the bank has no amount field and the server refuses an amount for it, however it is posted; a split keeps the amount its lines sum
/// to; 0 and text that is no number are refused. The service is called the way the page calls it, the page as the browser posts it.
/// </summary>
public class BookingAmountEditTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The service of the page, called as the person (the same scope a request has).</summary>
    private async Task<Result<BookingDto>> ChangeAsync(Person p, BookingChange change)
    {
        await using var owner = app.Services.CreateAsyncScope();
        var scope = owner.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(p.Cookie[(p.Cookie.IndexOf('=') + 1)..], None);
        return await scope.Run(owner.ServiceProvider.GetRequiredService<UpdateBooking>(), change, None);
    }

    private async Task<Guid> BankBookingAsync(Person p, Guid account, decimal amount)
    {
        var id = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at) values ($1, $2, $3, $4, 'booked', date '2026-11-10', $5, 'EUR', 'Laden Bank', 'LADEN BANK', now(), now())",
            None, id, p.Id, account, "file:" + id.ToString("N"), amount);
        return id;
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private Task<decimal> AmountAsync(Guid booking) => app.Db.ScalarAsync<decimal>("select amount from bookings where id = $1", None, booking);

    [Fact]
    public async Task The_service_changes_the_amount_of_a_booking_by_hand_and_notes_the_field_as_edited()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("betrag" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Dienst");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Dienst");
        var done = await ChangeAsync(p, new BookingChange(booking, "Notiz", false, -20.50m));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(-20.50m, await AmountAsync(booking));
        Assert.Equal(-20.50m, done.Value.Value);
        Assert.Contains("amount", string.Join(",", await app.Db.QueryAsync("select unnest(fields) from booking_origins where booking_id = $1 and effect = 'edited'", r => r.GetString(0), None, booking)));
    }

    [Fact]
    public async Task The_service_refuses_an_amount_for_a_booking_of_the_bank_and_leaves_it_as_it_was()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("bank" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Bank Dienst");
        var booking = await BankBookingAsync(p, account, -7.25m);
        var refused = await ChangeAsync(p, new BookingChange(booking, "Notiz", false, -1m));
        Assert.False(refused.Ok);
        Assert.Equal("booking.amount_bank", refused.Error!.Code);
        Assert.Equal(-7.25m, await AmountAsync(booking));
        Assert.Equal("", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, booking));   // nothing of the call was saved
        // the same amount is no change, and the note still saves
        var same = await ChangeAsync(p, new BookingChange(booking, "Nur Notiz", false, -7.25m));
        Assert.True(same.Ok, same.Error?.Code);
        Assert.Equal("Nur Notiz", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, booking));
    }

    [Fact]
    public async Task The_service_refuses_zero_too_many_digits_and_a_foreign_booking()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("null" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Null Dienst");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Null");
        var zero = await ChangeAsync(p, new BookingChange(booking, null, false, 0m));
        Assert.Equal("booking.zero", zero.Error!.Fields!["amount"]);
        var digits = await ChangeAsync(p, new BookingChange(booking, null, false, -1.234m));              // euro has two digits
        Assert.False(digits.Ok);
        Assert.True(digits.Error!.Fields!.ContainsKey("amount"));
        var stranger = await app.NewPersonAsync("fremd" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(404, (await ChangeAsync(stranger, new BookingChange(booking, null, false, -3m))).Error!.Status);
        Assert.Equal(-10m, await AmountAsync(booking));
    }

    [Fact]
    public async Task A_split_booking_by_hand_refuses_a_new_amount()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("teilung" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Teilung Dienst");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Teilung");
        var split = await PostAsync(p, $"/bookings/{booking}/split", ("currency", "EUR"), ("lines.0.amount", "-4"), ("lines.0.note", "a"), ("lines.1.amount", "-6"), ("lines.1.note", "b"));
        Assert.Equal(HttpStatusCode.SeeOther, split.Status);
        var refused = await ChangeAsync(p, new BookingChange(booking, null, false, -12m));
        Assert.False(refused.Ok);
        Assert.Equal("booking.amount_split", refused.Error!.Code);
        Assert.Equal(-10m, await AmountAsync(booking));
        // on the page the dialog comes back with the reason at the amount field, in the person's words, not as a page of its own
        var page = await PostAsync(p, $"/bookings/{booking}/edit", ("amount", "-12"), ("note", ""), ("shared", "0"));
        Assert.NotEqual(HttpStatusCode.SeeOther, page.Status);
        Assert.Contains("Erst die Aufteilung zurücknehmen", page.Html);
        Assert.Contains("name=\"amount\"", page.Html);
        Assert.Equal(-10m, await AmountAsync(booking));
        // the split taken back, the amount can change
        var back = await PostAsync(p, $"/bookings/{booking}/split", ("currency", "EUR"));
        Assert.Equal(HttpStatusCode.SeeOther, back.Status);
        Assert.True((await ChangeAsync(p, new BookingChange(booking, null, false, -12m))).Ok);
        Assert.Equal(-12m, await AmountAsync(booking));
    }

    [Fact]
    public async Task A_refund_by_hand_keeps_its_sign_but_its_amount_can_change()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("erstatt" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Erstattung Dienst");
        var spending = await p.BookingAsync(account, "2026-11-10", -30m, "Laden Erstattung");
        var refund = await p.BookingAsync(account, "2026-11-12", 10m, "Laden Erstattung zurück");
        await app.Db.ExecAsync("update bookings set refund_of_id = $2 where id = $1", None, refund, spending);
        // the refund and the spending it refunds keep their sign
        Assert.Equal("booking.amount_refund", (await ChangeAsync(p, new BookingChange(refund, null, false, -10m))).Error?.Code);
        Assert.Equal("booking.amount_refund", (await ChangeAsync(p, new BookingChange(spending, null, false, 30m))).Error?.Code);
        Assert.Equal(10m, await AmountAsync(refund));
        Assert.Equal(-30m, await AmountAsync(spending));
        // a new amount with the same sign is fine
        Assert.True((await ChangeAsync(p, new BookingChange(refund, null, false, 12.5m))).Ok);
        Assert.Equal(12.5m, await AmountAsync(refund));
    }

    [Fact]
    public async Task A_booking_by_hand_gets_a_new_amount_on_its_edit_page()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("seite" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Seite");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Seite");
        await p.BookingAsync(account, "2026-11-09", 100m, "Gehalt Seite");
        var saved = await PostAsync(p, $"/bookings/{booking}/edit", ("amount", "-20,50"), ("note", "korrigiert"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal($"/bookings/{booking}", saved.Location);
        Assert.Equal(-20.50m, await AmountAsync(booking));
        Assert.Equal("korrigiert", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, booking));
        // the form shows it again as it was typed: a comma, the digits of the currency
        var (_, form) = await GetAsync(p, $"/bookings/{booking}/edit");
        Assert.Contains("value=\"-20,50\"", form);
        // what the day list sums follows
        Assert.Equal(79.50m, await app.Db.ScalarAsync<decimal>("select sum(amount) from bookings where account_id = $1", None, account));
    }

    [Fact]
    public async Task The_edit_page_shows_the_amount_field_only_for_a_booking_by_hand()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("feld" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Feld");
        var byHand = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Feld");
        var bank = await BankBookingAsync(p, account, -7.25m);
        var (handStatus, hand) = await GetAsync(p, $"/bookings/{byHand}/edit");
        var (bankStatus, fromBank) = await GetAsync(p, $"/bookings/{bank}/edit");
        Assert.Equal(HttpStatusCode.OK, handStatus);
        Assert.Equal(HttpStatusCode.OK, bankStatus);
        Assert.Contains("name=\"amount\"", hand);
        Assert.DoesNotContain("name=\"amount\"", fromBank);
        Assert.Contains("name=\"note\"", fromBank);
    }

    [Fact]
    public async Task A_bank_booking_refuses_a_new_amount_also_when_posted_directly()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("direkt" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Direkt");
        var bank = await BankBookingAsync(p, account, -7.25m);
        var posted = await PostAsync(p, $"/bookings/{bank}/edit", ("amount", "-1,00"), ("note", "x"), ("shared", "0"));
        Assert.NotEqual(HttpStatusCode.SeeOther, posted.Status);
        Assert.Equal(-7.25m, await AmountAsync(bank));
        Assert.Equal(HttpStatusCode.Conflict, posted.Status);
        Assert.Contains("The amount of a booking from the bank cannot be changed", posted.Html);   // booking.amount_bank
        Assert.Equal("", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, bank));
    }

    [Fact]
    public async Task Zero_and_text_that_is_no_number_are_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("null" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Null");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Null Seite");
        var zero = await PostAsync(p, $"/bookings/{booking}/edit", ("amount", "0"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, zero.Status);
        Assert.Contains("f-amount-error", zero.Html);
        foreach (var bad in new[] { "abc", "12x", "", "1,2,3" })
        {
            var wrong = await PostAsync(p, $"/bookings/{booking}/edit", ("amount", bad), ("note", "nie"), ("shared", "0"));
            Assert.True(wrong.Status == HttpStatusCode.UnprocessableEntity, $"'{bad}' answered {wrong.Status}");
            Assert.Contains("f-amount-error", wrong.Html);
        }
        Assert.Equal(-10m, await AmountAsync(booking));
        Assert.Equal("", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, booking));
    }

    [Fact]
    public async Task Saving_without_changing_the_amount_keeps_working()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("gleich" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Betrag Gleich");
        var byHand = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Gleich");
        var bank = await BankBookingAsync(p, account, -7.25m);
        // a note alone (no amount field posted): both kinds
        var hand = await PostAsync(p, $"/bookings/{byHand}/edit", ("note", "nur Notiz"), ("shared", "0"));
        var fromBank = await PostAsync(p, $"/bookings/{bank}/edit", ("note", "nur Notiz Bank"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, hand.Status);
        Assert.Equal(HttpStatusCode.SeeOther, fromBank.Status);
        // the form of a booking by hand posts its amount as shown
        var same = await PostAsync(p, $"/bookings/{byHand}/edit", ("amount", "-10,00"), ("note", "gleich"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, same.Status);
        Assert.Equal(-10m, await AmountAsync(byHand));
        Assert.Equal(-7.25m, await AmountAsync(bank));
        Assert.Equal("nur Notiz Bank", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, bank));
        Assert.Equal("gleich", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, byHand));
    }
}
