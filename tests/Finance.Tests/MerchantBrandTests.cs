using Base.Data;
using Finance.Bookings;
using Finance.Merchants;

namespace Finance.Tests;

/// <summary>The built-in brands (ARCHITECTURE 13.2, "Brands"): every Amazon text of the bank is one merchant "Amazon". Invented data only (SEC-06).</summary>
public class MerchantBrandTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData("AMZN Mktp DE")]
    [InlineData("AMZN Mktp DE*2X3Y4Z")]
    [InlineData("Amazon Payments Europe S.C.A.")]
    [InlineData("AMAZON EU S.A R.L.")]
    [InlineData("Amazon.de")]
    [InlineData("AMZN Digital")]
    [InlineData("Amazon Prime")]
    public void Every_amazon_text_is_the_amazon_brand(string text) => Assert.Equal("Amazon", MerchantBrands.Find(Counterparty.Normalise(text)));

    [Theory]
    [InlineData("Amazonas Apotheke")]
    [InlineData("Dschungel Amazon Tours")]
    [InlineData("AMZNX Shop")]
    [InlineData("")]
    public void Other_texts_are_no_brand(string text) => Assert.Null(MerchantBrands.Find(Counterparty.Normalise(text)));

    [Fact]
    public async Task A_booking_with_an_amazon_text_gets_the_one_amazon_merchant_by_rule_and_a_chosen_merchant_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("br" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Girokonto");
        var a = await p.BookingAsync(account, "2026-11-10", -12m, "AMZN Mktp DE*2X3Y4Z");
        var b = await p.BookingAsync(account, "2026-11-11", -8m, "Amazon Payments Europe S.C.A.");
        var other = await p.BookingAsync(account, "2026-11-12", -5m, "Amazonas Apotheke");

        var merchants = await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1 and lower(name) = 'amazon'", None, p.Id);
        Assert.Equal(1L, merchants);
        var ma = await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, a);
        Assert.NotNull(ma);
        Assert.Equal(ma, await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, b));
        Assert.Equal("rule", await app.Db.ScalarAsync<string>("select merchant_source from bookings where id = $1", None, a));
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, other));

        // a merchant a person set is never replaced when the rules are applied again
        var mine = Guid.NewGuid();
        await app.Db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, 'Mein Laden', 'MEIN LADEN', now(), now())", None, mine, p.Id);
        await app.Db.ExecAsync("update bookings set merchant_id = $2, merchant_source = 'manual' where id = $1", None, b, mine);
        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(mine, await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, b));
    }
}
